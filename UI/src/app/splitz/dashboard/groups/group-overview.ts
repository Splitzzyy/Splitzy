import { MembersOverview } from '../members-dialog/members-dialog.component';
import { ExpenseCategory, MemberBalance } from '../../splitz.model';

/** GET GetGroupOverview, loaded without a limit. An older API leaves out everything with a question mark. */
export interface GroupOverview extends MembersOverview {
  createdAt: string; // UTC without Z, like all times here
  membersCount: number;
  expenses: GroupExpense[]; // newest first, like the settlements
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

const AHEAD = 5.5 * 60 * 60 * 1000;

/** The date in India, to be read with getUTC...() and toISOString(). Cheap: Intl takes a second for 400 expenses on a slow phone. */
export const inIndia = (time: number) => new Date(time + AHEAD);
export const serverTime = (time: string) => Date.parse(time + 'Z');
