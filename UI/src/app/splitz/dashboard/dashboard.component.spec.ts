import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';

import { throwError } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { environment } from '../../../environments/environment';
import { ExpenseModalComponent } from './expense-modal/expense-modal.component';
import { until } from '../../testing/http-testing';
import { expectSavedOnce } from '../../testing/save-once';
import { DashboardComponent } from './dashboard.component';

describe('DashboardComponent', () => {
  let component: DashboardComponent;
  let fixture: ComponentFixture<DashboardComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [DashboardComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(DashboardComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it("keeps the account's name for the sidebar, also after a Google login with another one", () => {
    localStorage.setItem('userName', 'Google Name');
    TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.DASHBOARD}`)
      .flush({ userName: 'Ann', oweTo: [], owedFrom: [], groupWiseSummary: [] });
    expect(localStorage.getItem('userName')).toBe('Ann');
    localStorage.removeItem('userName');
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
      component.showLoader = false;
      component.userId = 7;
      component.selectedGroupId = 1;
      component.addOrEdit = 'Add';
      component.selectedGroupMembers = [{ memberId: 7, memberName: 'Me' }, { memberId: 8, memberName: 'Bob' }];
      component.showExpenseModal = true;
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

      expect(show.calls.allArgs()).toEqual([['Failed to add expense. Please try again.', 'error']]);
      expect(modal().description).toBe('Dinner');
      expect(modal().amount).toBe(100);
      expect(saveButton().disabled).withContext('can try again').toBeFalse();
    });

    it('sends the same key again only for the same expense, so a lost answer adds nothing twice', () => {
      const lost = () => {
        saveButton().click();
        refresh();
        const sent = http.expectOne(url);
        sent.error(new ProgressEvent('error'));
        refresh();
        return sent.request;
      };
      const [first, again] = [lost(), lost()];
      expect(first.headers.get('Idempotency-Key')).toMatch(/^\d+(-\d+){3}$/);
      expect(first.body.idempotencyKey).toBeUndefined();
      expect(again.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));

      modal().amount = 120;
      refresh();
      const edited = lost();
      expect(edited.body.amount).toBe(120);
      expect(edited.headers.get('Idempotency-Key')).not.toBe(first.headers.get('Idempotency-Key'));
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

      expect(show.calls.allArgs()).toEqual([['Expense Added Successfully!', 'success']]);
      expect(modal()).toBeUndefined();
    });

    it('is saved once, also when the answer is lost', () => {
      expectSavedOnce(fixture, http, 'app-expense-modal', url, 'Add expense', () => (modal().amount = 120));
    });
  });

  it('creates a group once, also when the answer is lost and it is saved again', () => {
    component.openCreateGroupModal();
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
    const type = (field: string, value: string) => {
      const input = fixture.nativeElement.querySelector(field) as HTMLInputElement;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    type('#group-name', 'Trip');
    type('#group-email', 'a@example.com');

    expectSavedOnce(fixture, TestBed.inject(HttpTestingController), 'app-group-modal',
      `${environment.apiBaseUrl}${environment.endpoints.CREATE_GROUP}`, 'Create group', () => type('#group-email', 'b@example.com'));
  });

  it('shows why the API refused a reminder', () => {
    const service = TestBed.inject(SplitzService);
    const message = 'You already reminded this person in the last 24 hours';
    spyOn(service, 'sendReminder').and.returnValue(throwError(() => ({ status: 400, error: { success: false, message } })));
    const show = spyOn(service, 'show');

    component.sendReminder(2, 30);

    expect(show).toHaveBeenCalledWith(message, 'error');
  });
});
