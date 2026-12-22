import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { InviteLinkModalComponent } from './invite-link-modal.component';
import { environment } from '../../../../environments/environment';

const API = `${environment.apiBaseUrl}/api/Group/3/invite-link`;
const link = (token: string, canManage: boolean) => ({ enabled: true, url: `https://splitzy.test/join/${token}`, token, canManage });
const off = (canManage: boolean) => ({ enabled: false, url: null, token: null, canManage });

describe('InviteLinkModalComponent', () => {
  let fixture: ComponentFixture<InviteLinkModalComponent>;
  let http: HttpTestingController;

  function open(): void {
    TestBed.configureTestingModule({
      imports: [InviteLinkModalComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    fixture = TestBed.createComponent(InviteLinkModalComponent);
    fixture.componentInstance.groupId = 3;
    fixture.componentInstance.groupName = 'Trip';
    http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
  }

  function text(): string {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
    return fixture.nativeElement.textContent;
  }

  const click = (label: string) => {
    text();
    ([...fixture.nativeElement.querySelectorAll('button')] as HTMLElement[]).find(b => b.textContent!.trim() === label)!.click();
  };
  const shownUrl = () => (text(), fixture.nativeElement.querySelector('input')?.value);

  afterEach(() => http.verify());

  it('copies and shares the link', async () => {
    const copy = spyOn(navigator.clipboard, 'writeText').and.resolveTo();
    const share = jasmine.createSpy().and.resolveTo();
    const original = Object.getOwnPropertyDescriptor(navigator, 'share');
    Object.defineProperty(navigator, 'share', { value: share, configurable: true });
    try {
      open();
      http.expectOne(API).flush(link('one', false));
      expect(shownUrl()).toBe('https://splitzy.test/join/one');
      click('Copy link');
      click('Share');
      expect(copy).toHaveBeenCalledOnceWith('https://splitzy.test/join/one');
      expect(share.calls.mostRecent().args[0]).toEqual(jasmine.objectContaining({ url: 'https://splitzy.test/join/one' }));
    } finally {
      delete (navigator as any).share;
      if (original) Object.defineProperty(navigator, 'share', original);
    }
  });

  for (const canManage of [true, false]) {
    it(`${canManage ? 'offers' : 'hides'} reset and turn off when canManage is ${canManage}`, () => {
      open();
      http.expectOne(API).flush(link('one', canManage));
      expect(text().includes('Reset link')).toBe(canManage);
      expect(text().includes('Turn off link')).toBe(canManage);
    });
  }

  it('shows when the link expires', () => {
    open();
    http.expectOne(API).flush({ ...link('one', false), expiresAt: '2026-12-29T12:00:00Z' });
    expect(text()).toContain('Expires on Dec 29, 2026.');
  });

  it('shows no date when the API sends none', () => {
    open();
    http.expectOne(API).flush(link('one', false));
    expect(text()).not.toContain('Expires');
  });

  it('resets only after a confirmation, and shows the new link', () => {
    open();
    http.expectOne(API).flush(link('one', true));
    click('Reset link');
    http.expectNone(`${API}/reset`);
    click('Reset');
    http.expectOne(`${API}/reset`).flush(link('two', true));
    expect(shownUrl()).toBe('https://splitzy.test/join/two');
  });

  it('turns the link off and on again', () => {
    open();
    http.expectOne(API).flush(link('one', true));
    click('Turn off link');
    click('Turn off');
    const request = http.expectOne(API);
    expect(request.request.method).toBe('DELETE');
    request.flush(off(true));
    expect(text()).toContain('turned off');
    click('Create a new link');
    http.expectOne(`${API}/reset`).flush(link('two', true));
    expect(shownUrl()).toBe('https://splitzy.test/join/two');
  });

  it('tells other members who can turn it on', () => {
    open();
    http.expectOne(API).flush(off(false));
    expect(text()).toContain('Only the person who created this group can turn it on');
    expect(text()).not.toContain('Create a new link');
  });

  it('drops an answer that comes after closing', () => {
    open();
    const request = http.expectOne(API);
    fixture.destroy();
    expect(request.cancelled).toBeTrue();
  });

  it('shows the reason of a refusal', () => {
    open();
    http.expectOne(API).flush({ success: false, code: 'NOT_ALLOWED', message: 'You are not in this group.' }, { status: 403, statusText: 'Forbidden' });
    expect(text()).toContain('You are not in this group.');
  });
});
