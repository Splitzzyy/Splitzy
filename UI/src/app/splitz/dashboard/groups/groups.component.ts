import { Location, NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { auditTime, catchError, EMPTY, filter, finalize, map, merge, of, startWith, Subject, switchMap, takeUntil } from 'rxjs';
import { DialogComponent } from '../../../shared/dialog.component';
import { IconComponent } from '../../../shared/icon.component';
import { MessagePageComponent } from '../../../shared/message-page.component';
import { MoneyPipe } from '../../../shared/money.pipe';
import { SplitzService } from '../../services/splitz.service';
import { Debt } from '../../splitz.model';
import { ExpenseDetailsComponent } from '../../expense-details/expense-details.component';
import { ExpenseDetailsStore } from '../../expense-details/expense-details.store';
import { ActivityRowComponent } from '../../recentactivity/activity-row.component';
import { apiErrorMessage } from '../../utils/api-error.util';
import { plainDayLabel } from '../../utils/day-label.util';
import { ExpenseModalComponent } from '../expense-modal/expense-modal.component';
import { MembersDialogComponent } from '../members-dialog/members-dialog.component';
import { SettleupComponent } from '../settleup/settleup.component';
import { BalancesComponent } from './balances.component';
import { GroupDebt, GroupOverview } from './group-overview';
import { GroupRow, groupRows } from './group-rows';
import { SpendingComponent } from './spending.component';

const ROWS_AT_FIRST = 30;
const AT_ONCE = 6;
const TABS = [{ id: 'expenses', name: 'Expenses' }, { id: 'balances', name: 'Balances' }, { id: 'spending', name: 'Spending' }] as const;
type Tab = typeof TABS[number]['id'];

/** One group: its expenses, who owes whom, and what it spends. Side by side from 1024px, below that as tabs (?tab=balances). */
@Component({
  selector: 'app-groups',
  // The details and the three forms are only used in @defer, so they are loaded when first opened
  imports: [ActivityRowComponent, BalancesComponent, DialogComponent, ExpenseDetailsComponent, ExpenseModalComponent, IconComponent, MembersDialogComponent, MessagePageComponent, MoneyPipe, NgTemplateOutlet, RouterLink, SettleupComponent, SpendingComponent],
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
  /** The rows that have every word of the search: name, who paid, amount. Commas don't matter, so 12400 finds ₹12,400.00 */
  readonly found = computed(() => {
    const plain = (text: string) => text.toLowerCase().replaceAll(',', '');
    const words = plain(this.query()).split(/\s+/);
    return this.rows().filter(row => words.every(word => plain(`${row.text} ${row.groupName}`).includes(word)));
  });
  /** The rest is behind "Show earlier expenses" */
  readonly limit = signal(ROWS_AT_FIRST);
  /** So many rows are in the page, up to the limit: all of them at once would block a slow phone */
  private readonly drawn = signal(0);
  readonly days = computed(() => {
    const days = new Map<string, GroupRow[]>();
    for (const row of this.found().slice(0, Math.min(this.drawn(), this.limit()))) days.set(row.day, [...days.get(row.day) ?? [], row]);
    return [...days.values()].map(rows => ({ label: plainDayLabel(rows[0].day), rows }));
  });
  readonly balance = computed(() => this.overview()!.userSummaries.find(person => person.userId === this.me)?.balance ?? 0);
  readonly balanceLabel = computed(() => this.balance() > 0 ? "You're owed" : this.balance() < 0 ? 'You owe'
    : !this.rows().length ? 'No expenses yet' : this.overview()!.userSummaries.some(person => person.balance) ? "You're settled" : 'Everyone is settled');
  /** People who were invited by email and have not signed up */
  readonly invited = computed(() => {
    const names = this.overview()!.members.filter(member => member.isRegistered === false).map(member => member.memberName);
    if (names.length > 3) names.splice(2, names.length, `${names.length - 2} others`);
    return names.length ? `${new Intl.ListFormat('en-GB').format(names)} ${names.length === 1 ? 'has' : 'have'} been invited by email.` : '';
  });

  /** The id of the expense whose details are open */
  readonly openExpense = signal<number | null>(null);
  readonly adding = signal(false);
  readonly saving = signal(false);
  readonly saveError = signal('');
  readonly showMembers = signal(false);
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
    this.limit.set(ROWS_AT_FIRST); // clearing it must not draw hundreds of rows at once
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
    if (this.drawn() >= Math.min(this.limit(), this.rows().length)) return;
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
      groupId: this.groupId, groupName: this.overview()!.name, amount: debt.amount,
      from: { id: debt.fromUserId, name: debt.fromName }, to: { id: debt.toUserId, name: debt.toName }
    } : 'any');
  }

  /** The focus goes back to its row. A deleted expense is in the list until the reload answers: then to the next one. */
  closeExpense(deleted = false): void {
    const id = this.openExpense();
    this.openExpense.set(null);
    afterNextRender(() => {
      const page = this.page.nativeElement;
      const rows = [...page.querySelectorAll<HTMLElement>('[data-expense]')];
      const at = rows.findIndex(row => row.dataset['expense'] === `${id}`);
      (rows[deleted ? at + 1 : at] ?? rows[at - 1] ?? page.querySelector<HTMLElement>('h1'))?.focus();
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
        if (this.destroyRef.destroyed) this.splitzService.show(this.saveError(), 'error');
      }
    });
  }

  closeAll(): void {
    this.openExpense.set(null);
    this.adding.set(false);
    this.settling.set(null);
    this.showMembers.set(false);
  }
}
