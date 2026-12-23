import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { groupLook } from '../../shared/group-look';
import { IconComponent } from '../../shared/icon.component';
import { MoneyPipe } from '../../shared/money.pipe';
import { GroupModalComponent } from '../dashboard/group-modal/group-modal.component';
import { DashboardStore } from '../services/dashboard.store';

const FILTERS = ['All', 'To settle', 'Settled'] as const;
const money = new MoneyPipe();

@Component({
  selector: 'app-all-groups',
  imports: [GroupModalComponent, IconComponent, RouterLink],
  templateUrl: './all-groups.component.html'
})
export class AllGroupsComponent implements OnInit {
  readonly store = inject(DashboardStore);
  readonly filters = FILTERS;
  readonly filter = signal<typeof FILTERS[number]>('All');
  readonly query = signal('');
  readonly creating = signal(false);

  /** Null until they are loaded */
  readonly groups = computed(() => this.store.data() && (this.store.data()!.groupWiseSummary ?? []).map(group => ({
    ...group,
    look: groupLook(group.groupName),
    ...(group.netBalance > 0 ? { balance: `You get ${money.transform(group.netBalance)}`, color: 'text-get' }
      : group.netBalance < 0 ? { balance: `You owe ${money.transform(-group.netBalance)}`, color: 'text-owe' }
        : { balance: 'Settled', color: 'text-mute' })
  })));
  /** All cards stay in the page and the others are hidden: with 200 groups building them again takes a second on a slow phone. */
  readonly found = computed(() => {
    const [filter, query] = [this.filter(), this.query().trim().toLowerCase()];
    return new Set(this.groups()?.filter(group =>
      (filter === 'All' || (filter === 'Settled') === !group.netBalance) && group.groupName.toLowerCase().includes(query)));
  });

  ngOnInit(): void {
    this.store.load();
  }

  clear(): void {
    this.filter.set('All');
    this.query.set('');
  }
}
