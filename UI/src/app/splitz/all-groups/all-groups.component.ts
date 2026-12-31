import { ChangeDetectorRef, Component, ElementRef, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { groupLook } from '../../shared/group-look';
import { IconComponent } from '../../shared/icon.component';
import { MoneyPipe } from '../../shared/money.pipe';
import { StartWithGroupComponent } from '../../shared/start-with-group.component';
import { GroupModalComponent } from '../dashboard/group-modal/group-modal.component';
import { DashboardStore } from '../services/dashboard.store';

const FILTERS = ['All', 'To settle', 'Settled'] as const;

@Component({
  selector: 'app-all-groups',
  imports: [GroupModalComponent, IconComponent, MoneyPipe, RouterLink, StartWithGroupComponent],
  templateUrl: './all-groups.component.html'
})
export class AllGroupsComponent implements OnInit {
  private readonly changeDetector = inject(ChangeDetectorRef);
  readonly store = inject(DashboardStore);
  readonly filters = FILTERS;
  readonly filter = signal<typeof FILTERS[number]>('All');
  readonly query = signal('');
  readonly searching = signal(false);
  readonly creating = signal(false);
  private readonly field = viewChild<ElementRef<HTMLElement>>('search');
  private readonly toggle = viewChild<ElementRef<HTMLElement>>('toggle');
  readonly abs = Math.abs;

  /** Null until they are loaded */
  readonly groups = computed(() => this.store.data() && (this.store.data()!.groupWiseSummary ?? []).map(group => ({
    ...group,
    look: groupLook(group.groupName),
    label: group.netBalance > 0 ? 'You get' : group.netBalance < 0 ? 'You owe' : 'Settled'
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

  /** Closing the field also ends the search: nothing else would show why groups are missing. */
  toggleSearch(): void {
    this.searching.update(open => !open);
    this.query.set('');
    this.changeDetector.detectChanges(); // the field is there now
    this.field()?.nativeElement.focus();
  }

  clear(): void {
    this.filter.set('All');
    this.query.set('');
    (this.field() ?? this.toggle())?.nativeElement.focus(); // the button that was pressed goes away
  }
}
