import { afterNextRender, Component, computed, ElementRef, inject, Injector, input, model, signal, viewChild } from '@angular/core';
import { IconComponent } from './icon.component';
import { dayInIndia, plainDayLabel } from '../splitz/utils/day-label.util';

const DAY = 864e5;
const FIRST = '2000-01-01';
const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
/** Days are strings like "2026-12-12" and counted in UTC, so no time zone can move them */
const time = (day: string) => Date.parse(`${day}T00:00Z`);
const dayOf = (at: number) => new Date(at).toISOString().slice(0, 10);

let count = 0;

/** A button with the chosen day, which opens a calendar from 2000 up to `max`. Usage: UI/docs/ui-parts.md */
@Component({
  selector: 'app-date-picker',
  imports: [IconComponent],
  host: { class: 'flex min-w-0' },
  template: `
    <button type="button" [attr.popovertarget]="id" aria-haspopup="dialog" [attr.aria-label]="'Date, ' + label()"
      class="flex h-11 min-w-0 cursor-pointer items-center gap-2 rounded-full bg-track px-3.5 font-semibold whitespace-nowrap outline-offset-3 outline-brand focus-visible:outline-3">
      <app-icon name="calendar" [size]="17" />{{ label() }}</button>
    <div #calendar popover [id]="id" role="dialog" aria-label="Choose the date" (beforetoggle)="shown.set(value())" (toggle)="focusDay()" class="calendar">
      <div class="flex items-center gap-1">
        <select #month aria-label="Month" (change)="show(year(), +month.value)" class="h-11 rounded-full pl-3 text-base/11 font-semibold">
          @for (name of months; track name) {
          <option [value]="$index" [selected]="$index === monthIndex()" [disabled]="monthStart(year(), $index) > max()">{{ name.slice(0, 3) }}</option>
          }
        </select>
        <select #years aria-label="Year" (change)="show(+years.value, monthIndex())" class="h-11 rounded-full pl-3 text-base/11 font-semibold">
          @for (one of allYears(); track one) { <option [value]="one" [selected]="one === year()">{{ one }}</option> }
        </select>
        <button type="button" aria-label="Previous month" class="round ml-auto" [disabled]="shown() < '2000-02'" (click)="show(year(), monthIndex() - 1)"><app-icon name="chevron-left" /></button>
        <button type="button" aria-label="Next month" class="round" [disabled]="monthStart(year(), monthIndex() + 1) > max()" (click)="show(year(), monthIndex() + 1)"><app-icon name="chevron-right" /></button>
      </div>
      <table role="grid" [attr.aria-label]="months[monthIndex()] + ' ' + year()" class="mt-1 w-full table-fixed text-center" (keydown)="onKey($event)">
        <thead><tr>
          @for (name of ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday']; track name) {
          <th scope="col" class="h-9 text-sm font-medium text-mute"><abbr [title]="name" class="no-underline">{{ name[0] }}</abbr></th>
          }
        </tr></thead>
        <tbody>
          @for (week of weeks(); track $index) {
          <tr>
            @for (day of week; track $index) {
            <td class="p-0" [attr.aria-selected]="day ? day === value() : null">
              @if (day) {
              <button type="button" class="round" [disabled]="day > max()" [tabindex]="day === shown() ? 0 : -1" (click)="choose(day)"
                [attr.aria-label]="+day.slice(8) + ' ' + months[monthIndex()] + ' ' + year()" [attr.aria-current]="day === today() ? 'date' : null">{{ +day.slice(8) }}</button>
              }
            </td>
            }
          </tr>
          }
        </tbody>
      </table>
      <button type="button" class="btn btn-text btn-sm ml-auto" (click)="choose(today())">Today</button>
    </div>`,
  styles: `
    .calendar { inset: 0; margin: auto; width: 332px; height: fit-content; max-width: calc(100vw - 24px); padding: 12px; border-radius: 28px; background: var(--card); color: var(--ink); box-shadow: 0 12px 40px rgba(8,24,18,.22), 0 0 0 1px var(--line); }
    .calendar:popover-open { display: flex; flex-direction: column; }
    .calendar::backdrop { background: var(--scrim); }
    .round { display: inline-flex; align-items: center; justify-content: center; flex: none; width: min(44px, 100%); aspect-ratio: 1; border-radius: 999px; font-variant-numeric: tabular-nums; cursor: pointer; }
    .round:hover { background: var(--track); }
    .round:focus-visible, select:focus-visible { outline: 3px solid var(--brand); outline-offset: -3px; }
    .round[aria-current] { box-shadow: inset 0 0 0 1.5px var(--brand); color: var(--brand); font-weight: 600; }
    [aria-selected="true"] > .round { background: var(--brand); color: var(--on-brand); font-weight: 700; }
    [aria-selected="true"] > .round:focus-visible { outline-color: var(--ink); outline-offset: 2px; }
    .round:disabled { background: none; color: var(--mute); opacity: .45; cursor: default; }
    @position-try --middle { position-area: none; inset: 0; margin: auto; }
    /* Below its button where there is room for that; elsewhere, and in browsers that can't, in the middle */
    @media (min-width: 1024px) {
      @supports (position-area: bottom) {
        .calendar { inset: auto; margin: 6px 0; position-area: bottom span-right; position-try-fallbacks: flip-inline, flip-block, --middle; }
        .calendar::backdrop { background: none; }
      }
    }`
})
export class DatePickerComponent {
  readonly value = model.required<string>();
  readonly max = input.required<string>();

  readonly id = `calendar-${++count}`;
  readonly months = MONTHS;
  /** The day the arrow keys are on. Its month is the one that is shown. */
  readonly shown = signal(FIRST);
  readonly year = computed(() => +this.shown().slice(0, 4));
  readonly monthIndex = computed(() => +this.shown().slice(5, 7) - 1);
  readonly allYears = computed(() => Array.from({ length: +this.max().slice(0, 4) - 1999 }, (_, i) => +this.max().slice(0, 4) - i));
  /** Always six, so that nothing moves from month to month */
  readonly weeks = computed(() => {
    const first = time(`${this.shown().slice(0, 7)}-01`);
    const start = first - new Date(first).getUTCDay() * DAY;
    return Array.from({ length: 6 }, (_, week) => Array.from({ length: 7 }, (_, i) => {
      const day = dayOf(start + (week * 7 + i) * DAY);
      return day.slice(0, 7) === this.shown().slice(0, 7) ? day : null;
    }));
  });

  private readonly injector = inject(Injector);
  private readonly calendar = viewChild.required<ElementRef<HTMLElement>>('calendar');

  /** Not computed: both change at midnight */
  label = () => plainDayLabel(this.value());
  today = () => dayInIndia(Date.now());

  /** The month may be -1 or 12 */
  monthStart = (year: number, month: number) => dayOf(Date.UTC(year, month, 1));

  show(year: number, month: number): void {
    const last = new Date(Date.UTC(year, month + 1, 0)).getUTCDate();
    this.go(dayOf(Date.UTC(year, month, Math.min(+this.shown().slice(8), last))));
  }

  choose(day: string): void {
    this.value.set(day);
    this.calendar().nativeElement.hidePopover();
  }

  onKey(event: KeyboardEvent): void {
    const [year, month, at] = [this.year(), this.monthIndex(), time(this.shown())];
    const weekday = new Date(at).getUTCDay();
    const days = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7, Home: -weekday, End: 6 - weekday }[event.key];
    if (days != null) this.go(dayOf(at + days * DAY));
    else if (event.key === 'PageUp') this.show(year, month - 1);
    else if (event.key === 'PageDown') this.show(year, month + 1);
    else return;
    event.preventDefault();
    this.focusDay();
  }

  focusDay(): void {
    afterNextRender(() => this.calendar().nativeElement.querySelector<HTMLElement>('td [tabindex="0"]')?.focus(), { injector: this.injector });
  }

  private go(day: string): void {
    this.shown.set(day < FIRST ? FIRST : day > this.max() ? this.max() : day);
  }
}
