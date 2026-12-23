import { afterNextRender, Component, ElementRef, EventEmitter, inject, Injector, Input, OnDestroy, OnInit, Output, ViewChild } from '@angular/core';
import { finalize, tap } from 'rxjs';
import { AvatarComponent } from '../../../shared/avatar.component';
import { DialogComponent } from '../../../shared/dialog.component';
import { IconComponent } from '../../../shared/icon.component';
import { MoneyPipe } from '../../../shared/money.pipe';
import { SplitzService } from '../../services/splitz.service';
import { Debt, MemberBalance } from '../../splitz.model';
import { apiErrorMessage } from '../../utils/api-error.util';
import { IdempotencyKeys } from '../../utils/idempotency.util';

const paise = (rupees: number) => Math.round(rupees * 100);
const money = (paise: number) => new MoneyPipe().transform(paise / 100);
/** Read each time: another tab may have signed in as someone else, and requests use that session */
const signedInUser = () => localStorage.getItem('userId');

/**
 * Records a payment, and takes it back with Undo in the toast. Give it one `debt`, or `debts` with the same person in
 * several groups to ask for the group first, or only the `group` (an API without `debts`) to start with the two selects.
 * It reads its inputs once, when it opens.
 */
@Component({
  selector: 'app-settleup',
  imports: [AvatarComponent, DialogComponent, IconComponent, MoneyPipe],
  templateUrl: './settleup.component.html'
})
export class SettleupComponent implements OnInit, OnDestroy {
  @Input() debt?: Debt;
  @Input() debts: Debt[] = [];
  @Input() group?: { groupId: number; groupName: string };
  /** For "Change people". Without them the form loads them. */
  @Input() members: MemberBalance[] = [];
  /** The balances are different now, reload them. Once the form is gone, `SplitzService.paymentChanged` says so instead. */
  @Output() changed = new EventEmitter<void>();
  @Output() close = new EventEmitter<void>();

  @ViewChild('card') private card?: ElementRef<HTMLElement>;
  @ViewChild('closeButton') private closeButton?: ElementRef<HTMLElement>;

  /** The payment being recorded; undefined while the group has to be picked, or when nobody owes anything */
  current?: Omit<Debt, 'amount'>;
  /** At most this much can be paid, in paise */
  limit = 0;
  /** The payer owes more than that, but the receiver is owed only that */
  private capped = false;
  amount = '';
  choosingPeople = false;
  loading = false;
  saving = false;
  error = '';

  private people: MemberBalance[] = [];
  private me = 0;
  private readonly idempotencyKeys = new IdempotencyKeys();
  private destroyed = false;
  private readonly injector = inject(Injector);

  constructor(private splitzService: SplitzService) { }

  ngOnInit(): void {
    this.me = Number(this.splitzService.getUserId());
    this.people = this.members;
    const debt = this.debt ?? (this.debts.length === 1 ? this.debts[0] : undefined);
    if (debt) this.open(debt);
    else if (!this.debts.length && this.group) this.changePeople();
  }

  ngOnDestroy(): void { this.destroyed = true; }

  // ===== Texts =====

  get title(): string {
    return this.isMe((this.current ?? this.debts[0])?.from) ? 'Settle up' : 'Record payment';
  }

  get line(): string {
    const { from, to, groupName } = this.current!;
    return (this.isMe(from) ? `You pay ${to.name}` : `${from.name} paid ${this.isMe(to) ? 'you' : to.name}`) + `, in ${groupName}`;
  }

  get hint(): string {
    const { from, to } = this.current!;
    return this.isMe(from)
      ? `Pay ${to.name} your usual way first. Splitzy records the payment, it doesn't move money.`
      : `Record what ${this.isMe(to) ? 'you' : to.name} actually received. It can be part of the amount.`;
  }

  get note(): string {
    const { from, to } = this.current!;
    const typed = this.typed;
    if (typed === null) return 'Enter only digits, with at most two decimals';
    if (typed === 0) return 'Enter an amount';
    const left = money(Math.abs(this.limit - typed));
    if (typed > this.limit) {
      return `${left} more than ` + (this.capped
        ? (this.isMe(to) ? 'you are owed' : `${to.name} is owed`)
        : (this.isMe(from) ? 'you owe' : `${from.name} owes`));
    }
    if (typed < this.limit) {
      return this.capped ? `${this.isMe(to) ? 'You' : to.name} will still be owed ${left}` : `${this.isMe(from) ? 'You' : from.name} will still owe ${left}`;
    }
    return 'This settles everything ' + (this.isMe(from) ? `with ${to.name}` : this.isMe(to) ? `with ${from.name}` : 'between them');
  }

  private get changedText(): string {
    const { from, to } = this.current!;
    const payer = this.isMe(from) ? 'You owe' : `${from.name} owes`;
    return 'The balance has changed. ' + (
      !this.limit ? `${payer} ${this.isMe(to) ? 'you' : to.name} nothing now.`
        : this.capped ? `${this.isMe(to) ? 'You are' : `${to.name} is`} owed ${money(this.limit)} now.`
          : `${payer} ${money(this.limit)} now.`);
  }

  isMe(person?: { id: number }): boolean {
    return person?.id === this.me;
  }

  // ===== Amount =====

  /** The typed amount in paise, null if it isn't one with at most two decimals */
  get typed(): number | null {
    const text = this.amount.trim();
    return /^\d*\.?\d{0,2}$/.test(text) ? paise(Number(text) || 0) : null;
  }

  get valid(): boolean {
    return !!this.typed && this.typed <= this.limit;
  }

  useFull(): void {
    this.amount = (this.limit / 100).toFixed(2);
  }

  // ===== Group and people =====

  open(debt: Debt): void {
    this.current = debt;
    this.limit = paise(debt.amount);
    this.useFull();
  }

  get payers(): MemberBalance[] {
    return this.people.filter(p => paise(p.balance) < 0);
  }

  get receivers(): MemberBalance[] {
    return this.people.filter(p => paise(p.balance) > 0);
  }

  /** Not when the loaded balances say that nobody owes anything */
  get canChangePeople(): boolean {
    return !!(this.current || this.group) && !this.choosingPeople && (!this.people.length || !!this.payers.length);
  }

  changePeople(): void {
    if (this.people.length) return this.showPeople();
    this.loading = true;
    this.error = '';
    this.load((this.current ?? this.group!).groupId).pipe(finalize(() => this.loading = false)).subscribe({
      next: () => this.showPeople(),
      error: error => {
        this.error = apiErrorMessage(error, "The people of this group can't be loaded. Please try again.");
        this.focusCard();
      }
    });
  }

  private showPeople(): void {
    this.error = '';
    this.choosingPeople = true;
    this.pick(this.current?.from.id, this.current?.to.id);
    this.focusCard();
  }

  /** Someone who can't be picked is replaced by the signed-in person, or else by the first who can. */
  pick(payerId?: number, receiverId?: number): void {
    const choose = (list: MemberBalance[], id?: number) =>
      list.find(p => p.userId === id) ?? list.find(p => p.userId === this.me) ?? list[0];
    const [from, to] = [choose(this.payers, payerId), choose(this.receivers, receiverId)];
    this.error = '';
    if (!from || !to) {
      this.limit = 0;
      this.choosingPeople = false;
      this.error = 'Nobody owes anything in this group.';
      return;
    }
    const { groupId, groupName } = this.current ?? this.group!;
    this.current = { groupId, groupName, from: { id: from.userId, name: from.name }, to: { id: to.userId, name: to.name } };
    this.limitByBalances();
    this.useFull();
  }

  /** The API's own rule: not more than the payer owes, nor more than the receiver is owed */
  private limitByBalances(): void {
    const balance = (id: number) => paise(this.people.find(p => p.userId === id)?.balance ?? 0);
    const [owes, owed] = [-balance(this.current!.from.id), balance(this.current!.to.id)];
    this.limit = Math.max(0, Math.min(owes, owed));
    this.capped = owed < owes;
  }

  private load(groupId: number) {
    return this.splitzService.onFetchGroupData(groupId).pipe(tap(group => this.people = group.userSummaries ?? []));
  }

  /** For when the control that had the focus is gone. The card, not the amount: that would open a phone's keyboard. */
  focusCard(): void {
    afterNextRender(() => (this.card ?? this.closeButton)?.nativeElement.focus(), { injector: this.injector });
  }

  // ===== Saving =====

  save(): void {
    if (this.saving || this.loading || !this.valid) return;
    const { groupId, from, to } = this.current!;
    const user = signedInUser();
    this.saving = true;
    this.error = '';
    this.splitzService.onSettleExpense(this.idempotencyKeys.addTo(
      { groupId, paidByUserId: from.id, paidToUserId: to.id, amount: this.typed! / 100 })).subscribe({
      next: response => {
        this.saving = false;
        this.balancesChanged(groupId);
        this.close.emit();
        if (signedInUser() !== user) return;
        const id = response?.settlementId; // missing in an older API, which can't take it back
        this.splitzService.show('Payment recorded', 'success', undefined,
          id ? { label: 'Undo', run: () => this.undo(id, groupId, user) } : undefined);
      },
      error: error => {
        if (this.destroyed) {
          this.saving = false;
          if (signedInUser() === user) this.splitzService.show(apiErrorMessage(error, "The payment wasn't confirmed. Check the group."), 'error', 5000);
          return;
        }
        const message = apiErrorMessage(error, "The payment wasn't confirmed. Try again, it won't be recorded twice.");
        if (error?.status === 400) this.checkBalance(message);
        else this.fail(message);
      }
    });
  }

  private fail(message: string): void {
    this.saving = false;
    this.error = message;
  }

  /** The API refused the payment: probably someone else changed the balance meanwhile */
  private checkBalance(refusal: string): void {
    const { groupId, from, to } = this.current!;
    const [limit, wasFull] = [this.limit, this.typed === this.limit];
    this.load(groupId).subscribe({
      next: group => {
        const line = this.choosingPeople ? undefined : group.debts?.find((d: any) => d.fromUserId === from.id && d.toUserId === to.id);
        this.limitByBalances();
        if (line) {
          this.limit = paise(line.amount);
          this.capped = false;
        }
        if (this.limit === limit) return this.fail(refusal);
        if (wasFull) this.useFull(); // an amount the person typed stays
        this.fail(this.changedText);
        if (!this.limit) this.choosingPeople = false;
        this.balancesChanged(groupId);
        this.focusCard();
      },
      error: () => this.fail(refusal)
    });
  }

  /** From the toast, when this form is closed and perhaps another page is open */
  private undo(settlementId: number, groupId: number, user: string | null): void {
    if (signedInUser() !== user) return;
    this.splitzService.onTakeBackSettlement(settlementId).pipe(finalize(() => this.balancesChanged(groupId))).subscribe({
      next: () => this.splitzService.show('Payment taken back', 'success'),
      error: error => this.splitzService.show(apiErrorMessage(error, "Undo wasn't confirmed. Check the group."), 'error', 5000)
    });
  }

  private balancesChanged(groupId: number): void {
    if (this.destroyed) this.splitzService.paymentChanged.next(groupId);
    else this.changed.emit();
  }
}
