import { Location, NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { auditTime, catchError, debounceTime, EMPTY, filter, finalize, map, merge, of, startWith, Subject, switchMap, takeUntil } from 'rxjs';
import { DialogComponent } from '../../../shared/dialog.component';
import { groupLook } from '../../../shared/group-look';
import { IconComponent } from '../../../shared/icon.component';
import { MessagePageComponent } from '../../../shared/message-page.component';
import { currencyName, MoneyPipe } from '../../../shared/money.pipe';
import { SplitzService } from '../../services/splitz.service';
import { Debt } from '../../splitz.model';
import { ExpenseDetailsComponent } from '../../expense-details/expense-details.component';
import { ExpenseDetailsStore } from '../../expense-details/expense-details.store';
import { PaymentDetailsComponent } from '../../payment-details/payment-details.component';
import { ActivityRowComponent } from '../../recentactivity/activity-row.component';
import { target, targetSelector } from '../../recentactivity/activity-rows';
import { apiErrorMessage } from '../../utils/api-error.util';
import { plainDayLabel } from '../../utils/day-label.util';
import { ExpenseModalComponent } from '../expense-modal/expense-modal.component';
import { MembersDialogComponent } from '../members-dialog/members-dialog.component';
import { SettleupComponent } from '../settleup/settleup.component';
import { BalancesComponent } from './balances.component';
import { ChangeCurrencyComponent } from './change-currency.component';
import { GroupDebt, GroupOverview } from './group-overview';
import { GroupRow, groupRows, searchable } from './group-rows';
import { SpendingComponent } from './spending.component';

const ROWS_AT_FIRST = 30;
const AT_ONCE = 6;
const TABS = [{ id: 'expenses', name: 'Expenses' }, { id: 'balances', name: 'Balances' }, { id: 'spending', name: 'Spending' }] as const;
type Tab = typeof TABS[number]['id'];

/** One group: its expenses, who owes whom, and what it spends. Side by side from 1024px, below that as tabs (?tab=balances). */
@Component({
  selector: 'app-groups',
  // The details and the three forms are only used in @defer, so they are loaded when first opened
  imports: [ActivityRowComponent, BalancesComponent, ChangeCurrencyComponent, DialogComponent, ExpenseDetailsComponent, ExpenseModalComponent, IconComponent, MembersDialogComponent, MessagePageComponent, MoneyPipe, NgTemplateOutlet, PaymentDetailsComponent, RouterLink, SettleupComponent, SpendingComponent],
  providers: [ExpenseDetailsStore],
  templateUrl: './groups.component.html'
})
export class GroupsComponent {
  private readonly splitzService = inject(SplitzService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  private readonly page = inject<ElementRef<HTMLElement>>(ElementRef);

  /** Another group is another page, see PageReuseStrategy */
  readonly groupId = Number(this.route.snapshot.params['groupId']);
  readonly me = Number(this.splitzService.getUserId()); // not the one in the address: the link may come from someone else

  /** Null until the first answer. During a later request, or when one fails, the last answer stays. */
  readonly overview = signal<GroupOverview | null>(null);
  readonly failed = signal(false);
  /** Deleted, not a member, or no group's number in the address */
  readonly notFound = signal(!this.groupId);
  readonly reload = new Subject<void>();

  readonly tabs = TABS;
  readonly tab = toSignal(this.route.queryParamMap.pipe(
    map((query): Tab => TABS.find(tab => tab.id === query.get('tab'))?.id ?? 'expenses')), { requireSync: true });

  readonly rows = computed(() => groupRows(this.overview()!, this.me));
  readonly query = signal('');
  /** The rows that have every word of the search */
  readonly found = computed(() => {
    const words = searchable(this.query()).split(/\s+/).filter(Boolean);
    return words.length ? this.rows().filter(row => words.every(word => row.search.includes(word))) : this.rows();
  });
  readonly result = computed(() => {
    if (!this.query().trim()) return '';
    const count = this.found().length;
    return !count ? 'Nothing matches' : count === 1 ? '1 result' : `${count} results`;
  });
  /** The same for screen readers, once the typing pauses */
  readonly announced = toSignal(toObservable(this.result).pipe(debounceTime(300)), { initialValue: '' });
  /** The rest is behind "Show earlier expenses" */
  readonly limit = signal(ROWS_AT_FIRST);
  /** So many rows are in the page, up to the limit: all of them at once would block a slow phone */
  private readonly drawn = signal(0);
  /** The names of the days shown so far, new after each answer. Making one is too slow to do it again for every key of a search. */
  private readonly dayNames = computed(() => (this.rows(), new Map<string, string>()));
  readonly days = computed(() => {
    const days = new Map<string, GroupRow[]>();
    for (const row of this.found().slice(0, Math.min(this.drawn(), this.limit()))) {
      const rows = days.get(row.day);
      if (rows) rows.push(row);
      else days.set(row.day, [row]);
    }
    const names = this.dayNames();
    return [...days].map(([day, rows]) => {
      if (!names.has(day)) names.set(day, plainDayLabel(day));
      return { label: names.get(day)!, rows };
    });
  });
  readonly balance = computed(() => this.overview()!.userSummaries.find(person => person.userId === this.me)?.balance ?? 0);
  readonly look = computed(() => this.overview() && groupLook(this.overview()!.name));
  readonly balanceLabel = computed(() => this.balance() > 0 ? "You're owed" : this.balance() < 0 ? 'You owe'
    : !this.rows().length ? 'No expenses yet' : this.overview()!.userSummaries.some(person => person.balance) ? "You're settled" : 'Everyone is settled');
  /** People who were invited by email and have not signed up */
  readonly invited = computed(() => {
    const names = this.overview()!.members.filter(member => member.isRegistered === false).map(member => member.memberName);
    if (names.length > 3) names.splice(2, names.length, `${names.length - 2} others`);
    return names.length ? `${new Intl.ListFormat('en-GB').format(names)} ${names.length === 1 ? 'has' : 'have'} been invited by email.` : '';
  });

  /** The id of the expense whose details are open */
  /** Its expense or payment is open */
  readonly openRow = signal<GroupRow | null>(null);
  readonly adding = signal(false);
  readonly saving = signal(false);
  readonly saveError = signal('');
  readonly showMembers = signal(false);
  readonly changingCurrency = signal(false);
  readonly currencyName = currencyName;
  /** The debt to settle, or 'any' to choose the people in the form */
  readonly settling = signal<Debt | 'any' | null>(null);

  private readonly sections = viewChild<ElementRef<HTMLElement>>('sections');
  /** The page before was one of this app: not after an invite link or a reload */
  private readonly canGoBack: boolean;

  constructor() {
    this.destroyRef.onDestroy(() => clearTimeout(this.drawing));
    const opened = this.router.getCurrentNavigation();
    this.canGoBack = !!opened?.previousNavigation && opened.trigger !== 'popstate' && !opened.extras.replaceUrl;

    merge(
      // The members dialog says itself when to reload: not after leaving or deleting the group
      this.splitzService.changed$.pipe(filter(() => !this.showMembers())),
      this.splitzService.paymentChanged.pipe(filter(groupId => groupId === this.groupId)),
      this.reload
    ).pipe(
      auditTime(0), // most changes are reported twice, by the service and by the form
      startWith(null),
      switchMap(() => this.notFound() ? EMPTY : this.splitzService.onFetchGroupData(this.groupId, !this.overview()).pipe(
        map((group: GroupOverview) => ({ group, status: 0 })), catchError(error => of({ group: null, status: error?.status })))),
      takeUntil(this.splitzService.session$),
      takeUntilDestroyed()
    ).subscribe(({ group, status }) => {
      this.notFound.set([400, 403, 404].includes(status)); // 400: the number is too large for a group's
      this.failed.set(!group);
      if (!group) return;
      this.overview.set(group);
      this.drawMore();
    });
  }

  /** To the page before if it can, so that its filter or position stays. */
  goBack(): void {
    if (this.canGoBack) this.location.back();
    else this.router.navigate(['/all-groups']);
  }

  /** Replaces the address: Back leaves the group, and coming back opens the same tab. */
  show(tab: Tab): void {
    this.router.navigate([], { relativeTo: this.route, queryParams: { tab: tab === 'expenses' ? null : tab }, queryParamsHandling: 'merge', replaceUrl: true });
    const top = this.sections()?.nativeElement.offsetTop ?? 0;
    if (scrollY > top) scrollTo(0, top);
  }

  search(query: string): void {
    this.query.set(query);
    // Clearing it, or "Show earlier expenses" after that, must not draw all rows of before at once
    this.limit.set(ROWS_AT_FIRST);
    this.drawn.update(rows => Math.min(rows, ROWS_AT_FIRST));
    this.drawMore(); // it stops when a search has few results
  }

  showEarlier(): void {
    const first = this.limit();
    this.limit.set(first * 2);
    this.drawMore();
    afterNextRender(() => this.sections()!.nativeElement.querySelectorAll<HTMLElement>('li[data-row]')[first]?.focus({ preventScroll: true }), { injector: this.injector });
  }

  private drawing?: ReturnType<typeof setTimeout>;

  private drawMore(): void {
    clearTimeout(this.drawing);
    if (this.drawn() >= Math.min(this.limit(), this.found().length)) return;
    this.drawn.update(rows => rows + AT_ONCE);
    this.drawing = setTimeout(() => this.drawMore());
  }

  /** From the bar at the bottom of a phone, which is there when the person owes something. */
  settleUp(): void {
    const mine = this.overview()!.debts?.filter(debt => debt.fromUserId === this.me);
    if (mine && mine.length !== 1) this.show('balances'); // each has its own button there
    else this.settle(mine?.[0] ?? null);
  }

  settle(debt: GroupDebt | null): void {
    this.settling.set(debt ? {
      groupId: this.groupId, groupName: this.overview()!.name, currency: this.overview()!.currency, amount: debt.amount,
      from: { id: debt.fromUserId, name: debt.fromName }, to: { id: debt.toUserId, name: debt.toName }
    } : 'any');
  }

  /** The focus goes back to its row. What is deleted or taken back is in the list until the reload answers: then to the next one. */
  closeRow(gone = false): void {
    const selector = targetSelector(target(this.openRow()!)!);
    this.openRow.set(null);
    afterNextRender(() => {
      const page = this.page.nativeElement;
      const rows = [...page.querySelectorAll<HTMLElement>('[data-row] button')];
      const at = rows.findIndex(row => row.matches(selector));
      (rows[gone ? at + 1 : at] ?? rows[at - 1] ?? page.querySelector<HTMLElement>('h1'))?.focus();
    }, { injector: this.injector });
  }

  addExpense(): void {
    this.saveError.set('');
    this.adding.set(true);
  }

  save(expense: unknown): void {
    if (this.saving()) return; // a double click, before the button is disabled
    this.saving.set(true);
    this.saveError.set('');
    this.splitzService.onSaveExpense(expense).pipe(finalize(() => this.saving.set(false))).subscribe({
      next: () => {
        this.adding.set(false);
        this.search(''); // otherwise the new one may be hidden
        this.splitzService.show('Expense added', 'success');
      },
      error: error => {
        this.saveError.set(apiErrorMessage(error, 'Could not add the expense. Please try again.'));
        if (error?.error?.code === 'CURRENCY_CHANGED') this.reload.next(); // the form then shows the new one
        if (this.destroyRef.destroyed) this.splitzService.show(this.saveError(), 'error');
      }
    });
  }

  closeAll(): void {
    this.openRow.set(null);
    this.adding.set(false);
    this.settling.set(null);
    this.showMembers.set(false);
    this.changingCurrency.set(false);
  }
}
