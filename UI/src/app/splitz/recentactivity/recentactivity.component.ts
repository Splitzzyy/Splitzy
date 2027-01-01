import { Location } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, ViewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { catchError, merge, Observable, of, Subject, startWith, switchMap, takeUntil, tap } from 'rxjs';
import { MainLayoutComponent } from '../../layout/main-layout/main-layout.component';
import { IconComponent } from '../../shared/icon.component';
import { ExpenseDetailsComponent } from '../expense-details/expense-details.component';
import { ExpenseDetailsStore } from '../expense-details/expense-details.store';
import { PaymentDetailsComponent } from '../payment-details/payment-details.component';
import { SplitzService } from '../services/splitz.service';
import { ActivityItem } from '../splitz.model';
import { ActivityRowComponent } from './activity-row.component';
import { ActivityRow, activityRows, rowKey, target, targetSelector } from './activity-rows';

const AT_ONCE = 5;
const PAGE = 50;
/** So many are loaded again after a change: the API allows 60 requests a minute, for everything the person does */
const MOST_PAGES = 4;
const isLive = (row: ActivityRow) => !!target(row) && !row.deleted;

/**
 * What happened in all groups. The open expense or payment is in the address (?expense=23): from 1280px in a panel next to the
 * list, which starts with the first one without changing the address, below that in a dialog.
 */
@Component({
  selector: 'app-recentactivity',
  imports: [ActivityRowComponent, ExpenseDetailsComponent, IconComponent, PaymentDetailsComponent],
  providers: [ExpenseDetailsStore],
  templateUrl: './recentactivity.component.html'
})
export class RecentactivityComponent {
  private readonly splitzService = inject(SplitzService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly location = inject(Location);
  private readonly injector = inject(Injector);
  private readonly page: HTMLElement = inject(ElementRef).nativeElement;
  /** Has the form for a new expense */
  readonly frame = inject(MainLayoutComponent, { optional: true });

  readonly filters = [
    { kind: null, name: 'All', none: 'Nothing here yet' },
    { kind: 'expense', name: 'Expenses', none: 'No expenses yet' },
    { kind: 'payment', name: 'Payments', none: 'No payments yet' }
  ] as const;
  readonly filter = signal<(typeof this.filters)[number]>(this.filters[0]);

  /** Null until the first answer */
  readonly rows = signal<ActivityRow[] | null>(null);
  readonly failed = signal(false);
  readonly again = new Subject<void>();

  /** As the API sent them; `next` of the last one leads to older ones */
  private items: ActivityItem[] = [];
  /** Something changed since they were loaded: they have to be loaded from the start */
  private stale = true;
  readonly more = signal(false);
  /** One page more is wanted, and on its way */
  readonly loadingOlder = signal(false);
  readonly olderFailed = signal(false);
  private readonly older = new Subject<void>();
  @ViewChild('olderButton') private olderButton?: ElementRef<HTMLElement>;

  private readonly shown = computed(() => {
    const { kind } = this.filter();
    return (this.rows() ?? []).filter(row => !kind || row.kind === kind);
  });
  readonly days = computed(() => {
    const days = new Map<string, ActivityRow[]>();
    for (const row of this.shown().slice(0, this.drawn())) {
      days.set(row.day, [...days.get(row.day) ?? [], row]);
    }
    return [...days];
  });
  /** So many rows are in the page: all of them at once would block a slow phone */
  private readonly drawn = signal(AT_ONCE);

  private readonly media = matchMedia('(min-width: 80rem)'); // Tailwind's xl
  readonly wide = signal(this.media.matches);

  readonly target = target;
  private readonly inAddress = signal<string | null>(null);
  /** The first one that isn't deleted, and the same one for as long as it is in the list */
  private readonly first = signal<string | null>(null);
  /** With the close button, until another one is opened */
  private readonly closed = signal(false);
  readonly open = computed(() => this.closed() ? null : this.known(this.inAddress()) ?? (this.wide() ? this.first() : null));
  readonly openExpense = computed(() => Number(this.open()?.match(/^expense=(\d+)$/)?.[1]) || null);
  /** Has all of a payment. Of an expense only the group, which an older API doesn't send with the details. */
  readonly openRow = computed(() => this.rowOf(this.open()));

  @ViewChild('details') private details?: ExpenseDetailsComponent | PaymentDetailsComponent;
  /** The row that was clicked: an expense has more rows when it was edited */
  private opener?: HTMLElement;

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe(query => {
      const kind = ['payment', 'expense'].find(kind => Number(query.get(kind)));
      this.inAddress.set(kind ? `${kind}=${Number(query.get(kind))}` : null);
      if (this.inAddress()) this.closed.set(false);
    });

    merge(merge(this.splitzService.changed$, this.again).pipe(tap(() => this.stale = true)), this.older).pipe(
      startWith(null),
      switchMap(() => {
        const again = Math.min(Math.max(Math.ceil(this.items.length / PAGE), 1), MOST_PAGES);
        return (this.stale ? this.load([], again + Number(this.loadingOlder())) : this.load(this.items, 1)).pipe(catchError(() => of(null)));
      }),
      takeUntil(this.splitzService.session$),
      takeUntilDestroyed()
    ).subscribe(items => {
      const older = this.loadingOlder();
      this.loadingOlder.set(false);
      this.failed.set(!items && !older);
      this.olderFailed.set(!items && older);
      if (items) {
        const before = new Set(this.items.map(rowKey));
        this.items = items;
        this.stale = false;
        this.more.set(!!items.at(-1)?.next);
        this.setRows(activityRows(items));
        if (older) this.focusOlder(before);
      }
      this.drawMore();
    });

    const resized = () => this.wide.set(this.media.matches);
    this.media.addEventListener('change', resized);
    inject(DestroyRef).onDestroy(() => {
      this.media.removeEventListener('change', resized);
      clearTimeout(this.drawing);
    });
  }

  showOlder(): void {
    if (this.loadingOlder()) return;
    this.loadingOlder.set(true);
    this.failed.set(false);
    this.olderFailed.set(false);
    this.older.next();
  }

  /** The list and so many pages after it, one after the other */
  private load(list: ActivityItem[], pages: number): Observable<ActivityItem[]> {
    return this.splitzService.getRecentActivity(!this.rows(), PAGE, list.at(-1)?.next).pipe(switchMap(answer => {
      const page = answer ?? [];
      const known = new Set(list.map(rowKey));
      if (page.some(item => known.has(rowKey(item)))) throw new Error('An older API sent the newest ones again');
      const all = [...list.map(item => ({ ...item, next: null })), ...page];
      return pages > 1 && all.at(-1)?.next ? this.load(all, pages - 1) : of(all);
    }));
  }

  /** The first row after the ones that were there, unless the person went on to something else */
  private focusOlder(before: Set<string>): void {
    const focused = document.activeElement;
    if (focused !== document.body && focused !== this.olderButton?.nativeElement) return;
    const keys = this.items.map(rowKey);
    const added = new Set(keys.slice(Math.max(-1, ...keys.map((key, i) => before.has(key) ? i : -1)) + 1));
    const first = this.shown().findIndex(row => added.has(row.key));
    this.drawn.update(rows => Math.max(rows, first + 1));
    this.afterRender(() => (this.page.querySelectorAll<HTMLElement>('li[data-row]')[first]
      ?? this.olderButton?.nativeElement ?? this.page.querySelector<HTMLElement>('h1'))?.focus({ preventScroll: true }));
  }

  choose(filter: (typeof this.filters)[number]): void {
    this.filter.set(filter);
    this.drawn.set(AT_ONCE);
    this.drawMore();
  }

  private drawing?: ReturnType<typeof setTimeout>;

  private drawMore(): void {
    clearTimeout(this.drawing);
    if (this.drawn() < this.shown().length) this.drawing = setTimeout(() => {
      this.drawn.update(rows => rows + AT_ONCE);
      this.drawMore();
    });
  }

  async show(what: string, opener: HTMLElement): Promise<void> {
    this.opener = opener;
    const shown = await this.goTo(what);
    if (shown !== false && this.wide()) this.afterRender(() => this.details?.focus()); // a dialog takes the focus itself
  }

  /** `next`: whose row gets the focus */
  close(next = this.open()): void {
    this.closed.set(true);
    if (this.inAddress()) {
      if (this.cameFromList()) this.location.back();
      else this.router.navigate([], { relativeTo: this.route, replaceUrl: true });
    }
    this.focusRow(next);
  }

  private setRows(rows: ActivityRow[]): void {
    this.rows.set(rows);
    const live = rows.filter(isLive);
    if (!live.some(row => target(row) === this.first())) this.first.set(live.map(target)[0] ?? null);
  }

  private rowOf(what: string | null): ActivityRow | undefined {
    return this.rows()?.find(row => target(row) === what);
  }

  /** An expense is loaded from the API, a payment has to be in the list */
  private known(what: string | null): string | null {
    return what?.startsWith('payment') && !this.rowOf(what) ? null : what;
  }

  /** Deleted, or taken back. The new list is on its way; until then its rows are taken out here, and older deletions of an expense stay. */
  onGone(what: string): void {
    const rows = this.rows() ?? [];
    const others = rows.filter(row => target(row) !== what || row.deletion)
      .map(row => target(row) === what ? { ...row, deleted: true } : row);
    const at = rows.findIndex(row => target(row) === what);
    const next = target(others.slice(Math.max(at, 0)).find(isLive) ?? others.filter(isLive).at(-1) ?? {});
    const wasOpen = this.open() === what;
    this.setRows(others);
    if (!wasOpen) return;
    if (!this.wide() || !next) return this.close(next);
    this.first.set(next);
    if (this.inAddress()) this.goTo(next);
    this.focusRow(next);
  }

  /** One step in the history for all that are opened one after the other, so that Back closes them. */
  private goTo(what: string): Promise<boolean> {
    const replaceUrl = !!this.inAddress();
    return this.router.navigate([], {
      relativeTo: this.route, queryParams: Object.fromEntries([what.split('=')]), replaceUrl, state: { fromList: !replaceUrl || this.cameFromList() }
    });
  }

  private cameFromList(): boolean {
    return !!(this.location.getState() as { fromList?: boolean } | null)?.fromList;
  }

  private focusRow(what?: string | null): void {
    this.afterRender(() => {
      const rows = what ? [...this.page.querySelectorAll<HTMLElement>(targetSelector(what))] : [];
      (rows.find(row => row === this.opener) ?? rows[0] ?? this.page.querySelector<HTMLElement>('h1'))?.focus();
    });
  }

  private afterRender(run: () => void): void {
    afterNextRender(run, { injector: this.injector });
  }
}
