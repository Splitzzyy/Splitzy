import { Component, ElementRef, OnDestroy, OnInit, inject } from '@angular/core';
import { FormGroup, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Subject, takeUntil } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { FormFieldComponent } from '../signed-out/form-field.component';
import { emailField, refusal, showProblems } from '../signed-out/forms.util';
import { SignedOutPageComponent } from '../signed-out/signed-out-page.component';
import { apiErrorMessage } from '../utils/api-error.util';

/**
 * /verify-email. With ?token=... the page of the link in the email; after signing up "Check your email", with the address in
 * the state of the navigation; without either it asks for the address.
 */
@Component({
  selector: 'app-verify-email',
  imports: [FormFieldComponent, ReactiveFormsModule, RouterLink, SignedOutPageComponent],
  templateUrl: './verify-email.component.html'
})
export class VerifyEmailComponent implements OnInit, OnDestroy {
  readonly verifyEmailForm = new FormGroup({ email: emailField() });
  /** EmailVerification.ExpiresAt in the API's AuthController (signup and resend-verification); the email says it too */
  readonly linkHours = 24;
  isLoading = false;
  errorMessage = '';
  successMessage = '';
  showLoader = false;
  verified = false;
  sentTo = '';
  private destroy$ = new Subject<void>();
  private redirectTimer?: ReturnType<typeof setTimeout>;
  private readonly page: HTMLElement = inject(ElementRef).nativeElement;

  constructor(private splitzService: SplitzService, private router: Router, private route: ActivatedRoute) { }

  ngOnInit(): void {
    if (this.splitzService.isLoggedIn()) this.splitzService.redirectToDashboard();

    const email = history.state?.email;
    if (typeof email === 'string') this.verifyEmailForm.setValue({ email });
    if (this.verifyEmailForm.valid) this.sentTo = email;

    this.route.queryParams.pipe(takeUntil(this.destroy$)).subscribe(params => {
      if (params['token']) this.verify(params['token']);
    });
  }

  ngOnDestroy(): void {
    clearTimeout(this.redirectTimer);
    this.destroy$.next();
    this.destroy$.complete();
  }

  private verify(token: string): void {
    this.showLoader = true;
    this.splitzService.verifyEmail(token).subscribe({
      next: response => {
        this.showLoader = false;
        if (response.code === 'VERIFIED' || response.code === 'ALREADY_VERIFIED') {
          this.verified = true;
          this.successMessage = response.message;
          this.goToLogin(2000);
        } else {
          this.errorMessage = response.message;
        }
      },
      error: error => {
        this.showLoader = false;
        console.error(`Verifying the email failed with status ${error?.status}`);
        if (error.error?.code) {
          this.errorMessage = error.error.message; // expired or unknown: this page can send a new link
          return;
        }
        // A toast: this page is left at once
        this.splitzService.show(apiErrorMessage(error, 'Could not verify your email. Please try again.'), 'error');
        this.router.navigate(['/login']);
      }
    });
  }

  onSubmit(): void {
    if (this.isLoading || this.successMessage) return;
    if (this.verifyEmailForm.invalid) return showProblems(this.verifyEmailForm, this.page);
    this.isLoading = true;
    this.errorMessage = '';

    this.splitzService.resendVerificationEmail(this.verifyEmailForm.getRawValue().email).pipe(takeUntil(this.destroy$)).subscribe({
      // The API answers an empty 200 whether or not the account exists
      next: () => {
        this.isLoading = false;
        this.successMessage = 'If this email still needs verifying, a new link is on its way. Look in spam too.';
        if (!this.sentTo) this.goToLogin(3000);
      },
      error: error => {
        this.isLoading = false;
        this.errorMessage = refusal(error, this.verifyEmailForm, this.page);
      }
    });
  }

  private goToLogin(delay: number): void {
    clearTimeout(this.redirectTimer);
    this.redirectTimer = setTimeout(() => this.router.navigate(['/login']), delay);
  }
}
