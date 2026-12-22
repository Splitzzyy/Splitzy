import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { GroupsComponent } from './groups.component';
import { SplitzService } from '../../services/splitz.service';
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
