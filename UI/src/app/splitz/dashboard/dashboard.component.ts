import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { MainLayoutComponent } from '../../layout/main-layout/main-layout.component';
import { AvatarComponent } from '../../shared/avatar.component';
import { groupBalance, groupLook } from '../../shared/group-look';
import { IconComponent } from '../../shared/icon.component';
import { IconName } from '../../shared/icons';
import { MoneyPipe } from '../../shared/money.pipe';
import { StartWithGroupComponent } from '../../shared/start-with-group.component';
import { TileComponent } from '../../shared/tile.component';
import { DashboardStore } from '../services/dashboard.store';
import { SplitzService } from '../services/splitz.service';
import { Debt, PersonAmount } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';
import { SettleupComponent } from './settleup/settleup.component';

const people = (count: number, word: string) => !count ? 'All settled' : `${word} ${count} ${count === 1 ? 'person' : 'people'}`;

/** Home: what the signed-in person owes and is owed, with whom, and on a phone the groups. */
@Component({
  selector: 'app-dashboard',
  imports: [AvatarComponent, IconComponent, MoneyPipe, RouterLink, SettleupComponent, StartWithGroupComponent, TileComponent],
  templateUrl: './dashboard.component.html'
})
export class DashboardComponent implements OnInit {
  readonly store = inject(DashboardStore);
  /** Opens the forms for an expense and a group */
  readonly frame = inject(MainLayoutComponent);
  private readonly splitzService = inject(SplitzService);
  private readonly router = inject(Router);

  /** Null until they are loaded */
  readonly groups = computed(() => this.store.data() && (this.store.data()!.groupWiseSummary ?? []).map(group =>
    ({ ...group, look: groupLook(group.groupName), ...groupBalance(group.netBalance) })));
  /** Whom the person owes first, then by amount */
  readonly people = computed(() => {
    const byAmount = (list: PersonAmount[] | undefined, owe: boolean) =>
      [...list ?? []].sort((a, b) => b.amount - a.amount).map(person => ({ ...person, owe }));
    return [...byAmount(this.store.data()?.oweTo, true), ...byAmount(this.store.data()?.owedFrom, false)];
  });
  /** Not when debts in different groups cancel out: those are still to be paid. */
  readonly settled = computed(() => !this.people().length && !this.groups()?.some(group => group.netBalance));
  readonly cards = computed((): { label: string; icon: IconName; amount: number; note: string; look: string }[] => {
    const { totalBalance = 0, youOwe = 0, youAreOwed = 0, oweTo, owedFrom } = this.store.data() ?? {};
    return [
      {
        label: totalBalance > 0 ? "Overall, you're owed" : totalBalance < 0 ? 'Overall, you owe' : this.settled() ? "You're all settled" : "Overall, you're even",
        icon: 'wallet', amount: Math.abs(totalBalance), note: 'Across all your groups', look: 'bg-hero text-on-hero'
      },
      { label: 'You owe', icon: 'arrow-up', amount: youOwe, note: people(oweTo?.length ?? 0, 'to'), look: 'bg-owe-bg text-owe' },
      { label: "You're owed", icon: 'arrow-down', amount: youAreOwed, note: people(owedFrom?.length ?? 0, 'by'), look: 'bg-get-bg text-get' }
    ];
  });

  /** What the open settle-up form was opened with */
  readonly settling = signal<Debt[] | null>(null);
  readonly reminders = signal<Record<number, 'sending' | 'sent' | undefined>>({});

  /** Read each time: known before the balances are, and a new name shows at once. */
  get firstName(): string | undefined {
    return localStorage.getItem('userName')?.trim().split(/\s+/)[0];
  }

  ngOnInit(): void {
    this.store.load();
  }

  settle({ id, name, groups }: PersonAmount): void {
    const { userId, userName, groupWiseSummary } = this.store.data()!;
    if (groups?.length) {
      const [me, person] = [{ id: userId, name: userName }, { id, name }];
      this.settling.set([...groups].sort((a, b) => a.amount - b.amount).map(({ groupId, groupName, amount }) => ({
        groupId, groupName, amount: Math.abs(amount), from: amount < 0 ? me : person, to: amount < 0 ? person : me
      })));
      return;
    }
    // An older API doesn't say in which group. The debt can only be in one where the person owes something.
    const owing = groupWiseSummary?.filter(group => group.netBalance < 0) ?? [];
    this.router.navigate(owing.length === 1 ? ['/group', userId, owing[0].groupId] : ['/all-groups']);
  }

  remind({ id, name, amount }: PersonAmount): void {
    if (this.reminders()[id]) return;
    const set = (state?: 'sending' | 'sent') => this.reminders.update(all => ({ ...all, [id]: state }));
    const refused = (message: string) => {
      set();
      this.splitzService.show(message, 'error', 5000);
    };
    const fallback = "The reminder wasn't sent. Please try again.";
    set('sending');
    this.splitzService.sendReminder({ owedUserId: id, owedToUserId: this.store.data()!.userId, amount }).subscribe({
      next: answer => {
        if (!answer?.success) return refused(answer?.message || fallback);
        set('sent');
        this.splitzService.show(`Reminder sent to ${name}`, 'success');
      },
      error: error => refused(apiErrorMessage(error, fallback))
    });
  }
}
