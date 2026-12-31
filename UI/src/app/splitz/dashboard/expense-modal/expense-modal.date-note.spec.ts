import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ExpenseModalComponent } from './expense-modal.component';

// The day and the note of an expense (#286)
describe('ExpenseModalComponent date and note', () => {
  let fixture: ComponentFixture<ExpenseModalComponent>;
  let now: jasmine.Spy;
  let sent: any;

  const page = () => fixture.nativeElement as HTMLElement;
  const form = () => fixture.componentInstance;
  const picker = () => page().querySelector('app-date-picker')!;
  const dateButton = () => picker().querySelector<HTMLButtonElement>('[popovertarget]')!;
  /** Through the calendar, like a person: year, month, day */
  async function pick(date: string) {
    const [year, month, day] = date.split('-').map(Number);
    dateButton().click();
    await refresh();
    for (const [label, value] of [['Year', year], ['Month', month - 1]] as const) {
      const select = picker().querySelector<HTMLSelectElement>(`[aria-label=${label}]`)!;
      select.value = String(value);
      select.dispatchEvent(new Event('change'));
      await refresh();
    }
    const cell = [...picker().querySelectorAll<HTMLButtonElement>('td button')].find(b => b.textContent === String(day))!;
    cell.click();
    await refresh();
    return !cell.disabled;
  }
  const note = () => page().querySelector<HTMLTextAreaElement>('#expense-note')!;
  const footer = () => page().querySelector('[footer] p')!.textContent!.trim();

  async function refresh() {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  /** To edit when there are details. */
  async function open(details?: object, capabilities: object = { multiplePayers: true, expenseDateAndNote: true }) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ExpenseModalComponent);
    Object.entries({ groupId: 10, members: [{ memberId: 1, memberName: 'Ann' }], currentUserId: 1, addOrEdit: details ? 'Edit' : 'Add', expenseId: details ? 5 : null })
      .forEach(([name, value]) => fixture.componentRef.setInput(name, value));
    sent = undefined;
    fixture.componentInstance.save.subscribe(expense => sent = expense);
    fixture.componentInstance.edit.subscribe(expense => sent = expense);
    fixture.detectChanges();
    http.expectOne(r => r.url.endsWith('/capabilities')).flush(capabilities);
    if (details) http.expectOne(r => r.url.endsWith('/5')).flush({ success: true, data: {
      expenseId: 5, name: 'Dinner', amount: 100, category: 1, createdAt: '2026-12-10T20:00:00', paidBy: { userId: 1 }, payments: [{ userId: 1, amount: 100 }], splits: [{ userId: 1, amount: 100 }], ...details
    } });
    else Object.assign(fixture.componentInstance, { amount: 100, description: 'Dinner' });
    await refresh();
  }

  async function type(field: HTMLTextAreaElement, value: string) {
    field.value = value;
    field.dispatchEvent(new Event('input'));
    await refresh();
  }

  /** What was sent of the two, after pressing the button */
  function save() {
    page().querySelector<HTMLButtonElement>('button[form]')!.click();
    return ['expenseDate', 'note'].filter(key => key in sent).map(key => [key, sent[key]]);
  }

  // 00:10 on the 24th in India, still the 23rd in UTC
  beforeEach(() => now = spyOn(Date, 'now').and.returnValue(Date.parse('2026-12-23T18:40:00Z')));
  afterEach(() => localStorage.removeItem('lastGroupId'));

  it('starts with today in India and an empty note, and sends the day it shows', async () => {
    await open();
    expect([form().date, form().latestDate, dateButton().textContent!.trim(), note().value]).toEqual(['2026-12-24', '2026-12-24', 'Today', '']);
    expect(save()).toEqual([['expenseDate', '2026-12-24']]);
  });

  it('sends the same day with the same key when it is saved again after midnight', async () => {
    await open();
    save();
    const first = sent;
    now.and.returnValue(Date.parse('2026-12-24T18:40:00Z')); // 00:10 on the 25th in India
    await refresh();
    expect([form().date, dateButton().textContent!.trim()]).toEqual(['2026-12-24', 'Yesterday']);
    expect(save()).toEqual([['expenseDate', '2026-12-24']]);
    expect(sent).toEqual(first);
  });

  it('allows the later of today here and today in India, also when the form was opened before midnight', async () => {
    const offset = spyOn(Date.prototype, 'getTimezoneOffset');
    const latest = async (time: string, minutesAhead: number) => {
      now.and.returnValue(Date.parse(time));
      offset.and.returnValue(-minutesAhead);
      await refresh();
      return form().latestDate;
    };
    now.and.returnValue(Date.parse('2026-12-23T18:20:00Z'));
    offset.and.returnValue(-330);
    await open();
    expect(await latest('2026-12-23T18:20:00Z', 330)).toBe('2026-12-23');
    expect(await latest('2026-12-23T18:40:00Z', 330)).toBe('2026-12-24'); // midnight in India
    expect(await latest('2026-12-23T18:40:00Z', -480)).toBe('2026-12-24'); // Los Angeles is a day behind
    expect(await latest('2026-12-24T11:00:00Z', 330)).toBe('2026-12-24');
    expect(await latest('2026-12-24T11:00:00Z', 780)).toBe('2026-12-25'); // midnight in Auckland, 16:30 in India

    expect(form().date).toBe('2026-12-23');
    expect(await pick('2026-12-26')).withContext('in the future').toBeFalse();
    expect(form().date).toBe('2026-12-23');
    page().querySelector<HTMLElement>('[popover]')!.hidePopover();
    expect(await pick('2026-12-25')).toBeTrue();
    expect(save()).toEqual([['expenseDate', '2026-12-25']]);
  });

  it('sends the chosen day as it is, and the note without spaces around it', async () => {
    await open();
    await pick('2024-02-29');
    await type(note(), '  Table 4\nask Ben  ');
    expect(page().querySelector('#expense-note-count')!.textContent).toBe('15/500');
    expect(save()).toEqual([['expenseDate', '2024-02-29'], ['note', 'Table 4\nask Ben']]);
  });

  it('refuses a note that is too long, and cuts nothing off', async () => {
    await open();
    await type(note(), `${'x'.repeat(500)}  `);
    expect(footer()).not.toBe('Use a shorter note');
    await type(note(), 'x'.repeat(501));
    expect([footer(), page().querySelector('#expense-note-count')!.textContent, note().value.length, note().getAttribute('aria-invalid')])
      .toEqual(['Use a shorter note', '501/500', 501, 'true']);
    expect(page().querySelector<HTMLButtonElement>('button[form]')!.disabled).toBeTrue();
  });

  it('shows what is stored, and sends only what was changed', async () => {
    await open({ expenseDate: '2025-12-31', note: 'Table 4' });
    expect([form().date, dateButton().textContent!.trim(), note().value]).toEqual(['2025-12-31', 'Wed 31 Dec 2025', 'Table 4']);
    expect(save()).toEqual([]);
    await pick('2025-12-30');
    expect(save()).toEqual([['expenseDate', '2025-12-30']]);
    await pick('2025-12-31');
    await type(note(), 'Table 5');
    expect(save()).toEqual([['note', 'Table 5']]);
    await type(note(), ' ');
    expect(save()).toEqual([['note', '']]);
  });

  it('shows the day it was entered when the API sends no date', async () => {
    await open({});
    expect([form().date, note().value]).toEqual(['2026-12-11', '']);
    expect(save()).toEqual([]);
  });

  it('does not ask for them when the API would ignore them', async () => {
    await open(undefined, { multiplePayers: true });
    expect([picker(), note()]).toEqual([null!, null!]);
    expect(save()).toEqual([]);
  });
});
