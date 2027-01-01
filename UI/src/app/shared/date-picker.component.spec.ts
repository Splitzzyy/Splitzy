import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DatePickerComponent } from './date-picker.component';

describe('DatePickerComponent', () => {
  let fixture: ComponentFixture<DatePickerComponent>;
  let page: HTMLElement;

  beforeEach(() => {
    spyOn(Date, 'now').and.returnValue(Date.parse('2027-01-20T08:30:00Z'));
    fixture = TestBed.createComponent(DatePickerComponent);
    page = fixture.nativeElement;
  });

  const refresh = async () => { fixture.detectChanges(); await fixture.whenStable(); await new Promise(done => setTimeout(done)); fixture.detectChanges(); };
  const calendar = () => page.querySelector<HTMLElement>('[popover]')!;
  const opener = () => page.querySelector<HTMLButtonElement>('[popovertarget]')!;
  const button = (label: string) => page.querySelector<HTMLButtonElement>(`[aria-label="${label}"]`)!;
  const isOpen = () => calendar().matches(':popover-open');
  const shown = () => page.querySelector('[role=grid]')!.getAttribute('aria-label');
  const days = () => [...page.querySelectorAll<HTMLButtonElement>('td button')];
  const focused = () => document.activeElement!.getAttribute('aria-label');
  const press = async (key: string) => { document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })); await refresh(); };
  const choose = async (label: string, option: string) => {
    const select = button(label) as unknown as HTMLSelectElement;
    select.selectedIndex = [...select.options].findIndex(o => o.text === option);
    select.dispatchEvent(new Event('change'));
    await refresh();
  };
  const open = async (value: string) => {
    fixture.componentRef.setInput('value', value);
    fixture.componentRef.setInput('max', '2027-01-20');
    await refresh();
    opener().focus();
    opener().click();
    await refresh();
  };

  it('opens on the chosen day and puts the weekdays in the right columns', async () => {
    await open('2024-02-29');
    expect([opener().textContent!.trim(), opener().ariaLabel, isOpen(), shown(), focused()]).toEqual(['Thu 29 Feb 2024', 'Date, Thu 29 Feb 2024', true, 'February 2024', '29 February 2024']);
    expect(days().length).toBe(29);
    expect(days()[28].closest('td')!.cellIndex).withContext('Thursday').toBe(4);
    expect(days()[28].closest('td')!.ariaSelected).toBe('true');
    expect(page.querySelectorAll('[aria-selected=true]').length).toBe(1);
  });

  it('gives the chosen day, closes, and gives the focus back', async () => {
    await open('2027-01-20');
    expect(opener().textContent!.trim()).toBe('Today');
    button('19 January 2027').click();
    await refresh();
    expect([fixture.componentInstance.value(), opener().textContent!.trim(), isOpen(), document.activeElement === opener()]).toEqual(['2027-01-19', 'Yesterday', false, true]);
  });

  it('has nothing after the last day or before 2000', async () => {
    await open('2027-01-10');
    expect(days().filter(day => !day.disabled).length).toBe(20);
    expect([...button('Month').querySelectorAll('option')].filter(o => !o.disabled).length).toBe(1);
    expect([button('Next month').disabled, button('Previous month').disabled]).toEqual([true, false]);
    await choose('Year', '2000');
    expect([shown(), button('Next month').disabled, button('Previous month').disabled]).toEqual(['January 2000', false, true]);
    expect(button('Year').textContent!.trim()).toMatch(/^2027.*2000$/);
  });

  it('keeps the day within a shorter month and before the last day', async () => {
    await open('2026-12-31');
    await choose('Month', 'Feb');
    expect(page.querySelector('td [tabindex="0"]')!.textContent).toBe('28');
    await choose('Month', 'Dec');
    button('Next month').click();
    await refresh();
    expect(shown()).toBe('January 2027');
    button('Previous month').click();
    await refresh();
    await choose('Year', '2027');
    expect(shown()).withContext('December 2027 is still to come').toBe('January 2027');
    expect((button('Month') as unknown as HTMLSelectElement).selectedOptions[0].text).toBe('Jan');
  });

  it('is used with the keyboard, over the ends of months and years', async () => {
    await open('2027-01-01');
    for (const [key, day] of [['ArrowLeft', '31 December 2026'], ['ArrowRight', '1 January 2027'], ['ArrowDown', '8 January 2027'], ['ArrowUp', '1 January 2027'], ['Home', '27 December 2026'],
      ['End', '2 January 2027'], ['PageUp', '2 December 2026'], ['PageDown', '2 January 2027'], ['PageDown', '20 January 2027'], ['ArrowRight', '20 January 2027']]) {
      await press(key);
      expect(focused()).withContext(key).toBe(day);
    }
    expect(page.querySelectorAll('td [tabindex="0"]').length).toBe(1);
    expect(fixture.componentInstance.value()).withContext('only looked').toBe('2027-01-01');
  });

  it('goes back to today', async () => {
    await open('2003-05-05');
    expect(shown()).toBe('May 2003');
    [...calendar().querySelectorAll('button')].find(b => b.textContent === 'Today')!.click();
    expect(fixture.componentInstance.value()).toBe('2027-01-20');
  });

  it('starts at the chosen day again when it was closed without choosing', async () => {
    await open('2026-06-10');
    await press('PageUp');
    calendar().hidePopover();
    await refresh();
    opener().click();
    await refresh();
    expect(focused()).toBe('10 June 2026');
  });
});
