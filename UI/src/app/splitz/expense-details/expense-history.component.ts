import { NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, DestroyRef, ElementRef, inject, Injector, Input, OnChanges, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { IconComponent } from '../../shared/icon.component';
import { TileComponent } from '../../shared/tile.component';
import { SplitzService } from '../services/splitz.service';
import { HistoryRow, historyRow } from './expense-history';

let count = 0;

/** What happened to an expense, newest first. Closed until the person opens it, and loads only then. */
@Component({
  selector: 'app-expense-history',
  imports: [IconComponent, NgTemplateOutlet, TileComponent],
  host: { class: 'block' },
  template: `
    <ng-template #text let-line>
      <span class="min-w-0 text-mute">{{ line.label }}@if (line.to) {<span class="sr-only">: </span>}</span>
      @if (line.from) {
      <span class="ml-auto min-w-0 text-right tabular-nums"><span class="text-mute line-through">{{ line.from }}</span><span class="sr-only"> to </span><app-icon name="arrow-right" [size]="13" class="mx-1.5 inline-block align-[-2px] text-mute" /><b class="font-semibold">{{ line.to }}</b></span>
      } @else if (line.to) { <span class="min-w-0 tabular-nums" [class]="line.list ? '' : 'ml-auto text-right font-semibold'">{{ line.to }}</span> }
    </ng-template>
    <h3 class="text-lg font-bold tracking-[-.03em]">
      <button type="button" [attr.aria-controls]="listId" [attr.aria-expanded]="open()" (click)="toggle()"
        class="-ml-1 flex min-h-11 cursor-pointer items-center gap-1 rounded-lg pr-2 focus-visible:outline-3 focus-visible:outline-brand">
        <app-icon name="chevron-right" [size]="20" [class]="open() ? 'rotate-90' : ''" />History</button>
    </h3>
    <div [id]="listId" [hidden]="!open()">
      @if (open()) {
      @if (rows(); as rows) {
      <ol class="pt-2">
        @for (row of rows; track row.id; let last = $last) {
        <li data-event tabindex="-1" class="relative flex gap-3 pb-5 outline-none last:pb-0">
          @if (!last) { <span class="absolute top-10 bottom-1 left-[17px] w-0.5 rounded-full bg-line"></span> }
          <app-tile [look]="row.look" [size]="36" />
          <div class="min-w-0 flex-1">
            <h4 class="leading-snug font-semibold wrap-anywhere">{{ row.title }}</h4>
            @if (row.time) { <time [attr.datetime]="row.time" class="block text-[13px] text-mute">{{ row.day }}</time> }
            <div class="mt-2 rounded-[18px] border border-line bg-card px-4 py-2 text-sm">
              @for (line of row.lines; track $index) {
              @if (line.more) {
              <details data-line class="group">
                <summary class="-mx-2 flex min-h-11 cursor-pointer list-none items-center justify-between gap-4 rounded-xl px-2 text-mute outline-brand hover:bg-track focus-visible:outline-3 [&::-webkit-details-marker]:hidden">{{ line.label }}<app-icon name="chevron-right" [size]="16" class="group-open:rotate-90" /></summary>
                @for (one of line.more; track $index) {
                <p class="flex flex-wrap items-baseline justify-between gap-x-4 py-1 wrap-anywhere"><ng-container [ngTemplateOutlet]="text" [ngTemplateOutletContext]="{ $implicit: one }" /></p>
                }
              </details>
              } @else {
              <p data-line class="flex flex-wrap items-baseline justify-between gap-x-4 py-1 wrap-anywhere"><ng-container [ngTemplateOutlet]="text" [ngTemplateOutletContext]="{ $implicit: line }" /></p>
              }
              }
            </div>
          </div>
        </li>
        }
      </ol>
      }
      @if (failed()) { <p role="status" class="py-3">Couldn't load the history</p> }
      @if (loading() && !rows()) { <p class="py-3 text-mute">Loading history</p> }
      @if (failed() || more()) {
      <button type="button" class="btn btn-outline btn-sm mt-3" [attr.aria-busy]="loading()" (click)="load(last)">{{ failed() ? 'Try again' : 'Show earlier' }}</button>
      }
      }
    </div>`
})
export class ExpenseHistoryComponent implements OnChanges {
  /** A new object each time the page has loaded it again: the history may have more then */
  @Input({ required: true }) expense!: { expenseId: number; currency?: string };
  /** The signed-in person */
  @Input({ required: true }) me!: number;

  private readonly splitzService = inject(SplitzService);
  private readonly injector = inject(Injector);
  private readonly element: ElementRef<HTMLElement> = inject(ElementRef);

  readonly listId = `expense-history-${++count}`;
  readonly open = signal(false);
  readonly rows = signal<HistoryRow[] | null>(null);
  readonly more = signal(false);
  readonly loading = signal(false);
  readonly failed = signal(false);
  /** The rows shown go up to this event; undefined: start with the newest */
  last?: number;
  private request?: Subscription;
  private shownId?: number;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.request?.unsubscribe());
  }

  ngOnChanges(): void {
    this.request?.unsubscribe();
    this.loading.set(false);
    this.last = undefined;
    if (this.expense.expenseId !== this.shownId) {
      this.shownId = this.expense.expenseId;
      this.rows.set(null);
      this.open.set(false);
    }
    if (this.open()) return this.load();
    this.rows.set(null); // loads when it is opened
    this.more.set(false);
    this.failed.set(false);
  }

  toggle(): void {
    this.open.update(open => !open);
    if (this.open() && !this.rows()) this.load();
  }

  load(before?: number): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.failed.set(false);
    this.request = this.splitzService.getExpenseHistory(this.expense.expenseId, before).subscribe({
      next: ({ events, more }) => {
        const shown = before == null ? [] : this.rows() ?? [];
        this.rows.set([...shown, ...events.map(event => historyRow(event, this.me, this.expense.currency))]);
        this.more.set(more);
        this.last = events.at(-1)?.id ?? before;
        this.loading.set(false);
        if (before != null)
          afterNextRender(() => this.element.nativeElement.querySelectorAll<HTMLElement>('[data-event]')[shown.length]?.focus(), { injector: this.injector });
      },
      error: () => {
        this.loading.set(false);
        this.failed.set(true);
      }
    });
  }
}
