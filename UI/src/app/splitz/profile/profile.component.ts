import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, ElementRef, OnInit, ViewChild } from '@angular/core';
import { AbstractControl, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable, finalize } from 'rxjs';
import { IconComponent } from '../../shared/icon.component';
import { LoaderComponent } from '../loader/loader.component';
import { SplitzService } from '../services/splitz.service';
import { Profile } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';

const text = (...validators: any[]) => new FormControl('', { nonNullable: true, validators });

/** The signed-in person's account: name, password, and deleting it. A form is disabled while it is being sent. */
@Component({
  selector: 'app-profile',
  imports: [DatePipe, IconComponent, LoaderComponent, NgTemplateOutlet, ReactiveFormsModule, RouterLink],
  templateUrl: './profile.component.html'
})
export class ProfileComponent implements OnInit {
  @ViewChild('deleteDialog') deleteDialog!: ElementRef<HTMLDialogElement>;

  profile: Profile | null = null;
  loadError = '';
  failed: { form: FormGroup; message: string } | null = null;
  openGroups: { groupId: number; name: string }[] = [];
  showPasswords = false;

  // Every name the API accepts, also "José" and "O'Brien": 1 to 100 characters without the spaces around it
  readonly nameForm = new FormGroup({ name: text(Validators.required, Validators.pattern(/^\s*\S(.{0,98}\S)?\s*$/)) });
  readonly passwordForm = new FormGroup({
    currentPassword: text(Validators.required),
    newPassword: text(Validators.required, Validators.minLength(8), Validators.maxLength(128)),
    repeatPassword: text(Validators.required)
  }, form => form.get('newPassword')!.value === form.get('repeatPassword')!.value ? null : { mismatch: true });
  readonly deleteForm = new FormGroup({ confirmation: text(Validators.required) });

  readonly passwordFields = [
    { name: 'currentPassword', label: 'Current password', autocomplete: 'current-password', error: 'Enter your current password' },
    { name: 'newPassword', label: 'New password', autocomplete: 'new-password', error: 'Use 8 to 128 characters' },
    { name: 'repeatPassword', label: 'Repeat new password', autocomplete: 'new-password', error: 'Passwords do not match' }
  ];

  readonly card = 'block bg-white/95 dark:bg-zinc-800/95 border border-zinc-200/50 dark:border-zinc-700/50 shadow-md rounded-3xl p-6 md:p-8 mb-6';
  readonly heading = 'text-lg font-bold text-zinc-900 dark:text-white m-0 mb-5';
  readonly label = 'block text-sm font-medium text-gray-700 dark:text-gray-300 mb-2 break-words';
  readonly input = 'block w-full px-3 py-3 border border-gray-300 dark:border-zinc-600 rounded-lg focus:outline-none focus:ring-2 focus:ring-emerald-500 focus:border-transparent dark:bg-zinc-700 dark:text-white disabled:opacity-60 aria-[invalid=true]:border-red-400';
  readonly fieldError = 'mt-1 text-sm text-red-600 dark:text-red-400 empty:hidden';
  readonly primaryButton = 'w-full sm:w-auto px-6 py-3 rounded-lg font-semibold text-sm text-white bg-emerald-900 hover:bg-emerald-700 focus:outline-none focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-emerald-500 disabled:opacity-50 disabled:cursor-not-allowed transition-colors';
  readonly dangerButton = 'w-full sm:w-auto px-6 py-3 rounded-lg font-semibold text-sm text-white bg-red-600 hover:bg-red-700 focus:outline-none focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-red-500 disabled:opacity-50 disabled:cursor-not-allowed transition-colors';

  constructor(private splitzService: SplitzService) { }

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loadError = '';
    this.splitzService.getProfile().subscribe({
      next: profile => this.showProfile(profile),
      error: error => this.loadError = this.errorText(error, 'Could not load your profile. Please try again.')
    });
  }

  logOut(): void {
    this.splitzService.logout();
  }

  saveName(): void {
    this.send(this.nameForm, () => this.splitzService.updateProfile(this.nameForm.getRawValue().name.trim()), profile => {
      this.showProfile(profile);
      this.splitzService.show('Name updated', 'success');
    }, 'Could not save your name. Please try again.');
  }

  changePassword(): void {
    const { currentPassword, newPassword } = this.passwordForm.getRawValue();
    this.send(this.passwordForm, () => this.splitzService.changePassword(currentPassword, newPassword), () => {
      this.passwordForm.reset();
      this.showPasswords = false;
      this.splitzService.show('Password changed. Your other devices are signed out.', 'success', 5000);
    }, 'Could not change your password. Please try again.');
  }

  openDelete(): void {
    this.deleteDialog.nativeElement.showModal();
  }

  closeDelete(): void {
    if (!this.deleteForm.disabled) this.deleteDialog.nativeElement.close();
  }

  /** Escape */
  onDeleteCancel(event: Event): void {
    if (this.deleteForm.disabled) event.preventDefault();
  }

  onDeleteClick(event: Event): void {
    if (event.target === event.currentTarget) this.closeDelete(); // the backdrop
  }

  onDeleteClosed(): void {
    this.deleteForm.reset();
    this.failed = null;
    this.openGroups = [];
  }

  deleteAccount(): void {
    const { confirmation } = this.deleteForm.getRawValue();
    this.openGroups = [];
    this.send(this.deleteForm, () => this.splitzService.deleteAccount(
      this.profile!.hasPassword ? { password: confirmation } : { confirmEmail: confirmation.trim() }), () => {
      this.splitzService.clearLocalSession(); // also goes to the welcome page
      this.splitzService.show('Your account was deleted.', 'success', 5000);
    }, 'Could not delete your account. Please try again.');
  }

  invalid(control: AbstractControl): boolean {
    return control.touched && (control.invalid
      || control === this.passwordForm.controls.repeatPassword && this.passwordForm.hasError('mismatch'));
  }

  private showProfile(profile: Profile): void {
    this.profile = profile;
    this.nameForm.setValue({ name: profile.name });
    localStorage.setItem('userName', profile.name);
  }

  /** Not cancelled when leaving the page: the answer may hold this browser's new session. */
  private send<T>(form: FormGroup, request: () => Observable<T>, done: (answer: T) => void, fallback: string): void {
    if (form.disabled) return;
    this.failed = null;
    if (form.invalid) {
      form.markAllAsTouched();
      return;
    }
    const focused = document.activeElement as HTMLElement | null;
    form.disable();
    request().pipe(finalize(() => {
      form.enable();
      // Disabling took the focus away; give it back unless the person has moved on
      setTimeout(() => { if (focused?.isConnected && !document.activeElement?.matches('a, button, input')) focused.focus(); });
    })).subscribe({
      next: done,
      error: error => {
        this.failed = { form, message: this.errorText(error, fallback) };
        this.openGroups = error.status === 409 && error.error?.groups || [];
      }
    });
  }

  private errorText(error: any, fallback: string): string {
    return apiErrorMessage(error, navigator.onLine ? fallback : 'You are offline. Try again when you are connected.');
  }
}
