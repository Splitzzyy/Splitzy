import { Component, Input, ViewEncapsulation } from '@angular/core';
import { ExpenseCategory } from '../splitz/splitz.model';
import { IconComponent } from './icon.component';
import { MoneyPipe } from './money.pipe';
import { lookOf } from './tile.component';

/**
 * A receipt to tear off: title, amount and day in the color of the category, then what is put into it. There, `<section>`s
 * get a dashed line above, and each `<div>` of a `<dl>` and `<li>` of a `<ul>` is a line with something on the left and on the right.
 */
@Component({
  selector: 'app-receipt',
  imports: [IconComponent, MoneyPipe],
  encapsulation: ViewEncapsulation.None, // the styles are for the content too; all of them start with app-receipt
  template: `
    <div class="paper relative pt-9">
      <span class="absolute top-[5px] left-1/2 z-1 grid size-16 -translate-x-1/2 place-items-center rounded-[22px] ring-[5px] ring-card"
        [style.background]="badge.background" [style.color]="badge.color"><app-icon [name]="look.icon" [size]="30" /></span>
      <div class="top px-6 pt-11 pb-5 text-center" [class]="look.colors">
        <h3 class="text-lg leading-snug font-bold wrap-anywhere">{{ title }}</h3>
        <p class="leading-tight font-extrabold tracking-[-.04em] tabular-nums" [class]="amount < 1e5 ? 'text-[min(42px,10.5vw)]' : 'text-[29px]'">{{ amount | money:currency }}</p>
        <p class="mt-0.5 text-[13px]">{{ day }}</p>
      </div>
      <div class="rest bg-card px-6 pt-4 pb-9"><ng-content /></div>
    </div>`,
  styles: `
    app-receipt { display: block; font-size: 14px; filter: drop-shadow(0 8px 18px rgb(0 0 0 / .16)); }
    app-receipt .top { border-radius: 26px 26px 0 0; mask: radial-gradient(circle 10px at 0 100%, #0000 96%, #000), radial-gradient(circle 10px at 100% 100%, #0000 96%, #000); mask-composite: intersect; }
    app-receipt .rest { position: relative; mask: radial-gradient(circle 10px at 0 0, #0000 96%, #000), radial-gradient(circle 10px at 100% 0, #0000 96%, #000), conic-gradient(from -45deg at bottom, #0000, #000 1deg 89deg, #0000 90deg) 50% / 18px 100%; mask-composite: intersect; }
    app-receipt .rest::before { content: ''; position: absolute; inset: 0 16px auto; border-top: 2px dashed var(--edge); }
    app-receipt section { margin-top: 12px; padding-top: 12px; border-top: 1.5px dashed var(--edge); }
    app-receipt section > h3 { padding-bottom: 2px; color: var(--mute); font-size: 13px; font-weight: 600; }
    app-receipt :is(dl > div, li) { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding-block: 5px; }
    app-receipt :is(dl > div, li) > * { min-width: 0; overflow-wrap: anywhere; }
    app-receipt :is(dt, li > :last-child) { flex: none; }
    app-receipt dt { color: var(--mute); }
    app-receipt dd { text-align: right; font-weight: 600; }
    app-receipt li > :last-child { font-weight: 600; font-variant-numeric: tabular-nums; }
    @media (prefers-reduced-motion: no-preference) { app-receipt .paper { animation: receipt-print .45s cubic-bezier(.2, .8, .2, 1); } }
    @keyframes receipt-print { from { clip-path: inset(0 0 100%); translate: 0 -10px; } to { clip-path: inset(0); } }`
})
export class ReceiptComponent {
  @Input({ required: true }) title!: string;
  @Input({ required: true }) day!: string;
  @Input({ required: true }) amount!: number;
  /** Of the group */
  @Input({ required: true }) currency!: string | undefined;
  /** For the icon and the colors */
  @Input() category?: ExpenseCategory | 'payment' | null;

  get look() {
    return lookOf(this.category);
  }

  /** The two colors the other way round: "bg-food-bg text-food" */
  get badge() {
    const [color, background] = this.look.colors.split(' ').map(name => `var(--${name.replace(/^(bg|text)-/, '')})`);
    return { color, background };
  }
}
