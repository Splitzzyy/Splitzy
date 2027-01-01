import { currencyName, currencySymbol, MoneyPipe } from './money.pipe';

describe('money', () => {
  const money = new MoneyPipe();

  for (const [amount, text] of [
    [0, '₹0.00'], [-0, '₹0.00'], [-0.001, '₹0.00'], [0.5, '₹0.50'], [1234.5, '₹1,234.50'],
    [123456, '₹1,23,456.00'], [1234567.89, '₹12,34,567.89'], [-2180.5, '−₹2,180.50']
  ] as const) {
    it(`${amount} is ${text}`, () => expect(money.transform(amount, 'INR')).toBe(text));
  }

  for (const [currency, text, symbol] of [
    ['USD', '−$1,234,567.50', '$'], ['EUR', '−€1,234,567.50', '€'], ['GBP', '−£1,234,567.50', '£'],
    ['AED', '−AED\u00a01,234,567.50', 'AED'], ['THB', '−THB\u00a01,234,567.50', 'THB'], ['SGD', '−SGD\u00a01,234,567.50', 'SGD']
  ]) {
    it(`shows ${currency} as ${symbol}`, () => {
      expect(money.transform(-1234567.5, currency)).toBe(text);
      expect(currencySymbol(currency)).toBe(symbol);
    });
  }

  it('takes a group of an older API for one in rupees', () => {
    expect(money.transform(5, undefined)).toBe('₹5.00');
    expect(currencySymbol(undefined)).toBe('₹');
  });

  it('names a currency', () => expect(currencyName('GBP')).toBe('GBP · British Pound'));

  it('shows the plus of a balance only when asked to', () => {
    expect(money.transform(5950, 'INR', 'signed')).toBe('+₹5,950.00');
    expect(money.transform(-2180.5, 'INR', 'signed')).toBe('−₹2,180.50');
    expect(money.transform(0, 'INR', 'signed')).toBe('₹0.00');
  });

  it('shows nothing for a missing amount', () => {
    expect(money.transform(null, 'INR')).toBe('');
    expect(money.transform(undefined, 'INR')).toBe('');
  });
});
