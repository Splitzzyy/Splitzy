import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';

import { GroupsComponent } from './groups.component';
import { SplitzService } from '../../services/splitz.service';
import { ExpenseModalComponent } from '../expense-modal/expense-modal.component';
import { SettleupComponent } from '../settleup/settleup.component';
import { expectSavedOnce } from '../../../testing/save-once';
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

  // #232: only the creator may delete a group; an API without canDelete leaves the button as it was
  for (const [canDelete, shown] of [[true, true], [undefined, true], [false, false]] as const) {
    it(`${shown ? 'shows' : 'hides'} "Delete Group" when canDelete is ${canDelete}`, () => {
      component.groupData = { id: 1, name: 'Trip', balance: 0, canDelete };
      fixture.componentRef.changeDetectorRef.markForCheck();
      fixture.detectChanges();

      expect(fixture.nativeElement.textContent.includes('Add Member')).toBeTrue();
      expect(fixture.nativeElement.textContent.includes('Delete Group')).toBe(shown);
    });
  }

  // #236
  const API = `${environment.apiBaseUrl}/api/Group/1`;
  const text = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
    return fixture.nativeElement.textContent as string;
  };
  const showMembers = (canRemoveMembers?: boolean) => {
    component.groupId = 1;
    component.userId = '7'; // from the route: a string
    component.activeTab = 'members';
    component.groupData = { id: 1, name: 'Trip', balance: 0, canRemoveMembers };
    component.members = [{ memberId: 7, memberName: 'Me', memberEmail: '' }, { memberId: 8, memberName: 'Bob <b>', memberEmail: '' }];
    text();
  };
  const removeButtons = () => [...fixture.nativeElement.querySelectorAll('button[aria-label^="Remove "]')].map((b: any) => b.getAttribute('aria-label'));

  it('lets the creator remove others, but not leave', () => {
    showMembers(true);
    expect(removeButtons()).toEqual(['Remove Bob <b>']);
    expect(text()).toContain('Invite via link');
    expect(text()).not.toContain('Leave this group');
    expect(text()).not.toContain('Leave Group');
  });

  it('lets other members leave, but not remove anyone', () => {
    showMembers(false);
    expect(removeButtons()).toEqual([]);
    expect(text()).toContain('Invite via link');
    expect(text()).toContain('Leave this group');
    expect(text()).toContain('Leave Group'); // desktop header
  });

  it('offers none of it with an older API', () => {
    showMembers(undefined);
    expect(removeButtons()).toEqual([]);
    expect(text()).not.toContain('Invite via link');
    expect(text()).not.toContain('Leave this group');
  });

  it('leaves after a confirmation and goes to the dashboard', () => {
    const http = TestBed.inject(HttpTestingController);
    const navigate = spyOn(TestBed.inject(Router), 'navigate');
    showMembers(false);
    component.openLeaveGroupModal();
    http.expectNone(`${API}/leave`);
    component.onConfirmDelete();
    http.expectOne(`${API}/leave`).flush({ success: true });
    expect(navigate).toHaveBeenCalledOnceWith(['/dashboard']);
  });

  it('shows why someone cannot leave yet', () => {
    const show = spyOn(TestBed.inject(SplitzService), 'show');
    const navigate = spyOn(TestBed.inject(Router), 'navigate');
    showMembers(false);
    component.openLeaveGroupModal();
    component.onConfirmDelete();
    TestBed.inject(HttpTestingController).expectOne(`${API}/leave`).flush(
      { success: false, code: 'BALANCE_NOT_SETTLED', message: 'You owe ₹50.00 in this group. Settle up first.', amount: -50 },
      { status: 409, statusText: 'Conflict' });
    expect(show.calls.mostRecent().args.slice(0, 2)).toEqual(['You owe ₹50.00 in this group. Settle up first.', 'error']);
    expect(navigate).not.toHaveBeenCalled();
    expect(component.showConfirmModal).toBeFalse();
  });

  it('does not pull someone back who left the page before the answer', () => {
    const show = spyOn(TestBed.inject(SplitzService), 'show');
    const navigate = spyOn(TestBed.inject(Router), 'navigate');
    showMembers(false);
    component.openLeaveGroupModal();
    component.onConfirmDelete();
    const request = TestBed.inject(HttpTestingController).expectOne(`${API}/leave`);
    fixture.destroy();
    request.flush({ success: true });
    expect(show).toHaveBeenCalledOnceWith('You left the group', 'success');
    expect(navigate).not.toHaveBeenCalled();
  });

  it('shows names as text in the delete dialogs too', () => {
    component.groupData = { id: 1, name: `<a href='x'>Trip</a>`, balance: 0 };
    component.openDeleteGroupModal();
    expect(component.confirmModalConfig.message).toContain('&#60;a href=&#39;x&#39;&#62;Trip');
    component.openDeleteExpenseModal(5, '<a href="x">Dinner</a>');
    expect(component.confirmModalConfig.message).not.toContain('<a');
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
      showMembers(false);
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

  it('offline: settling up and adding members show an error and keep their forms', () => {
    const http = TestBed.inject(HttpTestingController);
    const show = spyOn(TestBed.inject(SplitzService), 'show');
    spyOnProperty(navigator, 'onLine').and.returnValue(false);
    showMembers(false);
    component.openSettleModal();
    component.onSettleUpSaved({ groupId: 1, idempotencyKey: 'k' });
    http.expectOne(r => r.url.endsWith(environment.endpoints.SETTLEUP)).error(new ProgressEvent('error'));
    expect(show.calls.mostRecent().args).toEqual(['Settle Up Failed', 'error']);
    expect(component.showSettleModal).toBeTrue();

    component.openAddMemberModal();
    component.onAddMembers({ groupId: 1, userEmails: ['a@x.in'] });
    http.expectOne(r => r.url.includes(environment.endpoints.ADDUSERTOGROUP)).error(new ProgressEvent('error'));
    expect(show.calls.mostRecent().args).toEqual(['Add members failed. Please try again.', 'error']);
    expect(component.errorMessage).toBe('Add members failed. Please try again.');
    expect(component.showAddMemberModal).toBeTrue();
  });

  it('records a settlement once, also when the answer is lost and it is saved again', () => {
    showMembers(false);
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

  it('removes a member and reloads the group; the name is shown as text', () => {
    const http = TestBed.inject(HttpTestingController);
    const overview = `${environment.apiBaseUrl}${environment.endpoints.GROUP}/1`;
    showMembers(true);
    component.openRemoveMemberModal(component.members[1]);
    expect(component.confirmModalConfig.message).not.toContain('<b>');
    expect(text()).toContain('Bob <b>');
    component.onConfirmDelete();
    const request = http.expectOne(`${API}/members/8`);
    expect(request.request.method).toBe('DELETE');
    http.expectNone(overview);
    request.flush({ success: true });
    http.expectOne(overview);
  });
});
