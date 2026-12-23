import { Component, OnDestroy, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, RouterModule } from '@angular/router';
import { finalize } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { ExpenseModalComponent } from './expense-modal/expense-modal.component';
import { GroupModalComponent } from './group-modal/group-modal.component';
import { LoaderComponent } from '../loader/loader.component';
import { MobileDashboardComponent } from '../mobile-dashboard/mobile-dashboard.component';
import { DialogComponent } from '../../shared/dialog.component';
import { OwedFrom, ReminderRequest } from '../splitz.model';
import { apiErrorMessage } from '../utils/api-error.util';

export interface Group {
  groupId: number;
  groupName: string;
  netBalance: number;
}

@Component({
  selector: 'app-dashboard',
  imports: [
    CommonModule,
    RouterModule,
    DialogComponent,
    ExpenseModalComponent,
    GroupModalComponent,
    LoaderComponent,
    MobileDashboardComponent
  ],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.css'
})
export class DashboardComponent implements OnInit, OnDestroy {

  public userName: string = '';
  public totalBalance: number = 0;
  public youOwe: number = 0;
  public youAreOwed: number = 0;
  public oweTo: any[] = [];
  public owedFrom: OwedFrom[] = [];
  public groups: Group[] = [];
  public userId: number | null = null;
  public showExpenseModal: boolean = false;
  public savingExpense: boolean = false;
  public selectedGroupId: number | null = null;
  public selectedGroupMembers: any[] = [];
  public showGroupModal: boolean = false;
  public savingGroup: boolean = false;
  public showLoader: boolean = true;
  public userEmail: string = '';
  addOrEdit: 'Add' | 'Edit' | null = null;

  constructor(
    private router: Router,
    private splitzService: SplitzService,
  ) { }

  ngOnInit(): void {
    this.onloadDashboardData();
  }

  onloadDashboardData() {
    this.userEmail = localStorage.getItem('userEmail') ?? '';
    this.splitzService.onFetchDashboardData().subscribe({
      next: data => {
        this.userName = data.userName;
        localStorage.setItem('userName', data.userName); // the sidebar's name; Google's may differ from the profile's
        this.totalBalance = data.totalBalance;
        this.youOwe = data.youOwe;
        this.youAreOwed = data.youAreOwed;
        this.oweTo = data.oweTo;
        this.owedFrom = data.owedFrom;
        this.groups = data.groupWiseSummary;
        this.userId = data.userId;
        this.showLoader = false;
      }
    });
  }

  openAddExpenseModal(groupId: number): void {
    this.selectedGroupId = groupId;
    this.addOrEdit = 'Add';
    this.splitzService.onFetchGroupData(groupId).subscribe((data: any) => {
      this.selectedGroupMembers = data.members || [];
      this.showExpenseModal = true;
    });
  }

  closeExpenseModal(): void {
    this.showExpenseModal = false;
    this.selectedGroupId = null;
    this.addOrEdit = null;
    this.selectedGroupMembers = [];
  }

  onExpenseSaved(expense: any): void {
    this.savingExpense = true;
    this.splitzService.onSaveExpense(expense).pipe(finalize(() => this.savingExpense = false)).subscribe({
      next: (response: any) => {
        this.onloadDashboardData();
        this.closeExpenseModal();
        this.splitzService.show('Expense Added Successfully!', 'success');
      },
      error: (error: any) => {
        console.error('Error saving expense:', error);
        this.splitzService.show(apiErrorMessage(error, 'Failed to add expense. Please try again.'), 'error')
      }
    });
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
        this.onloadDashboardData();
      },
      error: (error: any) => {
        console.error('Error creating group:', error);
        this.splitzService.show(apiErrorMessage(error, 'Failed to create group. Please try again.'), 'error');
      }
    });
  }

  navigateToAllGroups(): void {
    this.router.navigate(['/all-groups']);
  }

  sendReminder( owedUserId: number, amount: number) {
    this.splitzService.show('Sending reminder...', 'info');
    const currentUserId = Number(this.userId);

    const reminderRequest: ReminderRequest = {
      owedUserId: owedUserId,
      owedToUserId: currentUserId,
      amount: amount,
    };

    this.splitzService.sendReminder(reminderRequest).subscribe({
      next: (response) => {
        if (response.success) {
          this.splitzService.show(
            `Reminder sent successfully! Amount: ₹${response.amount}`,
            'success',
          );
        } else {
          this.splitzService.show(
            response.message || 'Failed to send reminder',
            'error',
          );
        }
      },
      error: (error) => {
        console.error('Error sending reminder:', error);
        this.splitzService.show(
          apiErrorMessage(error, 'Failed to send reminder. Please try again.'),
          'error',
        );
      },
    });
  }

  getCurrentDate(): string {
    return new Date().toLocaleDateString('en-IN', {
      weekday: 'long',
      year: 'numeric',
      month: 'long',
      day: 'numeric'
    });
  }

  getInitials(name: string): string {
    return name
      .split(' ')
      .map(word => word.charAt(0).toUpperCase())
      .join('')
      .substring(0, 2);
  }

  getGroupStatus(netBalance: number): string {
    if (netBalance > 0) {
      return 'You are owed';
    } else if (netBalance < 0) {
      return 'You owe';
    } else {
      return 'Settled up';
    }
  }

  trackByPersonName(index: number, person: any): string {
    return person.name;
  }

  trackByGroupId(index: number, group: any): string {
    return group.groupId;
  }

  ngOnDestroy(): void {
    console.clear();
  }
}