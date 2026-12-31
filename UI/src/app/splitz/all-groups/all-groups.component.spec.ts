import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { environment } from '../../../environments/environment';
import { renderAtWidth } from '../../testing/render-at-width';
import { expectSavedOnce } from '../../testing/save-once';
import { SplitzService } from '../services/splitz.service';
import { AllGroupsComponent } from './all-groups.component';

const GOA = { groupId: 1, groupName: 'Goa trip', netBalance: 5950, membersCount: 4 };
const FLAT = { groupId: 2, groupName: 'Flat 302', netBalance: -2180.5, membersCount: 1 };
const LUNCH = { groupId: 3, groupName: 'Office lunches', netBalance: 0, membersCount: 3 };

describe('AllGroupsComponent', () => {
  const dashboardUrl = `${environment.apiBaseUrl}${environment.endpoints.DASHBOARD}`;
  let fixture: ComponentFixture<AllGroupsComponent>;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [AllGroupsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    fixture = TestBed.createComponent(AllGroupsComponent);
    http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  const answer = (...groupWiseSummary: object[]) => {
    http.expectOne(dashboardUrl).flush({ userId: 7, groupWiseSummary });
    fixture.detectChanges();
  };
  const all = (selector: string) => [...fixture.nativeElement.querySelectorAll(selector)] as HTMLElement[];
  const text = (element?: Element | null) => element?.textContent!.replace(/\s+/g, ' ').trim();
  const cards = () => all('a').map(card => [...card.querySelectorAll('h2, p')].map(text).join(' '));
  const names = () => all('li').filter(card => card.checkVisibility()).map(card => text(card.querySelector('h2')));
  const button = (label: string) => all('button').find(b => text(b) === label)!;
  const click = (label: string) => { button(label).click(); fixture.detectChanges(); };
  const count = () => text(all('[role=status]')[0]);
  const toggleSearch = () => { all('[aria-label="Find a group"]')[0].click(); fixture.detectChanges(); };
  const search = (value: string) => {
    if (!all('input[type=search]').length) toggleSearch();
    const field = all('input[type=search]')[0] as HTMLInputElement;
    field.value = value;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  };

  it('shows each group as one link, with members and balance in words', () => {
    answer(GOA, FLAT, LUNCH);
    expect(cards()).toEqual(['Goa trip 4 members You get ₹5,950.00', 'Flat 302 1 member You owe ₹2,180.50', 'Office lunches 3 members Settled ₹0.00']);
    expect(all('a').map(a => a.getAttribute('href'))).toEqual(['/group/7/1', '/group/7/2', '/group/7/3']);
    expect(all('a').map(a => /text-\w+/.exec(a.className)![0])).withContext('in the color of the group').toEqual(['text-travel', 'text-housing', 'text-food']);
  });

  it('leaves the members out with an API that does not send them', () => {
    answer({ ...GOA, membersCount: undefined });
    expect(cards()).toEqual(['Goa trip You get ₹5,950.00']);
  });

  describe('search and filters', () => {
    beforeEach(() => answer(GOA, FLAT, LUNCH, { groupId: 4, groupName: 'Goa 2025', netBalance: 0 }));

    for (const [filter, query, found] of [
      ['All', '', ['Goa trip', 'Flat 302', 'Office lunches', 'Goa 2025']],
      ['To settle', '', ['Goa trip', 'Flat 302']],
      ['Settled', '', ['Office lunches', 'Goa 2025']],
      ['All', '  gOA ', ['Goa trip', 'Goa 2025']],
      ['To settle', 'goa', ['Goa trip']],
      ['Settled', 'goa', ['Goa 2025']],
      ['All', 'a t', ['Goa trip']],
      ['All', '   ', ['Goa trip', 'Flat 302', 'Office lunches', 'Goa 2025']]
    ] as const) {
      it(`${filter} with "${query}"`, () => {
        click(filter);
        search(query);
        expect(names()).toEqual([...found]);
        expect(count()).toBe(found.length === 1 ? '1 group' : `${found.length} groups`);
        expect(all('[aria-pressed=true]').map(text)).toEqual([filter]);
      });
    }

    it('says so when nothing matches, and starts over with Clear search', () => {
      click('To settle');
      search('ladakh');
      expect(names()).toEqual([]);
      expect(count()).toBe('No group matches');
      expect(text(fixture.nativeElement)).toContain('Try another name or filter.');
      click('Clear search');
      expect(names().length).toBe(4);
      const field = all('input[type=search]')[0] as HTMLInputElement;
      expect(field.value).toBe('');
      expect(document.activeElement).toBe(field);
    });

    it('opens the field with the focus in it, and closing it ends the search', () => {
      expect(all('input').length).toBe(0);
      toggleSearch();
      expect(document.activeElement).toBe(all('input[type=search]')[0]);
      search('goa');
      expect(names().length).toBe(2);
      expect(all('[aria-label="Find a group"]')[0].getAttribute('aria-expanded')).toBe('true');
      toggleSearch();
      expect(all('input').length).toBe(0);
      expect(names().length).toBe(4);
    });

    it('keep the cards, so that typing stays fast with many groups', () => {
      const before = all('li');
      search('goa');
      search('');
      expect(all('li')).toEqual(before);
    });

    it('stay while the groups are loaded again', () => {
      click('To settle');
      search('goa');
      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      http.expectOne(r => r.method === 'DELETE').flush({});
      fixture.detectChanges();
      expect(names()).toEqual(['Goa trip']);
      answer(GOA, FLAT, { groupId: 5, groupName: 'Goa 2027', netBalance: -1 });
      expect(names()).toEqual(['Goa trip', 'Goa 2027']);
      expect((all('input[type=search]')[0] as HTMLInputElement).value).toBe('goa');
    });
  });

  it('keeps the focus after Clear search when only the filter was used', () => {
    answer(LUNCH);
    click('To settle');
    click('Clear search');
    expect(names()).toEqual(['Office lunches']);
    expect(document.activeElement).toBe(all('[aria-label="Find a group"]')[0]);
  });

  it('shows only how to start when there is no group', () => {
    answer();
    expect(text(fixture.nativeElement)).toContain('Start with a group');
    expect(text(fixture.nativeElement)).toContain('Has someone already made one? Open the invite link they sent you.');
    expect(all('input').length).toBe(0);
    click('Create a group');
    expect(all('app-group-modal').length).toBe(1);
    http.expectOne(`${environment.apiBaseUrl}/api/User/GetAllUsers`).flush([]);
  });

  it('shows grey blocks while loading, and can try again when that fails', () => {
    expect(all('[aria-busy=true]').length).toBe(1);
    expect(text(fixture.nativeElement)).not.toContain('Start with a group');
    http.expectOne(dashboardUrl).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text(all('[role=alert]')[0])).toContain("Couldn't load your groups");
    expect(all('[aria-busy=true]').length).toBe(0);
    click('Try again');
    expect(all('[role=alert]').length).toBe(0);
    answer(GOA);
    expect(names()).toEqual(['Goa trip']);
  });

  it('creates a group once, also when the answer is lost and it is saved again', () => {
    answer(GOA);
    click('New group');
    http.expectOne(`${environment.apiBaseUrl}/api/User/GetAllUsers`).flush([]);
    const name = all('#group-name')[0] as HTMLInputElement;
    const type = (value: string) => { name.value = value; name.dispatchEvent(new Event('input')); };
    type('Trip');
    expectSavedOnce(fixture, http, 'app-group-modal', `${environment.apiBaseUrl}${environment.endpoints.CREATE_GROUP}`, 'Create group', () => type('Trip 2'));
  });

  for (const width of [320, 360, 1024, 1920]) {
    it(`fits at ${width} px with a long name and a big amount`, () => {
      answer({ groupId: 9, groupName: 'Ladakh'.repeat(17).slice(0, 100), netBalance: -99999999.99, membersCount: 1000 }, GOA, FLAT, LUNCH);
      const doc = renderAtWidth(fixture.nativeElement, width);
      try {
        expect(doc.documentElement.scrollWidth).toBeLessThanOrEqual(width);
        const [first, second] = [...doc.querySelectorAll('a')].map(card => card.getBoundingClientRect());
        expect(first.top === second.top).withContext('next to each other').toBe(width >= 1024);
        for (const part of doc.querySelectorAll<HTMLElement>('a, a h2, a p')) {
          expect(part.scrollWidth).withContext(part.textContent!).toBeLessThanOrEqual(part.clientWidth);
        }
      } finally {
        doc.defaultView!.frameElement!.remove();
      }
    });
  }
});
