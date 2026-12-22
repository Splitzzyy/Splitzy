import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { SetupPasswordComponent } from './setup-password.component';

describe('SetupPasswordComponent', () => {
  it('requires 8 characters, like the API', () => {
    TestBed.configureTestingModule({
      imports: [SetupPasswordComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    const component = TestBed.createComponent(SetupPasswordComponent).componentInstance;

    component.setupPasswordForm.setValue({ newPassword: '1234567', confirmPassword: '1234567' });
    expect(component.setupPasswordForm.valid).toBeFalse();
    expect(component.getErrorMessage('newPassword')).toBe('Password must be at least 8 characters long');

    component.setupPasswordForm.setValue({ newPassword: '12345678', confirmPassword: '12345678' });
    expect(component.setupPasswordForm.valid).toBeTrue();
  });
});
