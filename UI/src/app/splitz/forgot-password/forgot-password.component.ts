import { Component, DestroyRef, ElementRef, OnInit, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormGroup, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { SplitzService } from '../services/splitz.service';
import { FormFieldComponent } from '../signed-out/form-field.component';
import { emailField, refusal, showProblems } from '../signed-out/forms.util';
import { SignedOutPageComponent } from '../signed-out/signed-out-page.component';

@Component({
  selector: 'app-forgot-password',
  imports: [FormFieldComponent, ReactiveFormsModule, RouterLink, SignedOutPageComponent],
  templateUrl: './forgot-password.component.html'
})
export class ForgotPasswordComponent implements OnInit {
  readonly forgotPasswordForm = new FormGroup({ email: emailField() });
  isLoading = false;
  errorMessage = '';
  successMessage = '';

  private readonly destroyRef = inject(DestroyRef);
  private readonly page: HTMLElement = inject(ElementRef).nativeElement;

  constructor(private splitzService: SplitzService) { }

  ngOnInit(): void {
    if (this.splitzService.isLoggedIn()) this.splitzService.redirectToDashboard();
  }

  onSubmit(): void {
    if (this.isLoading) return;
    if (this.forgotPasswordForm.invalid) return showProblems(this.forgotPasswordForm, this.page);
    this.isLoading = true;
    this.errorMessage = '';
    this.successMessage = '';

    this.splitzService.forgotPassword(this.forgotPasswordForm.getRawValue().email).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: response => {
        this.isLoading = false;
        // The same words whether or not the email has an account, like the API
        if (response.success) this.successMessage = 'If that email has an account, a link is on its way. Look in spam too.';
        else this.errorMessage = response.message || 'Could not send the link. Please try again.';
      },
      error: error => {
        this.isLoading = false;
        this.errorMessage = refusal(error, this.forgotPasswordForm, this.page);
      }
    });
  }
}
