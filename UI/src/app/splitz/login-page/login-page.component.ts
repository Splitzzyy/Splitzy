import { Component, DestroyRef, ElementRef, OnInit, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormGroup, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { SplitzService } from '../services/splitz.service';
import { FormFieldComponent } from '../signed-out/form-field.component';
import { emailField, passwordField, refusal, showProblems } from '../signed-out/forms.util';
import { GoogleSignInComponent } from '../signed-out/google-sign-in.component';
import { SignedOutPageComponent } from '../signed-out/signed-out-page.component';

@Component({
  selector: 'app-login-page',
  imports: [FormFieldComponent, GoogleSignInComponent, ReactiveFormsModule, RouterLink, SignedOutPageComponent],
  templateUrl: './login-page.component.html'
})
export class LoginPageComponent implements OnInit {
  readonly loginForm = new FormGroup({ email: emailField(), password: passwordField() });
  isLoading = false;
  errorMessage = '';
  unverified = false;

  private readonly destroyRef = inject(DestroyRef);
  private readonly page: HTMLElement = inject(ElementRef).nativeElement;

  constructor(private splitzService: SplitzService) { }

  ngOnInit(): void {
    if (this.splitzService.isLoggedIn()) this.splitzService.redirectToDashboard();
  }

  onSubmit(): void {
    if (this.isLoading) return;
    if (this.loginForm.invalid) return showProblems(this.loginForm, this.page);
    this.isLoading = true;
    this.errorMessage = '';
    const login = this.loginForm.getRawValue();

    this.splitzService.login(login).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: response => {
        this.isLoading = false;
        if (!response.success || !response.data.id) return this.refuse(response.message || 'Login failed. Please try again.');
        this.splitzService.setUserId(response.data.id);
        localStorage.setItem('userEmail', login.email);
        if (response.data.token) this.splitzService.setToken(response.data.token);
        this.splitzService.redirectToDashboard();
      },
      error: error => {
        this.isLoading = false;
        this.refuse(refusal(error, this.loginForm, this.page));
      }
    });
  }

  private refuse(reason: string): void {
    this.unverified = /verify your email/i.test(reason); // the API has no code for it
    this.errorMessage = reason === 'Invalid credentials'
      ? "That email and password don't match. Check both, or reset your password." : reason;
  }
}
