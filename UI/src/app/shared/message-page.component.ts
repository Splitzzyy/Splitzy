import { Component, Input } from '@angular/core';

/** A page that only says something, e.g. "We can't find that group", with the buttons that lead on. Usage: UI/docs/ui-parts.md */
@Component({
  selector: 'app-message-page',
  host: { class: 'flex min-h-dvh items-center justify-center bg-bg px-5 py-6 text-[15px] text-ink' },
  template: `
    <div class="flex w-full max-w-[440px] flex-col gap-5">
      <div role="alert" class="flex flex-col gap-3 rounded-card border border-line bg-card px-[26px] py-7">
        <span class="flex size-[52px] items-center justify-center rounded-field bg-tint text-on-tint"><ng-content select="[icon]" /></span>
        <h1 class="text-[28px] leading-[1.15] font-bold tracking-[-.03em] text-balance">{{ title }}</h1>
        <p class="text-pretty text-mute">{{ text }}</p>
      </div>
      <ng-content />
    </div>`
})
export class MessagePageComponent {
  @Input({ required: true }) title!: string;
  @Input({ required: true }) text!: string;
}
