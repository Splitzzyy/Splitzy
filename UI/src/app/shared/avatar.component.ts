import { Component, Input } from '@angular/core';

const TINTS = ['bg-avatar-0', 'bg-avatar-1', 'bg-avatar-2', 'bg-avatar-3', 'bg-avatar-4'];

/** First letter of a name, on a color that belongs to the person. Decorative: show the name next to it. */
@Component({
  selector: 'app-avatar',
  host: {
    'aria-hidden': 'true',
    '[class]': '"inline-flex flex-none items-center justify-center rounded-field font-semibold text-on-avatar " + tint',
    '[style.width.px]': 'size', '[style.height.px]': 'size'
  },
  template: `{{ letter }}`
})
export class AvatarComponent {
  @Input({ required: true }) name!: string | null | undefined;
  @Input({ required: true }) userId!: number | null | undefined;
  @Input() size = 40;

  get letter() {
    return [...(this.name ?? '').trim()][0]?.toUpperCase() ?? '?';
  }

  get tint() {
    return TINTS[(this.userId ?? 0) % TINTS.length];
  }
}
