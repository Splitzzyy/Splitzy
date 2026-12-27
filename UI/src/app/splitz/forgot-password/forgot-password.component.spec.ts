import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { environment } from '../../../environments/environment';
import { ForgotPasswordComponent } from './forgot-password.component';

const URL = `${environment.apiBaseUrl}${environment.endpoints.FORGOTPASS}`;

describe('ForgotPasswordComponent', () => {
  let fixture: ComponentFixture<ForgotPasswordComponent>;
  let page: HTMLElement;
  let http: HttpTestingController;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      imports: [ForgotPasswordComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ForgotPasswordComponent);
    page = fixture.nativeElement;
    fixture.detectChanges();
  });

  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  function send(email: string) {
    const input = page.querySelector<HTMLInputElement>('input')!;
    input.value = email;
    input.dispatchEvent(new Event('input'));
    page.querySelector('form')!.dispatchEvent(new Event('submit'));
    refresh();
  }

  it('asks for a link and stays on the page, without telling whether the account exists', () => {
    jasmine.clock().install();
    try {
      const navigate = spyOn(TestBed.inject(Router), 'navigateByUrl');
      send('ann@example.com');
      send('ann@example.com'); // once at a time
      const sent = http.expectOne(URL);
      expect(sent.request.body).toEqual({ email: 'ann@example.com' });
      sent.flush({ success: true, message: 'x' });
      refresh();
      jasmine.clock().tick(10_000);
      expect(page.querySelector('[role=status]')!.textContent).toBe('If that email has an account, a link is on its way. Look in spam too.');
      expect(navigate).not.toHaveBeenCalled();
    } finally {
      jasmine.clock().uninstall();
    }
  });

  it('sends nothing without an email', () => {
    send('ann');
    http.expectNone(URL);
    expect(page.querySelector('input')!.getAttribute('aria-invalid')).toBe('true');
  });

  it('tells nothing about the account when it fails', () => {
    send('ann@example.com');
    http.expectOne(URL).flush(null, { status: 404, statusText: 'Not Found' });
    refresh();
    expect(page.querySelector('[role=alert]')!.textContent!.trim()).toBe('Something went wrong. Please try again.');
  });
});
