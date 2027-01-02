import { ComponentFixture, TestBed } from '@angular/core/testing';
import { GroupExpense, GroupOverview } from './group-overview';
import { SpendingComponent } from './spending.component';

describe('SpendingComponent', () => {
  let fixture: ComponentFixture<SpendingComponent>;
  let page: HTMLElement;
  const text = (selector: string) => page.querySelector(selector)?.textContent!.trim().replace(/\s+/g, ' ');
  const bars = () => [...page.querySelectorAll<HTMLButtonElement>('[aria-label^="Spending by month"] button')];
  const pressed = () => bars().filter(bar => bar.ariaPressed === 'true').map(bar => bar.ariaLabel);
  const written = () => bars().map(bar => bar.querySelector('span')!.textContent!.trim()).filter(Boolean);
  const click = (button: HTMLElement) => { button.click(); fixture.detectChanges(); };
  const yearButton = () => page.querySelector<HTMLButtonElement>('h3 + button')!;
  const expense = (date: string, amount: number, category?: number, yourShare?: number) =>
    ({ createdAt: `${date}T08:00:00`, amount, category, yourShare }) as GroupExpense;
  const years = () => [...page.querySelectorAll<HTMLButtonElement>('[aria-label=Year] button')];
  const render = (expenses: GroupExpense[], name = 'Flat 302', groupId = 1) => {
    fixture.componentRef.setInput('overview', { groupId, name, expenses, createdAt: '2025-02-03T09:00:00' } as GroupOverview);
    fixture.detectChanges();
  };

  beforeEach(() => {
    jasmine.clock().install().mockDate(new Date('2026-12-24T12:00:00+05:30'));
    fixture = TestBed.createComponent(SpendingComponent);
    page = fixture.nativeElement;
  });
  afterEach(() => jasmine.clock().uninstall());

  const YEAR = [
    expense('2026-12-20', 3900, 1, 1300), expense('2026-12-21', 2641.5, 3, 880.5), expense('2026-11-10', 5400, 1, 1800),
    expense('2026-10-10', 12400, 2, 100), expense('2026-01-10', 100, 1, 50), expense('2025-06-01', 1000, 1, 1)
  ];

  it('opens with this month, its change, your share and its categories', () => {
    render(YEAR);
    expect(text('h3')).toBe('December');
    expect(text('div > p')).toBe('₹6,541.50');
    expect(text('div > p + p')).toBe('21% more than NovemberYour share ₹2,180.50');
    expect(pressed()).toEqual(['₹6.5k Dec, ₹6,541.50']);
    expect([...page.querySelectorAll('li')].map(li => li.textContent!.trim().replace(/\s+/g, ' '))).toEqual(['Food₹3,900.0060%', 'Utilities₹2,641.5040%']);
    expect(bars().length).toBe(12);
    expect(written()).withContext('only the chosen and the highest month').toEqual(['₹12.4k', '₹6.5k']);
  });

  it('a bar chooses its month, and the chosen one again or the button the whole year', () => {
    render(YEAR);
    click(bars()[9]);
    expect(pressed()).toEqual(['₹12.4k Oct, ₹12,400.00']);
    expect(text('ul')).toBe('Travel₹12,400.00100%');
    expect(yearButton().textContent).toBe('Show all of 2026');
    click(yearButton());
    expect(pressed()).toEqual([]);
    expect([text('h3'), text('div > p'), text('div > p + p')]).toEqual(['All of 2026', '₹24,441.50', 'Highest month: OctoberYour share ₹4,130.50']);
    expect(yearButton().textContent).toBe('Show December');
    click(yearButton());
    expect(pressed()).toEqual(['₹6.5k Dec, ₹6,541.50']);
    click(bars()[11]);
    expect(text('h3')).toBe('All of 2026');
  });

  it('has the colors of the group, like the header of its page', () => {
    for (const [name, note, bar] of [['Flat 302', 'housing', 'housing'], ['Goa trip', 'travel', 'travel']]) {
      render(YEAR, name);
      expect(page.querySelector('div > p + p span')!.className).withContext(name).toContain(`text-${note}`);
      expect(bars()[11].querySelectorAll('span')[1].className).withContext(name).toContain(`text-${bar}`);
    }
  });

  it('has room for 100%', async () => {
    render([expense('2026-12-20', 100, 1)]);
    expect((await document.fonts.load('400 13px Inter')).length).withContext('another font can be narrower').toBeGreaterThan(0);
    const percent = [...page.querySelectorAll('li span')].find(span => span.textContent === '100%')!;
    const text = document.createRange();
    text.selectNodeContents(percent);
    expect(text.getBoundingClientRect().width).toBeLessThanOrEqual(percent.getBoundingClientRect().width);
  });

  it('a small part is not 0%', () => {
    render([expense('2026-12-20', 10000, 1), expense('2026-12-21', 1, 2)]);
    expect([...page.querySelectorAll('li')].map(li => li.textContent!.trim().split('.00')[1])).toEqual(['100%', '<1%']);
  });

  it('names each bar with the text it shows, for speech input', () => {
    render(YEAR);
    for (const bar of bars()) expect(bar.ariaLabel!.split(', ₹')[0]).toBe(bar.textContent!.trim());
  });

  it('compares with the month before only if there was one with spending', () => {
    render(YEAR);
    const note = (month: number) => { if (bars()[month].ariaPressed !== 'true') click(bars()[month]); return text('div > p + p span'); };
    expect([0, 1, 2, 9, 10].map(note)).toEqual([
      'Highest month: October', '100% less than January', 'Highest month: October', 'Highest month: October', '56% less than October']);
  });

  it('keeps the chosen month when the group is loaded again', () => {
    render(YEAR);
    click(bars()[9]);
    render([...YEAR, expense('2026-10-11', 1, 1, 1)]);
    expect(pressed()).toEqual(['₹12.4k Oct, ₹12,401.00']);
  });

  it('in a new year shows the last month with spending, with its year', () => {
    jasmine.clock().mockDate(new Date('2027-01-01T12:00:00+05:30'));
    render(YEAR);
    expect([text('[aria-label=Year]'), text('h3'), text('div > p')]).toEqual(['2026', 'December', '₹6,541.50']);
    expect(pressed()).toEqual(['₹6.5k Dec, ₹6,541.50']);
    expect(yearButton().textContent).toBe('Show all of 2026');
    click(yearButton());
    expect([text('h3'), yearButton().textContent]).toEqual(['All of 2026', 'Show December']);
    for (const choose of [() => {}, () => click(bars()[9])]) {
      render(YEAR);
      choose();
      render([...YEAR, expense('2027-01-01', 50, 1, 25)]);
      expect([text('h3'), text('div > p')]).withContext('the first expense of the new year').toEqual(['January', '₹50.00']);
    }
  });

  it('goes back to older years and forward again', () => {
    jasmine.clock().mockDate(new Date('2027-01-02T12:00:00+05:30'));
    const list = [...YEAR, expense('2027-01-01', 50, 1, 25)];
    render(list);
    const [previous, next] = years();
    const off = (button: HTMLButtonElement) => button.ariaDisabled === 'true';
    expect([text('[aria-label=Year]'), text('h3'), off(previous), off(next)]).withContext('opens with this year').toEqual(['2027', 'January', false, true]);
    click(previous);
    expect([text('[aria-label=Year]'), text('h3'), text('div > p'), off(previous), off(next)]).toEqual(['2026', 'December', '₹6,541.50', false, false]);
    click(yearButton());
    expect([text('h3'), text('div > p')]).toEqual(['All of 2026', '₹24,441.50']);
    click(previous);
    expect([text('h3'), text('div > p'), off(previous)]).withContext('the first one').toEqual(['June', '₹1,000.00', true]);
    expect(previous.disabled).withContext('it would lose the focus').toBeFalse();
    click(previous);
    expect(text('[aria-label=Year]')).withContext('no older one').toBe('2025');
    render([...list, expense('2027-01-02', 1, 1, 1)]);
    expect(text('h3')).withContext('stays when the group is loaded again').toBe('June');
    click(next);
    click(next);
    expect([text('h3'), text('div > p'), off(next)]).toEqual(['January', '₹51.00', true]);
    click(next);
    expect(text('[aria-label=Year]')).withContext('no later one').toBe('2027');
    click(previous);
    render(list, 'Goa trip', 2);
    expect(text('h3')).withContext('another group').toBe('January');
  });

  it('leaves a year whose expenses were all deleted', () => {
    render(YEAR);
    click(years()[0]);
    expect([text('[aria-label=Year]'), text('h3')]).toEqual(['2025', 'June']);
    render(YEAR.slice(0, -1));
    expect([years().length, text('h3'), text('div > p')]).toEqual([0, 'December', '₹6,541.50']);
  });

  it('has no arrows when everything was spent this year', () => {
    render([expense('2026-01-10', 100, 1, 50)]);
    expect(years()).toEqual([]);
  });

  it('nothing spent, and older API without category and share', () => {
    render([expense('2025-06-01', 1000)]);
    expect(page.querySelector('ul')).toBeNull();
    expect(page.textContent).not.toMatch(/undefined|NaN|Your share/);
    render([]);
    expect(text('div > p + p')).toMatch(/^Nothing spent/);
    expect(page.querySelector('ul')).toBeNull();
    expect(written()).toEqual([]);
    expect(page.textContent).not.toMatch(/undefined|NaN/);
  });

  it('shows the total of all years and when the group was created', () => {
    render(YEAR);
    expect(text('dl')).toBe('Spent since the start₹25,441.50Group createdMon 3 Feb 2025');
  });

  it('moves the amount of the highest month up when it would touch the chosen one next to it', () => {
    render([expense('2026-12-20', 990), expense('2026-11-10', 1000)]);
    const [november, december] = [10, 11].map(month => bars()[month].querySelector('span')!.className.includes('pb-4'));
    expect([november, december]).toEqual([true, false]);
  });
});
