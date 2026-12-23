import { Component, Input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IconComponent } from '../../shared/icon.component';

/** Frame of the pages around signing in: from 1024px a panel on the left, below it the logo above the form. */
@Component({
  selector: 'app-signed-out-page',
  imports: [IconComponent, RouterLink],
  template: `
    <div class="flex min-h-dvh bg-bg text-[15px] leading-[1.4] text-ink">
      <aside class="hidden w-[44%] flex-none flex-col justify-between gap-10 bg-tint px-16 py-11 text-on-tint lg:flex">
        <a routerLink="/welcome" class="flex min-h-11 items-center gap-2.5 self-start text-[28px] leading-none font-bold tracking-[-.04em]">
          <img src="icons/icon-192x192.png" alt="" width="40" height="40">Splitzy</a>
        <div class="flex flex-col gap-[22px]">
          <p class="text-[54px] leading-[1.12] font-bold tracking-[-.055em]">Your people.<br>Your plans.<br><span class="text-brand">All balanced.</span></p>
          <p class="text-[17px] text-pretty">Add what each person paid. Splitzy works out who owes whom.</p>
          <div class="flex gap-5 pt-3.5">
            @for (tile of tiles; track tile.icon) {
            <span class="flex size-14 items-center justify-center rounded-field" [class]="tile.colors"><app-icon [name]="tile.icon" [size]="28" /></span>
            }
          </div>
        </div>
        <p class="flex items-center gap-2 text-sm"><app-icon name="heart" [size]="18" />Shared expenses. Lighter friendships.</p>
      </aside>
      <main class="flex min-w-0 flex-1 flex-col items-center px-6 pt-7 pb-8">
        <a routerLink="/welcome" class="flex min-h-11 items-center gap-2.5 self-start text-[26px] leading-none font-bold tracking-[-.04em] lg:hidden">
          <img src="icons/icon-192x192.png" alt="" width="38" height="38">Splitzy</a>
        <div class="mt-4 flex w-full max-w-[400px] flex-col gap-5 lg:my-auto">
          <div class="flex flex-col gap-2" [attr.role]="alert ? 'alert' : null">
            <h1 class="text-[32px] leading-[1.15] font-bold tracking-[-.03em] text-balance wrap-anywhere">{{ heading }}</h1>
            <p class="text-pretty text-mute wrap-anywhere">{{ text }}</p>
          </div>
          <ng-content />
        </div>
      </main>
    </div>`
})
export class SignedOutPageComponent {
  @Input({ required: true }) heading!: string;
  @Input({ required: true }) text!: string;
  /** The heading and the text say what went wrong */
  @Input() alert = false;

  readonly tiles = [
    { icon: 'utensils', colors: 'bg-food-bg text-food' },
    { icon: 'luggage', colors: 'bg-travel-bg text-travel' },
    { icon: 'car', colors: 'bg-transport-bg text-transport' },
    { icon: 'house', colors: 'bg-housing-bg text-housing' }
  ] as const;
}
