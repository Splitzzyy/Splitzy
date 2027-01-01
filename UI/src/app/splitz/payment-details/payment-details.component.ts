import { NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, DestroyRef, ElementRef, EventEmitter, inject, Injector, Input, OnChanges, Output, signal, SimpleChanges, ViewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { DialogComponent } from '../../shared/dialog.component';
import { IconComponent } from '../../shared/icon.component';
import { ReceiptComponent } from '../../shared/receipt.component';
import { ActivityRow } from '../recentactivity/activity-rows';
import { SplitzService } from '../services/splitz.service';
import { apiErrorMessage } from '../utils/api-error.util';

/**
 * A recorded payment, with Undo. Looks like `app-expense-details`: its own dialog, or with `panel` a card for the page.
 * The row has everything it shows, so nothing is loaded.
 */
@Component({
  selector: 'app-payment-details',
  imports: [DialogComponent, IconComponent, NgTemplateOutlet, ReceiptComponent, RouterLink],
  host: { class: 'contents' },
  templateUrl: './payment-details.component.html'
})
export class PaymentDetailsComponent implements OnChanges {
  /** With its `payment` */
  @Input({ required: true }) row!: ActivityRow;
  @Input({ required: true }) group!: { groupId?: number; groupName?: string };
  /** A card next to other content instead of a dialog */
  @Input() panel = false;
  /** On the page of this group: the group's name closes the details instead of leading there. */
  @Input() onGroupPage = false;
  /** The person closed it. */
  @Output() close = new EventEmitter<void>();
  /** This payment (settlementId) is gone: take it out of the list and close, or show another one. */
  @Output() undone = new EventEmitter<number>();

  private readonly splitzService = inject(SplitzService);
  private readonly injector = inject(Injector);

  readonly me = Number(this.splitzService.getUserId());
  readonly asking = signal(false);
  readonly undoingId = signal<number | null>(null);
  readonly problem = signal('');

  @ViewChild('title') private title?: ElementRef<HTMLElement>;
  @ViewChild('keepButton') private keepButton?: ElementRef<HTMLElement>;
  @ViewChild('undoButton') private undoButton?: ElementRef<HTMLElement>;
  @ViewChild('confirmButton') private confirmButton?: ElementRef<HTMLElement>;
  /** The page is gone or the person signed out: an answer that arrives now does nothing here */
  private left = false;

  constructor() {
    this.splitzService.session$.pipe(takeUntilDestroyed()).subscribe(() => this.left = true);
    inject(DestroyRef).onDestroy(() => this.left = true);
  }

  ngOnChanges({ row }: SimpleChanges): void {
    if (!row || row.previousValue?.payment.settlementId === this.payment.settlementId) return; // the list was loaded again
    this.asking.set(false);
    this.problem.set('');
  }

  get payment() {
    return this.row.payment!;
  }

  get undoing(): boolean {
    return this.undoingId() === this.payment.settlementId;
  }

  /** For a page that opened it as a panel; a dialog takes the focus itself. */
  focus(): void {
    this.title?.nativeElement.focus();
  }

  ask(asking: boolean): void {
    this.problem.set('');
    this.asking.set(asking);
    this.focusNext(() => asking ? this.keepButton : this.undoButton);
  }

  /** Only this one, also when it was recorded together with payments in other groups */
  undo(): void {
    if (this.undoingId()) return;
    const id = this.payment.settlementId;
    const { groupId } = this.group;
    this.undoingId.set(id);
    this.problem.set('');
    this.splitzService.onTakeBackSettlement(id).pipe(finalize(() => this.undoingId.set(null))).subscribe({
      next: () => {
        if (this.left) return;
        this.splitzService.show('Payment taken back', 'success');
        this.undone.emit(id);
      },
      error: error => {
        if (this.left) return;
        if (groupId) this.splitzService.paymentChanged.next(groupId); // it may have worked
        if (error?.status === 404) {
          this.splitzService.show('This payment was already taken back', 'info');
          return this.undone.emit(id);
        }
        const message = apiErrorMessage(error, "Undo wasn't confirmed. Please try again.");
        if (id !== this.payment.settlementId) return this.splitzService.show(message, 'error', 5000);
        this.problem.set(message);
        this.focusNext(() => this.confirmButton);
      }
    });
  }

  private focusNext(element: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender(() => element()?.nativeElement.focus(), { injector: this.injector });
  }
}
