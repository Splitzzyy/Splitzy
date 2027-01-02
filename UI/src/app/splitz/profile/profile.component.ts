import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { ChangeDetectorRef, Component, DestroyRef, Injector, OnInit, afterNextRender, inject } from '@angular/core';
import { AbstractControl, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable, finalize, takeUntil } from 'rxjs';
import { androidAppUrl } from '../../shared/android-app';
import { AvatarComponent } from '../../shared/avatar.component';
import { DialogComponent } from '../../shared/dialog.component';
import { IconComponent } from '../../shared/icon.component';
import { LeftAfterPressDirective } from '../../shared/left-after-press.directive';
import { MoneyPipe } from '../../shared/money.pipe';
import { ThemeService } from '../../shared/theme.service';
import { DashboardStore } from '../services/dashboard.store';
import { SplitzService } from '../services/splitz.service';
import { Profile } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';

/** balance is missing when the numbers of the sidebar don't have it */
interface OpenGroup { groupId: number; name: string; balance?: number; currency?: string }

const text = (...validators: any[]) => new FormControl('', { nonNullable: true, validators });

/** The signed-in person's account: name, password, and deleting it. A form is disabled while it is being sent. */
@Component({
  selector: 'app-profile',
  imports: [AvatarComponent, DatePipe, DialogComponent, IconComponent, LeftAfterPressDirective, MoneyPipe, NgTemplateOutlet, ReactiveFormsModule, RouterLink],
  templateUrl: './profile.component.html'
})
export class ProfileComponent implements OnInit {
  private readonly store = inject(DashboardStore);
  private readonly changeDetector = inject(ChangeDetectorRef);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  readonly userId = localStorage.getItem('userId');
  readonly storedName = localStorage.getItem('userName');
  readonly abs = Math.abs;
  readonly theme = inject(ThemeService);
  readonly androidAppUrl = androidAppUrl;
  readonly themes = [{ id: 'device', name: 'Device' }, { id: 'light', name: 'Light' }, { id: 'dark', name: 'Dark' }] as const;

  profile: Profile | null = null;
  loadError = '';
  failed: { form: FormGroup; message: string } | null = null;
  /** Groups with open balances named by the API when it refused to delete the account */
  private refusedFor: OpenGroup[] = [];
  showPasswords = false;
  changingName = false;
  changingPassword = false;
  deleting = false;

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

  /** A line of the list: what it is on the left, what can be done on the right, or below it when there is no room */
  readonly row = 'flex flex-wrap items-center justify-between gap-x-6 gap-y-3 border-t border-line py-[18px]';
  readonly heading = 'font-semibold';
  readonly input = 'h-[50px] w-full rounded-field bg-track px-4 text-base outline-offset-3 outline-brand focus-visible:outline-3 disabled:text-mute aria-[invalid=true]:border-2 aria-[invalid=true]:border-err';
  readonly fieldError = 'font-medium text-err empty:hidden';

  constructor(private splitzService: SplitzService) { }

  ngOnInit(): void {
    this.load();
    this.store.load(); // the open balances, as they are now
  }

  load(): void {
    this.loadError = '';
    this.splitzService.getProfile().pipe(takeUntil(this.splitzService.session$)).subscribe({
      next: profile => this.showProfile(profile),
      error: error => this.loadError = this.errorText(error, 'Could not load your profile. Please try again.')
    });
  }

  logOut(): void {
    this.splitzService.logout();
  }

  get nameChanged(): boolean {
    return this.nameForm.getRawValue().name.trim() !== this.profile!.name;
  }

  openNameForm(): void {
    this.changingName = true;
    this.focusNext('name');
  }

  closeNameForm(): void {
    this.nameForm.reset({ name: this.profile!.name });
    this.changingName = false;
    if (this.failed?.form === this.nameForm) this.failed = null;
    this.focusNext('open-name');
  }

  saveName(): void {
    this.send(this.nameForm, () => this.splitzService.updateProfile(this.nameForm.getRawValue().name.trim()), profile => {
      this.showProfile(profile);
      this.closeNameForm();
      this.splitzService.show('Name updated', 'success');
    }, 'Could not save your name. Please try again.');
  }

  openPasswordForm(): void {
    this.changingPassword = true;
    this.focusNext('currentPassword');
  }

  closePasswordForm(): void {
    this.passwordForm.reset();
    this.showPasswords = this.changingPassword = false;
    if (this.failed?.form === this.passwordForm) this.failed = null;
    this.focusNext('open-password');
  }

  /** For when the button that was pressed is gone, unless the person has moved on. */
  private focusNext(id: string): void {
    if (this.destroyRef.destroyed) return; // saved after the person left the page
    afterNextRender(() => { if (document.activeElement === document.body) document.getElementById(id)?.focus(); }, { injector: this.injector });
  }

  changePassword(): void {
    const { currentPassword, newPassword } = this.passwordForm.getRawValue();
    this.send(this.passwordForm, () => this.splitzService.changePassword(currentPassword, newPassword), () => {
      this.closePasswordForm();
      this.splitzService.show('Password changed. Your other devices are signed out.', 'success', 5000);
    }, 'Could not change your password. Please try again.');
  }

  /** Groups that keep the account from being deleted. Empty while that isn't known: then the API decides. */
  get unsettled(): OpenGroup[] {
    if (this.store.failed()) return [];
    return (this.store.data()?.groupWiseSummary ?? []).filter(group => group.netBalance)
      .map(({ groupId, groupName, netBalance, currency }) => ({ groupId, name: groupName, balance: netBalance, currency }));
  }

  get openGroups(): OpenGroup[] {
    return this.unsettled.length ? this.unsettled : this.refusedFor;
  }

  closeDelete(): void {
    this.deleting = false;
    this.deleteForm.reset();
    this.failed = null;
    this.refusedFor = [];
  }

  deleteAccount(): void {
    if (this.unsettled.length) return;
    const { confirmation } = this.deleteForm.getRawValue();
    this.refusedFor = [];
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
    this.changeDetector.detectChanges(); // busy before the next key: Escape would still close the dialog
    request().pipe(finalize(() => {
      form.enable();
      // Disabling took the focus away; give it back unless the person has moved on
      setTimeout(() => { if (focused?.isConnected && !document.activeElement?.matches('a, button, input')) focused.focus(); });
    })).subscribe({
      next: done,
      error: error => {
        this.failed = { form, message: this.errorText(error, fallback) };
        this.refusedFor = error.status === 409 && error.error?.groups || [];
      }
    });
  }

  private errorText(error: any, fallback: string): string {
    return apiErrorMessage(error, navigator.onLine ? fallback : 'You are offline. Try again when you are connected.');
  }
}
