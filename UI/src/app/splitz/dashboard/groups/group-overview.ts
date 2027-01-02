import { MembersOverview } from '../members-dialog/members-dialog.component';
import { ExpenseCategory, MemberBalance } from '../../splitz.model';

/** GET GetGroupOverview, loaded without a limit. An older API leaves out everything with a question mark. */
export interface GroupOverview extends MembersOverview {
  createdAt: string; // UTC without Z, like all times here
  membersCount: number;
  /** The person may change it, and nothing was ever added */
  canChangeCurrency?: boolean;
  expenses: GroupExpense[]; // the newest day first
  settlements: GroupPayment[];
  userSummaries: MemberBalance[];
  debts?: GroupDebt[];
}

export interface GroupExpense {
  expenseId: number;
  name: string;
  amount: number;
  paidBy: string;
  payerCount?: number;
  createdAt: string;
  /** The day it counts for, like 2026-12-12: no time, no zone. Read it with expenseDay() */
  expenseDate?: string | null;
  /** Share minus paid, or paid minus share: one of them is 0 */
  youOwe: number;
  youLent: number;
  category?: ExpenseCategory;
  yourShare?: number;
}

export interface GroupPayment {
  settlementId: number;
  paidByUserId: number;
  paidByName: string;
  paidToUserId: number;
  paidToName: string;
  /** Null for older payments */
  recordedByUserId?: number | null;
  recordedByName?: string | null;
  amount: number;
  createdAt: string;
}

/** One of the transfers that settle the group */
export interface GroupDebt {
  fromUserId: number;
  fromName: string;
  toUserId: number;
  toName: string;
  amount: number;
}
