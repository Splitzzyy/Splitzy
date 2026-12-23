import { Component, EventEmitter, Output } from '@angular/core';
import { IconComponent } from './icon.component';

/** What Home and Groups show to someone without a group. */
@Component({
  selector: 'app-start-with-group',
  imports: [IconComponent],
  host: { class: 'flex flex-col gap-5' },
  template: `
    <div class="rounded-card border border-line bg-card p-6">
      <h2 class="text-[28px] leading-tight font-bold tracking-[-.03em]">Start with a group</h2>
      <p class="mt-3 text-mute">Make one for a trip, a flat or a regular lunch. Add what people paid, and Splitzy works out who owes whom.</p>
    </div>
    <button type="button" class="btn btn-main" (click)="create.emit()">
      <app-icon name="plus" [size]="18" [stroke]="2.4" />Create a group</button>
    <p class="text-mute">Has someone already made one? Open the invite link they sent you.</p>`
})
export class StartWithGroupComponent {
  @Output() create = new EventEmitter<void>();
}
