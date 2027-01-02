import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { environment } from '../../../../environments/environment';
import { renderAtWidth } from '../../../testing/render-at-width';
import { expectSavedOnce } from '../../../testing/save-once';
import { until } from '../../../testing/http-testing';
import { SplitzService } from '../../services/splitz.service';
import { MembersDialogComponent, MembersOverview } from './members-dialog.component';

const API = `${environment.apiBaseUrl}/api/Group/3`;
const LINK = `${API}/invite-link`;
const ADD = `${environment.apiBaseUrl}${environment.endpoints.ADDUSERTOGROUP}/3`;
const DELETE = `${environment.apiBaseUrl}${environment.endpoints.DELETE_GROUP}/3`;

const link = (token: string, canManage: boolean) => ({ enabled: true, url: `https://splitzy.test/join/${token}`, token, canManage });
const off = (canManage: boolean) => ({ enabled: false, url: null, token: null, canManage });
const refusal = (code: string, message: string) => [{ success: false, code, message }, { status: 409, statusText: 'Conflict' }] as const;

const person = (memberId: number, memberName: string, isRegistered = true) =>
  ({ memberId, memberName, memberEmail: `${memberName.toLowerCase()}@example.com`, isRegistered });
const PEOPLE = [person(8, 'Kabir'), person(7, 'Ananya'), person(9, 'Meera'), person(10, 'Dev')];

const CREATOR = { canDelete: true, canRemoveMembers: true, canRename: true };
const MEMBER = { canDelete: false, canRemoveMembers: false, canRename: false };
const OLD_GROUP = { canDelete: true, canRemoveMembers: false, canRename: true }; // nobody is recorded as its creator
const OLD_API = {};

describe('MembersDialogComponent', () => {
  let fixture: ComponentFixture<MembersDialogComponent>;
  let http: HttpTestingController;
  let show: jasmine.Spy;
  let navigate: jasmine.Spy;
  let events: string[];

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
    show = spyOn(TestBed.inject(SplitzService), 'show');
    navigate = spyOn(TestBed.inject(Router), 'navigate');
    events = [];
  });
  afterEach(() => http.verify());

  const overview = (values: Partial<MembersOverview> = {}, balances: Record<number, number> = {}): MembersOverview => ({
    groupId: 3, name: 'Goa trip', members: PEOPLE, expenses: [], ...values,
    userSummaries: (values.members ?? PEOPLE).map(m => ({ userId: m.memberId, name: m.memberName, balance: balances[m.memberId] ?? 0 }))
  });

  /** `answer` to the request for the link; null leaves it unanswered */
  function open(data: MembersOverview, answer: object | null = link('one', true)): TestRequest | undefined {
    fixture = TestBed.createComponent(MembersDialogComponent);
    fixture.componentRef.setInput('overview', data);
    fixture.componentRef.setInput('currentUserId', '7'); // from localStorage: a string
    for (const name of ['close', 'changed', 'showBalances'] as const) fixture.componentInstance[name].subscribe(() => events.push(name));
    fixture.detectChanges();
    if (data.canRemoveMembers === undefined) return;
    const request = http.expectOne(LINK);
    if (answer) request.flush(answer);
    refresh();
    return request;
  }

  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  const squash = (text: string | null | undefined) => (text ?? '').replace(/\s+/g, ' ').trim();
  const text = () => (refresh(), squash(fixture.nativeElement.textContent));
  const find = <T extends HTMLElement>(selector: string) => (refresh(), fixture.nativeElement.querySelector(selector) as T);
  const buttons = (root: ParentNode = fixture.nativeElement) => (refresh(), [...root.querySelectorAll('button')]);
  const labels = () => buttons().map(b => squash(b.getAttribute('aria-label') ?? b.textContent));
  const button = (label: string, root?: ParentNode) => buttons(root).find(b => squash(b.getAttribute('aria-label') ?? b.textContent) === label)!;
  const click = (label: string) => {
    button(label).click();
    refresh();
  };
  const people = () => (refresh(), [...fixture.nativeElement.querySelectorAll('li')].map(li => [...li.querySelectorAll('p')].map(p => squash(p.textContent)).join(' ')));
  const box = () => {
    refresh();
    return fixture.nativeElement.querySelectorAll('dialog')[1] as HTMLDialogElement | undefined;
  };
  const question = () => {
    const dialog = box()!;
    return { title: squash(dialog.querySelector('h2')!.textContent), text: [...dialog.querySelectorAll('p')].map(p => squash(p.textContent)).join(' '), buttons: buttons(dialog).map(b => squash(b.textContent)) };
  };
  const answerYes = (label: string) => {
    const yes = button(label, box()!);
    yes.click();
    yes.click(); // twice, before the page is drawn again
    refresh();
  };

  // ---------- who sees what ----------

  for (const [who, rights, expected] of [
    ['the creator', CREATOR, ['Rename group', 'Reset link', 'Turn off', 'Remove Kabir', 'Remove Meera', 'Remove Dev', 'Delete group']],
    ['another member', MEMBER, ['Leave group']],
    ['a member of an old group without a creator', OLD_GROUP, ['Rename group', 'Reset link', 'Turn off', 'Leave group', 'Delete group']],
    ['a member, with an older API', OLD_API, ['Delete group']]
  ] as const) {
    it(`offers ${who} what the API allows`, () => {
      open(overview(rights), link('one', rights !== MEMBER));
      const always = ['Close', 'Copy link', 'Share', 'Add'];
      expect(labels().filter(l => !always.includes(l))).toEqual([...expected]);
      expect(text().includes('Invite link')).toBe(rights !== OLD_API);
    });
  }

  it('does not offer the last person in a group to leave it', () => {
    open(overview({ ...OLD_GROUP, members: [person(7, 'Ananya')] }));
    expect(labels()).not.toContain('Leave group');
    expect(labels()).toContain('Delete group');
    expect(text()).toMatch(/\b1 member(?!s)/);
  });

  // ---------- currency ----------

  describe('currency', () => {
    it('is named, also once it is fixed, and cannot be changed then', () => {
      open(overview({ ...CREATOR, currency: 'USD', canChangeCurrency: false }));
      expect(text()).toContain('CurrencyUSD · US Dollar');
      expect(labels()).not.toContain('Change currency');
    });

    it('is named for a group in rupees too', () => {
      open(overview({ ...MEMBER, currency: 'INR' }));
      expect(text()).toContain('CurrencyINR · Indian Rupee');
    });

    it('is left out when an older API sends none', () => {
      open(overview(CREATOR));
      expect(text()).not.toContain('Currency');
    });

    it('can be changed while the API allows it, and the group is loaded again', () => {
      open(overview({ ...CREATOR, currency: 'USD', canChangeCurrency: true }));
      click('Change currency');
      http.expectOne(`${environment.apiBaseUrl}${environment.endpoints.DASHBOARD}`)
        .flush({ userName: 'Ananya', groupWiseSummary: [], newGroupCurrencies: ['INR', 'USD'], newGroupCurrency: 'INR' });
      const dropdown = find<HTMLSelectElement>('#change-currency');
      dropdown.value = 'INR';
      dropdown.dispatchEvent(new Event('change'));
      click('Save');
      const request = http.expectOne(`${API}/currency`);
      expect(request.request.body).toEqual({ currency: 'INR' });
      request.flush({ success: true });
      http.expectOne(`${environment.apiBaseUrl}${environment.endpoints.DASHBOARD}`); // Home's totals load again
      refresh();
      expect(events).toEqual(['changed']);
      expect(find('#change-currency')).toBeNull();
    });
  });

  // ---------- renaming ----------

  describe('renaming', () => {
    const RENAME = `${API}/name`;
    const field = () => find<HTMLInputElement>('#rename-group');
    const type = (name: string) => {
      field().value = name;
      field().dispatchEvent(new Event('input'));
      refresh();
    };
    const start = (name = 'Goa trip') => {
      open(overview({ ...CREATOR, name }));
      click('Rename group');
    };

    it('starts with the name, saves the new one without spaces around it, and has the group loaded again', () => {
      start('<b>Goa</b>');
      expect(field().value).toBe('<b>Goa</b>');
      expect(field().maxLength).toBe(100);
      expect(document.activeElement).toBe(field());
      type('  Goa 2027 ');
      button('Save', box()!).click();
      const { request } = http.expectOne(RENAME);
      expect([request.method, request.body]).toEqual(['PUT', { groupName: 'Goa 2027' }]);
      http.match(RENAME);
    });

    it('closes and tells the page once it is saved', () => {
      start();
      type('Goa 2027');
      button('Save', box()!).click();
      http.expectOne(RENAME).flush({ success: true });
      expect(box()).toBeUndefined();
      expect(show).toHaveBeenCalledOnceWith('Group renamed', 'success');
      expect(events).toEqual(['changed']);
    });

    it('needs a name, and sends nothing for the same one', () => {
      start();
      type('   ');
      expect(button('Save', box()!).disabled).toBeTrue();
      type(' Goa trip ');
      button('Save', box()!).click();
      expect(box()).toBeUndefined();
      expect(events).toEqual([]);
    });

    it('shows the reason when it is refused', () => {
      start();
      type('Goa 2027');
      button('Save', box()!).click();
      http.expectOne(RENAME).flush(...refusal('NOT_ALLOWED', 'Only the person who created this group can rename it.'));
      expect(squash(box()!.querySelector('[role=alert]')?.textContent)).toBe('Only the person who created this group can rename it.');
      expect(field().value).toBe('Goa 2027');
    });

    it('is sent once', () => {
      start();
      type('Goa 2027');
      expectSavedOnce(fixture, http, 'app-rename-group', RENAME, 'Save', () => type('Goa 2028'));
    });
  });

  // ---------- invite link ----------

  describe('invite link', () => {
    const url = () => find<HTMLInputElement>('input[readonly]')?.value;
    const withShare = (share: unknown, run: () => void) => {
      const original = Object.getOwnPropertyDescriptor(navigator, 'share');
      Object.defineProperty(navigator, 'share', { value: share, configurable: true });
      try { run(); } finally {
        delete (navigator as any).share;
        if (original) Object.defineProperty(navigator, 'share', original);
      }
    };

    it('is copied', async () => {
      const copy = spyOn(navigator.clipboard, 'writeText').and.resolveTo();
      open(overview(MEMBER), link('one', false));
      expect(url()).toBe('https://splitzy.test/join/one');
      click('Copy link');
      await until(() => labels().includes('Copied'));
      expect(copy).toHaveBeenCalledOnceWith('https://splitzy.test/join/one');
    });

    it('is selected when it may not be copied', async () => {
      spyOn(navigator.clipboard, 'writeText').and.rejectWith(new DOMException('no', 'NotAllowedError'));
      open(overview(MEMBER), link('one', false));
      click('Copy link');
      await until(() => text().includes('Could not copy. The link is selected'));
      const field = find<HTMLInputElement>('input[readonly]');
      expect(document.activeElement).toBe(field);
      expect(field.value.slice(field.selectionStart!, field.selectionEnd!)).toBe('https://splitzy.test/join/one');
      expect(labels()).toContain('Copy link');
    });

    it('is shared where the browser can', () => {
      const share = jasmine.createSpy().and.resolveTo();
      withShare(share, () => {
        open(overview(MEMBER), link('one', false));
        click('Share');
        expect(share).toHaveBeenCalledOnceWith({ title: 'Splitzy', text: 'Join "Goa trip" on Splitzy', url: 'https://splitzy.test/join/one' });
      });
    });

    it('has no Share where the browser cannot', () => {
      withShare(undefined, () => {
        open(overview(MEMBER), link('one', false));
        expect(labels()).not.toContain('Share');
      });
    });

    it('says when it expires, in India', () => {
      open(overview(MEMBER), { ...link('one', false), expiresAt: '2027-01-21T20:00:00Z' });
      expect(text()).toContain('Anyone with this link can join after signing in. Expires on 22 Jan 2027.');
    });

    it('shows no date when the API sends none', () => {
      open(overview(MEMBER), link('one', false));
      expect(text()).not.toContain('Expires');
    });

    it('is reset after a question', async () => {
      spyOn(navigator.clipboard, 'writeText').and.resolveTo();
      open(overview(CREATOR));
      click('Copy link');
      await until(() => labels().includes('Copied'));
      click('Reset link');
      http.expectNone(`${LINK}/reset`);
      expect(question()).toEqual({ title: 'Reset the invite link?', text: 'The current link stops working and you get a new one.', buttons: ['Keep it', 'Reset link'] });
      answerYes('Reset link');
      http.expectOne(`${LINK}/reset`).flush(link('two', true));
      expect(url()).toBe('https://splitzy.test/join/two');
      expect(box()).toBeUndefined();
      expect(labels()).withContext('the new one is not copied yet').toContain('Copy link');
    });

    it('is turned off after a question, and a new one is made', () => {
      open(overview(CREATOR));
      click('Turn off');
      answerYes('Turn off');
      const request = http.expectOne(LINK);
      expect(request.request.method).toBe('DELETE');
      request.flush(off(true));
      expect(text()).toContain('The link is off. Nobody can join with it.');
      button('Create a new link').click();
      button('Create a new link')?.click();
      http.expectOne(`${LINK}/reset`).flush(link('two', true));
      expect(url()).toBe('https://splitzy.test/join/two');
    });

    it('tells other members who can turn it on', () => {
      open(overview(MEMBER), off(false));
      expect(text()).toContain('Only the person who created this group can turn it on');
      expect(labels()).not.toContain('Create a new link');
    });

    it('drops an answer that comes after closing', () => {
      const request = open(overview(CREATOR), null)!;
      fixture.destroy();
      expect(request.cancelled).toBeTrue();
    });

    it('says why there is none, and tries again', () => {
      open(overview(CREATOR), null)!.flush({ success: false, code: 'NOT_ALLOWED', message: 'You are not in this group.' }, { status: 403, statusText: 'Forbidden' });
      expect(text()).toContain('You are not in this group.');
      click('Try again');
      http.expectOne(LINK).flush(link('one', true));
      expect(text()).not.toContain('You are not in this group.');
      expect(url()).toBe('https://splitzy.test/join/one');
    });
  });

  // ---------- members ----------

  it('lists everyone, you first, and who has not signed up yet', () => {
    const { isRegistered, ...olderApi } = person(12, 'Cara');
    open(overview({ ...MEMBER, members: [person(8, 'Kabir'), person(11, 'ravi', false), olderApi, person(7, 'Ananya')] }));
    expect(text()).toContain('4 members');
    expect(people()).toEqual(['You ananya@example.com', 'Kabir kabir@example.com', 'ravi Pending ravi@example.com', 'Cara cara@example.com']);
  });

  it('shows names as text', () => {
    const name = '<b>Bob</b><img src=x>';
    open(overview({ ...CREATOR, name, members: [person(7, 'Ananya'), person(8, name)] }));
    click(`Remove ${name}`);
    expect(question().title).toBe(`Remove ${name}?`);
    button('Keep them').click();
    fixture.componentInstance.askDelete();
    expect(question().title).toBe(`Delete ${name}?`);
    expect(find('b, img')).toBeNull();
    expect(find('h2').textContent).toBe(name);
  });

  describe('adding someone', () => {
    const type = (email: string) => {
      const field = find<HTMLInputElement>('#member-email');
      field.value = email;
      field.dispatchEvent(new Event('input'));
      refresh();
    };
    const add = (email: string) => {
      type(email);
      find('form').dispatchEvent(new Event('submit'));
      find('form').dispatchEvent(new Event('submit'));
      refresh();
    };
    const alert = () => squash(find('form [role=alert]')?.textContent);

    it('updates the list, the count and the page', () => {
      open(overview(MEMBER), link('one', false));
      let stores = 0;
      TestBed.inject(SplitzService).changed$.subscribe(() => stores++);
      add('  Riya@example.com ');
      expect(button('Adding').disabled).toBeTrue();
      const request = http.expectOne(ADD);
      expect(request.request.body).toEqual({ groupId: 3, userEmails: ['Riya@example.com'] });
      request.flush({ addedUsers: [{ userId: 20, name: 'Riya', email: 'riya@example.com', isRegistered: true }], invitedEmails: [], totalMembers: 5 });
      expect(text()).toContain('5 members');
      expect(people().at(-1)).toBe('Riya riya@example.com');
      expect(text()).toContain('Riya is in the group now.');
      expect(events).toEqual(['changed']);
      expect(stores).withContext('the shared store loads again').toBe(1);
      expect(find<HTMLInputElement>('#member-email').value).toBe('');
      expect(PEOPLE.length).withContext('the page\'s own list').toBe(4);
    });

    it('invites someone without an account', () => {
      open(overview(MEMBER), link('one', false));
      add('new.friend@example.com');
      http.expectOne(ADD).flush({ addedUsers: [{ userId: 21, name: 'new.friend', email: 'new.friend@example.com', isRegistered: false }], invitedEmails: ['new.friend@example.com'] });
      expect(people().at(-1)).toBe('new.friend Pending new.friend@example.com');
      expect(text()).toContain('new.friend@example.com is added, and sees the group after signing up with this address.');
    });

    for (const [email, error] of [
      ['', 'Enter a full email address.'], ['kabir@', 'Enter a full email address.'], ['KABIR@example.com', 'This person is already in the group.']
    ]) {
      it(`refuses "${email}" without asking the server`, () => {
        open(overview(MEMBER), link('one', false));
        add(email);
        expect(alert()).toBe(error);
        expect(find('#member-email').getAttribute('aria-invalid')).toBe('true');
        expect(find('#member-email').getAttribute('maxlength')).withContext('the limit of the API').toBe('150');
        type('dev');
        expect(alert()).toBe('');
      });
    }

    it('shows why the server refused, keeps what was typed and loads the group again', () => {
      open(overview(MEMBER), link('one', false));
      add('riya@example.com');
      http.expectOne(ADD).flush('All provided users are already members of this group.', { status: 400, statusText: 'Bad Request' });
      expect(alert()).toBe('All provided users are already members of this group.');
      expect(find<HTMLInputElement>('#member-email').value).toBe('riya@example.com');
      expect(text()).toContain('4 members');
      expect(events).toEqual(['changed']);
    });

    it('is busy at once, and shows a refusal also after the page was left', () => {
      open(overview(MEMBER), link('one', false));
      type('riya@example.com');
      const dialog = find('dialog');
      find('form').dispatchEvent(new Event('submit'));
      expect(dialog.getAttribute('closedby')).toBe('none');
      const request = http.expectOne(ADD);
      fixture.destroy();
      request.flush('A group can have at most 100 members.', { status: 400, statusText: 'Bad Request' });
      expect(show).toHaveBeenCalledOnceWith('A group can have at most 100 members.', 'error', 5000);
    });

    it('does not offer to rename the group meanwhile', () => {
      open(overview(CREATOR));
      type('riya@example.com');
      find('form').dispatchEvent(new Event('submit'));
      expect(button('Rename group').disabled).toBeTrue();
      http.expectOne(ADD).flush({ addedUsers: [], invitedEmails: ['riya@example.com'] });
      expect(button('Rename group').disabled).toBeFalse();
    });

    it('offline: says so, and can be sent again', () => {
      spyOnProperty(navigator, 'onLine').and.returnValue(false);
      open(overview(MEMBER), link('one', false));
      add('riya@example.com');
      http.expectOne(ADD).error(new ProgressEvent('error'));
      expect(alert()).toBe('You are offline. Try again when you are connected.');
      expect(events).toEqual([]);
      expect(button('Add').disabled).toBeFalse();
      find('form').dispatchEvent(new Event('submit'));
      http.expectOne(ADD);
    });
  });

  // ---------- questions ----------

  const BACK = 'They can join again with the invite link until it expires or you reset it.';
  const settled = { [8]: 0 };
  // [case, rights, balances, button, title, text, buttons]
  const TABLE: [string, object, Record<number, number>, string, string, string, string[]][] = [
    ['remove, settled', CREATOR, settled, 'Remove Kabir', 'Remove Kabir?', `They stop seeing this group. Past expenses stay. ${BACK}`, ['Keep them', 'Remove']],
    ['remove, others not settled', CREATOR, { 9: -50, 7: 50 }, 'Remove Kabir', 'Remove Kabir?', `They stop seeing this group. Past expenses stay. ${BACK}`, ['Keep them', 'Remove']],
    ['remove, owes', CREATOR, { 8: -1050, 7: 1050 }, 'Remove Kabir', "Kabir can't be removed yet", 'Kabir still owes ₹1,050.00 here. Settle that first.', ['OK', 'See balances']],
    ['remove, is owed', CREATOR, { 8: 123456.5, 7: -123456.5 }, 'Remove Kabir', "Kabir can't be removed yet", 'Kabir is still owed ₹1,23,456.50 here. Settle that first.', ['OK', 'See balances']],
    ['leave, owes', MEMBER, { 7: -2180.5, 8: 2180.5 }, 'Leave group', "You can't leave yet", 'You still owe ₹2,180.50 here. Settle that first.', ['OK', 'See balances']],
    ['leave, is owed', OLD_GROUP, { 7: 10, 8: -10 }, 'Leave group', "You can't leave yet", 'You are still owed ₹10.00 here. Settle that first.', ['OK', 'See balances']],
    ['leave, settled', MEMBER, { 9: -50, 8: 50 }, 'Leave group', 'Leave Goa trip?', "You won't see its expenses any more.", ['Stay', 'Leave group']],
    ['delete, three owe', CREATOR, { 7: 30, 8: -10, 9: -10, 10: -10 }, 'Delete group', "Goa trip can't be deleted yet", 'Kabir, Meera and Dev still owe money. Settle their balances first.', ['OK', 'See balances']],
    ['delete, one owes', CREATOR, { 7: 30, 8: -30 }, 'Delete group', "Goa trip can't be deleted yet", 'Kabir still owes money. Settle their balance first.', ['OK', 'See balances']],
    ['delete, you owe', OLD_GROUP, { 7: -30, 8: 30 }, 'Delete group', "Goa trip can't be deleted yet", 'You still owe money. Settle your balance first.', ['OK', 'See balances']],
    ['delete, you and another owe', OLD_GROUP, { 7: -30, 8: 60, 9: -30 }, 'Delete group', "Goa trip can't be deleted yet", 'You and Meera still owe money. Settle your balances first.', ['OK', 'See balances']],
    ['delete, settled', CREATOR, {}, 'Delete group', 'Delete Goa trip?', "It goes away for everyone. You can restore it from Activity for 30 days.", ['Keep it', 'Delete group']],
    ['delete, settled, in an old group', OLD_GROUP, {}, 'Delete group', 'Delete Goa trip?', "It goes away for everyone. You can restore it from Activity for 30 days.", ['Keep it', 'Delete group']]
  ];
  for (const [name, rights, balances, press, title, body, answers] of TABLE) {
    it(`asks: ${name}`, () => {
      open(overview(rights, balances));
      click(press);
      expect(question()).toEqual({ title, text: body, buttons: answers });
      expect(box()!.matches(':modal')).toBeTrue();
      expect(squash(document.activeElement!.textContent)).withContext('focus on the safe button').toBe(answers[0]);
    });
  }

  it('names two people and counts the others when more than three owe', () => {
    open(overview({ ...CREATOR, members: [...PEOPLE, person(11, 'Ravi')] }, { 7: 40, 8: -10, 9: -10, 10: -10, 11: -10 }));
    click('Delete group');
    expect(question().text).toBe('Kabir, Meera and 2 others still owe money. Settle their balances first.');
  });

  it('does not promise that the link works when it is off', () => {
    open(overview(CREATOR), off(true));
    click('Remove Kabir');
    expect(question().text).toBe('They stop seeing this group. Past expenses stay.');
  });

  it('"See balances" closes the dialog and asks for the balances', () => {
    open(overview(MEMBER, { 7: -5 }));
    click('Leave group');
    click('See balances');
    expect(events).toEqual(['showBalances', 'close']);
  });

  it('the safe button closes only the question, sends nothing and gives the focus back', async () => {
    open(overview(CREATOR));
    button('Remove Kabir').focus();
    click('Remove Kabir');
    click('Keep them');
    await until(() => !box());
    expect(document.activeElement).toBe(button('Remove Kabir'));
    expect(events).toEqual([]);
  });

  it('removes someone once, from the list right away, and the page loads again', async () => {
    open(overview(CREATOR));
    await new Promise(resolve => setTimeout(resolve)); // the link is there
    button('Remove Kabir').focus();
    click('Remove Kabir');
    answerYes('Remove');
    // The dialog behind it too: Escape goes there when the box doesn't take it
    expect([...fixture.nativeElement.querySelectorAll('dialog')].map(d => d.getAttribute('closedby'))).withContext('cannot be closed while sending').toEqual(['none', 'none']);
    expect(people().length).withContext('nothing disappears before the answer').toBe(4);
    const request = http.expectOne(`${API}/members/8`);
    expect(request.request.method).toBe('DELETE');
    request.flush({ success: true });
    expect(text()).toContain('3 members');
    expect(people().join()).not.toContain('Kabir');
    expect(box()).toBeUndefined();
    expect(events).toEqual(['changed']);
    expect(show).toHaveBeenCalledOnceWith('Member removed', 'success');
    await until(() => squash(document.activeElement!.textContent) === '3 members');
  });

  for (const [press, yes, url, message, code, title, buttonsLeft] of [
    ['Remove Kabir', 'Remove', `${API}/members/8`, 'Kabir owes ₹50.00 in this group. Settle up first.', 'BALANCE_NOT_SETTLED', "Kabir can't be removed yet", ['OK', 'See balances']],
    ['Leave group', 'Leave group', `${API}/leave`, 'You owe ₹50.00 in this group. Settle up first.', 'BALANCE_NOT_SETTLED', "You can't leave yet", ['OK', 'See balances']],
    ['Leave group', 'Leave group', `${API}/leave`, "You created this group, so you can't leave it while others are in it. Delete the group instead.", 'CREATOR_CANNOT_LEAVE', "You can't leave yet", ['OK']],
    ['Leave group', 'Leave group', `${API}/leave`, 'You are the only member. Delete the group instead.', 'LAST_MEMBER', "You can't leave yet", ['OK']]
  ] as const) {
    it(`shows the server's ${code} for "${press}", and nothing disappears`, async () => {
      open(overview(press === 'Leave group' ? OLD_GROUP : CREATOR));
      click(press);
      answerYes(yes);
      http.expectOne(url).flush(...refusal(code, message));
      expect(question()).toEqual({ title, text: message, buttons: [...buttonsLeft] });
      expect(box()!.querySelector('[role=alert]')!.textContent).toBe(message);
      expect(people().length).toBe(4);
      expect(navigate).not.toHaveBeenCalled();
      expect(events).withContext('for the new balances').toEqual(['changed']);
      await until(() => document.activeElement === button('OK'));
    });
  }

  it('shows why the server did not delete the group', () => {
    open(overview(CREATOR));
    click('Delete group');
    answerYes('Delete group');
    http.expectOne(DELETE).flush({ success: false, message: 'Group cannot be deleted until all balances are settled.' }, { status: 400, statusText: 'Bad Request' });
    expect(question()).toEqual({ title: "Goa trip can't be deleted yet", text: 'Group cannot be deleted until all balances are settled.', buttons: ['OK', 'See balances'] });
    expect(navigate).not.toHaveBeenCalled();
  });

  it('keeps the question when the request got lost, to send it again', () => {
    open(overview(MEMBER));
    click('Leave group');
    answerYes('Leave group');
    http.expectOne(`${API}/leave`).error(new ProgressEvent('error'));
    expect(question()).toEqual({ title: 'Leave Goa trip?', text: "You won't see its expenses any more. Something went wrong. Please try again.", buttons: ['Stay', 'Leave group'] });
    expect(events).toEqual([]);
    answerYes('Leave group');
    http.expectOne(`${API}/leave`).flush({ success: true });
    expect(navigate).toHaveBeenCalledOnceWith(['/dashboard']);
    expect(show).toHaveBeenCalledOnceWith('You left the group', 'success');
  });

  it('brings the question back when it was closed just before it became busy, and the request got lost', () => {
    open(overview(MEMBER));
    click('Leave group');
    button('Leave group', box()!).click();
    box()!.dispatchEvent(new Event('close')); // Escape, before the page was drawn again
    expect(box()).toBeUndefined();
    http.expectOne(`${API}/leave`).error(new ProgressEvent('error'));
    expect(question().text).toContain('Something went wrong. Please try again.');
  });

  it('is busy at once, not only when the page is drawn again', () => {
    open(overview(MEMBER));
    click('Leave group');
    const [dialog, question] = fixture.nativeElement.querySelectorAll('dialog');
    button('Leave group', question).click();
    expect([dialog, question].map(d => d.getAttribute('closedby'))).toEqual(['none', 'none']);
    http.expectOne(`${API}/leave`);
  });

  it('shows a refusal also to someone who left the page before the answer', () => {
    open(overview(MEMBER));
    click('Leave group');
    answerYes('Leave group');
    const request = http.expectOne(`${API}/leave`);
    fixture.destroy();
    request.flush(...refusal('BALANCE_NOT_SETTLED', 'You owe ₹50.00 in this group. Settle up first.'));
    expect(show).toHaveBeenCalledOnceWith('You owe ₹50.00 in this group. Settle up first.', 'error', 5000);
  });

  it('deletes the group and goes to the dashboard', () => {
    open(overview(CREATOR));
    click('Delete group');
    http.expectNone(DELETE);
    answerYes('Delete group');
    http.expectOne(DELETE).flush({ success: true });
    expect(navigate).toHaveBeenCalledOnceWith(['/dashboard']);
    expect(show).toHaveBeenCalledOnceWith('Group deleted', 'success');
  });

  it('does not pull someone back who left the page before the answer', () => {
    open(overview(MEMBER));
    click('Leave group');
    answerYes('Leave group');
    const request = http.expectOne(`${API}/leave`);
    fixture.destroy();
    request.flush({ success: true });
    expect(show).toHaveBeenCalledOnceWith('You left the group', 'success');
    expect(navigate).not.toHaveBeenCalled();
  });

  // ---------- export and layout ----------

  it('exports every expense as a file named after the group', async () => {
    let blob: Blob | undefined;
    let file = '';
    const revoke = spyOn(URL, 'revokeObjectURL');
    spyOn(URL, 'createObjectURL').and.callFake(b => (blob = b as Blob, 'blob:test'));
    spyOn(HTMLAnchorElement.prototype, 'click').and.callFake(function (this: HTMLAnchorElement) { file = this.download; });
    const expenses = Array.from({ length: 300 }, (_, i) => ({ createdAt: '2026-12-15T10:00:00', name: `Chai ${i}`, amount: 100, paidBy: 'Ann', youOwe: 0, youLent: 50 }));
    open(overview({ ...MEMBER, expenses }));
    expect(labels().slice(0, 2)).withContext('above the members, however many there are').toEqual(['Close', 'Export expenses']);
    click('Export expenses');
    expect(file).toBe('Goa trip_Expenses.csv');
    expect((await blob!.text()).split('\n').length).toBe(301);
    await new Promise(resolve => setTimeout(resolve, 1100));
    expect(revoke).toHaveBeenCalledOnceWith('blob:test');
  });

  it('has nothing to export without expenses', () => {
    open(overview(MEMBER));
    expect(labels()).not.toContain('Export expenses');
  });

  it('fits long names and addresses, in two columns from 1024px', () => {
    const long = 'Venkatanarasimharajuvaripeta'.repeat(3);
    const expenses = [{ createdAt: '2026-12-15T10:00:00', name: 'Chai', amount: 100, paidBy: 'Ann' }];
    open(overview({ ...CREATOR, name: long, members: [person(7, long), person(8, long, false)], expenses }));
    for (const width of [320, 360, 1024, 1920]) {
      const page = renderAtWidth(find('dialog'), width);
      const dialog = page.querySelector('dialog')!;
      dialog.close();
      dialog.showModal();
      expect([...dialog.querySelectorAll('*')].filter(e => e.scrollWidth > e.clientWidth && e.clientWidth && !e.matches('input')).map(e => e.outerHTML.slice(0, 80)))
        .withContext(`cut off at ${width}px`).toEqual([]);
      const [invite, members] = [...dialog.querySelectorAll('h3')].map(h => h.getBoundingClientRect());
      expect(members.left > invite.right).withContext(`${width}px`).toBe(width >= 1024);
      for (const name of ['Rename group', 'Export expenses']) {
        const height = [...dialog.querySelectorAll('button')].find(b => squash(b.textContent) === name)!.getBoundingClientRect().height;
        expect(height).withContext(`${name} in one line at ${width}px`).toBe(44);
      }
      const small = [...dialog.querySelectorAll('button')].filter(b => b.getBoundingClientRect().height < 44);
      expect(small.length).withContext('at least 44px high').toBe(0);
      page.defaultView!.frameElement!.remove();
    }
  });
});
