import { MoneyPipe } from './money.pipe';

describe('money', () => {
  const money = new MoneyPipe();

  for (const [amount, text] of [
    [0, '₹0.00'], [-0, '₹0.00'], [-0.001, '₹0.00'], [0.5, '₹0.50'], [1234.5, '₹1,234.50'],
    [123456, '₹1,23,456.00'], [1234567.89, '₹12,34,567.89'], [-2180.5, '−₹2,180.50']
  ] as const) {
    it(`${amount} is ${text}`, () => expect(money.transform(amount)).toBe(text));
  }

  it('shows the plus of a balance only when asked to', () => {
    expect(money.transform(5950, 'signed')).toBe('+₹5,950.00');
    expect(money.transform(-2180.5, 'signed')).toBe('−₹2,180.50');
    expect(money.transform(0, 'signed')).toBe('₹0.00');
  });

  it('shows nothing for a missing amount', () => {
    expect(money.transform(null)).toBe('');
    expect(money.transform(undefined)).toBe('');
  });
});
