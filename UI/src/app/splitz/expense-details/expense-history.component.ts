import { afterNextRender, Component, DestroyRef, ElementRef, inject, Injector, Input, OnChanges, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { IconComponent } from '../../shared/icon.component';
import { SplitzService } from '../services/splitz.service';
import { HistoryRow, historyRow } from './expense-history';

let count = 0;

/** What happened to an expense, newest first. Open until the person closes it, and loads by itself. */
@Component({
  selector: 'app-expense-history',
  imports: [IconComponent],
  host: { class: 'block' },
  template: `
    <h3 class="text-lg font-bold tracking-[-.03em]">
      <button type="button" [attr.aria-controls]="listId" [attr.aria-expanded]="open()" (click)="toggle()"
        class="-ml-1 flex min-h-11 cursor-pointer items-center gap-1 rounded-lg pr-2 focus-visible:outline-3 focus-visible:outline-brand">
        <app-icon name="chevron-right" [size]="20" [class]="open() ? 'rotate-90' : ''" />History</button>
    </h3>
    <div [id]="listId" [hidden]="!open()">
      @if (open()) {
      @if (rows(); as rows) {
      <ol class="rounded-card border border-line bg-card px-[18px] py-1">
        @for (row of rows; track row.id) {
        <li data-event tabindex="-1" class="border-b border-line py-3 outline-none last:border-b-0">
          <h4 class="font-semibold wrap-anywhere">{{ row.title }}</h4>
          @if (row.time) { <time [attr.datetime]="row.time" class="block text-sm text-mute">{{ row.day }}</time> }
          @for (line of row.lines; track $index) { <p data-line class="mt-1 text-sm wrap-anywhere">{{ line }}</p> }
        </li>
        }
      </ol>
      }
      @if (failed()) { <p role="status" class="py-3">Couldn't load the history</p> }
      @if (loading() && !rows()) { <p class="py-3 text-mute">Loading history</p> } <!-- not announced: nobody asked for it -->
      @if (failed() || more()) {
      <button type="button" class="btn btn-outline btn-sm mt-3" [attr.aria-busy]="loading()" (click)="load(last)">{{ failed() ? 'Try again' : 'Show earlier' }}</button>
      }
      }
    </div>`
})
export class ExpenseHistoryComponent implements OnChanges {
  /** A new object each time the page has loaded it again: the history may have more then */
  @Input({ required: true }) expense!: { expenseId: number };
  /** The signed-in person */
  @Input({ required: true }) me!: number;

  private readonly splitzService = inject(SplitzService);
  private readonly injector = inject(Injector);
  private readonly element: ElementRef<HTMLElement> = inject(ElementRef);

  readonly listId = `expense-history-${++count}`;
  readonly open = signal(true);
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
      this.open.set(true);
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
        this.rows.set([...shown, ...events.map(event => historyRow(event, this.me))]);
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
