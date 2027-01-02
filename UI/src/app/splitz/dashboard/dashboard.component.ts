import { Component, DestroyRef, ElementRef, Injector, OnInit, ViewChild, afterNextRender, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { Subscription, takeUntil } from 'rxjs';

import { MainLayoutComponent } from '../../layout/main-layout/main-layout.component';
import { AvatarComponent } from '../../shared/avatar.component';
import { groupBalance, groupLook } from '../../shared/group-look';
import { IconComponent } from '../../shared/icon.component';
import { IconName } from '../../shared/icons';
import { currencySymbol, MoneyPipe } from '../../shared/money.pipe';
import { StartWithGroupComponent } from '../../shared/start-with-group.component';
import { TileComponent } from '../../shared/tile.component';
import { ExpenseDetailsComponent } from '../expense-details/expense-details.component';
import { ExpenseDetailsStore } from '../expense-details/expense-details.store';
import { PaymentDetailsComponent } from '../payment-details/payment-details.component';
import { ActivityRowComponent } from '../recentactivity/activity-row.component';
import { ActivityRow, activityRows, target } from '../recentactivity/activity-rows';
import { DashboardStore } from '../services/dashboard.store';
import { SplitzService } from '../services/splitz.service';
import { CurrencyBalances, Debt, PersonAmount } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';
import { debtsWith, SettleupComponent } from './settleup/settleup.component';

const LATEST = 4;
const people = (count: number, word: string) => `${word} ${!count ? 'nobody' : count === 1 ? '1 person' : count + ' people'}`;
/** A card without an amount: neither red nor green */
const NOTHING = 'bg-card text-mute inset-ring inset-ring-line';

/** In which groups the debt with a person is. An older API doesn't say. */
const where = (groups: PersonAmount['groups']) => !groups?.length ? '' : groups.length === 1 ? `in ${groups[0].groupName}` : `across ${groups.length} groups`;

/** Home: what the signed-in person owes and is owed, with whom, what happened last, and on a phone the groups. */
@Component({
  selector: 'app-dashboard',
  imports: [ActivityRowComponent, AvatarComponent, ExpenseDetailsComponent, IconComponent, MoneyPipe, PaymentDetailsComponent, RouterLink, SettleupComponent, StartWithGroupComponent, TileComponent],
  providers: [ExpenseDetailsStore],
  templateUrl: './dashboard.component.html'
})
export class DashboardComponent implements OnInit {
  readonly store = inject(DashboardStore);
  /** Opens the forms for an expense and a group */
  readonly frame = inject(MainLayoutComponent);
  private readonly splitzService = inject(SplitzService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);

  /** Null until they are loaded */
  readonly groups = computed(() => this.store.data() && (this.store.data()!.groupWiseSummary ?? []).map(group =>
    ({ ...group, look: groupLook(group.groupName), ...groupBalance(group.netBalance, group.currency) })));
  /** Whom the person owes first, then by amount */
  readonly people = computed(() => {
    const byAmount = (list: PersonAmount[] | undefined, owe: boolean) =>
      [...list ?? []].sort((a, b) => b.amount - a.amount).map(person => ({ ...person, owe, where: where(person.groups), others: this.others(person.id) }));
    return [...byAmount(this.store.shown()?.oweTo, true), ...byAmount(this.store.shown()?.owedFrom, false)];
  });
  /** Not when debts in different groups cancel out: those are still to be paid. */
  readonly settled = computed(() => !this.people().length && !this.groups()?.some(group => group.netBalance));
  readonly cards = computed((): { label: string; icon: IconName; amount: number; note: string; look: string }[] => {
    const { totalBalance = 0, youOwe = 0, youAreOwed = 0, oweTo, owedFrom, currency } = this.store.shown() ?? {};
    return [
      {
        label: totalBalance > 0 ? "Overall, you're owed" : totalBalance < 0 ? 'Overall, you owe' : this.settled() ? "You're all settled" : "Overall, you're even",
        icon: 'wallet', amount: Math.abs(totalBalance), note: this.store.balances().length > 1 ? `Across your ${currency} groups` : 'Across all your groups', look: 'bg-hero text-on-hero'
      },
      { label: 'You owe', icon: 'arrow-up', amount: youOwe, note: people(oweTo?.length ?? 0, 'to'), look: youOwe ? 'bg-owe-bg text-owe' : NOTHING },
      { label: "You're owed", icon: 'arrow-down', amount: youAreOwed, note: people(owedFrom?.length ?? 0, 'by'), look: youAreOwed ? 'bg-get-bg text-get' : NOTHING }
    ];
  });

  /** What is open with a person in the currencies not shown. The amount says the currency if it has no symbol of its own: AED 385.00 */
  private others(id: number) {
    const inCurrency = ({ currency, oweTo, owedFrom }: CurrencyBalances) => [
      ...(oweTo ?? []).map(person => ({ ...person, owe: true })), ...(owedFrom ?? []).map(person => ({ ...person, owe: false }))
    ].filter(person => person.id === id).map(({ amount, owe }) => ({ currency, amount, owe, name: currencySymbol(currency).length > 1 ? '' : ` in ${currency}` }));
    return this.store.balances().filter(({ currency }) => currency !== this.store.shown().currency).flatMap(inCurrency);
  }

  /** Shows another currency, and stays at the person */
  showOther(currency: string, id: number): void {
    this.store.pick(currency);
    afterNextRender(() => document.querySelector<HTMLElement>(`#person-${id} ~ div button`)?.focus(), { injector: this.injector });
  }

  /** What the open settle-up form was opened with */
  readonly settling = signal<Debt[] | null>(null);
  readonly reminders = signal<Record<number, 'sending' | 'sent' | undefined>>({});

  /** The newest activity, null until the first answer */
  readonly latest = signal<ActivityRow[] | null>(null);
  readonly latestFailed = signal(false);
  private latestRequest?: Subscription;
  /** The row whose expense or payment is open */
  readonly opened = signal<ActivityRow | null>(null);
  private opener?: HTMLElement;
  @ViewChild('latestTitle') private latestTitle?: ElementRef<HTMLElement>;

  /** Read each time: known before the balances are, and a new name shows at once. */
  get firstName(): string | undefined {
    return localStorage.getItem('userName')?.trim().split(/\s+/)[0];
  }

  constructor() {
    const { changed$, paymentChanged, session$ } = this.splitzService;
    changed$.pipe(takeUntil(session$), takeUntilDestroyed()).subscribe(() => this.loadLatest());
    paymentChanged.pipe(takeUntil(session$), takeUntilDestroyed()).subscribe(() => this.refresh());
  }

  ngOnInit(): void {
    this.store.load();
    this.loadLatest();
  }

  /** Something may have changed. After a change sent from here, this joins the requests that are running. */
  refresh(): void {
    this.store.load();
    if (this.latestRequest!.closed) this.loadLatest();
  }

  loadLatest(): void {
    this.latestRequest?.unsubscribe();
    this.latestFailed.set(false);
    this.latestRequest = this.splitzService.getRecentActivity(false, LATEST)
      .pipe(takeUntil(this.splitzService.session$), takeUntilDestroyed(this.injector.get(DestroyRef))).subscribe({
        next: items => this.latest.set(activityRows((items ?? []).slice(0, LATEST))),
        error: () => this.latestFailed.set(true)
      });
  }

  open(row: ActivityRow, opener: HTMLElement): void {
    this.opener = opener;
    this.opened.set(row);
  }

  /** `gone`: deleted, or taken back. Its rows go at once, the new list is on its way. */
  closeRow(gone?: ActivityRow): void {
    if (gone) this.latest.update(rows => rows!.filter(row => target(row) !== target(gone)));
    this.opened.set(null);
    afterNextRender(() => (this.opener?.isConnected ? this.opener : this.latestTitle?.nativeElement)?.focus(), { injector: this.injector });
  }

  /** Records a payment to this person, or from them when they owe */
  settle({ id, name, groups, owe }: PersonAmount & { owe: boolean }): void {
    const { userId, userName, groupWiseSummary } = this.store.data()!;
    if (groups?.length) {
      this.settling.set(debtsWith({ id, name }, { id: userId, name: userName }, groups, this.store.shown().currency));
      return;
    }
    // An older API doesn't say in which group. The debt can only be in one where the signed-in person owes, or is owed, something.
    const possible = groupWiseSummary?.filter(group => owe ? group.netBalance < 0 : group.netBalance > 0) ?? [];
    this.router.navigate(possible.length === 1 ? ['/group', userId, possible[0].groupId] : ['/all-groups']);
  }

  remind({ id, name, amount }: PersonAmount): void {
    if (this.reminders()[id]) return;
    const set = (state?: 'sending' | 'sent') => this.reminders.update(all => ({ ...all, [id]: state }));
    const refused = (message: string) => {
      set();
      this.splitzService.show(message, 'error', 5000);
    };
    const fallback = "The reminder wasn't sent. Please try again.";
    set('sending');
    this.splitzService.sendReminder({ owedUserId: id, owedToUserId: this.store.data()!.userId, amount, currency: this.store.shown().currency }).subscribe({
      next: answer => {
        if (!answer?.success) return refused(answer?.message || fallback);
        set('sent');
        this.splitzService.show(`Reminder sent to ${name}`, 'success');
      },
      error: error => refused(apiErrorMessage(error, fallback))
    });
  }
}
