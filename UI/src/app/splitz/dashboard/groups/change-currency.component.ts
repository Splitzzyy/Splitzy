import { ChangeDetectorRef, Component, EventEmitter, inject, Input, OnDestroy, OnInit, Output } from '@angular/core';
import { finalize } from 'rxjs';
import { DialogComponent } from '../../../shared/dialog.component';
import { currencyName } from '../../../shared/money.pipe';
import { DashboardStore } from '../../services/dashboard.store';
import { SplitzService } from '../../services/splitz.service';
import { apiErrorMessage } from '../../utils/api-error.util';
import { IdempotencyKeys } from '../../utils/idempotency.util';

/** Asks for another currency of a group without expenses (#328) and saves it. The parent only removes it on (close). */
@Component({
  selector: 'app-change-currency',
  imports: [DialogComponent],
  template: `
    <app-dialog #box small title="Change currency" [busy]="saving" (closed)="close.emit()">
      <form id="currency-form" (submit)="$event.preventDefault(); save()" class="flex flex-col gap-2">
        <label for="change-currency" class="font-semibold">Currency</label>
        <select #field id="change-currency" [disabled]="saving" (change)="picked = field.value; error = ''" aria-describedby="change-currency-note"
          class="h-[50px] leading-[50px] w-full rounded-field bg-track pl-4">
          @for (code of currencies; track code) {
          <option [value]="code" [selected]="code === picked">{{ currencyName(code) }}</option>
          }
        </select>
        @if (!store.data()) {
        <p role="status" class="flex min-h-11 flex-wrap items-center gap-x-3 text-sm text-mute">
          @if (store.failed()) { The other currencies didn't load. <button type="button" (click)="store.load()" class="btn btn-text btn-sm">Try again</button> }
          @else { Loading the other currencies }</p>
        }
        <p id="change-currency-note" class="text-sm text-mute">It can't be changed after the first expense or payment.</p>
        @if (error) { <p role="alert" class="font-medium text-err wrap-anywhere">{{ error }}</p> }
      </form>
      <div footer class="flex flex-wrap gap-2.5">
        <button type="button" (click)="box.close()" [disabled]="saving" class="btn btn-outline btn-sm flex-1">Cancel</button>
        <button form="currency-form" [disabled]="saving" [attr.aria-busy]="saving" class="btn btn-main btn-sm flex-1">{{ saving ? 'Saving' : 'Save' }}</button>
      </div>
    </app-dialog>`
})
export class ChangeCurrencyComponent implements OnInit, OnDestroy {
  @Input({ required: true }) groupId!: number;
  @Input({ required: true }) currency!: string;
  @Output() close = new EventEmitter<void>();
  /** It is another one now, or the API refused because the page is out of date: load the group again. */
  @Output() changed = new EventEmitter<void>();

  readonly currencyName = currencyName;
  picked = '';
  saving = false;
  error = '';

  private destroyed = false;
  private readonly idempotencyKeys = new IdempotencyKeys();
  private readonly splitzService = inject(SplitzService);
  readonly store = inject(DashboardStore);
  private readonly changeDetector = inject(ChangeDetectorRef);

  ngOnInit(): void {
    this.picked = this.currency;
    if (!this.store.data()) this.store.load(); // also when the one of the frame failed
  }

  ngOnDestroy(): void { this.destroyed = true; }

  /** Also the one the group has, which new groups may not be able to pick any more */
  get currencies(): string[] {
    return [...new Set([this.currency, ...this.store.data()?.newGroupCurrencies ?? []])];
  }

  save(): void {
    if (this.saving) return;
    if (this.picked === this.currency) return this.close.emit();
    this.saving = true;
    this.error = '';
    this.changeDetector.detectChanges(); // busy before the next key: Escape would still close the dialog
    this.splitzService.changeCurrency(this.groupId, this.idempotencyKeys.addTo({ currency: this.picked })).pipe(finalize(() => this.saving = false)).subscribe({
      next: () => {
        this.splitzService.show('Currency changed', 'success');
        this.changed.emit();
        this.close.emit();
      },
      error: error => {
        this.error = apiErrorMessage(error, 'Could not change the currency. Please try again.');
        if ([403, 409].includes(error?.status)) this.changed.emit();
        if (this.destroyed) this.splitzService.show(this.error, 'error');
      }
    });
  }
}
