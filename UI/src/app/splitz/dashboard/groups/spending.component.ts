import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { MoneyPipe } from '../../../shared/money.pipe';
import { LOOKS, TileComponent } from '../../../shared/tile.component';
import { dayLabel } from '../../utils/day-label.util';
import { GroupOverview } from './group-overview';
import { shortMoney, spendingOf, sumOf } from './spending';

const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
const BAR = 104;
const LABEL = 20;
const money = (amount: number) => new MoneyPipe().transform(amount);

/** What a group spent: this year by month, and the categories of the chosen month or of the year. */
@Component({
  selector: 'app-group-spending',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [MoneyPipe, TileComponent],
  templateUrl: './spending.component.html'
})
export class SpendingComponent {
  readonly overview = input.required<GroupOverview>();

  readonly spending = computed(() => spendingOf(this.overview().expenses));
  /** Undefined until the person chooses: this month. Null: the whole year */
  private readonly chosen = signal<number | null | undefined>(undefined);
  readonly month = computed(() => this.chosen() === undefined ? this.spending().thisMonth : this.chosen()!);
  readonly shown = computed(() => this.month() === null ? this.spending().wholeYear : this.spending().months[this.month()!]);
  readonly title = computed(() => this.month() === null ? `All of ${this.spending().year}` : MONTHS[this.month()!]);
  readonly note = computed(() => {
    const { months, highest } = this.spending();
    const month = this.month();
    const before = month ? months[month - 1].amount : 0;
    if (before) {
      const change = Math.round((this.shown().amount / before - 1) * 100);
      return (change ? `${Math.abs(change).toLocaleString('en-IN')}% ${change > 0 ? 'more' : 'less'} than ` : 'Same as ') + MONTHS[month! - 1];
    }
    return highest === null ? 'Nothing spent' : `Highest month: ${MONTHS[highest]}`;
  });
  readonly bars = computed(() => {
    const { months, highest } = this.spending();
    const height = (month: number) => months[month].amount && Math.max(4, months[month].amount / months[highest!].amount * BAR);
    const value = (month: number) => months[month].amount && (month === this.month() || month === highest) ? shortMoney(months[month].amount) : '';
    return months.map(({ amount }, month) => ({
      month, name: MONTHS[month].slice(0, 3), height: height(month), value: value(month),
      // Starts with the text the bar shows, so that speech input finds it
      label: `${value(month)} ${MONTHS[month].slice(0, 3)}, ${money(amount)}`.trim(),
      chosen: month === this.month(),
      // Amounts of two months next to each other are wider than their bars: the higher one moves up a line
      raised: month === highest && Math.abs(month - (this.month() ?? month)) === 1 && BAR - height(this.month()!) < LABEL
    }));
  });
  readonly categories = computed(() => this.shown().categories.map(item => ({
    ...item, color: LOOKS[item.category]?.colors.split(' ')[1] ?? 'text-on-tint', width: item.amount / this.shown().categories[0].amount * 100
  })));

  readonly allTime = computed(() => sumOf(this.overview().expenses.map(expense => expense.amount)));
  readonly created = computed(() => dayLabel(this.overview().createdAt));

  choose(month: number): void {
    this.chosen.set(month === this.month() ? null : month);
  }

  toggleYear(): void {
    this.chosen.set(this.month() === null ? undefined : null);
  }

  get yearButton(): string {
    return this.month() === null ? `Show ${MONTHS[this.spending().thisMonth]}` : `Show all of ${this.spending().year}`;
  }
}
