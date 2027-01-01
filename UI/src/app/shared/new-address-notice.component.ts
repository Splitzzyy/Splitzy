import { Component, signal } from '@angular/core';
import { IconComponent } from './icon.component';

/** The same page at the new address, or null when this isn't the old one. */
export function newAddress({ hostname, pathname, search, hash }: Pick<Location, 'hostname' | 'pathname' | 'search' | 'hash'>) {
  return hostname === 'splitzy.aarshiv.in' ? `https://splitzy.bytego.app${pathname}${search}${hash}` : null;
}

/** Asks people on the old address to move to the new one. Closing it lasts until the page is loaded again. */
@Component({
  selector: 'app-new-address-notice',
  imports: [IconComponent],
  host: { class: 'contents' },
  template: `
    @if (!closed() && url; as url) {
    <!-- In the flow of the page, and next to the sidebar of the signed-in pages -->
    <aside aria-label="New address" class="notice bg-bg px-5 pt-[max(12px,env(safe-area-inset-top))] text-[15px] lg:[body:has(.sidebar)_&]:ml-[260px]">
      <div class="flex items-center gap-2 rounded-field bg-soft py-1 pr-1 pl-[18px] text-ink">
        <p class="min-w-0 flex-1 py-2 text-pretty">
          <b>Splitzy is moving to a new address.</b> Please use
          <a [href]="url" class="font-semibold break-words text-brand underline">splitzy.bytego.app</a>
          from now on. Your account and groups are there too. You may have to log in once more.</p>
        <button type="button" aria-label="Close" (click)="closed.set(true)"
          class="flex size-11 flex-none cursor-pointer items-center justify-center rounded-full focus-visible:outline-3 focus-visible:outline-brand">
          <app-icon name="x" [size]="19" [stroke]="2.2" /></button>
      </div>
    </aside>
    }`,
})
export class NewAddressNoticeComponent {
  readonly closed = signal(false);

  /** Read again on each check: the link follows the open page, e.g. an invite. */
  get url() { return newAddress(location); }
}
