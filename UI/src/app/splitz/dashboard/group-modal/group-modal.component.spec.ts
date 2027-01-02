import { Component } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { environment } from '../../../../environments/environment';
import { until } from '../../../testing/http-testing';
import { expectSavedOnce } from '../../../testing/save-once';
import { DashboardStore } from '../../services/dashboard.store';
import { SplitzService } from '../../services/splitz.service';
import { GroupModalComponent } from './group-modal.component';

/** Like a page: closes the form with @if */
@Component({
  imports: [GroupModalComponent],
  template: `@if (open) { <app-group-modal (close)="open = false" /> }`
})
class PageComponent { open = true; }

describe('GroupModalComponent', () => {
  const url = `${environment.apiBaseUrl}${environment.endpoints.CREATE_GROUP}`;
  const dashboardUrl = `${environment.apiBaseUrl}${environment.endpoints.DASHBOARD}`;
  let fixture: ComponentFixture<PageComponent>;
  let http: HttpTestingController;
  let people: TestRequest;
  let navigate: jasmine.Spy;
  let show: jasmine.Spy;
  const PEOPLE = [['Riya Shah', 'riya@example.com'], ['Ananya Nair', 'ananya@example.com'], ['Dev', 'dev@example.com'], ['Riya', 'r2@work.in']].map(([name, email]) => ({ name, email }));

  beforeEach(() => {
    localStorage.setItem('userId', '7');
    localStorage.setItem('userName', 'Ananya Nair');
    localStorage.setItem('userEmail', 'Ananya@Example.com');
    TestBed.configureTestingModule({
      imports: [PageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    http = TestBed.inject(HttpTestingController);
    navigate = spyOn(TestBed.inject(Router), 'navigate');
    show = spyOn(TestBed.inject(SplitzService), 'show');
    fixture = TestBed.createComponent(PageComponent);
    refresh();
    people = http.expectOne(`${environment.apiBaseUrl}/api/User/GetAllUsers`);
  });

  afterEach(() => {
    localStorage.clear();
    http.verify();
  });

  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  const all = (selector: string) => [...fixture.nativeElement.querySelectorAll(selector)] as HTMLElement[];
  const text = (element?: HTMLElement) => element?.textContent!.replace(/\s+/g, ' ').trim();
  const button = (label: string) => all('button').find(b => (b.ariaLabel ?? [...b.childNodes].filter(node => node.nodeName !== 'APP-AVATAR').map(node => node.textContent).join('').replace(/\s+/g, ' ').trim()) === label) as HTMLButtonElement;
  const click = (label: string) => { button(label).click(); refresh(); };
  const nameField = () => all('#group-name')[0] as HTMLInputElement;
  const emailField = () => all('#group-email')[0] as HTMLInputElement;
  const type = (field: HTMLInputElement, value: string) => {
    field.value = value;
    field.dispatchEvent(new Event('input'));
    refresh();
  };
  const add = (emails: string) => { type(emailField(), emails); click('Add'); };
  const paste = (pasted: string) => {
    const event = new ClipboardEvent('paste', { clipboardData: new DataTransfer(), cancelable: true, bubbles: true });
    event.clipboardData!.setData('text/plain', pasted);
    emailField().dispatchEvent(event);
    refresh();
    return event;
  };
  const list = () => all('li').map(row => text(row.querySelector<HTMLElement>('.wrap-anywhere')!));
  const emails = () => list().slice(1);
  const error = () => text(all('#group-email-error')[0]);
  const create = () => { click('Create group'); return http.expectOne(url); };

  it('sends what it always sent for the same input', () => {
    type(nameField(), '  Goa trip ');
    add(' Riya@Example.com ');
    add('dev@example.com');
    expect(create().request.body).toEqual({ groupName: 'Goa trip', userEmails: ['Riya@Example.com', 'dev@example.com'] });
  });

  it('needs a name of at most 100 characters', () => {
    expect(button('Create group')).toBeUndefined();
    expect(button('Name the group to continue').disabled).toBeTrue();
    type(nameField(), '   ');
    expect(button('Name the group to continue').disabled).toBeTrue();
    all('form')[0].dispatchEvent(new Event('submit', { cancelable: true }));
    expect(nameField().maxLength).toBe(100);
  });

  it('works without any address', () => {
    type(nameField(), 'Goa trip');
    expect(create().request.body).toEqual({ groupName: 'Goa trip', userEmails: [] });
  });

  it('lists you and each added address, which can be removed again', () => {
    expect(list()).toEqual(['You']);
    add('riya@example.com');
    add('dev@example.com');
    expect(list()).toEqual(['You', 'riya@example.com', 'dev@example.com']);
    expect(emailField().value).toBe('');
    expect(document.activeElement).toBe(emailField());
    expect(text(all('[role=status]')[0])).toBe('2 people added');
    click('Remove riya@example.com');
    expect(list()).toEqual(['You', 'dev@example.com']);
    expect(document.activeElement).withContext('focus stays in the dialog').toBe(all('ul')[0]);
    expect(text(all('[role=status]')[0])).toBe('1 person added');
  });

  it('adds with Enter, without saving', () => {
    type(nameField(), 'Goa trip');
    type(emailField(), 'riya@example.com');
    const enter = new KeyboardEvent('keydown', { key: 'Enter', cancelable: true });
    emailField().dispatchEvent(enter);
    refresh();
    expect(enter.defaultPrevented).toBeTrue();
    expect(emails()).toEqual(['riya@example.com']);
  });

  for (const [typed, message] of [
    ['', 'Enter a full email address'], ['riya', 'Enter a full email address'], ['riya@example', 'Enter a full email address'],
    ['riya@@example.com', 'Enter a full email address'],
    [`${'r'.repeat(139)}@example.com`, 'An email address can have at most 150 characters'],
    ['dev@example.com', 'Already on the list'], [' DEV@example.COM ', 'Already on the list'],
    ['ananya@example.com', 'Already on the list'] // the person who creates the group
  ]) {
    it(`refuses "${typed}" and keeps it`, () => {
      add('dev@example.com');
      add(typed);
      expect(error()).toBe(message);
      expect(emailField().value).toBe(typed.trim());
      expect(emailField().getAttribute('aria-invalid')).toBe('true');
      expect(emailField().getAttribute('aria-describedby')).toBe('group-email-error');
      expect(emails()).toEqual(['dev@example.com']);
      type(emailField(), 'x');
      expect(error()).withContext('gone when typing on').toBeUndefined();
    });
  }

  for (const separator of [', ', ',', '; ', ' ', '\n', '\r\n', '\t']) {
    it(`adds a pasted list separated by ${JSON.stringify(separator)}`, () => {
      paste(['a@example.com', 'b@example.com', 'c@example.com'].join(separator));
      expect(emails()).toEqual(['a@example.com', 'b@example.com', 'c@example.com']);
      expect(emailField().value).toBe('');
      expect(error()).toBeUndefined();
    });
  }

  it('adds the good addresses of a pasted list, and keeps the wrong ones in the field', () => {
    add('dev@example.com');
    paste('a@example.com, wrong, A@example.com, dev@example.com\nb@example.com also@wrong');
    expect(emails()).toEqual(['dev@example.com', 'a@example.com', 'b@example.com']);
    expect(emailField().value).toBe('wrong, also@wrong');
    expect(error()).toBe('Enter a full email address');
  });

  it('reads the addresses of a list copied from a mail', () => {
    paste('<riya@example.com>, "dev@example.com"');
    expect(emails()).toEqual(['riya@example.com', 'dev@example.com']);
  });

  it('leaves pasting one address to the browser, so it can be corrected', () => {
    expect(paste('riya@example.com\n').defaultPrevented).toBeFalse();
    expect(emails()).toEqual([]);
  });

  it('takes 50 addresses, the limit of the API', () => {
    const many = Array.from({ length: 52 }, (_, i) => `p${i}@example.com`);
    paste(many.join('\n'));
    expect(emails()).toEqual(many.slice(0, 50));
    expect(emailField().value).toBe('p50@example.com, p51@example.com');
    expect(error()).toBe('You can add at most 50 addresses. Invite the others with the group\'s link.');
    type(nameField(), 'Goa trip');
    click('Create group');
    http.expectNone(url);
    type(emailField(), '');
    expect(create().request.body.userEmails.length).toBe(50);
  });

  describe('an address typed but not added yet', () => {
    beforeEach(() => type(nameField(), 'Goa trip'));

    it('is added by Create group', () => {
      add('dev@example.com');
      type(emailField(), 'riya@example.com');
      expect(create().request.body.userEmails).toEqual(['dev@example.com', 'riya@example.com']);
    });

    it('stops Create group when it is wrong', () => {
      type(emailField(), 'riya@');
      nameField().focus();
      click('Create group');
      http.expectNone(url);
      expect(error()).toBe('Enter a full email address');
      expect(document.activeElement).toBe(emailField());
    });

    it('does not matter when it is on the list already', () => {
      add('dev@example.com');
      type(emailField(), 'dev@example.com');
      expect(create().request.body.userEmails).toEqual(['dev@example.com']);
      expect(error()).toBeUndefined();
    });
  });

  it('is saved once', () => {
    type(nameField(), 'Goa trip');
    type(emailField(), 'riya@example.com');
    expectSavedOnce(fixture, http, 'app-group-modal', url, 'Create group', () => type(nameField(), 'Goa trip 2'));
  });

  it('closes and opens the new group', () => {
    type(nameField(), 'Goa trip');
    const sent = create();
    expect(text(button('Creating group'))).toBe('Creating group');
    expect(button('Creating group').ariaBusy).toBe('true');
    sent.flush({ groupId: 9, name: 'Goa trip', members: [] });
    refresh();
    expect(fixture.componentInstance.open).toBeFalse();
    expect(show.calls.allArgs()).toEqual([['Group created', 'success']]);
    expect(navigate.calls.allArgs()).toEqual([[['/group', '7', 9]]]);
  });

  describe('when the answer has no id', () => {
    beforeEach(() => {
      type(nameField(), 'Goa trip ');
      create().flush({});
      refresh();
    });

    it('finds the new group in the list', () => {
      expect(button('Creating group').disabled).toBeTrue();
      http.expectOne(dashboardUrl).flush({ groupWiseSummary: [
        { groupId: 3, groupName: 'Goa trip' }, { groupId: 12, groupName: 'Goa trip' }, { groupId: 13, groupName: 'Flat' }] });
      expect(navigate.calls.allArgs()).toEqual([[['/group', '7', 12]]]);
      expect(fixture.componentInstance.open).toBeFalse();
    });

    for (const [name, answer] of [['not listed', { groupWiseSummary: [] }], ['not loaded', null]] as const) {
      it(`stays on the page when it is ${name}`, () => {
        const list = http.expectOne(dashboardUrl);
        answer ? list.flush(answer) : list.error(new ProgressEvent('error'));
        expect(navigate).not.toHaveBeenCalled();
        expect(fixture.componentInstance.open).toBeFalse();
        expect(show.calls.allArgs()).toEqual([['Group created', 'success']]);
      });
    }
  });

  it('says why it failed, and keeps what was typed', async () => {
    type(nameField(), 'Goa trip');
    add('riya@example.com');
    button('Create group').focus();
    create().flush('Invalid email(s): riya@example.com', { status: 400, statusText: 'Bad Request' });
    refresh();
    expect(text(all('footer [role=alert]')[0])).toBe('Invalid email(s): riya@example.com');
    create().flush('<html>', { status: 502, statusText: 'Bad Gateway' });
    refresh();
    expect(text(all('footer [role=alert]')[0])).toBe("The group wasn't confirmed. Try again, it won't be created twice.");
    expect([nameField().value, ...emails()]).toEqual(['Goa trip', 'riya@example.com']);
    await until(() => document.activeElement === button('Create group'));
    expect(show).not.toHaveBeenCalled();
  });

  describe('when the person left the page meanwhile', () => {
    it('does not take them to the group', () => {
      type(nameField(), 'Goa trip');
      const sent = create();
      fixture.destroy();
      sent.flush({ groupId: 9 });
      expect(navigate).not.toHaveBeenCalled();
      expect(show.calls.allArgs()).toEqual([['Group created', 'success']]);
    });

    it('says that it failed', () => {
      type(nameField(), 'Goa trip');
      const sent = create();
      fixture.destroy();
      sent.error(new ProgressEvent('error'));
      expect(show.calls.allArgs()).toEqual([["The group wasn't confirmed. Check your groups.", 'error', 5000]]);
    });
  });

  describe('people from other groups', () => {
    const suggested = () => all('[aria-labelledby=group-people] button').map(b => {
      const seen = b.cloneNode(true) as HTMLElement;
      seen.querySelector('app-avatar')!.remove();
      return text(seen);
    });

    it('are suggested, added with one press, and offered again once removed', () => {
      expect(suggested()).toEqual([]);
      people.flush(PEOPLE);
      for (const typed of ['', 'e', 'ex', ' ex ']) {
        type(emailField(), typed);
        expect(suggested()).withContext(`fewer than three characters: "${typed}"`).toEqual([]);
      }
      type(emailField(), 'exa');
      expect(suggested()).withContext('by name, without oneself').toEqual(['Add Dev dev@example.com', 'Add Riya Shah riya@example.com']);
      click('Add Dev dev@example.com');
      expect(emails()).toEqual(['Dev dev@example.com']);
      expect([emailField().value, suggested()]).toEqual(['', []]);
      expect(document.activeElement).withContext('its button is gone').toBe(all('ul')[0]);
      type(nameField(), 'Goa trip');
      type(emailField(), 'dev');
      expect(suggested()).withContext('already on the list').toEqual([]);
      click('Remove dev@example.com');
      expect(suggested()).toEqual(['Add Dev dev@example.com']);
      type(emailField(), 'riya');
      click('Add Riya r2@work.in');
      expect(create().request.body).toEqual({ groupName: 'Goa trip', userEmails: ['r2@work.in'] });
    });

    it('are found by name and address while typing, and what was typed is replaced', () => {
      people.flush(PEOPLE);
      type(emailField(), ' RIYA');
      expect(suggested()).toEqual(['Add Riya r2@work.in', 'Add Riya Shah riya@example.com']);
      type(emailField(), 'work');
      click('Add Riya r2@work.in');
      expect([emails(), emailField().value]).toEqual([['Riya r2@work.in'], '']);
      type(emailField(), 'nobody');
      expect(all('#group-people')).toEqual([]);
    });

    it('are at most six at a time', () => {
      people.flush(Array.from({ length: 30 }, (_, i) => ({ name: `P${i}`, email: `p${i}@example.com` })));
      type(emailField(), 'example');
      expect(suggested().length).toBe(6);
    });

    it('are left out when they cannot be loaded', () => {
      people.flush('', { status: 500, statusText: 'Error' });
      type(emailField(), 'riya');
      expect(suggested()).toEqual([]);
      add('riya@example.com');
      expect(emails()).toEqual(['riya@example.com']);
    });
  });

  describe('currency', () => {
    const allow = (newGroupCurrencies: string[], newGroupCurrency = 'INR') => {
      TestBed.inject(DashboardStore).load();
      http.expectOne(dashboardUrl).flush({ userName: 'Ananya Nair', groupWiseSummary: [], newGroupCurrencies, newGroupCurrency });
      refresh();
    };
    const field = () => all('#group-currency')[0] as HTMLSelectElement | undefined;
    const create = () => {
      type(nameField(), 'New York');
      all('#group-form')[0].dispatchEvent(new Event('submit', { cancelable: true }));
      return http.expectOne(url).request.body;
    };

    it('is not asked for, nor sent, while there is only one', () => {
      expect(field()).withContext('not known yet').toBeUndefined();
      allow(['INR']);
      expect(field()).toBeUndefined();
      expect('currency' in create()).toBeFalse();
    });

    it('starts with the suggested one', () => {
      allow(['INR', 'USD', 'AED'], 'AED');
      expect([...field()!.options].map(option => option.text)).toEqual(['INR · Indian Rupee', 'USD · US Dollar', 'AED · United Arab Emirates Dirham']);
      expect(field()!.value).toBe('AED');
      expect(create().currency).toBe('AED');
    });

    it('is the one the person picks', () => {
      allow(['INR', 'USD', 'AED']);
      field()!.value = 'USD';
      field()!.dispatchEvent(new Event('change'));
      refresh();
      expect(field()!.value).toBe('USD');
      expect(create().currency).toBe('USD');
    });
  });
});
