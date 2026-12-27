import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';

import { environment } from '../../../environments/environment';
import { authInterceptor } from '../../interceptors/auth.interceptor';
import { SetupPasswordComponent } from './setup-password.component';

const URL = `${environment.apiBaseUrl}${environment.endpoints.SETUPPASS}`;

describe('SetupPasswordComponent', () => {
  let fixture: ComponentFixture<SetupPasswordComponent>;
  let page: HTMLElement;
  let http: HttpTestingController;

  function open(params: Record<string, string> = { token: 'abc' }) {
    localStorage.clear();
    TestBed.configureTestingModule({
      imports: [SetupPasswordComponent],
      providers: [provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting(), provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(params) } } }]
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(SetupPasswordComponent);
    page = fixture.nativeElement;
    fixture.detectChanges();
  }
  const input = () => page.querySelector<HTMLInputElement>('input')!;
  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  function save(password: string) {
    input().value = password;
    input().dispatchEvent(new Event('input'));
    page.querySelector('form')!.dispatchEvent(new Event('submit'));
    refresh();
  }
  const alert = () => page.querySelector('[role=alert]')?.textContent?.trim();

  for (const [password, accepted] of [['1234567', false], ['12345678', true], ['a'.repeat(128), true], ['a'.repeat(129), false]] as const) {
    it(`${accepted ? 'accepts' : 'refuses'} ${password.length} characters, like the API`, () => {
      open();
      save(password);
      expect(input().getAttribute('aria-invalid')).toBe(`${!accepted}`);
      const sent = http.match(URL);
      expect(sent.map(s => s.request.body)).toEqual(accepted ? [{ token: 'abc', newPassword: password }] : []);
    });
  }

  it('has one password field, known to password managers', () => {
    open();
    expect(page.querySelectorAll('input').length).toBe(1);
    expect(input().autocomplete as string).toBe('new-password');
  });

  it('goes to log in after saving, unless the page was left', () => {
    for (const leave of [false, true]) {
      jasmine.clock().install();
      try {
        TestBed.resetTestingModule();
        open();
        const navigate = spyOn(TestBed.inject(Router), 'navigate');
        save('12345678');
        http.expectOne(URL).flush({ success: true, message: 'Password updated successfully' });
        refresh();
        expect(page.querySelector('[role=status]')!.textContent).toContain('Your password is saved');
        if (leave) fixture.destroy();
        jasmine.clock().tick(5000);
        expect(navigate.calls.allArgs()).toEqual(leave ? [] : [[['/login']]]);
      } finally {
        jasmine.clock().uninstall();
      }
    }
  });

  it('shows why a link is refused, and leads to a new one', () => {
    open();
    save('12345678');
    http.expectOne(URL).flush({ success: false, message: 'This reset link has already been used. Please request a new one.' }, { status: 401, statusText: 'Unauthorized' });
    refresh();
    http.verify(); // no attempt to refresh a session, which would lead to the landing page
    expect(alert()).toBe('This reset link has already been used. Please request a new one.');
    expect(page.querySelector('a[href="/forgot-password"]')).not.toBeNull();
    expect(page.querySelector('form')).toBeNull();
  });

  it('shows what the API says about the password next to it', () => {
    open();
    save('        ');
    http.expectOne(URL).flush({ errors: { NewPassword: ['The NewPassword field is required.'] } }, { status: 400, statusText: 'Bad Request' });
    refresh();
    expect(page.querySelector('#newPassword-note')!.textContent).toBe('The NewPassword field is required.');
    expect(alert()).toBeUndefined();
  });

  it('asks for a new link when the token is missing', () => {
    open({});
    expect(alert()).toContain('not complete');
    expect(page.querySelector('form')).toBeNull();
    expect(page.querySelector('a[href="/forgot-password"]')).not.toBeNull();
  });
});
