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

  describe('after signing up', () => {
    const text = () => fixture.nativeElement.textContent.replace(/\s+/g, ' ');
    const refresh = () => {
      fixture.componentRef.changeDetectorRef.markForCheck();
      fixture.detectChanges();
    };

    beforeEach(() => {
      history.replaceState({ email: 'ann@example.com' }, '');
      fixture = TestBed.createComponent(VerifyEmailComponent);
      component = fixture.componentInstance;
      fixture.detectChanges();
    });
    afterEach(() => history.replaceState(null, ''));

    it('says where the link went and how long it works, and sends it again without leaving the page', () => {
      jasmine.clock().install();
      try {
        const navigate = spyOn(TestBed.inject(Router), 'navigate');
        expect(text()).toContain('We sent a link to ann@example.com.');
        expect(text()).toContain('The link works for 24 hours.');
        expect(fixture.nativeElement.querySelector('input')).toBeNull();

        const again = fixture.nativeElement.querySelector('button');
        again.click();
        again.click(); // once only
        const request = TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.RESEND_VERIFICATION}`);
        expect(request.request.body).toEqual({ email: 'ann@example.com' });
        request.flush(null);
        refresh();
        jasmine.clock().tick(10_000);
        expect(text()).toContain('a new link is on its way');
        expect(again.disabled).toBeTrue();
        expect(navigate).not.toHaveBeenCalled();
      } finally {
        jasmine.clock().uninstall();
      }
    });

    it('says so when too many links were asked for', () => {
      component.onSubmit();
      TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.RESEND_VERIFICATION}`)
        .flush(null, { status: 429, statusText: 'Too Many Requests' });
      refresh();
      expect(fixture.nativeElement.querySelector('[role=alert]').textContent).toContain('Too many tries');
    });
  });

  it('asks for the email when it is not known, instead of loading forever', () => {
    expect(fixture.nativeElement.querySelector('input[type=email]')).not.toBeNull();
  });

  for (const [code, message] of [['TOKEN_EXPIRED', 'Verification link expired'], ['TOKEN_INVALID', 'Invalid verification link']]) {
    it(`says why the link is refused and offers a new one: ${code}`, () => {
      TestBed.inject(ActivatedRoute).queryParams = of({ token: 'abc' });
      const navigate = spyOn(TestBed.inject(Router), 'navigate');
      component.ngOnInit();
      TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.VERIFY_EMAIL}`)
        .flush({ code, message }, { status: 400, statusText: 'Bad Request' });
      fixture.componentRef.changeDetectorRef.markForCheck();
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('[role=alert]').textContent).toContain(message);
      expect(fixture.nativeElement.querySelector('input[type=email]')).not.toBeNull();
      expect(navigate).not.toHaveBeenCalled();
    });
  }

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
