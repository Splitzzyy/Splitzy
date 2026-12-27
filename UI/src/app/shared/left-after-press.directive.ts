import { Directive, ElementRef, inject } from '@angular/core';
import { NgControl } from '@angular/forms';

/**
 * For inputs that say what is wrong once they are left. An error that appears on mouse down moves the page, and the
 * press misses what it was meant for. So a field left by a press counts as left when the press ends; with Tab, at once.
 */
@Directive({
  selector: 'input[appLeftAfterPress]',
  // The mouse events also come with a tap. A link that is dragged ends without mouseup, and a key means that the press is over.
  host: { '(document:mousedown)': 'pressing = true', '(document:mouseup)': 'end()', '(document:dragend)': 'end()', '(document:keydown)': 'end()' }
})
export class LeftAfterPressDirective {
  private readonly field = inject(NgControl, { self: true });
  pressing = false;
  private left = false;

  constructor() {
    // Capture: before Angular's own listener, which marks the field as touched
    inject<ElementRef<HTMLInputElement>>(ElementRef).nativeElement.addEventListener('blur', event => {
      if (!this.pressing) return;
      event.stopImmediatePropagation();
      this.left = true;
    }, { capture: true });
  }

  end(): void {
    if (this.left) this.field.control!.markAsTouched();
    this.pressing = this.left = false;
  }
}
