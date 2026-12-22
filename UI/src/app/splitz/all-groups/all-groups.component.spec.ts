import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';

import { environment } from '../../../environments/environment';
import { expectSavedOnce } from '../../testing/save-once';
import { GroupModalComponent } from '../dashboard/group-modal/group-modal.component';
import { AllGroupsComponent } from './all-groups.component';

describe('AllGroupsComponent', () => {
  it('creates a group once, also when the answer is lost and it is saved again', () => {
    TestBed.configureTestingModule({
      imports: [AllGroupsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    const fixture = TestBed.createComponent(AllGroupsComponent);
    fixture.componentInstance.openCreateGroupModal();
    fixture.detectChanges();
    const form: GroupModalComponent = fixture.debugElement.query(By.directive(GroupModalComponent)).componentInstance;
    Object.assign(form, { groupName: 'Trip', userEmails: ['a@example.com'] });

    expectSavedOnce(fixture, TestBed.inject(HttpTestingController), 'app-group-modal',
      `${environment.apiBaseUrl}${environment.endpoints.CREATE_GROUP}`, 'Create Group', () => (form.groupName = 'Trip 2'));
  });
});
