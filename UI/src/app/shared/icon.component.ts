import { Component, Input } from '@angular/core';
import { ICONS, IconName } from './icons';

/** A Lucide icon in the color of the text. Decorative: a button with only an icon needs its own aria-label. */
@Component({
  selector: 'app-icon',
  host: { 'aria-hidden': 'true', class: 'inline-flex flex-none' },
  template: `<svg [attr.width]="size" [attr.height]="size" viewBox="0 0 24 24" fill="none" stroke="currentColor"
    [attr.stroke-width]="stroke" stroke-linecap="round" stroke-linejoin="round"><path [attr.d]="icons[name]" /></svg>`
})
export class IconComponent {
  @Input({ required: true }) name!: IconName;
  @Input() size = 20;
  @Input() stroke = 1.8;
  readonly icons = ICONS;
}
