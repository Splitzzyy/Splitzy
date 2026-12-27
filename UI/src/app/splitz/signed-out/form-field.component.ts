import { Component, Input } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { LeftAfterPressDirective } from '../../shared/left-after-press.directive';

/** Label, input and what is wrong with it. A password can be shown; a new one says how long it has to be. */
@Component({
  selector: 'app-form-field',
  imports: [LeftAfterPressDirective, ReactiveFormsModule],
  template: `
    <div class="flex items-center justify-between gap-3">
      <label [for]="name" class="font-medium">{{ label }}</label>
      <ng-content />
    </div>
    <div class="relative mt-1.5">
      <input appLeftAfterPress [id]="name" [name]="name" [type]="shown ? 'text' : type" [formControl]="control" [autocomplete]="autocomplete"
        autocapitalize="{{ type === 'text' ? 'words' : 'none' }}" spellcheck="false"
        [attr.aria-invalid]="wrong" [attr.aria-describedby]="note ? name + '-note' : null"
        class="h-[50px] w-full rounded-field border border-field-edge bg-soft px-4 focus-visible:outline-3 focus-visible:outline-offset-3 focus-visible:outline-brand aria-[invalid=true]:border-2 aria-[invalid=true]:border-err"
        [class.pr-[74px]]="type === 'password'">
      @if (type === 'password') {
      <button type="button" class="btn btn-text btn-sm absolute top-[3px] right-1 px-3" (click)="shown = !shown"
        [attr.aria-label]="shown ? 'Hide password' : 'Show password'">{{ shown ? 'Hide' : 'Show' }}</button>
      }
    </div>
    <p [id]="name + '-note'" aria-live="polite" class="mt-1.5 text-sm empty:hidden"
      [class]="wrong ? 'text-err' : control.valid && isNewPassword ? 'text-get' : 'text-mute'">{{ note }}</p>`
})
export class FormFieldComponent {
  @Input({ required: true }) control!: FormControl<string>;
  /** Also the id of the input */
  @Input({ required: true }) name!: string;
  @Input({ required: true }) label!: string;
  @Input() type: 'text' | 'email' | 'password' = 'text';
  @Input({ required: true }) autocomplete!: string;
  @Input() hint = '';

  shown = false;

  get isNewPassword(): boolean {
    return this.autocomplete === 'new-password';
  }

  get wrong(): boolean {
    return this.control.touched && this.control.invalid;
  }

  get note(): string {
    if (this.wrong) return this.problem;
    if (!this.isNewPassword) return this.hint;
    if (this.control.valid) return 'Good length.';
    return this.control.value ? this.problem : 'At least 8 characters.';
  }

  private get problem(): string {
    const { server, email, minlength, maxlength } = this.control.errors ?? {};
    if (server) return server;
    if (email) return 'Enter a full email address, like name@example.com.';
    if (minlength) return `${minlength.requiredLength - minlength.actualLength} more to go. Use at least ${minlength.requiredLength} characters.`;
    if (maxlength) return `Use at most ${maxlength.requiredLength} characters.`;
    return `Enter your ${this.label.toLowerCase()}.`;
  }
}
