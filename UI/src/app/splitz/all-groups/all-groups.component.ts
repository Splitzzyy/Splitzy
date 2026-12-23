import { Component, OnInit, effect, inject } from '@angular/core';
import { CommonModule, CurrencyPipe } from '@angular/common';
import { RouterModule } from '@angular/router';
import { finalize } from 'rxjs';
import { DashboardStore } from '../services/dashboard.store';
import { SplitzService } from '../services/splitz.service';
import { LoaderComponent } from '../loader/loader.component';
import { GroupModalComponent } from '../../splitz/dashboard/group-modal/group-modal.component';
import { GroupSummary } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';

@Component({
  selector: 'app-all-groups',
  imports: [
    CommonModule,
    RouterModule,
    CurrencyPipe,
    LoaderComponent,
    GroupModalComponent,
  ],
  templateUrl: './all-groups.component.html',
  styleUrl: './all-groups.component.css'
})
export class AllGroupsComponent implements OnInit {
  public groups: GroupSummary[] = [];
  public userId: number | null = null;
  public showLoader: boolean = true;
  public showGroupModal: boolean = false;
  public savingGroup: boolean = false;
  readonly store = inject(DashboardStore);

  constructor(
    private splitzService: SplitzService
  ) {
    effect(() => {
      const data = this.store.data();
      this.showLoader = !data;
      if (!data) return;
      this.groups = data.groupWiseSummary;
      this.userId = data.userId;
    });
  }

  ngOnInit(): void {
    this.store.load();
  }

  getGroupStatus(balance: number): string {
    if (balance > 0) return 'You are owed';
    if (balance < 0) return 'You owe';
    return 'Settled up';
  }

  openCreateGroupModal(): void {
    this.showGroupModal = true;
  }

  closeGroupModal(): void {
    this.showGroupModal = false;
  }

  onGroupSaved(group: any): void {
    this.savingGroup = true;
    this.splitzService.onCreateGroup(group).pipe(finalize(() => this.savingGroup = false)).subscribe({
      next: (response: any) => {
        this.closeGroupModal();
        this.splitzService.show('Group created successfully!', 'success');
      },
      error: (error: any) => {
        console.error('Error creating group:', error);
        this.splitzService.show(apiErrorMessage(error, 'Failed to create group. Please try again.'), 'error');
      }
    });
  }
}
