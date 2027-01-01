import { Pipe, PipeTransform } from '@angular/core';

/** Of a group of an older API, which doesn't say: then there are only rupees */
export const RUPEES = 'INR';

const formats = new Map<string, Intl.NumberFormat>();

function format(currency: string, signDisplay: 'negative' | 'exceptZero'): Intl.NumberFormat {
  const key = currency + signDisplay;
  if (!formats.has(key)) {
    formats.set(key, new Intl.NumberFormat(currency === RUPEES ? 'en-IN' : 'en-US', { style: 'currency', currency, signDisplay } as Intl.NumberFormatOptions));
  }
  return formats.get(key)!;
}

/** ₹, $, or the code where the symbol could be taken for another one: AED, SGD */
export const currencySymbol = (currency: string | undefined) =>
  format(currency ?? RUPEES, 'negative').formatToParts(0).find(part => part.type === 'currency')!.value;

const names = new Intl.DisplayNames('en', { type: 'currency' });
/** "GBP · British Pound" */
export const currencyName = (currency: string) => `${currency} · ${names.of(currency)}`;

/**
 * ₹1,23,456.00 or $123,456.00; with 'signed' also a plus: +₹5,950.00. Nothing for a missing amount.
 * The currency is the group's. It can be undefined, but not left out: a dollar must never be shown as a rupee by accident.
 */
@Pipe({ name: 'money' })
export class MoneyPipe implements PipeTransform {
  transform(amount: number | null | undefined, currency: string | undefined, sign?: 'signed'): string {
    return amount == null ? '' : format(currency ?? RUPEES, sign ? 'exceptZero' : 'negative').format(amount).replace('-', '−');
  }
}
