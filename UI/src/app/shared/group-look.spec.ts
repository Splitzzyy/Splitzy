import { ExpenseCategory } from '../splitz/splitz.model';
import { groupBalance, groupLook } from './group-look';
import { LOOKS } from './tile.component';

describe('groupLook', () => {
  const { Travel, Housing, Food, Transportation } = ExpenseCategory;
  for (const [look, names] of [
    [Travel, ['Goa trip', 'TOUR 2027', 'Travel', 'Roadtrip', 'Diwali holidays', 'Summer vacation', 'Himalaya trek', 'गोवा trip']],
    [Housing, ['Flat 302', 'Home', 'Beach house', 'Flatmates', 'Roommates', 'Rent 2026', 'House rent', 'Roommates rent', 'Housewarming', 'PG', 'Sai PG, Pune']],
    [Food, ['Office lunches', 'Dinner', 'Food', 'Hostel mess', 'Breakfast club']],
    [Transportation, ['Car', 'Office cab', 'Bike ride', 'Fuel', 'car/fuel']]
  ] as const) {
    it(`${ExpenseCategory[look]}: ${names.join(', ')}`, () => {
      for (const name of names) expect(groupLook(name)).withContext(name).toBe(LOOKS[look]);
    });
  }

  it('anything else has the common icon, also words that only contain a short one', () => {
    for (const name of ['Carpet', 'Scar', 'Cabinet', 'Bride', 'Fuelled', 'Upgrade', 'Parents', 'Different friends', 'Messi fans', 'Family', 'घर', '', '   ', '🎉'])
      expect(groupLook(name)).withContext(name).toEqual({ icon: 'users', colors: jasmine.stringMatching(/^bg-(?!tint)/) as unknown as string });
  });

  it('the first row that fits wins', () => {
    expect(groupLook('Trip home by car')).toBe(LOOKS[Travel]);
    expect(groupLook('House food')).toBe(LOOKS[Housing]);
  });
});

it('groupBalance says what a balance means', () => {
  expect([5950, -2180.5, 0].map(net => groupBalance(net, 'INR'))).toEqual([
    { balance: 'You get ₹5,950.00', color: 'text-get' }, { balance: 'You owe ₹2,180.50', color: 'text-owe' }, { balance: 'Settled', color: 'text-mute' }]);
  expect(groupBalance(-20, 'USD').balance).toBe('You owe $20.00');
});
