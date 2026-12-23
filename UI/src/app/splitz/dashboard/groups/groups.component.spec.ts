import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';

import { GroupsComponent } from './groups.component';
import { SplitzService } from '../../services/splitz.service';
import { ExpenseModalComponent } from '../expense-modal/expense-modal.component';
import { SettleupComponent } from '../settleup/settleup.component';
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
    const saveButton = () => ([...fixture.nativeElement.querySelectorAll('app-expense-modal button')] as HTMLButtonElement[])
      .find(b => b.textContent!.includes('Add Expense'))!;

    beforeEach(() => {
      http = TestBed.inject(HttpTestingController);
      show = spyOn(TestBed.inject(SplitzService), 'show');
      showGroup();
      component.openExpenseModal();
      refresh();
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

      expect(show.calls.allArgs()).toEqual([['Failed to add expense. Please try again.', 'error']]);
      expect(modal().description).toBe('Dinner');
      expect(modal().amount).toBe(100);
      expect(saveButton().disabled).withContext('can try again').toBeFalse();
    });

    it('cannot be closed while saving, so the answer never reaches another form', () => {
      const close = () => {
        const backdrop = fixture.nativeElement.querySelector('app-expense-modal > div') as HTMLElement;
        const [x, cancel] = [backdrop.querySelector('button')!, saveButton().previousElementSibling as HTMLButtonElement];
        [x, cancel, backdrop].forEach(e => e.click());
        refresh();
      };
      saveButton().click();
      refresh();
      close();
      expect(modal()?.description).toBe('Dinner');

      http.expectOne(url).error(new ProgressEvent('error'));
      refresh();
      close();
      expect(modal()).toBeUndefined();
    });

    it('sends it once when the button is pressed twice, and closes when it is saved', () => {
      saveButton().click();
      refresh();
      expect(saveButton().disabled).toBeTrue();
      saveButton().click();
      http.expectOne(url).flush({});
      refresh();

      expect(show.calls.allArgs()).toEqual([['Expense Added Successfully!', 'success']]);
      expect(modal()).toBeUndefined();
    });
  });

  it('offline: settling up shows an error and keeps its form', () => {
    const http = TestBed.inject(HttpTestingController);
    const show = spyOn(TestBed.inject(SplitzService), 'show');
    spyOnProperty(navigator, 'onLine').and.returnValue(false);
    showGroup();
    component.openSettleModal();
    component.onSettleUpSaved({ groupId: 1, idempotencyKey: 'k' });
    http.expectOne(r => r.url.endsWith(environment.endpoints.SETTLEUP)).error(new ProgressEvent('error'));
    expect(show.calls.mostRecent().args).toEqual(['Settle Up Failed', 'error']);
    expect(component.showSettleModal).toBeTrue();
  });

  it('records a settlement once, also when the answer is lost and it is saved again', () => {
    showGroup();
    component.openSettleModal();
    text();
    const form: SettleupComponent = fixture.debugElement.query(By.directive(SettleupComponent)).componentInstance;
    Object.assign(form.settleUpData, { paidToUserId: 8, amount: 50 });

    expectSavedOnce(fixture, TestBed.inject(HttpTestingController), 'app-settleup',
      `${environment.apiBaseUrl}${environment.endpoints.SETTLEUP}`, 'Settle Up', () => (form.settleUpData.amount = 60));
  });

  it('offline: a failed edit keeps the form open', () => {
    const http = TestBed.inject(HttpTestingController);
    const show = spyOn(TestBed.inject(SplitzService), 'show');
    component.showExpenseModal = true;
    component.handleExpenseEdit({ expenseId: 5 });
    http.expectOne(r => r.method === 'PUT').error(new ProgressEvent('error'));
    expect(show.calls.allArgs()).toEqual([['Failed to update expense', 'error']]);
    expect(component.showExpenseModal).toBeTrue();
  });
});
