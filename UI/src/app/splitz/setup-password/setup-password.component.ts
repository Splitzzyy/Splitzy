import { Component, DestroyRef, ElementRef, OnDestroy, OnInit, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormGroup, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { SplitzService } from '../services/splitz.service';
import { FormFieldComponent } from '../signed-out/form-field.component';
import { newPasswordField, refusal, showProblems } from '../signed-out/forms.util';
import { SignedOutPageComponent } from '../signed-out/signed-out-page.component';

/** /setup-password?token=..., the page of the link in the "reset your password" email. */
@Component({
  selector: 'app-setup-password',
  imports: [FormFieldComponent, ReactiveFormsModule, RouterLink, SignedOutPageComponent],
  templateUrl: './setup-password.component.html'
})
export class SetupPasswordComponent implements OnInit, OnDestroy {
  readonly setupPasswordForm = new FormGroup({ newPassword: newPasswordField() });
  isLoading = false;
  errorMessage = '';
  successMessage = '';
  /** Only a new link helps */
  linkRefused = false;
  resetToken = '';

  private redirectTimer?: ReturnType<typeof setTimeout>;
  private readonly destroyRef = inject(DestroyRef);
  private readonly page: HTMLElement = inject(ElementRef).nativeElement;

  constructor(private splitzService: SplitzService, private router: Router, private route: ActivatedRoute) { }

  ngOnInit(): void {
    if (this.splitzService.isLoggedIn()) this.splitzService.redirectToDashboard();

    this.resetToken = this.route.snapshot.queryParamMap.get('token') ?? '';
    if (!this.resetToken) {
      this.linkRefused = true;
      this.errorMessage = 'This link is not complete. Open it from the email again, or get a new one.';
    }
  }

  ngOnDestroy(): void {
    clearTimeout(this.redirectTimer);
  }

  onSubmit(): void {
    if (this.isLoading) return;
    if (this.setupPasswordForm.invalid) return showProblems(this.setupPasswordForm, this.page);
    this.isLoading = true;
    this.errorMessage = '';

    this.splitzService.setupPassword({ token: this.resetToken, newPassword: this.setupPasswordForm.getRawValue().newPassword })
      .pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: response => {
          this.isLoading = false;
          if (!response.success) return void (this.errorMessage = response.message || 'Could not save the password. Please try again.');
          this.successMessage = 'Your password is saved. Taking you to log in.';
          this.redirectTimer = setTimeout(() => this.router.navigate(['/login']), 2000);
        },
        error: error => {
          this.isLoading = false;
          this.linkRefused = error.status === 401; // expired, used already, or not one of ours
          this.errorMessage = refusal(error, this.setupPasswordForm, this.page);
        }
      });
  }
}
