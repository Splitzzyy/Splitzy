import { Component, ElementRef, inject, Input, signal } from '@angular/core';
import { finalize } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { apiErrorMessage } from '../utils/api-error.util';
import { IdempotencyKeys } from '../utils/idempotency.util';

/** Brings a deleted group back. The list around it loads again after every change, and then has no such button any more. */
@Component({
  selector: 'app-restore-group',
  host: { class: 'flex-none' },
  template: `<button type="button" class="btn btn-outline btn-sm" [attr.aria-label]="'Restore ' + name" [disabled]="saving()" [attr.aria-busy]="saving()"
    (click)="restore()">{{ saving() ? 'Restoring' : 'Restore' }}</button>`
})
export class RestoreGroupComponent {
  @Input({ required: true }) groupId!: number;
  @Input({ required: true }) name!: string;
  readonly saving = signal(false);

  private readonly idempotencyKeys = new IdempotencyKeys();
  private readonly splitzService = inject(SplitzService);
  private readonly host: HTMLElement = inject(ElementRef).nativeElement;

  restore(): void {
    if (this.saving()) return;
    this.saving.set(true);
    this.splitzService.restoreGroup(this.groupId, this.idempotencyKeys.addTo({})).pipe(finalize(() => this.saving.set(false))).subscribe({
      next: ({ groupName, restored }) => {
        this.splitzService.show(restored ? `${groupName} is back` : `${groupName} was already restored`, restored ? 'success' : 'info');
        this.host.closest('li')?.focus(); // the button goes away
      },
      error: error => this.splitzService.show(apiErrorMessage(error, 'Could not restore the group. Please try again.'), 'error')
    });
  }
}
