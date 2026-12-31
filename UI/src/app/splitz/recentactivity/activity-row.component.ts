import { NgTemplateOutlet } from '@angular/common';
import { booleanAttribute, ChangeDetectionStrategy, Component, EventEmitter, Input, Output } from '@angular/core';
import { IconComponent } from '../../shared/icon.component';
import { MoneyPipe } from '../../shared/money.pipe';
import { TileComponent } from '../../shared/tile.component';
import { ActivityRow } from './activity-rows';

/** One of `activityRows(...)` for an <li> of any list: a button if it has an expense or a payment to open, otherwise only text. */
@Component({
  selector: 'app-activity-row',
  changeDetection: ChangeDetectionStrategy.OnPush, // a page has many of them
  imports: [IconComponent, MoneyPipe, NgTemplateOutlet, TileComponent],
  template: `
    @if (row.expenseId || row.payment) {
    <button #button type="button" [attr.data-expense]="row.expenseId" [attr.data-payment]="row.payment?.settlementId" [attr.aria-current]="current || null" (click)="open.emit(button)"
      class="row cursor-pointer hover:bg-soft focus-visible:outline-3 focus-visible:-outline-offset-3 focus-visible:outline-brand aria-[current=true]:bg-track">
      <ng-container [ngTemplateOutlet]="content" />
      <app-icon name="chevron-right" [size]="18" class="-mx-1.5 text-mute" />
    </button>
    } @else {
    <div class="row"><ng-container [ngTemplateOutlet]="content" /></div>
    }

    <ng-template #content>
      <app-tile [category]="row.category" [icon]="row.icon" />
      <span class="min-w-0 flex-1">
        <span class="font-semibold wrap-anywhere" [class]="row.kind === 'other' ? 'block' : 'line-clamp-3'">{{ row.text }}</span> <!-- two names of a group can be long -->
        @if (row.note) { <span class="line-clamp-3 text-sm wrap-anywhere">{{ row.note }}</span> }
        @if (row.groupName || showDay) {
        <span class="line-clamp-2 text-sm text-mute wrap-anywhere">@if (showDay) {{{ row.day }}{{ row.groupName && ', ' }}} @else if (row.paid) {<span class="hidden lg:inline">{{ row.paid }}, </span>}{{ row.groupName }}</span>
        }
      </span>
      @if (row.amount) {
      <span class="flex-none text-right">
        @if (row.label) { <span class="block text-xs text-mute">{{ row.label }}</span> }
        <span class="block font-semibold tabular-nums" [class]="row.color">{{ row.amount | money }}</span>
      </span>
      }
    </ng-template>`,
  styles: `
    .row { display: flex; align-items: center; gap: 12px; width: 100%; min-height: 64px; padding: 8px 18px; text-align: left; }
    div.row { padding-right: 36px; } /* no arrow: the amounts stay in one column */`
})
export class ActivityRowComponent {
  @Input({ required: true }) row!: ActivityRow;
  /** What it opens is shown next to the list */
  @Input() current = false;
  /** For a list without days as headings: the day instead of who paid */
  @Input({ transform: booleanAttribute }) showDay = false;
  /** The person wants to see row.expenseId or row.payment; sends the button, to give the focus back later */
  @Output() open = new EventEmitter<HTMLElement>();
}
