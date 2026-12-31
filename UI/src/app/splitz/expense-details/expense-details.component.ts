import { NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, EventEmitter, inject, Injector, Input, OnChanges, Output, signal, SimpleChanges, ViewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, filter, finalize, map, merge, of, Subject, Subscription, switchMap, takeUntil } from 'rxjs';
import { AvatarComponent } from '../../shared/avatar.component';
import { DialogComponent } from '../../shared/dialog.component';
import { IconComponent } from '../../shared/icon.component';
import { MoneyPipe } from '../../shared/money.pipe';
import { ReceiptComponent } from '../../shared/receipt.component';
import { ExpenseModalComponent } from '../dashboard/expense-modal/expense-modal.component';
import { SplitzService } from '../services/splitz.service';
import { ExpenseCategory, ExpenseDetails } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';
import { IdempotencyKeys } from '../utils/idempotency.util';
import { dayLabel, expenseDay, plainDayLabel } from '../utils/day-label.util';
import { toPaise } from '../utils/split-amounts.util';
import { ExpenseDetailsStore } from './expense-details.store';
import { ExpenseHistoryComponent } from './expense-history.component';
import { showRestored, undoDelete } from './undo-delete';

/**
 * Everything about one expense, with Edit and Delete, or Restore when it is deleted. Brings its own dialog, or with `panel` a card for the page. The
 * page provides ExpenseDetailsStore. After an edit it reloads by itself, and SplitzService.changed$ tells everyone else.
 */
@Component({
  selector: 'app-expense-details',
  // The form is only used in @defer, so it is loaded when first opened
  imports: [AvatarComponent, DialogComponent, ExpenseModalComponent, ExpenseHistoryComponent, IconComponent, MoneyPipe, NgTemplateOutlet, ReceiptComponent, RouterLink],
  host: { class: 'contents' },
  templateUrl: './expense-details.component.html'
})
export class ExpenseDetailsComponent implements OnChanges {
  @Input({ required: true }) expenseId!: number;
  /** A card next to other content instead of a dialog */
  @Input() panel = false;
  /** If the page knows it: an older API doesn't send the group with the expense, and without it there is no Edit. With the members Edit opens without a request. */
  @Input() group?: { groupId?: number; groupName?: string; members?: unknown[]; /** The expense was, when the page loaded */ deleted?: boolean };
  /** On the page of this group: the group's name closes the details instead of leading there. */
  @Input() onGroupPage = false;
  /** The person closed it. */
  @Output() close = new EventEmitter<void>();
  /** This expense is gone: take it out of the list and close, or show another one. */
  @Output() deleted = new EventEmitter<number>();

  private readonly splitzService = inject(SplitzService);
  private readonly store = inject(ExpenseDetailsStore);
  private readonly injector = inject(Injector);

  readonly me = Number(this.splitzService.getUserId());
  readonly expense = signal<ExpenseDetails | null>(null);
  readonly failure = signal<'gone' | 'error' | null>(null);
  /** Load it: another expense, or try again */
  readonly load = new Subject<void>();
  readonly asking = signal(false);
  readonly deletingId = signal<number | null>(null);
  /** From the click on Edit until the form is closed */
  readonly editing = signal(false);
  readonly members = signal<unknown[] | null>(null);
  readonly restoring = signal(false);
  readonly saving = signal(false);
  readonly saveError = signal('');
  readonly problem = signal('');

  @ViewChild('title') private title?: ElementRef<HTMLElement>;
  @ViewChild('keepButton') private keepButton?: ElementRef<HTMLElement>;
  @ViewChild('editButton') private editButton?: ElementRef<HTMLElement>;
  @ViewChild('deleteButton') private deleteButton?: ElementRef<HTMLElement>;
  @ViewChild('confirmButton') private confirmButton?: ElementRef<HTMLElement>;
  @ViewChild('restoreButton') private restoreButton?: ElementRef<HTMLElement>;
  private people?: Subscription;
  /** The page is gone or the person signed out: an answer that arrives now does nothing here */
  private left = false;

  readonly day = computed(() => plainDayLabel(expenseDay(this.expense() ?? {}), 0)); // with the year, never "Today"
  readonly deletedDay = computed(() => dayLabel(this.expense()?.deletedAt));
  readonly category = computed(() => ExpenseCategory[this.expense()?.category ?? -1]);
  readonly payers = computed(() => {
    const { payments, paidBy, amount } = this.expense()!;
    return payments?.length ? payments : [{ ...paidBy, amount }];
  });
  readonly splitTitle = computed(() => {
    const shares = this.expense()!.splits.map(share => toPaise(share.amount));
    // Equal shares can differ by one paisa
    return Math.max(...shares) - Math.min(...shares) > 1 ? 'Split by amount' : `Split equally, ${shares.length} ${shares.length === 1 ? 'person' : 'people'}`;
  });
  /** What it means for the person; no amount when they aren't part of it */
  readonly mine = computed(() => {
    const share = this.expense()!.splits.find(part => part.userId === this.me)?.amount;
    const lent = (toPaise(this.payers().find(part => part.userId === this.me)?.amount ?? 0) - toPaise(share ?? 0)) / 100;
    return lent > 0 ? { lent: true, text: 'You lent', amount: lent }
      : share == null ? { text: "You're not part of this expense" } : { text: 'Your share', amount: share };
  });

  constructor() {
    // Not after deleting this one: it would not be found
    merge(this.load, this.splitzService.changed$.pipe(filter(() => !this.deleting))).pipe(
      switchMap(() => this.store.get(this.expenseId, this.shouldBeDeleted()).pipe(
        map(expense => ({ expense, failure: null })),
        catchError(error => of({ expense: null, failure: [403, 404].includes(error?.status) ? 'gone' as const : 'error' as const })))),
      takeUntil(this.splitzService.session$),
      takeUntilDestroyed()
    ).subscribe(({ expense, failure }) => {
      const restored = this.expense()?.deletedAt && expense && !expense.deletedAt;
      this.expense.set(expense);
      this.failure.set(failure);
      if (restored) this.focusNext(() => this.editButton);
    });

    const leave = () => {
      this.left = true;
      this.people?.unsubscribe();
    };
    this.splitzService.session$.pipe(takeUntilDestroyed()).subscribe(leave);
    inject(DestroyRef).onDestroy(leave);
  }

  ngOnChanges({ expenseId }: SimpleChanges): void {
    if (!expenseId) return;
    this.people?.unsubscribe();
    this.expense.set(null);
    this.failure.set(null);
    this.asking.set(false);
    this.editing.set(false);
    this.problem.set('');
    this.restoreKeys = new IdempotencyKeys();
    this.load.next();
  }

  /** What is shown is newer than what the page knows, and restoring it tells everyone to reload */
  private shouldBeDeleted(): boolean {
    const shown = this.expense();
    return !this.restoring() && !!(shown ? shown.deletedAt : this.group?.deleted);
  }

  get deleting(): boolean {
    return this.deletingId() === this.expenseId;
  }

  get groupId(): number | undefined {
    return this.expense()?.groupId ?? this.group?.groupId;
  }

  get groupName(): string | undefined {
    return this.expense()?.groupName ?? this.group?.groupName;
  }

  nameOf(person: { userId: number; userName: string | null }): string {
    return person.userId === this.me ? 'You' : person.userName || 'Someone';
  }

  /** For a page that opened it as a panel; a dialog takes the focus itself. */
  focus(): void {
    this.title?.nativeElement.focus();
  }

  /** New each time the form opens: the same content may be right again after someone else's change */
  private idempotencyKeys = new IdempotencyKeys();

  edit(): void {
    if (this.editing()) return;
    this.problem.set('');
    this.saveError.set('');
    this.members.set(null);
    this.idempotencyKeys = new IdempotencyKeys();
    this.editing.set(true);
    if (this.group?.members) return this.members.set(this.group.members);
    this.people = this.splitzService.onFetchGroupData(this.groupId).subscribe({
      next: group => this.members.set(group.members ?? []),
      error: error => {
        this.editing.set(false);
        this.problem.set(apiErrorMessage(error, "Couldn't open the form. Please try again."));
      }
    });
  }

  save(changes: object): void {
    if (this.saving()) return; // a double click, before the button is disabled
    const id = this.expenseId;
    this.saving.set(true);
    this.saveError.set('');
    this.splitzService.onUpdateExpense(this.idempotencyKeys.addTo(changes)).pipe(finalize(() => this.saving.set(false))).subscribe({
      next: () => {
        if (this.left) return;
        if (id === this.expenseId) this.editing.set(false);
        this.splitzService.show('Expense saved', 'success');
      },
      error: error => {
        if (this.left) return;
        const message = apiErrorMessage(error, 'Could not save the expense. Please try again.');
        if (id === this.expenseId && this.editing()) this.saveError.set(message);
        else this.splitzService.show(message, 'error', 5000);
      }
    });
  }

  ask(asking: boolean): void {
    this.people?.unsubscribe();
    this.editing.set(false);
    this.problem.set('');
    this.asking.set(asking);
    this.focusNext(() => asking ? this.keepButton : this.deleteButton);
  }

  delete(): void {
    const id = this.expenseId;
    this.deletingId.set(id);
    this.problem.set('');
    this.splitzService.onDeleteExpense(id).pipe(finalize(() => this.deletingId.set(null))).subscribe({
      next: () => {
        if (this.left) return;
        this.splitzService.show('Expense deleted', 'success', undefined, { label: 'Undo', run: undoDelete(this.splitzService, id) });
        this.deleted.emit(id);
      },
      error: error => {
        if (this.left) return;
        const message = apiErrorMessage(error, 'Could not delete the expense. Please try again.');
        if (id !== this.expenseId) return this.splitzService.show(message, 'error', 5000);
        this.problem.set(message);
        this.focusNext(() => this.confirmButton);
      }
    });
  }

  /** Kept until it worked, so that trying again after a lost answer is the same request */
  private restoreKeys = new IdempotencyKeys();

  restore(): void {
    const id = this.expenseId;
    this.restoring.set(true);
    this.problem.set('');
    this.splitzService.restoreExpense(id, this.restoreKeys.addTo({})).pipe(finalize(() => this.restoring.set(false))).subscribe({
      next: ({ restored }) => {
        this.restoreKeys = new IdempotencyKeys();
        if (!this.left) showRestored(this.splitzService, restored);
      },
      error: error => {
        if (this.left) return;
        const message = apiErrorMessage(error, 'Could not restore the expense. Please try again.');
        if (id !== this.expenseId) return this.splitzService.show(message, 'error', 5000);
        this.problem.set(message);
        this.focusNext(() => this.restoreButton);
      }
    });
  }

  private focusNext(element: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender(() => element()?.nativeElement.focus(), { injector: this.injector });
  }
}
