import { ChangeDetectorRef, Component, EventEmitter, inject, Input, OnDestroy, OnInit, Output } from '@angular/core';
import { finalize } from 'rxjs';
import { DialogComponent } from '../../../shared/dialog.component';
import { SplitzService } from '../../services/splitz.service';
import { apiErrorMessage } from '../../utils/api-error.util';
import { IdempotencyKeys } from '../../utils/idempotency.util';

/** Asks for a group's new name (#284) and saves it. The parent only removes it on (close). */
@Component({
  selector: 'app-rename-group',
  imports: [DialogComponent],
  template: `
    <app-dialog #box small title="Rename group" [busy]="saving" (closed)="close.emit()">
      <form id="rename-form" (submit)="$event.preventDefault(); save()" class="flex flex-col gap-2">
        <label for="rename-group" class="font-semibold">Group name</label>
        <input #field id="rename-group" autofocus autocomplete="off" maxlength="100" [value]="newName" (input)="newName = field.value; error = ''"
          [readonly]="saving" class="h-[50px] w-full rounded-field border border-field-edge bg-soft px-4 select-text!">
        @if (error) { <p role="alert" class="font-medium text-err wrap-anywhere">{{ error }}</p> }
      </form>
      <div footer class="flex flex-wrap gap-2.5">
        <button type="button" (click)="box.close()" [disabled]="saving" class="btn btn-outline btn-sm flex-1">Cancel</button>
        <button form="rename-form" [disabled]="saving || !newName.trim()" [attr.aria-busy]="saving" class="btn btn-main btn-sm flex-1">{{ saving ? 'Saving' : 'Save' }}</button>
      </div>
    </app-dialog>`
})
export class RenameGroupComponent implements OnInit, OnDestroy {
  @Input({ required: true }) groupId!: number;
  @Input({ required: true }) name!: string;
  @Output() close = new EventEmitter<void>();
  @Output() renamed = new EventEmitter<void>();

  newName = '';
  saving = false;
  error = '';

  private destroyed = false;
  private readonly idempotencyKeys = new IdempotencyKeys();
  private readonly splitzService = inject(SplitzService);
  private readonly changeDetector = inject(ChangeDetectorRef);

  ngOnInit(): void { this.newName = this.name; }

  ngOnDestroy(): void { this.destroyed = true; }

  save(): void {
    const groupName = this.newName.trim();
    if (this.saving || !groupName) return;
    if (groupName === this.name.trim()) return this.close.emit();
    this.saving = true;
    this.error = '';
    this.changeDetector.detectChanges(); // busy before the next key: Escape would still close the dialog
    this.splitzService.renameGroup(this.groupId, this.idempotencyKeys.addTo({ groupName })).pipe(finalize(() => this.saving = false)).subscribe({
      next: () => {
        this.splitzService.show('Group renamed', 'success');
        this.renamed.emit();
        this.close.emit();
      },
      error: error => {
        this.error = apiErrorMessage(error, 'Could not rename the group. Please try again.');
        if (this.destroyed) this.splitzService.show(this.error, 'error');
      }
    });
  }
}
