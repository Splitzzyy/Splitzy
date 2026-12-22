import { Component, OnInit } from '@angular/core';
import { CommonModule, CurrencyPipe } from '@angular/common';
import { RouterModule } from '@angular/router';
import { finalize } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { LoaderComponent } from '../loader/loader.component';
import { GroupModalComponent } from '../../splitz/dashboard/group-modal/group-modal.component';
import { apiErrorMessage } from '../utils/api-error.util';

export interface Group {
  groupId: number;
  groupName: number;
  netBalance: number;
}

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
  public groups: Group[] = [];
  public userId: number | null = null;
  public showLoader: boolean = true;
  public showGroupModal: boolean = false;
  public savingGroup: boolean = false;


  constructor(
    private splitzService: SplitzService
  ) { }

  ngOnInit(): void {
    this.loadAllGroups();
  }

  loadAllGroups(): void {
    this.splitzService.onFetchDashboardData().subscribe({
      next: data => {
        this.groups = data.groupWiseSummary;
        this.userId = data.userId;
        this.showLoader = false;
      }
    });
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
        this.loadAllGroups();
        this.splitzService.show('Group created successfully!', 'success');
      },
      error: (error: any) => {
        console.error('Error creating group:', error);
        this.splitzService.show(apiErrorMessage(error, 'Failed to create group. Please try again.'), 'error');
      }
    });
  }
}
