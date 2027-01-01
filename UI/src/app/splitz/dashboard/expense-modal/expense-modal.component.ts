import { NgTemplateOutlet } from '@angular/common';
import { Component, EventEmitter, Input, OnChanges, OnDestroy, OnInit, Output, SimpleChanges } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Subscription } from 'rxjs';
import { AmountLimitDirective } from '../../../shared/amount-limit.directive';
import { AvatarComponent } from '../../../shared/avatar.component';
import { DatePickerComponent } from '../../../shared/date-picker.component';
import { DialogComponent } from '../../../shared/dialog.component';
import { groupLook } from '../../../shared/group-look';
import { IconComponent } from '../../../shared/icon.component';
import { currencySymbol, MoneyPipe, RUPEES } from '../../../shared/money.pipe';
import { lookOf } from '../../../shared/tile.component';
import { SplitzService } from '../../services/splitz.service';
import { ExpenseCategory, ExpensePayment, SplitMember } from '../../splitz.model';
import { apiErrorMessage } from '../../utils/api-error.util';
import { dayInIndia, expenseDay } from '../../utils/day-label.util';
import { categorizeExpense } from '../../utils/expense-categorizer.util';
import { IdempotencyKeys } from '../../utils/idempotency.util';
import { isSplitTotalAccepted, MAX_AMOUNT, roundToPaise, splitEqually, toPaise } from '../../utils/split-amounts.util';

/** localStorage: the group of the expense saved last in this browser */
const LAST_GROUP = 'lastGroupId';

@Component({
  selector: 'app-expense-modal',
  standalone: true,
  imports: [NgTemplateOutlet, FormsModule, AmountLimitDirective, AvatarComponent, DatePickerComponent, DialogComponent, IconComponent, MoneyPipe],
  templateUrl: './expense-modal.component.html',
  styleUrls: ['./expense-modal.component.css']
})
export class ExpenseModalComponent implements OnInit, OnChanges, OnDestroy {
  @Input() groupId!: number;
  /** To choose from when no group is given (opened from Home or +) */
  @Input() groups: { groupId: number; groupName: string; currency?: string }[] = [];
  /** Start with a group in this currency, when none is given */
  @Input() startCurrency?: string;
  @Input() members: any[] = [];
  @Input() currentUserId!: number;
  @Input() addOrEdit: 'Add' | 'Edit' | null = null;
  @Input() expenseId: number | null = null;
  /** The parent is saving; it closes the form once that worked, so a failure keeps what was typed. */
  @Input() saving = false;
  /** Why it could not be saved */
  @Input() error = '';
  @Output() close = new EventEmitter<void>();
  @Output() save = new EventEmitter<any>();
  @Output() edit = new EventEmitter<any>();

  amount: number | null = null;
  description: string = '';
  paidBy: number | null = null;
  /** Several payers, each with an amount (#189); off means paidBy paid it all. */
  multiplePayers = false;
  /** The API accepts several payers; until it says so only one payer can be picked. */
  multiplePayersSupported = false;
  /** What each member paid, by member id, while multiplePayers is on. */
  paidAmounts: Record<number, number> = {};
  splitMembers: SplitMember[] = [];
  isUnequalSplit: boolean = false;
  selectedCategory: ExpenseCategory = ExpenseCategory.Uncategorized;
  /** The API stores the date and the note; until it says so the form doesn't ask for them. */
  dateAndNoteSupported = false;
  /** Like 2026-12-12, and empty while it isn't a whole date. Never made into a Date: that could move it by a day. */
  date = dayInIndia(Date.now());
  note = '';
  /** What the form started with. An edit sends only what the person changed. */
  private saved = { date: this.date, note: '' };
  /** The members of the chosen group, or the expense to edit */
  loading = false;
  loadError = '';

  private request?: Subscription;
  /** Shares entered by a person stay when the total or the people change; until then they are kept equal. */
  private sharesTyped = false;
  /** The equal shares of the expense to edit, by member id. They stay while the amount and the people are the same. */
  private savedShares = new Map<number, number>();
  private categoryDebounceTimer: any = null;
  /** Only a category guessed from the text changes with the text. */
  private categoryFrom: 'text' | 'stored' | 'person' = 'text';
  private readonly idempotencyKeys = new IdempotencyKeys();

  ExpenseCategory = ExpenseCategory;
  readonly groupLook = groupLook;
  categoryList = Object.entries(ExpenseCategory)
    .filter(([, value]) => typeof value === 'number')
    .map(([key, value]) => ({ label: key, value: value as ExpenseCategory, icon: lookOf(value as ExpenseCategory).icon }));

  constructor(private splitzService: SplitzService) { }

  ngOnInit() {
    // The group page doesn't say who is signed in
    this.currentUserId = Number(this.currentUserId || localStorage.getItem('userId'));
    this.setMembers(this.members);

    this.splitzService.supportsMultiplePayers().subscribe(supported => this.multiplePayersSupported = supported);
    this.splitzService.supportsDateAndNote().subscribe(supported => this.dateAndNoteSupported = supported);

    if (this.addOrEdit === 'Edit' && this.expenseId) this.loadExpense();
    else this.chooseFirstGroup();
  }

  /** The groups may arrive after the form was opened. */
  ngOnChanges({ groups }: SimpleChanges) {
    if (groups && !groups.firstChange) this.chooseFirstGroup();
  }

  ngOnDestroy() {
    clearTimeout(this.categoryDebounceTimer);
    this.request?.unsubscribe();
  }

  /** Of the chosen group */
  get currency(): string | undefined {
    return this.groups.find(g => g.groupId === this.groupId)?.currency;
  }

  get symbol(): string {
    return currencySymbol(this.currency);
  }

  /** The list says which group has which */
  get severalCurrencies(): boolean {
    return new Set(this.groups.map(g => g.currency ?? RUPEES)).size > 1;
  }

  /** The group page may leave out the groups: then there is no name to show. */
  isGroupKnown(): boolean {
    return this.groups.some(g => g.groupId === this.groupId);
  }

  nameOf(member: SplitMember): string {
    return member.id === this.currentUserId ? 'You' : member.name;
  }

  isChecked(event: Event): boolean {
    return (event.target as HTMLInputElement).checked;
  }

  /** Scrolling with the pointer over a focused amount would change it. */
  onWheel({ target }: Event) {
    if (target instanceof HTMLInputElement && target === document.activeElement) target.blur();
  }

  /** So that typing replaces the amount */
  selectText(event: Event) {
    (event.target as HTMLInputElement).select();
  }

  /** The group used last in this browser, unless one was given. Home shows one currency: then only a group in that one. */
  private chooseFirstGroup() {
    if (this.groupId != null) return;
    const last = Number(localStorage.getItem(LAST_GROUP));
    const fitting = this.groups.filter(g => g.currency === this.startCurrency);
    const groups = this.startCurrency && fitting.length ? fitting : this.groups;
    const group = groups.find(g => g.groupId === last) ?? groups[0];
    if (group) this.changeGroup(group.groupId);
  }

  changeGroup(groupId: number) {
    this.groupId = groupId;
    this.load();
  }

  load() {
    this.request?.unsubscribe(); // an older answer must not replace the people of the group chosen last
    if (this.addOrEdit === 'Edit') this.loadExpense();
    else this.loadMembers();
  }

  private loadMembers() {
    this.setMembers([]);
    this.loading = true;
    this.loadError = '';
    this.request = this.splitzService.onFetchGroupData(this.groupId).subscribe({
      next: group => {
        this.loading = false;
        this.setMembers(group.members ?? []);
      },
      error: error => this.failed(apiErrorMessage(error, "Couldn't load the people of this group."))
    });
  }

  private setMembers(members: any[]) {
    // By id, whatever order they arrive in: splitEqually depends on it
    this.splitMembers = members.map((member): SplitMember => ({
      name: member.memberName || member.name || 'Unknown',
      isPending: member.isRegistered === false,
      isSelected: this.addOrEdit !== 'Edit',
      id: member.memberId || member.id,
      amount: 0,
      customAmount: 0
    })).sort((a, b) => a.id - b.id);
    if (this.currentUserId) this.paidBy = this.currentUserId;
    this.multiplePayers = false;
    this.sharesTyped = false;
    if (this.isUnequalSplit) this.initializeUnequalSplit();
  }

  private loadExpense() {
    this.loading = true;
    this.loadError = '';
    this.request = this.splitzService.onGetExpenseDetails(this.expenseId!).subscribe({
      next: (response) => {
        if (!response.success) return this.failed(response.message);
        this.loading = false;
        this.expenseId = response.data.expenseId;
        this.description = response.data.name;
        this.amount = response.data.amount;
        this.paidBy = response.data.paidBy.userId;
        const payments: ExpensePayment[] = response.data.payments ?? [];
        if (payments.length > 1) {
          this.multiplePayers = true;
          this.paidAmounts = Object.fromEntries(this.splitMembers.map(m =>
            [m.id, payments.find(p => p.userId === m.id)?.amount ?? 0]));
        }
        this.selectedCategory = response.data.category ?? ExpenseCategory.Uncategorized;
        this.categoryFrom = 'stored';
        this.saved = { date: expenseDay(response.data), note: response.data.note ?? '' };
        ({ date: this.date, note: this.note } = this.saved);

        const splits = response.data.splits;
        const firstSplitAmount = splits[0]?.amount || 0;
        // Equal shares can differ by one paisa
        this.isUnequalSplit = splits.some((split: any) => Math.abs(toPaise(split.amount) - toPaise(firstSplitAmount)) > 1);
        this.sharesTyped = this.isUnequalSplit;
        this.savedShares = new Map(this.isUnequalSplit ? [] : splits.map((split: any) => [split.userId, split.amount]));

        splits.forEach((split: any) => {
          const member = this.splitMembers.find(m => m.id === split.userId);
          if (member) {
            member.isSelected = true;
            member.amount = split.amount;
            if (this.isUnequalSplit) {
              member.customAmount = split.amount;
            }
          }
        });
      },
      error: error => this.failed(apiErrorMessage(error, 'Failed to fetch expense details'))
    });
  }

  private failed(message: string) {
    this.loading = false;
    this.loadError = message;
  }

  onDescriptionChange() {
    if (this.categoryFrom === 'person') return;
    clearTimeout(this.categoryDebounceTimer);

    if (!this.description?.trim()) {
      // Description cleared → reset everything
      this.categoryFrom = 'text';
      this.selectedCategory = ExpenseCategory.Uncategorized;
      return;
    }

    if (this.categoryFrom === 'text') this.categoryDebounceTimer = setTimeout(() => this.guessCategory(), 300);
  }

  private guessCategory() {
    clearTimeout(this.categoryDebounceTimer);
    this.categoryDebounceTimer = null;
    this.selectedCategory = categorizeExpense(this.description);
  }

  /** Picked by the person: typing doesn't change it any more */
  onCategoryChange() {
    clearTimeout(this.categoryDebounceTimer);
    this.categoryDebounceTimer = null;
    this.categoryFrom = 'person';
  }

  /** The share of everyone selected, by member id. */
  shares(): Map<number, number> {
    const selected = this.splitMembers.filter(m => m.isSelected);
    const amounts = this.isUnequalSplit ? selected.map(m => m.customAmount || 0) : this.equalShares(selected);
    return new Map(selected.map((m, i) => [m.id, amounts[i]]));
  }

  /** The saved shares if they are for these people and this amount, otherwise new ones. */
  private equalShares(people: SplitMember[]): number[] {
    const saved = this.savedShares;
    const total = [...saved.values()].reduce((sum, share) => sum + toPaise(share), 0);
    return people.length === saved.size && people.every(m => saved.has(m.id)) && total === toPaise(this.amount ?? 0)
      ? people.map(m => saved.get(m.id)!)
      : splitEqually(this.amount ?? 0, people.length);
  }

  getSplitAmount(member: SplitMember): number {
    return this.shares().get(member.id) ?? 0;
  }

  setSplitMode(isUnequal: boolean) {
    if (this.isUnequalSplit === isUnequal) return;

    this.isUnequalSplit = isUnequal;
    this.sharesTyped = false;

    if (this.isUnequalSplit) {
      this.initializeUnequalSplit();
    } else {
      this.splitMembers.forEach(member => member.customAmount = 0);
    }
  }

  initializeUnequalSplit() {
    const selectedMembers = this.splitMembers.filter(m => m.isSelected);
    if (selectedMembers.length === 0 || !this.amount) return;

    const shares = this.equalShares(selectedMembers);
    selectedMembers.forEach((member, i) => member.customAmount = shares[i]);
  }

  isEveryoneSelected(): boolean {
    return this.splitMembers.every(m => m.isSelected);
  }

  isSomeoneSelected(): boolean {
    return this.splitMembers.some(m => m.isSelected);
  }

  selectEveryone(selected: boolean) {
    this.splitMembers.forEach(member => member.isSelected = selected);
    this.onMemberToggle();
  }

  onAmountChange() {
    if (this.isUnequalSplit && !this.sharesTyped) this.initializeUnequalSplit();
  }

  onMemberToggle() {
    if (this.isUnequalSplit && !this.sharesTyped) this.initializeUnequalSplit();
  }

  onCustomAmountChange(member: SplitMember) {
    this.sharesTyped = true;
    if (member.customAmount && member.customAmount < 0) {
      member.customAmount = 0;
    }
  }

  getTotalCustomAmount(): number {
    // Summed in paise: adding rupee floats drifts (0.1 + 0.2 !== 0.3)
    const paise = this.splitMembers
      .filter(m => m.isSelected)
      .reduce((sum, m) => sum + toPaise(m.customAmount || 0), 0);
    return paise / 100;
  }

  getRemainingAmount(): number {
    return (toPaise(this.amount ?? 0) - toPaise(this.getTotalCustomAmount())) / 100;
  }

  isSplitValid(): boolean {
    if (!this.isUnequalSplit) return true;
    return isSplitTotalAccepted(this.amount ?? 0, this.splitMembers.filter(m => m.isSelected).map(m => m.customAmount || 0));
  }

  /** Starts from the current payer paying it all; turning it off goes back to that single payer. */
  setMultiplePayers(on: boolean) {
    if (on && !this.multiplePayers) {
      this.paidAmounts = Object.fromEntries(
        this.splitMembers.map(m => [m.id, m.id === this.paidBy ? roundToPaise(this.amount ?? 0) : 0]));
    }
    this.multiplePayers = on;
  }

  pickPayer(memberId: number) {
    this.setMultiplePayers(false);
    this.paidBy = memberId;
  }

  /** Members who paid something, in member order. */
  private enteredPayments(): ExpensePayment[] {
    return this.splitMembers
      .map(m => ({ userId: m.id, amount: roundToPaise(this.paidAmounts[m.id] || 0) }))
      .filter(p => p.amount !== 0);
  }

  /** Amount still to assign to payers: negative when the payments go over the total. In paise, no float drift. */
  getPaymentsRemaining(): number {
    const paid = this.enteredPayments().reduce((sum, p) => sum + toPaise(p.amount), 0);
    return (toPaise(this.amount ?? 0) - paid) / 100;
  }

  isPaymentsValid(): boolean {
    if (!this.multiplePayers) return this.paidBy !== null;
    const payments = this.enteredPayments();
    return payments.length > 0 && payments.every(p => p.amount > 0) && this.getPaymentsRemaining() === 0;
  }

  get categoryIcon() {
    return lookOf(this.selectedCategory).icon;
  }

  /** Today here or in India, whichever is later. The API allows a day that has started somewhere. */
  get latestDate(): string {
    const now = Date.now();
    const here = new Date(now - new Date(now).getTimezoneOffset() * 60_000).toISOString().slice(0, 10);
    return here > dayInIndia(now) ? here : dayInIndia(now);
  }

  isOverLimit(): boolean {
    return (this.amount ?? 0) > MAX_AMOUNT;
  }

  /** What is missing before it can be saved. */
  problem(): string | null {
    const amount = this.amount ?? 0;
    const what = this.addOrEdit === 'Edit' ? 'the expense' : 'the people';
    return this.loading ? `Loading ${what}`
      : this.loadError ? `Couldn't load ${what}`
      : this.groupId == null ? 'Choose a group'
      : toPaise(amount) <= 0 ? 'Enter an amount'
      : this.isOverLimit() ? `The most you can enter is ${new MoneyPipe().transform(MAX_AMOUNT, this.currency)}`
      : !this.description.trim() ? 'Say what it was for'
      : this.description.length > 255 ? 'Use a shorter text'
      : this.note.trim().length > 500 ? 'Use a shorter note'
      : !this.isSomeoneSelected() ? 'Pick who shares it'
      : !this.isPaymentsValid() ? (this.multiplePayers ? 'Payments must match the total' : 'Pick who paid')
      : !this.isSplitValid() ? 'Shares must match the total'
      : null;
  }

  isValid(): boolean {
    return this.problem() === null;
  }

  /** The line above the button: what is missing, unless an empty field at the top says it, or what the expense means for the person. */
  summary(): { text: string; amount?: number; color?: string } {
    const problem = this.problem();
    if (problem) return { text: ['Enter an amount', 'Say what it was for'].includes(problem) ? '' : problem };

    const me = this.splitMembers.find(m => m.id === this.currentUserId);
    const share = me ? this.getSplitAmount(me) : 0;
    const paid = this.multiplePayers ? this.paidAmounts[this.currentUserId] ?? 0 : this.paidBy === this.currentUserId ? this.amount! : 0;
    const change = toPaise(paid) - toPaise(share);
    if (change > 0) return { text: 'You get back', amount: change / 100, color: 'text-get' };
    if (change === 0) return { text: 'No change for you' };
    // An expense that is edited may be settled already
    return this.addOrEdit === 'Edit' ? { text: 'Your share', amount: share } : { text: 'You owe', amount: -change / 100, color: 'text-owe' };
  }

  saveExpense() {
    if (this.saving || !this.isValid()) return;
    if (this.categoryDebounceTimer) this.guessCategory(); // saved right after typing
    localStorage.setItem(LAST_GROUP, String(this.groupId));

    // Always sent: the API refuses (409) an edit without payments of an expense that has several payers
    const payments = this.multiplePayers
      ? this.enteredPayments()
      : [{ userId: this.paidBy!, amount: roundToPaise(this.amount!) }];

    const expense = {
      groupId: this.groupId,
      amount: roundToPaise(this.amount!),
      name: this.description,
      // Keep the primary payer while they still paid something, so editing other fields doesn't change "Paid by"
      paidByUserId: payments.some(p => p.userId === this.paidBy) ? this.paidBy! : payments[0].userId,
      payments,
      category: this.selectedCategory,
      splitDetails: this.splitMembers
        .filter(m => m.isSelected)
        .map(m => ({
          userId: m.id,
          amount: roundToPaise(this.getSplitAmount(m))
        })),
      // A new expense always has the day that is shown. If it were left out until midnight has passed, saving again after a
      // lost answer would be a different request, and the API would add the expense twice
      ...(this.addOrEdit === 'Add' ? this.dateAndNoteSupported : this.date !== this.saved.date) && { expenseDate: this.date },
      ...this.note.trim() !== this.saved.note && { note: this.note.trim() }
    };

    if (this.addOrEdit === 'Add') {
      // The API refuses the expense if someone changed the currency meanwhile
      this.save.emit(this.idempotencyKeys.addTo({ ...expense, ...this.currency && { currency: this.currency } }));
    } else {
      this.edit.emit({ ...expense, expenseId: this.expenseId });
    }
  }
}
