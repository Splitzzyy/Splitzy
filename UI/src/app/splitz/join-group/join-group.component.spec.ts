import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { JoinGroupComponent } from './join-group.component';
import { environment } from '../../../environments/environment';
import { pendingInviteToken } from '../utils/pending-invite.util';

const TOKEN = 'abcdefghijklmnopqrs_-1';
const API = `${environment.apiBaseUrl}/api/Group/join`;

describe('JoinGroupComponent', () => {
  let fixture: ComponentFixture<JoinGroupComponent>;
  let http: HttpTestingController;
  let navigate: jasmine.Spy;

  function open(token = TOKEN, signedIn = true): void {
    localStorage.clear();
    if (signedIn) localStorage.setItem('userId', '7');
    TestBed.configureTestingModule({
      imports: [JoinGroupComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ token }) } } }]
    });
    fixture = TestBed.createComponent(JoinGroupComponent);
    http = TestBed.inject(HttpTestingController);
    navigate = spyOn(TestBed.inject(Router), 'navigate');
    fixture.detectChanges();
  }

  function text(): string {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
    return fixture.nativeElement.textContent.replace(/\s+/g, ' ');
  }

  const click = (label: string) =>
    [...fixture.nativeElement.querySelectorAll('button')].find((b: HTMLElement) => b.textContent!.includes(label))!.click();
  const showPreview = (extra = {}) => http.expectOne(`${API}/preview`)
    .flush({ groupName: 'Trip', creatorFirstName: 'Ann', memberCount: 2, alreadyMember: false, groupId: null, ...extra });

  afterEach(() => {
    http.verify();
    localStorage.clear();
  });

  it('shows the preview, joins and opens the group', () => {
    open();
    showPreview();
    expect(text()).toContain('Trip');
    expect(text()).toContain('Created by Ann · 2 members');
    expect(pendingInviteToken()).toBeNull();

    click('Join group');
    const join = http.expectOne(API);
    expect(join.request.body).toEqual({ token: TOKEN });
    join.flush({ groupId: 3, groupName: 'Trip', alreadyMember: false });
    expect(navigate).toHaveBeenCalledOnceWith(['/group', '7', 3], { replaceUrl: true });
  });

  it('leaves out the creator of an older group', () => {
    open();
    showPreview({ creatorFirstName: null, memberCount: 1 });
    expect(text()).toContain('1 member ');
    expect(text()).not.toContain('Created by');
  });

  it('offers a member to open the group instead of joining', () => {
    open();
    showPreview({ alreadyMember: true, groupId: 3 });
    expect(text()).toContain("You're already in this group");
    expect(text()).not.toContain('Join group');
    click('Open group');
    expect(navigate).toHaveBeenCalledOnceWith(['/group', '7', 3], { replaceUrl: true });
  });

  it('asks to sign in first, without calling the API, and remembers the invite', () => {
    open(TOKEN, false);
    expect(text()).toContain('Log in');
    expect([...fixture.nativeElement.querySelectorAll('a')].map((a: HTMLAnchorElement) => a.getAttribute('href')))
      .toEqual(jasmine.arrayContaining(['/login', '/register']));
    expect(pendingInviteToken()).toBe(TOKEN);
  });

  it('shows why the API refuses a link, and forgets it', () => {
    open();
    http.expectOne(`${API}/preview`).flush({ success: false, code: 'GROUP_FULL', message: 'This group is full (100 members).' },
      { status: 409, statusText: 'Conflict' });
    expect(text()).toContain('This group is full (100 members).');
    expect(text()).not.toContain('Try again');
    expect(pendingInviteToken()).toBeNull();
  });

  it('shows a refusal that comes only when joining', () => {
    open();
    showPreview();
    text();
    click('Join group');
    http.expectOne(API).flush({ success: false, code: 'LINK_INVALID', message: 'This invite link is no longer valid. Ask for a new one.' },
      { status: 404, statusText: 'Not Found' });
    expect(text()).toContain('no longer valid');
  });

  it('does not open the group when the page was left while joining', () => {
    open();
    showPreview();
    text();
    click('Join group');
    const join = http.expectOne(API);
    fixture.destroy();
    join.flush({ groupId: 3, groupName: 'Trip', alreadyMember: false });
    expect(navigate).not.toHaveBeenCalled();
  });

  it('keeps the invite and offers another try when the API cannot be reached', () => {
    open();
    http.expectOne(`${API}/preview`).error(new ProgressEvent('error'));
    expect(text()).toContain('Try again');
    expect(pendingInviteToken()).toBe(TOKEN);
    click('Try again');
    showPreview();
    expect(text()).toContain('Trip');
  });

  it('does not queue anything while offline', () => {
    spyOnProperty(navigator, 'onLine').and.returnValue(false);
    open();
    expect(text()).toContain('Try again');
  });

  it('refuses a cut-off link without calling the API', () => {
    open('abc');
    expect(text()).toContain('not complete');
    expect(pendingInviteToken()).toBeNull();
  });

  it('links to the app on Android only', () => {
    spyOnProperty(navigator, 'userAgent').and.returnValue('Mozilla/5.0 (Linux; Android 15)');
    open(TOKEN, false);
    text();
    expect(fixture.nativeElement.querySelector(`a[href="splitzy-native://join/${TOKEN}"]`)?.textContent).toContain('Open in app');
  });
});
