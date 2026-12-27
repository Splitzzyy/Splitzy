import { Pipe, PipeTransform } from '@angular/core';

const format = (signDisplay: 'negative' | 'exceptZero') =>
  new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR', signDisplay } as Intl.NumberFormatOptions);
const plain = format('negative');
const signed = format('exceptZero');

/** ₹1,23,456.00; with 'signed' also a plus: +₹5,950.00. Nothing for a missing amount. */
@Pipe({ name: 'money' })
export class MoneyPipe implements PipeTransform {
  transform(amount: number | null | undefined, sign?: 'signed'): string {
    return amount == null ? '' : (sign ? signed : plain).format(amount).replace('-', '−');
  }
}
