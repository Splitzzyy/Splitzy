import { Component, DestroyRef, inject, Input, NgZone, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ExpenseCategory } from '../splitz.model';
import { AvatarComponent } from '../../shared/avatar.component';
import { MoneyPipe } from '../../shared/money.pipe';
import { ReceiptComponent } from '../../shared/receipt.component';
import { dayInIndia, plainDayLabel } from '../utils/day-label.util';

const { Food, Travel, Transportation, Utilities, Housing } = ExpenseCategory;
/** Expenses for two, `lent`: you paid. All with the same number of lines, so nothing moves when the next one comes. */
const EXAMPLES = [
  { title: 'Dinner at the shack', amount: 400, group: 'Goa trip', category: Food, name: 'Food', friend: 'Anna', lent: false },
  { title: 'Airport cab', amount: 860, group: 'Goa trip', category: Transportation, name: 'Transportation', friend: 'Kabir', lent: true },
  { title: 'Electricity bill', amount: 1840, group: 'Flat 302', category: Utilities, name: 'Utilities', friend: 'Meera', lent: false },
  { title: 'Hotel stay', amount: 6200, group: 'Manali trek', category: Travel, name: 'Travel', friend: 'Dev', lent: true },
  { title: 'Rent for the flat', amount: 24000, group: 'Flat 302', category: Housing, name: 'Housing', friend: 'Meera', lent: false }
];
/** Goes on from page to page, so each starts with another one */
let shown = -1;

/** Frame of the pages around signing in: the logo and the form, from 1024px next to examples of receipts, a new one every few seconds. */
@Component({
  selector: 'app-signed-out-page',
  imports: [AvatarComponent, MoneyPipe, ReceiptComponent, RouterLink],
  template: `
    <div class="flex min-h-dvh bg-bg text-[15px] leading-[1.4] text-ink">
      <main class="flex min-w-0 flex-1 flex-col items-center px-6 pt-7 pb-8 lg:px-11">
        <a routerLink="/welcome" class="flex min-h-11 items-center gap-2.5 self-start text-[26px] leading-none font-bold tracking-[-.04em]">
          <img src="logo.svg" alt="" width="38" height="38">Splitzy</a>
        <div class="mt-4 flex w-full max-w-[440px] flex-col gap-5 lg:my-auto">
          <div class="flex flex-col gap-2" [attr.role]="alert ? 'alert' : null">
            <h1 class="text-[32px] leading-[1.15] font-bold tracking-[-.04em] text-balance wrap-anywhere lg:text-[42px]">{{ heading }}</h1>
            <p class="text-pretty text-mute wrap-anywhere">{{ text }}</p>
          </div>
          <ng-content />
        </div>
      </main>
      <aside (mouseenter)="paused = true" (mouseleave)="paused = false" class="m-4 hidden w-[calc(50%-32px)] flex-none flex-col items-center justify-center gap-10 overflow-hidden rounded-[28px] bg-tint px-8 py-10 text-on-tint lg:flex">
        @for (item of [example()]; track item.title) {
        <app-receipt aria-hidden="true" [title]="item.title" [day]="day" [amount]="item.amount" currency="INR" [category]="item.category" class="w-full max-w-[330px] -rotate-4 text-ink">
          <dl>
            <div><dt>Group</dt><dd class="text-brand">{{ item.group }}</dd></div>
            <div><dt>Category</dt><dd>{{ item.name }}</dd></div>
            <div><dt>Added by</dt><dd>{{ item.lent ? 'You' : item.friend }}</dd></div>
          </dl>
          @for (list of [{ title: 'Paid by', names: [item.lent ? 'You' : item.friend], amount: item.amount }, { title: 'Split equally, 2 people', names: [item.friend, 'You'], amount: item.amount / 2 }]; track list.title) {
          <section>
            <h3>{{ list.title }}</h3>
            <ul>
              @for (name of list.names; track name) {
              <li><app-avatar [name]="name" [userId]="name === 'You' ? 1 : name.length" [size]="28" class="text-xs" /><span class="flex-1">{{ name }}</span><span>{{ list.amount | money:'INR' }}</span></li>
              }
            </ul>
          </section>
          }
          <p class="mt-3 flex justify-between gap-4 rounded-xl px-4 py-3 text-base font-bold" [class]="item.lent ? 'bg-get-bg text-get' : 'bg-tint text-on-tint'"><span>{{ item.lent ? 'You lent' : 'Your share' }}</span><span>{{ item.amount / 2 | money:'INR' }}</span></p>
        </app-receipt>
        }
        <p class="text-center text-[clamp(28px,2.6vw,38px)] leading-[1.15] font-bold tracking-[-.045em]">Your people. Your plans.<br><span class="text-brand">All balanced.</span></p>
      </aside>
    </div>`
})
export class SignedOutPageComponent {
  @Input({ required: true }) heading!: string;
  @Input({ required: true }) text!: string;
  /** The heading and the text say what went wrong */
  @Input() alert = false;

  readonly day = plainDayLabel(dayInIndia(Date.now() - 864e5), 0);
  readonly example = signal(this.next());
  /** While the pointer is on it */
  paused = false;

  constructor() {
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    const zone = inject(NgZone);
    // Outside, or the page would never count as finished loading
    const timer = zone.runOutsideAngular(() => setInterval(() => {
      if (!this.paused && !document.hidden) zone.run(() => this.example.set(this.next()));
    }, 6000));
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  private next() {
    return EXAMPLES[shown = (shown + 1) % EXAMPLES.length];
  }
}
