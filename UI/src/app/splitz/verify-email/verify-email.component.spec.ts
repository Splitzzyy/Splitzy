import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, Router, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { ToastComponent } from '../toast/toast.component';
import { VerifyEmailComponent } from './verify-email.component';
import { environment } from '../../../environments/environment';

describe('VerifyEmailComponent', () => {
  let component: VerifyEmailComponent;
  let fixture: ComponentFixture<VerifyEmailComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [VerifyEmailComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(VerifyEmailComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  // #228: the API reads the email from the body and answers an empty 200, whether or not the account exists
  it('sends the email in the body and treats an empty 200 as sent', () => {
    const http = TestBed.inject(HttpTestingController);
    component.verifyEmailForm.setValue({ email: 'ann@example.com' });
    component.onSubmit();

    const request = http.expectOne(`${environment.apiBaseUrl}${environment.endpoints.RESEND_VERIFICATION}`);
    expect(request.request.body).toEqual({ email: 'ann@example.com' });
    request.flush(null);

    expect(component.successMessage).toContain('new link');
    expect(component.errorMessage).toBe('');
    expect(component.showLoader).toBeFalse();
  });

  for (const leaves of [false, true]) {
    it(`after a resend, ${leaves ? 'does not redirect a user who left the page' : 'goes to login without the email in the URL'}`, () => {
      jasmine.clock().install();
      try {
        const navigate = spyOn(TestBed.inject(Router), 'navigate');
        component.verifyEmailForm.setValue({ email: 'ann@example.com' });
        component.onSubmit();
        TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.RESEND_VERIFICATION}`).flush(null);
        if (leaves) fixture.destroy();
        jasmine.clock().tick(5000);

        expect(navigate.calls.allArgs()).toEqual(leaves ? [] : [[['/login']]]);
      } finally {
        jasmine.clock().uninstall();
      }
    });
  }

  it('shows readable text, on the login page too, when the API cannot be reached', () => {
    const toast = TestBed.createComponent(ToastComponent); // part of AppComponent, so it outlives this page
    TestBed.inject(ActivatedRoute).queryParams = of({ token: 'abc' });
    const navigate = spyOn(TestBed.inject(Router), 'navigate');
    component.ngOnInit();
    TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.VERIFY_EMAIL}`).error(new ProgressEvent('error'));
    expect(navigate).toHaveBeenCalledOnceWith(['/login']);
    fixture.destroy();
    toast.detectChanges();
    expect(toast.nativeElement.textContent).toContain('Could not verify your email. Please try again.');
  });

  it('posts the token of the link in the body, not in the URL', () => {
    TestBed.inject(ActivatedRoute).queryParams = of({ token: 'abc' });
    spyOn(TestBed.inject(Router), 'navigate');
    component.ngOnInit();

    const request = TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.VERIFY_EMAIL}`);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ token: 'abc' });
    request.flush({ code: 'VERIFIED', message: 'Email verified successfully' });

    expect(component.successMessage).toBe('Email verified successfully');
  });
});
