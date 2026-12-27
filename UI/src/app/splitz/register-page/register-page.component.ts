import { Component, DestroyRef, ElementRef, OnInit, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormGroup, ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { SplitzService } from '../services/splitz.service';
import { FormFieldComponent } from '../signed-out/form-field.component';
import { emailField, nameField, newPasswordField, refusal, showProblems } from '../signed-out/forms.util';
import { GoogleSignInComponent } from '../signed-out/google-sign-in.component';
import { SignedOutPageComponent } from '../signed-out/signed-out-page.component';

@Component({
  selector: 'app-register-page',
  imports: [FormFieldComponent, GoogleSignInComponent, ReactiveFormsModule, RouterLink, SignedOutPageComponent],
  templateUrl: './register-page.component.html'
})
export class RegisterPageComponent implements OnInit {
  readonly registerForm = new FormGroup({ name: nameField(), email: emailField(), password: newPasswordField() });
  isLoading = false;
  errorMessage = '';

  private readonly destroyRef = inject(DestroyRef);
  private readonly page: HTMLElement = inject(ElementRef).nativeElement;

  constructor(private router: Router, private splitzService: SplitzService) { }

  ngOnInit(): void {
    if (this.splitzService.isLoggedIn()) this.splitzService.redirectToDashboard();
  }

  onSubmit(): void {
    if (this.isLoading) return;
    if (this.registerForm.invalid) return showProblems(this.registerForm, this.page);
    this.isLoading = true;
    this.errorMessage = '';
    const { name, email, password } = this.registerForm.getRawValue();

    this.splitzService.register({ name: name.trim(), email, password }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: response => {
        this.isLoading = false;
        // The address goes along outside the URL, where it would end up in logs and statistics
        if (response.success) this.router.navigate(['/verify-email'], { state: { email } });
        else this.errorMessage = response.message || 'Could not create your account. Please try again.';
      },
      error: error => {
        this.isLoading = false;
        const reason = refusal(error, this.registerForm, this.page);
        if (error.status === 400 && /email/i.test(reason)) {
          this.registerForm.controls.email.setErrors({ server: reason });
          showProblems(this.registerForm, this.page);
        } else {
          this.errorMessage = reason;
        }
      }
    });
  }
}
