import { Component, OnDestroy, OnInit, HostListener } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { CommonModule, Location } from '@angular/common';
import { SplitzService } from '../../services/splitz.service';
import { finalize, firstValueFrom, Observable, Subscription } from 'rxjs';
import { ExpenseModalComponent } from '../expense-modal/expense-modal.component';
import { SettleupComponent } from '../settleup/settleup.component';
import { Debt } from '../../splitz.model';
import { AddMemberModalComponent } from '../add-member-modal/add-member-modal.component';
import { InviteLinkModalComponent } from '../invite-link-modal/invite-link-modal.component';
import { LoaderComponent } from '../../loader/loader.component';
import { ConfirmationModalComponent } from '../confirmation-modal/confirmation-modal.component';
import { DialogComponent } from '../../../shared/dialog.component';
import { apiErrorMessage } from '../../utils/api-error.util';

/** Names go into the confirmation modal's HTML; people joining by link choose their own. */
const escapeHtml = (text = '') => text.replace(/[&<>"']/g, c => `&#${c.charCodeAt(0)};`);

export interface Group {
  id: number;
  name: string;
  balance: number;
  description?: string;
  memberCount?: number;
  createdDate?: Date;
  canDelete?: boolean;
  /** Whether the user created the group. Undefined from an API without invite links, leaving and removing (#236). */
  canRemoveMembers?: boolean;
}

export interface MonthlyChartData {
  month: string;
  shortMonth: string;
  amount: number;
}

@Component({
  selector: 'app-groups',
  imports: [
    CommonModule,
    DialogComponent,
    ExpenseModalComponent,
    SettleupComponent,
    AddMemberModalComponent,
    InviteLinkModalComponent,
    LoaderComponent,
    ConfirmationModalComponent
  ],
  templateUrl: './groups.component.html',
  styleUrls: ['./groups.component.css']
})
export class GroupsComponent implements OnInit, OnDestroy {
  groupId: number = 0;
  groupData: Group | null = null;
  activeTab: string = 'expenses'; // Default active tab
  userId: any;
  expenses: any[] = [];
  members: any[] = [];
  balanceSummary: any[] = [];
  debts: any[] = []; // stays empty with an older API
  showExpenseModal: boolean = false;
  savingExpense = false;
  showSettleModal: boolean = false;
  settleDebt?: Debt;
  showAddMemberModal: boolean = false;
  showInviteLinkModal: boolean = false;
  errorMessage: string = '';
  showConfirmModal: boolean = false;
  confirmModalConfig: any = {};
  expenseId: number | null = null;
  pendingDeleteAction: () => void = () => { };
  expandedExpenseMenu: number | null = null;
  userName: string | null = null;
  addOrEdit: 'Add' | 'Edit' | null = 'Add';
  expandedExpenseOverview: number | null = null;
  expenseDetailsCache: Map<number, any> = new Map();
  settlements: any[] = [];

  combinedActivities: any[] = [];
  showGroupMenu: boolean = false;

  // Chart state
  chartData: MonthlyChartData[] = [];
  chartMaxAmount: number = 1;
  chartSelectedMonth: MonthlyChartData | null = null;
  chartHoveredMonth: string | null = null;
  chartGridLines: number[] = [];
  chartTotalAmount: number = 0;
  chartYear: number = new Date().getFullYear();
  Math = Math;

  private readonly CHART_BAR_HEIGHT = 150;

  private destroyed = false;
  private paymentChanged?: Subscription;

  constructor(
    private route: ActivatedRoute,
    private router: Router,
    private location: Location,
    public splitzService: SplitzService
  ) { }

  ngOnInit(): void {
    this.getDataFromRouteParams();
    this.userName = localStorage.getItem('userName');
    this.paymentChanged = this.splitzService.paymentChanged.subscribe(groupId => {
      if (groupId === this.groupId) this.fetchGroupData(groupId);
    });
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.paymentChanged?.unsubscribe();
  }

  private getDataFromRouteParams(): void {
    this.route.params.subscribe(params => {
      this.userId = this.splitzService.getUserId(); // not the one in the URL: the link may come from someone else
      this.groupId = +params['groupId'];

      if (!this.groupData) {
        this.fetchGroupData(this.groupId);
      }
    });
  }

  // Method 4: Fetch data from service/API if not available
  async fetchGroupData(groupId: number): Promise<void> {
    try {
      const data: any = await firstValueFrom(this.splitzService.onFetchGroupData(groupId));
      this.groupData = {
        id: data.groupId,
        name: data.name,
        balance: data.groupBalance ?? 0,
        description: '',
        memberCount: data.membersCount,
        createdDate: data.createdAt,
        canDelete: data.canDelete,
        canRemoveMembers: data.canRemoveMembers
      };
      this.expenses = data.expenses || [];
      this.settlements = data.settlements || [];
      this.members = data.members || [];
      this.balanceSummary = data.userSummaries || [];
      this.debts = data.debts || [];

      // Combine expenses and settlements, then sort by date
      this.combinedActivities = [
        ...this.expenses.map((e: any) => ({ ...e, type: 'expense' })),
        ...this.settlements.map((s: any) => ({ ...s, type: 'settlement' }))
      ].sort((a: any, b: any) => new Date(b.createdAt).getTime() - new Date(a.createdAt).getTime());

      this.buildChartData();
    } catch (error: any) {
      console.error('Error fetching group data:', error);
      this.groupData = null;
      if ((error?.status === 403 || error?.status === 404) && !this.destroyed) {
        this.splitzService.show('This group no longer exists, or you are not in it.', 'error');
        this.router.navigate(['/dashboard'], { replaceUrl: true });
      }
    }
  }

  // ===================== CHART LOGIC =====================
  private buildChartData(): void {
    const monthNames = ['January','February','March','April','May','June',
                        'July','August','September','October','November','December'];
    const shortNames = ['Jan','Feb','Mar','Apr','May','Jun',
                        'Jul','Aug','Sep','Oct','Nov','Dec'];

    const now = new Date();
    this.chartYear = now.getFullYear();

    const monthMap = new Map<number, number>();
    for (let i = 0; i < 12; i++) monthMap.set(i, 0);

    this.expenses.forEach(expense => {
      const date = new Date(expense.createdAt + 'Z');
      const istDate = new Date(date.toLocaleString('en-US', { timeZone: 'Asia/Kolkata' }));
      if (istDate.getFullYear() === this.chartYear) {
        const m = istDate.getMonth();
        monthMap.set(m, (monthMap.get(m) || 0) + expense.amount);
      }
    });

    this.chartData = Array.from(monthMap.entries()).map(([idx, amount]) => ({
      month: monthNames[idx],
      shortMonth: shortNames[idx],
      amount
    }));

    this.chartMaxAmount = Math.max(...this.chartData.map(d => d.amount), 1);
    this.chartTotalAmount = this.chartData.reduce((sum, d) => sum + d.amount, 0);

    this.chartGridLines = [
      this.chartMaxAmount,
      this.chartMaxAmount * 0.75,
      this.chartMaxAmount * 0.5,
      this.chartMaxAmount * 0.25
    ];

    const currentMonthName = monthNames[now.getMonth()];
    this.chartSelectedMonth = this.chartData.find(d => d.month === currentMonthName) || null;
  }

  getBarHeight(amount: number): number {
    if (this.chartMaxAmount === 0) return 0;
    return Math.max((amount / this.chartMaxAmount) * this.CHART_BAR_HEIGHT, amount > 0 ? 4 : 0);
  }

  selectChartMonth(data: MonthlyChartData): void {
    this.chartSelectedMonth = this.chartSelectedMonth?.month === data.month ? null : data;
  }

  getChartMonthChange(): number | null {
    if (!this.chartSelectedMonth) return null;
    const idx = this.chartData.findIndex(d => d.month === this.chartSelectedMonth!.month);
    if (idx <= 0) return null;
    const prev = this.chartData[idx - 1].amount;
    if (prev === 0) return null;
    return Math.round(((this.chartSelectedMonth.amount - prev) / prev) * 100);
  }

  formatYAxisLabel(value: number): string {
    if (value >= 100000) return (value / 100000).toFixed(1).replace(/\.0$/, '') + 'L';
    if (value >= 1000) return (value / 1000).toFixed(1).replace(/\.0$/, '') + 'k';
    return Math.round(value).toString();
  }

  getPeakMonth(): string {
    if (this.chartTotalAmount === 0) return '—';
    const peak = this.chartData.find(d => d.amount === this.chartMaxAmount);
    return peak?.shortMonth || '—';
  }

  getPrevMonthShortName(): string {
    if (!this.chartSelectedMonth) return '';
    const idx = this.chartData.findIndex(d => d.month === this.chartSelectedMonth!.month);
    if (idx <= 0) return '';
    return this.chartData[idx - 1]?.shortMonth || '';
  }
  // ===================== END CHART LOGIC =====================

  /** To the page before, if that was one of this app: after an invite link or a reload it may not be. */
  goBack(): void {
    const opened = this.router.lastSuccessfulNavigation;
    if (opened?.previousNavigation && opened.trigger !== 'popstate' && !opened.extras.replaceUrl) this.location.back();
    else this.router.navigate(['/all-groups']);
  }

  navigateToExpenses(): void {
    if (this.groupData) this.router.navigate(['/group', this.groupData.id, 'expenses']);
  }

  navigateToMembers(): void {
    if (this.groupData) this.router.navigate(['/group', this.groupData.id, 'members']);
  }

  setActiveTab(tab: string): void { this.activeTab = tab; }

  openExpenseModal() { this.addOrEdit = 'Add'; this.showExpenseModal = true; }
  /** Opens with what the user owes, else what they are owed, else any debt of the group. */
  openSettleModal() {
    const me = +this.userId;
    const debt = this.debts.find(d => d.fromUserId === me) ?? this.debts.find(d => d.toUserId === me) ?? this.debts[0];
    this.settleDebt = debt && {
      groupId: this.groupId, groupName: this.groupData?.name ?? '', amount: debt.amount,
      from: { id: debt.fromUserId, name: debt.fromName }, to: { id: debt.toUserId, name: debt.toName }
    };
    this.showSettleModal = true;
  }
  openAddMemberModal() { this.errorMessage = ''; this.showAddMemberModal = true; }

  handleExpenseSave(expense: any) {
    this.savingExpense = true;
    this.splitzService.onSaveExpense(expense).pipe(finalize(() => this.savingExpense = false)).subscribe({
      next: () => {
        this.closeExpenseModal();
        this.fetchGroupData(this.groupId);
        this.splitzService.show('Expense Added Successfully!', 'success');
      },
      error: (error) => {
        console.error('Error saving expense:', error);
        this.splitzService.show(apiErrorMessage(error, 'Failed to add expense. Please try again.'), 'error');
      }
    });
  }

  handleExpenseEdit(expense: any) {
    this.savingExpense = true;
    this.splitzService.onUpdateExpense(expense).pipe(finalize(() => this.savingExpense = false)).subscribe({
      next: () => {
        this.closeExpenseModal();
        this.splitzService.show('Expense Updated Successfully!', 'success');
        this.expenseDetailsCache.delete(expense.expenseId);
        this.fetchGroupData(this.groupId);
      },
      error: (error) => {
        if (error?.status === 409) {
          // Several payers stored, and the edit sent none (e.g. opened before they were added): start from fresh data
          this.closeExpenseModal();
          this.splitzService.show('This expense has several payers. Reopen it to edit.', 'error');
          this.expenseDetailsCache.delete(expense.expenseId);
          this.fetchGroupData(this.groupId);
          return;
        }
        this.splitzService.show(apiErrorMessage(error, 'Failed to update expense'), 'error');
        console.error('Error updating expense', error.error);
      }
    });
  }

  onAddMembers(members: any) {
    this.splitzService.onAddMemeber(members).subscribe({
      next: (response: any) => {
        if (response) this.splitzService.show('Member Added Successfully', 'success');
        this.showAddMemberModal = false;
      },
      error: (error) => {
        this.errorMessage = apiErrorMessage(error, 'Add members failed. Please try again.');
        this.splitzService.show(this.errorMessage, 'error');
      }
    });
  }

  openDeleteGroupModal(): void {
    this.confirmModalConfig = {
      title: 'Delete Group',
      message: `Are you sure you want to delete <strong>${escapeHtml(this.groupData?.name)}</strong>?<br>This action cannot be undone.`,
      confirmText: 'Delete', cancelText: 'Cancel', isDanger: true
    };
    this.pendingDeleteAction = () => this.deleteGroup();
    this.showConfirmModal = true;
  }

  private deleteGroup(): void {
    this.splitzService.onDeleteGroup(this.groupId).subscribe({
      next: () => {
        this.splitzService.show('Group deleted successfully', 'success');
        this.showConfirmModal = false;
        this.router.navigate(['/dashboard']);
      },
      error: (error) => {
        this.splitzService.show(error?.error?.message || 'Failed to delete group', 'error');
      }
    });
  }

  canRemove(member: { memberId: number }): boolean {
    return !!this.groupData?.canRemoveMembers && member.memberId !== +this.userId;
  }

  openLeaveGroupModal(): void {
    this.confirmModalConfig = {
      title: 'Leave Group',
      message: `Leave <strong>${escapeHtml(this.groupData?.name)}</strong>? You will no longer see its expenses.`,
      confirmText: 'Leave', cancelText: 'Cancel', isDanger: true
    };
    this.pendingDeleteAction = () => this.endMembership(this.splitzService.leaveGroup(this.groupId), 'You left the group',
      () => this.router.navigate(['/dashboard']));
    this.showConfirmModal = true;
  }

  openRemoveMemberModal(member: { memberId: number, memberName: string }): void {
    this.confirmModalConfig = {
      title: 'Remove Member',
      message: `Remove <strong>${escapeHtml(member.memberName)}</strong> from this group?<br>They can join again with the invite link until it expires or you reset it.`,
      confirmText: 'Remove', cancelText: 'Cancel', isDanger: true
    };
    this.pendingDeleteAction = () => this.endMembership(this.splitzService.removeMember(this.groupId, member.memberId), 'Member removed',
      () => this.fetchGroupData(this.groupId));
    this.showConfirmModal = true;
  }

  private endMembership(request: Observable<any>, done: string, next: () => void): void {
    this.showConfirmModal = false;
    request.subscribe({
      next: () => {
        this.splitzService.show(done, 'success');
        if (!this.destroyed) next(); // the message matters anywhere, the navigation only here
      },
      // e.g. "You owe ₹50.00 in this group. Settle up first."
      error: (error) => this.splitzService.show(apiErrorMessage(error, 'Something went wrong. Please try again.'), 'error', 5000)
    });
  }

  openDeleteExpenseModal(expenseId: number, expenseName: string): void {
    this.confirmModalConfig = {
      title: 'Delete Expense',
      message: `Are you sure you want to delete <strong>"${escapeHtml(expenseName)}"</strong> expense?<br>This action cannot be undone.`,
      confirmText: 'Delete', cancelText: 'Cancel', isDanger: true
    };
    this.pendingDeleteAction = () => this.deleteExpense(expenseId);
    this.showConfirmModal = true;
  }

  openEditExpenseModal(expenseId: number) {
    this.addOrEdit = 'Edit';
    this.showExpenseModal = true;
    this.expenseId = expenseId;
  }

  private deleteExpense(expenseId: number): void {
    this.splitzService.onDeleteExpense(expenseId).subscribe({
      next: () => {
        this.splitzService.show('Expense deleted successfully', 'success');
        this.showConfirmModal = false;
        this.expandedExpenseMenu = null;
        this.fetchGroupData(this.groupId);
      },
      error: (error) => this.splitzService.show(apiErrorMessage(error, 'Failed to delete expense'), 'error')
    });
  }

  onConfirmDelete(): void { this.pendingDeleteAction(); }
  onCancelDelete(): void { this.showConfirmModal = false; }

  toggleExpenseMenu(expenseId: number): void {
    this.expandedExpenseMenu = this.expandedExpenseMenu === expenseId ? null : expenseId;
  }

  formatName(fullName: string): string {
    if (!fullName) return '';
    if (fullName === this.userName) return 'You';
    const parts = fullName.split(' ');
    if (fullName === 'Deleted user') return fullName; // not a person's name: see the API's User.DeletedName
    return parts.length > 1 ? `${parts[0]} ${parts[1][0]}.` : fullName;
  }

  getTotalBalance(totalOrMonthly: string): number {
    const now = new Date();
    const currentMonth = now.getMonth();
    const currentYear = now.getFullYear();
    let totalAmount = 0.0;

    this.expenses.forEach((expense: any) => {
      if (totalOrMonthly === 'total') { totalAmount += expense.amount; return; }
      const expenseDate = new Date(expense.createdAt + 'Z');
      const expenseIST = new Date(expenseDate.toLocaleString('en-US', { timeZone: 'Asia/Kolkata' }));
      if (expenseIST.getMonth() === currentMonth && expenseIST.getFullYear() === currentYear) {
        totalAmount += expense.amount;
      }
    });

    return totalAmount;
  }

  closeExpenseModal(): void { this.showExpenseModal = false; this.addOrEdit = null; }

  toggleExpenseOverview(expenseId: number, event: Event): void {
    event.stopPropagation();
    if (this.expandedExpenseOverview === expenseId) {
      this.expandedExpenseOverview = null;
    } else {
      this.expandedExpenseOverview = expenseId;
      if (!this.expenseDetailsCache.has(expenseId)) {
        this.splitzService.onGetExpenseDetails(expenseId).subscribe({
          next: (response) => {
            if (response.success) {
              this.expenseDetailsCache.set(expenseId, response.data);
            } else {
              this.splitzService.show(response.message, 'error');
              this.expandedExpenseOverview = null;
            }
          },
          error: (error) => {
            this.splitzService.show(error.error, 'error');
            this.expandedExpenseOverview = null;
          }
        });
      }
    }
  }

  getExpenseSplits(expenseId: number): any[] {
    return this.expenseDetailsCache.get(expenseId)?.splits || [];
  }

  /** Every payer of the expense, when several paid (one payer is already shown on the row). */
  getExpensePayers(expenseId: number): any[] {
    const payments: any[] = this.expenseDetailsCache.get(expenseId)?.payments || [];
    return payments.length > 1 ? payments : [];
  }

  /** "Paid by" on a list row: the primary payer, plus how many others paid. */
  paidByLabel(expense: { paidBy: string; payerCount?: number }): string {
    const others = (expense.payerCount ?? 1) - 1;
    return this.formatName(expense.paidBy) + (others > 0 ? ` +${others}` : '');
  }

  /** "Paid By" in the CSV export: the primary payer +N, the same whichever rows are expanded. */
  csvPaidBy(expense: { paidBy: string; payerCount?: number }): string {
    const others = (expense.payerCount ?? 1) - 1;
    return (expense.paidBy || '') + (others > 0 ? ` +${others}` : '');
  }
  closeExpenseMenu(): void {
    this.expandedExpenseMenu = null;
    this.expandedExpenseOverview = null;
  }

  toggleGroupMenu(event: Event): void {
    event.stopPropagation();
    this.showGroupMenu = !this.showGroupMenu;
  }

  // Close menus when clicking outside
  @HostListener('document:click')
  onDocumentClick() {
    this.showGroupMenu = false;
    this.expandedExpenseMenu = null;
  }

  getGroupedActivities(): { date: string, displayDate: string, activities: any[] }[] {
    const grouped = new Map<string, any[]>();
    this.combinedActivities.forEach(activity => {
      const istDateStr = new Date(activity.createdAt + 'Z')
        .toLocaleDateString('en-CA', { timeZone: 'Asia/Kolkata' });
      if (!grouped.has(istDateStr)) grouped.set(istDateStr, []);
      grouped.get(istDateStr)!.push(activity);
    });

    return Array.from(grouped.entries())
      .map(([date, activities]) => ({ date, displayDate: this.formatGroupDate(date), activities }))
      .sort((a, b) => new Date(b.date).getTime() - new Date(a.date).getTime());
  }

  formatGroupDate(dateString: string): string {
    const [year, month, day] = dateString.split('-').map(Number);
    const dateIST = new Date(year, month - 1, day);
    const now = new Date();
    const todayMidnight = new Date(now.getFullYear(), now.getMonth(), now.getDate());
    const yesterdayMidnight = new Date(todayMidnight);
    yesterdayMidnight.setDate(yesterdayMidnight.getDate() - 1);

    if (dateIST.getTime() === todayMidnight.getTime()) return 'Today';
    if (dateIST.getTime() === yesterdayMidnight.getTime()) return 'Yesterday';

    return dateIST.toLocaleDateString('en-IN', { month: 'long', day: 'numeric', year: 'numeric' });
  }

  exportToExcel(): void {
    if (!this.groupData || !this.expenses?.length) {
      this.splitzService.show('No expenses to export', 'info');
      return;
    }
    const headers = ['Date', 'Expense Name', 'Amount', 'Paid By', 'You Owe', 'You Lent'];
    const rows = this.expenses.map(expense => {
      const date = new Date(expense.createdAt + 'Z').toLocaleDateString('en-IN', { timeZone: 'Asia/Kolkata' });
      const name = `"${(expense.name || '').replace(/"/g, '""')}"`;
      const paidBy = `"${this.csvPaidBy(expense).replace(/"/g, '""')}"`;
      return [date, name, expense.amount, paidBy, expense.youOwe, expense.youLent].join(',');
    });

    // Combine headers and rows
    const csvContent = [headers.join(','), ...rows].join('\n');

    // Create a Blob and trigger download
    // BOM: without it Excel reads the UTF-8 file as ANSI and garbles non-ASCII names
    const blob = new Blob(['\uFEFF' + csvContent], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.setAttribute('href', url);
    link.setAttribute('download', `${this.groupData.name}_Expenses.csv`);
    link.style.visibility = 'hidden';
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
  }
}