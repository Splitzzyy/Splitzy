import { FormControl, FormGroup, ValidatorFn, Validators } from '@angular/forms';
import { apiErrorMessage } from '../utils/api-error.util';

// The limits of the API: UserDTO.cs
const field = (...validators: ValidatorFn[]) => new FormControl('', { nonNullable: true, validators: [Validators.required, ...validators] });
export const nameField = () => field(Validators.pattern(/\S/), Validators.maxLength(100));
export const emailField = () => field(Validators.email, Validators.maxLength(150));
export const newPasswordField = () => field(Validators.minLength(8), Validators.maxLength(128));
/** Any length: passwords set under older rules must keep working */
export const passwordField = () => field();

/** Shows what is wrong next to every field, and puts the cursor into the first one. */
export function showProblems(form: FormGroup, page: HTMLElement): void {
  form.markAllAsTouched();
  setTimeout(() => page.querySelector<HTMLElement>('input.ng-invalid')?.focus()); // once the page shows them
}

/** Why the API refused, for above the form: '' when it is shown next to the fields. */
export function refusal(error: any, form?: FormGroup, page?: HTMLElement): string {
  // { errors: { Email: ['...'] } }
  const problems = Object.entries<string[]>(error?.error?.errors ?? {})
    .map(([name, messages]) => [form?.get(name[0]?.toLowerCase() + name.slice(1)), messages[0]] as const);
  if (problems.length && problems.every(([control]) => control)) {
    problems.forEach(([control, server]) => control!.setErrors({ server })); // gone as soon as the field is changed
    showProblems(form!, page!);
    return '';
  }
  if (error?.status === 429) return 'Too many tries. Wait a minute, then try again.';
  if (!error?.status) return 'Could not reach Splitzy. Check your connection and try again.'; // also a timeout
  return apiErrorMessage(error, 'Something went wrong. Please try again.');
}
