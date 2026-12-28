import { Location } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, ViewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { catchError, map, merge, of, Subject, startWith, switchMap, takeUntil } from 'rxjs';
import { MainLayoutComponent } from '../../layout/main-layout/main-layout.component';
import { IconComponent } from '../../shared/icon.component';
import { ExpenseDetailsComponent } from '../expense-details/expense-details.component';
import { ExpenseDetailsStore } from '../expense-details/expense-details.store';
import { SplitzService } from '../services/splitz.service';
import { ActivityRowComponent } from './activity-row.component';
import { ActivityRow, activityRows } from './activity-rows';

const AT_ONCE = 5;
const isLive = (row: ActivityRow) => !!row.expenseId && !row.deleted;

/**
 * What happened in all groups. The open expense is in the address (?expense=23): from 1280px in a panel next to the
 * list, which starts with the first one without changing the address, below that in a dialog.
 */
@Component({
  selector: 'app-recentactivity',
  imports: [ActivityRowComponent, ExpenseDetailsComponent, IconComponent],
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

  private readonly inAddress = signal<number | null>(null);
  /** The first expense that isn't deleted, and the same one for as long as it is in the list */
  private readonly first = signal<number | null>(null);
  /** With the close button, until another one is opened */
  private readonly closed = signal(false);
  readonly open = computed(() => this.closed() ? null : this.inAddress() ?? (this.wide() ? this.first() : null));
  /** An older API doesn't send the group with the details */
  readonly openRow = computed(() => this.rows()?.find(row => row.expenseId === this.open()));

  @ViewChild(ExpenseDetailsComponent) private details?: ExpenseDetailsComponent;
  /** The row that was clicked: an expense has more rows when it was edited */
  private opener?: HTMLElement;

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe(query => {
      this.inAddress.set(Number(query.get('expense')) || null);
      if (this.inAddress()) this.closed.set(false);
    });

    merge(this.splitzService.changed$, this.again).pipe(
      startWith(null),
      switchMap(() => this.splitzService.getRecentActivity(!this.rows()).pipe(map(items => activityRows(items ?? [])), catchError(() => of(null)))),
      takeUntil(this.splitzService.session$),
      takeUntilDestroyed()
    ).subscribe(rows => {
      this.failed.set(!rows);
      if (rows) this.setRows(rows);
      this.drawMore();
    });

    const resized = () => this.wide.set(this.media.matches);
    this.media.addEventListener('change', resized);
    inject(DestroyRef).onDestroy(() => {
      this.media.removeEventListener('change', resized);
      clearTimeout(this.drawing);
    });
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

  async show(expenseId: number, opener: HTMLElement): Promise<void> {
    this.opener = opener;
    const shown = await this.goTo(expenseId);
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
    if (!live.some(row => row.expenseId === this.first())) this.first.set(live[0]?.expenseId ?? null);
  }

  /** The new list is on its way; until then its rows are taken out here, and its older deletions stay. */
  onDeleted(expenseId: number): void {
    const rows = this.rows() ?? [];
    const others = rows.filter(row => row.expenseId !== expenseId || row.deletion)
      .map(row => row.expenseId === expenseId ? { ...row, deleted: true } : row);
    const at = rows.findIndex(row => row.expenseId === expenseId);
    const next = (others.slice(Math.max(at, 0)).find(isLive) ?? others.filter(isLive).at(-1))?.expenseId;
    const wasOpen = this.open() === expenseId;
    this.setRows(others);
    if (!wasOpen) return;
    if (!this.wide() || !next) return this.close(next);
    this.first.set(next);
    if (this.inAddress()) this.goTo(next);
    this.focusRow(next);
  }

  /** One step in the history for all expenses opened one after the other, so that Back closes them. */
  private goTo(expenseId: number): Promise<boolean> {
    const replaceUrl = !!this.inAddress();
    return this.router.navigate([], {
      relativeTo: this.route, queryParams: { expense: expenseId }, replaceUrl, state: { fromList: !replaceUrl || this.cameFromList() }
    });
  }

  private cameFromList(): boolean {
    return !!(this.location.getState() as { fromList?: boolean } | null)?.fromList;
  }

  private focusRow(expenseId?: number | null): void {
    this.afterRender(() => {
      const rows = [...this.page.querySelectorAll<HTMLElement>(`[data-expense="${expenseId}"]`)];
      (rows.find(row => row === this.opener) ?? rows[0] ?? this.page.querySelector<HTMLElement>('h1'))?.focus();
    });
  }

  private afterRender(run: () => void): void {
    afterNextRender(run, { injector: this.injector });
  }
}
