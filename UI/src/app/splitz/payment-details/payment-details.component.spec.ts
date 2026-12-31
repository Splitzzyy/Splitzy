import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { environment } from '../../../environments/environment';
import { ActivityRow, Payment } from '../recentactivity/activity-rows';
import { SplitzService } from '../services/splitz.service';
import { PaymentDetailsComponent } from './payment-details.component';

const undoUrl = (id: number) => `${environment.apiBaseUrl}/api/Settleup/${id}`;
const row = (more: Partial<Payment> = {}, text = 'Cara paid you'): ActivityRow => ({
  key: 'payment', day: 'Today', kind: 'payment', text, groupId: 2, groupName: 'Flat 302', category: 'payment', amount: 200, color: '',
  payment: { settlementId: 5, from: 'Cara', to: 'You', recordedBy: 'Anna', day: 'Thu 31 Dec 2026', ...more }
});

describe('PaymentDetailsComponent', () => {
  let fixture: ComponentFixture<PaymentDetailsComponent>;
  let http: HttpTestingController;
  let page: HTMLElement;
  let show: jasmine.Spy;
  let undone: number[];

  function open(inputs: Partial<PaymentDetailsComponent> = {}): void {
    localStorage.setItem('userId', '7');
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
    show = spyOn(TestBed.inject(SplitzService), 'show');
    fixture = TestBed.createComponent(PaymentDetailsComponent);
    for (const [name, value] of Object.entries({ row: row(), group: { groupId: 2, groupName: 'Flat 302' }, panel: true, ...inputs })) fixture.componentRef.setInput(name, value);
    undone = [];
    fixture.componentInstance.undone.subscribe(id => undone.push(id));
    fixture.detectChanges();
    page = fixture.nativeElement;
    document.body.append(page);
  }
  afterEach(() => {
    http.verify();
    page.remove();
    localStorage.clear();
  });

  const text = (element: Element | null) => element?.textContent!.replace(/\s+/g, ' ').trim() ?? '';
  const facts = () => [...page.querySelectorAll('dl > div')].map(line => [...line.children].map(text).join(': '));
  const button = (label: string) => [...page.querySelectorAll('button')].find(b => (b.ariaLabel ?? text(b)) === label)!;
  const press = async (label: string) => {
    button(label).click();
    fixture.detectChanges();
    await fixture.whenStable();
  };
  const ask = async () => {
    await press('Undo');
    expect(text(page)).toContain('Undo this payment? The debt will be open again.');
    expect(document.activeElement).withContext('the safe answer').toBe(button('Keep it'));
  };

  it('shows who paid whom, where, when and who recorded it', () => {
    open();
    expect(text(page.querySelector('h3'))).toBe('Cara paid you');
    expect(text(page)).toContain('₹200.00');
    expect(text(page)).toContain('Thu 31 Dec 2026');
    expect(facts()).toEqual(['Group: Flat 302', 'Recorded by: Anna', 'Paid by: Cara', 'Paid to: You']);
    expect(page.querySelector('dl a')!.getAttribute('href')).toBe('/group/7/2');
  });

  it('leaves out who recorded an older payment', () => {
    open({ row: row({ recordedBy: undefined }) });
    expect(facts()).toEqual(['Group: Flat 302', 'Paid by: Cara', 'Paid to: You']);
  });

  it('on the page of the group its name closes it', async () => {
    open({ onGroupPage: true });
    let closed = 0;
    fixture.componentInstance.close.subscribe(() => closed++);
    await press('Flat 302');
    expect(closed).toBe(1);
  });

  it('asks first, and keeps the payment', async () => {
    open();
    await ask();
    await press('Keep it');
    expect(document.activeElement).toBe(button('Undo'));
    http.expectNone(undoUrl(5));
  });

  it('takes it back once', async () => {
    open();
    await ask();
    button('Undo payment').click();
    button('Undo payment').click();
    const request = http.expectOne(undoUrl(5));
    expect(request.request.method).toBe('DELETE');
    fixture.detectChanges();
    expect(button('Undoing payment').disabled).toBeTrue();
    request.flush({ success: true });
    expect(show).toHaveBeenCalledOnceWith('Payment taken back', 'success');
    expect(undone).toEqual([5]);
  });

  it('says why it was refused, and can be tried again', async () => {
    open();
    await ask();
    await press('Undo payment');
    http.expectOne(undoUrl(5)).flush('Cara has left the group.', { status: 400, statusText: 'Bad Request' });
    fixture.detectChanges();
    expect(text(page.querySelector('[role=alert]'))).toBe('Cara has left the group.');
    await press('Undo payment');
    http.expectOne(undoUrl(5)).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text(page.querySelector('[role=alert]'))).toBe("Undo wasn't confirmed. Please try again.");
    expect(undone).toEqual([]);
  });

  it('one that was taken back already is gone too', async () => {
    open();
    const changed: number[] = [];
    TestBed.inject(SplitzService).paymentChanged.subscribe(id => changed.push(id));
    await ask();
    await press('Undo payment');
    http.expectOne(undoUrl(5)).flush('Payment not found', { status: 404, statusText: 'Not Found' });
    expect(show).toHaveBeenCalledOnceWith('This payment was already taken back', 'info');
    expect([undone, changed]).toEqual([[5], [2]]);
  });

  it('stops asking for another payment, not when the same one was loaded again', async () => {
    open();
    await ask();
    fixture.componentRef.setInput('row', row());
    fixture.detectChanges();
    expect(button('Undo payment')).toBeDefined();
    fixture.componentRef.setInput('row', row({ settlementId: 6 }));
    fixture.detectChanges();
    expect(button('Undo payment')).toBeUndefined();
  });

  it('an answer after leaving does nothing', async () => {
    open();
    await ask();
    await press('Undo payment');
    fixture.destroy();
    http.expectOne(undoUrl(5)).flush({ success: true });
    expect([show.calls.count(), undone.length]).toEqual([0, 0]);
  });
});
