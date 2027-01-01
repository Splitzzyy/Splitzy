import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { AvatarComponent } from '../../../shared/avatar.component';
import { IconComponent } from '../../../shared/icon.component';
import { MoneyPipe } from '../../../shared/money.pipe';
import { SplitzService } from '../../services/splitz.service';
import { apiErrorMessage } from '../../utils/api-error.util';
import { GroupDebt, GroupOverview } from './group-overview';

/** Who pays whom, with the action for each line. An older API sends only what each person owes or gets. */
@Component({
  selector: 'app-group-balances',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AvatarComponent, IconComponent, MoneyPipe],
  templateUrl: './balances.component.html'
})
export class BalancesComponent {
  readonly overview = input.required<GroupOverview>();
  readonly me = input.required<number>();
  /** Open the settle-up form: with this debt, or without one to choose the people there */
  readonly pay = output<GroupDebt | null>();

  private readonly splitzService = inject(SplitzService);
  /** By the person who owes */
  readonly reminders = signal<Record<number, 'sending' | 'sent' | undefined>>({});

  /** What the person owes first, then what they get */
  readonly lines = computed(() => {
    const kindOf = (debt: GroupDebt) => debt.fromUserId === this.me() ? 'owe' : debt.toUserId === this.me() ? 'get' : 'others';
    const lines = (this.overview().debts ?? []).map(debt => ({ debt, kind: kindOf(debt) }));
    return ['owe', 'get', 'others'].flatMap(kind => lines.filter(line => line.kind === kind));
  });
  readonly settled = computed(() => !this.overview().debts?.length && !this.overview().userSummaries.some(person => person.balance));

  remind({ fromUserId: id, fromName, amount }: GroupDebt): void {
    if (this.reminders()[id]) return;
    const set = (state?: 'sending' | 'sent') => this.reminders.update(all => ({ ...all, [id]: state }));
    const refused = (message: string) => {
      set();
      this.splitzService.show(message, 'error');
    };
    const fallback = "The reminder wasn't sent. Please try again.";
    set('sending');
    this.splitzService.sendReminder({ owedUserId: id, owedToUserId: this.me(), amount, currency: this.overview().currency }).subscribe({
      next: answer => {
        if (!answer?.success) return refused(answer?.message || fallback);
        set('sent');
        // The server adds up all groups of this currency the two share, so it can be another amount than here
        this.splitzService.show(`Reminder sent to ${fromName}` + (answer.amount ? ` for ${new MoneyPipe().transform(answer.amount, this.overview().currency)}` : ''), 'success', 4000);
      },
      error: error => refused(apiErrorMessage(error, fallback))
    });
  }
}
