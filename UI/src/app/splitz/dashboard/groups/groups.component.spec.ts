import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';

import { GroupsComponent } from './groups.component';
import { SplitzService } from '../../services/splitz.service';
import { ExpenseModalComponent } from '../expense-modal/expense-modal.component';
import { MembersDialogComponent } from '../members-dialog/members-dialog.component';
import { expectSavedOnce } from '../../../testing/save-once';
import { renderAtWidth } from '../../../testing/render-at-width';
import { MainLayoutComponent } from '../../../layout/main-layout/main-layout.component';
import { until } from '../../../testing/http-testing';
import { environment } from '../../../../environments/environment';

describe('GroupsComponent', () => {
  let component: GroupsComponent;
  let fixture: ComponentFixture<GroupsComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [GroupsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(GroupsComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  // Next to the sidebar the page is much narrower than the window
  for (const width of [360, 900, 1024, 1280, 1440, 1536, 1920]) {
    it(`fits the header in a ${width} px window, with every action`, () => {
      spyOn(MainLayoutComponent.prototype, 'checkAuthStatus');
      const layout = TestBed.createComponent(MainLayoutComponent);
      layout.detectChanges();
      component.groupData = { id: 1, name: 'A very long group name '.repeat(5).slice(0, 100), balance: 5, memberCount: 3 };
      component.overview = { groupId: 1, name: 'Trip', members: [] };
      component.expenses = [{ expenseId: 1, name: 'Lunch', amount: 12345.67, createdAt: new Date().toISOString().replace('Z', '') }];
      fixture.componentRef.changeDetectorRef.markForCheck();
      fixture.detectChanges();
      layout.nativeElement.querySelector('router-outlet').after(fixture.nativeElement);

      const page = renderAtWidth(layout.nativeElement, width);
      try {
        expect(page.body.scrollWidth).withContext('no sideways scrolling').toBeLessThanOrEqual(width);
        const visible = (e: Element) => e.getClientRects().length > 0;
        const label = (e: Element) => (e.textContent!.trim() || e.getAttribute('aria-label')!).replace(/\s+/g, ' ');
        const buttons = [...page.querySelectorAll('.z-40 button')].filter(visible);
        const inHeader = buttons.filter(b => !b.closest('.mobile-bottom-nav'));
        const row = [page.querySelector('h1')!, ...inHeader.filter(b => !b.parentElement!.querySelector('h1'))]; // the count is below the name
        expect(row[0].getBoundingClientRect().width).withContext('group name').toBeGreaterThan(100);
        const boxes = row.map(e => e.getBoundingClientRect()).sort((a, b) => a.left - b.left);
        boxes.slice(1).forEach((box, i) => expect(box.left).withContext('no overlap').toBeGreaterThanOrEqual(boxes[i].right));
        expect(boxes.at(-1)!.right).toBeLessThanOrEqual(width);
        row.slice(1).flatMap(b => [...b.querySelectorAll('span')]).forEach(s =>
          expect(s.getBoundingClientRect().height).withContext(`${s.textContent} on one line`).toBeLessThan(30));

        expect(page.querySelectorAll('.grid p.truncate').length).toBe(2);
        const cut = [...page.querySelectorAll('.grid p.truncate')].filter(p => p.scrollWidth > p.clientWidth);
        if (width >= 1024) expect(cut.map(p => p.textContent)).withContext('amounts cut off').toEqual([]);

        const settle = [...page.querySelectorAll('button')].filter(visible).map(label).filter(l => l === 'Settle Up');
        expect(settle.length).toBe(1);
        expect(inHeader.map(label).map(l => l.toLowerCase())).toEqual(jasmine.arrayContaining(
          ['go back', 'add expense', '3 members', 'members']));
      } finally {
        page.defaultView!.frameElement!.remove();
      }
    });
  }

  // The bottom bar is not on this page: the arrow must always lead somewhere in the app
  for (const [from, how, extras, expected] of [
    ['/recent-activity', 'a link', {}, '/recent-activity'],
    ['/recent-activity', 'an address that replaced the one before', { replaceUrl: true }, '/all-groups'],
    [null, 'the first page', {}, '/all-groups']
  ] as const) {
    it(`goes back to ${expected} when the group was opened by ${how}`, async () => {
      const router = TestBed.inject(Router);
      const location = TestBed.inject(Location);
      router.resetConfig(['recent-activity', 'all-groups', 'group'].map(path => ({ path, children: [] })));
      if (from) await router.navigateByUrl(from);
      await router.navigateByUrl('/group', extras);
      router.initialNavigation(); // listens to Back
      component.goBack();
      await until(() => router.url === expected);
      expect(location.path()).toBe(expected);
    });
  }

  const OVERVIEW = `${environment.apiBaseUrl}${environment.endpoints.GROUP}/1`;
  const text = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
    return fixture.nativeElement.textContent as string;
  };
  const showGroup = () => {
    component.groupId = 1;
    component.userId = '7'; // from localStorage: a string
    component.groupData = { id: 1, name: 'Trip', balance: 0, memberCount: 2 };
    component.members = [{ memberId: 7, memberName: 'Me', memberEmail: '' }, { memberId: 8, memberName: 'Bob <b>', memberEmail: '' }];
    component.overview = { groupId: 1, name: 'Trip', members: component.members, userSummaries: [{ userId: 8, name: 'Bob <b>', balance: -5 }] };
    text();
  };
  // #164
  it('shortens names, but not "Deleted user"', () => {
    expect(component.formatName('Ann Sharma')).toBe('Ann S.');
    expect(component.formatName('Deleted user')).toBe('Deleted user');
  });

  // #268
  describe('the members dialog', () => {
    const button = (label: string) => ([...fixture.nativeElement.querySelectorAll('button')] as HTMLButtonElement[])
      .find(b => (b.getAttribute('aria-label') ?? b.textContent!.trim().replace(/\s+/g, ' ')) === label)!;
    const dialog = () => fixture.debugElement.query(By.directive(MembersDialogComponent))?.componentInstance as MembersDialogComponent;
    const settle = () => new Promise(resolve => setTimeout(resolve));
    const answer = (members: any[]) => ({ groupId: 1, name: 'Trip', membersCount: members.length, members, expenses: [], settlements: [], userSummaries: [] });

    for (const label of ['2 members', 'Members']) {
      it(`opens with "${label}" and closes again`, () => {
        showGroup();
        button(label).click();
        text();
        expect(dialog().overview).toBe(component.overview!);
        expect(dialog().currentUserId).toBe(7);
        dialog().close.emit();
        text();
        expect(dialog()).toBeUndefined();
      });
    }

    it('replaces the menu and the tab', () => {
      showGroup();
      const labels = [...fixture.nativeElement.querySelectorAll('nav button')].map((b: any) => b.textContent.trim());
      expect(labels).toEqual(['Expenses', 'Chart', 'Balances']);
      expect(button('More options')).toBeUndefined();
    });

    it('loads the group again after a change, and stays open', async () => {
      const http = TestBed.inject(HttpTestingController);
      showGroup();
      button('2 members').click();
      text();
      dialog().changed.emit();
      http.expectOne(OVERVIEW).flush(answer([...component.members, { memberId: 9, memberName: 'Cara', memberEmail: '' }]));
      await settle();
      expect(text()).toContain('Cara');
      expect(button('3 members')).toBeTruthy();
    });

    it('does not show an answer from before the last change', async () => {
      const http = TestBed.inject(HttpTestingController);
      showGroup();
      component.fetchGroupData(1);
      component.fetchGroupData(1);
      const [before, after] = http.match(OVERVIEW);
      after.flush(answer([{ memberId: 7, memberName: 'Me', memberEmail: '' }]));
      before.flush(answer([]));
      await settle();
      expect(component.groupData!.memberCount).toBe(1);
    });

    it('keeps the page and the dialog when loading again fails', async () => {
      showGroup();
      button('2 members').click();
      text();
      dialog().changed.emit();
      TestBed.inject(HttpTestingController).expectOne(OVERVIEW).error(new ProgressEvent('error'));
      await settle();
      text();
      expect(fixture.nativeElement.querySelector('h1').textContent).toBe('Trip');
      expect(dialog()).toBeTruthy();
    });

    it('"See balances" closes it and opens the balances', () => {
      showGroup();
      button('2 members').click();
      text();
      const { showBalances, close } = dialog();
      showBalances.emit();
      close.emit();
      text();
      expect(dialog()).toBeUndefined();
      expect(component.activeTab).toBe('balances');
    });
  });

  it('shows an expense name as text in the delete question', () => {
    component.openDeleteExpenseModal(5, `<a href='x'>Dinner</a>`);
    expect(component.confirmModalConfig.message).toContain('&#60;a href=&#39;x&#39;&#62;Dinner');
  });

  // An expense that cannot be saved (e.g. offline) must keep the form
  describe('saving an expense', () => {
    const url = `${environment.apiBaseUrl}${environment.endpoints.EXPENSE}`;
    let http: HttpTestingController;
    let show: jasmine.Spy;
    const refresh = () => {
      fixture.componentRef.changeDetectorRef.markForCheck();
      fixture.detectChanges();
    };
    const modal = () => fixture.debugElement.query(By.directive(ExpenseModalComponent))?.componentInstance as ExpenseModalComponent;
    const saveButton = () => fixture.nativeElement.querySelector('app-expense-modal button[form]') as HTMLButtonElement;

    beforeEach(async () => {
      http = TestBed.inject(HttpTestingController);
      show = spyOn(TestBed.inject(SplitzService), 'show');
      showGroup();
      component.openExpenseModal();
      await until(() => (refresh(), !!modal())); // loaded when it is opened
      modal().description = 'Dinner';
      modal().amount = 100;
      modal().paidBy = 7;
      modal().splitMembers.forEach(m => (m.isSelected = true));
      refresh();
    });

    it('offline: shows the error and keeps what was typed', () => {
      spyOnProperty(navigator, 'onLine').and.returnValue(false);
      saveButton().click();
      refresh();
      http.expectOne(url).error(new ProgressEvent('error'));
      refresh();

      expect(fixture.nativeElement.querySelector('app-expense-modal [role=alert]').textContent).toBe('Could not add the expense. Please try again.');
      expect(show).not.toHaveBeenCalled();
      expect(modal().description).toBe('Dinner');
      expect(modal().amount).toBe(100);
      expect(saveButton().disabled).withContext('can try again').toBeFalse();
    });

    it('cannot be closed while saving, so the answer never reaches another form', async () => {
      const close = async () => {
        const backdrop = fixture.nativeElement.querySelector('app-expense-modal dialog') as HTMLDialogElement;
        const x = backdrop.querySelector('button')!;
        [x, backdrop].forEach(e => e.click());
        await new Promise(resolve => setTimeout(resolve, 20)); // the browser reports the closing a moment later
        refresh();
      };
      saveButton().click();
      refresh();
      await close();
      expect(modal()?.description).toBe('Dinner');

      http.expectOne(url).error(new ProgressEvent('error'));
      refresh();
      await close();
      expect(modal()).toBeUndefined();
    });

    it('sends it once when the button is pressed twice, and closes when it is saved', () => {
      saveButton().click();
      refresh();
      expect(saveButton().disabled).toBeTrue();
      saveButton().click();
      http.expectOne(url).flush({});
      refresh();

      expect(show.calls.allArgs()).toEqual([['Expense added', 'success']]);
      expect(modal()).toBeUndefined();
    });
  });

  it('saves an edited expense once', async () => {
    const http = TestBed.inject(HttpTestingController);
    const api = `${environment.apiBaseUrl}${environment.endpoints.GET_EXPENSE_DETAILS}`;
    spyOn(TestBed.inject(SplitzService), 'show');
    showGroup();
    component.openEditExpenseModal(5);
    const form = () => fixture.debugElement.query(By.directive(ExpenseModalComponent))?.componentInstance as ExpenseModalComponent;
    await until(() => (fixture.componentRef.changeDetectorRef.markForCheck(), fixture.detectChanges(), !!form()));
    http.expectOne(`${api}/5`).flush({ success: true, data: {
      expenseId: 5, name: 'Dinner', amount: 100, category: 1, paidBy: { userId: 8 }, payments: [{ userId: 8, amount: 100 }],
      splits: [{ userId: 7, amount: 50 }, { userId: 8, amount: 50 }]
    } });

    expectSavedOnce(fixture, http, 'app-expense-modal', `${environment.apiBaseUrl}${environment.endpoints.UPDATE_EXPENSE}`,
      'Save changes', () => (form().amount = 120));
  });

  // #262
  describe('settling up', () => {
    const overview = `${environment.apiBaseUrl}${environment.endpoints.GROUP}/1`;
    const settleUrl = `${environment.apiBaseUrl}${environment.endpoints.SETTLEUP}`;
    const line = (fromUserId: number, toUserId: number, amount: number) =>
      ({ fromUserId, fromName: `P${fromUserId}`, toUserId, toName: `P${toUserId}`, amount });
    const button = (label: string) => ([...fixture.nativeElement.querySelectorAll('button')] as HTMLButtonElement[])
      .find(b => b.textContent!.trim() === label)!;
    const field = () => fixture.nativeElement.querySelector('#settle-amount') as HTMLInputElement;
    let http: HttpTestingController;

    beforeEach(() => {
      http = TestBed.inject(HttpTestingController);
      showGroup();
      component.groupData!.balance = 100;
      component.balanceSummary = [{ userId: 7, name: 'Me', balance: -100 }, { userId: 8, name: 'Bob', balance: 100 }];
      text();
    });

    for (const [name, debts, title] of [
      ['what you owe', [line(9, 10, 5), line(9, 7, 6), line(7, 8, 4)], 'You pay P8, in Trip'],
      ['what you are owed', [line(9, 10, 5), line(9, 7, 6)], 'P9 paid you, in Trip'],
      ['a debt between others', [line(9, 10, 5)], 'P9 paid P10, in Trip'],
      ['the people selects with an older API', [], 'You pay Bob, in Trip'],
    ] as const) {
      it(`opens with ${name}`, () => {
        spyOn(TestBed.inject(SplitzService), 'getUserId').and.returnValue('7');
        component.debts = [...debts];
        text();
        button('Settle Up').click();
        expect(text()).toContain(title);
        expect(fixture.nativeElement.querySelectorAll('app-settleup select').length).toBe(debts.length ? 0 : 2);
      });
    }

    it('records a payment once, also when the answer is lost and it is saved again', () => {
      component.openSettleModal();
      text();
      expectSavedOnce(fixture, http, 'app-settleup', settleUrl, 'Record payment', () => {
        field().value = '60';
        field().dispatchEvent(new Event('input'));
      });
    });

    it('takes two clicks for a full debt, and reloads after it and after Undo', () => {
      const show = spyOn(TestBed.inject(SplitzService), 'show');
      component.debts = [line(7, 8, 100)];
      text();
      button('Settle Up').click();
      text();
      button('Record payment').click();
      const request = http.expectOne(settleUrl);
      expect(request.request.body).toEqual({ groupId: 1, paidByUserId: 7, paidToUserId: 8, amount: 100 });
      request.flush({ success: true, settlementId: 55 });
      http.expectOne(overview);
      text();
      expect(component.showSettleModal).toBeFalse();

      show.calls.mostRecent().args[3]!.run();
      http.expectNone(overview);
      http.expectOne(`${environment.apiBaseUrl}/api/Settleup/55`).flush({ success: true });
      http.expectOne(overview);
    });

    it('does not reload for a payment in another group, or after leaving the page', () => {
      const { paymentChanged } = TestBed.inject(SplitzService);
      paymentChanged.next(2);
      fixture.destroy();
      paymentChanged.next(1);
      expect(http.match(overview).length).toBe(0);
    });
  });

  it('offline: a failed edit keeps the form open', () => {
    const http = TestBed.inject(HttpTestingController);
    const show = spyOn(TestBed.inject(SplitzService), 'show');
    component.showExpenseModal = true;
    component.handleExpenseEdit({ expenseId: 5 });
    component.handleExpenseEdit({ expenseId: 5 }); // a double click
    http.expectOne(r => r.method === 'PUT').error(new ProgressEvent('error'));
    expect(component.saveError).toBe('Could not save the changes. Please try again.');
    expect(component.showExpenseModal).toBeTrue();

    component.handleExpenseEdit({ expenseId: 5 });
    expect(component.saveError).withContext('while trying again').toBe('');
    fixture.destroy(); // e.g. the browser's Back
    http.expectOne(r => r.method === 'PUT').error(new ProgressEvent('error'));
    expect(show).toHaveBeenCalledOnceWith('Could not save the changes. Please try again.', 'error');
  });
});
