import { Directive, ElementRef, inject } from '@angular/core';

const MAX_LENGTH = '99999999.99'.length; // MAX_AMOUNT of split-amounts.util.ts

/** maxlength for amounts: browsers ignore that on number fields. An amount that is still over the limit needs a message. */
@Directive({ selector: 'input[type=number]' })
export class AmountLimitDirective {
  constructor() {
    const field = inject<ElementRef<HTMLInputElement>>(ElementRef).nativeElement;
    // Capture: before ngModel reads the value
    field.addEventListener('input', () => {
      if (field.value.length > MAX_LENGTH) field.value = field.value.slice(0, MAX_LENGTH).replace(/\D+$/, ''); // "12." is no number
    }, { capture: true });
  }
}
