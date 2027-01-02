export interface LoginRequest {
    email: string;
    password: string;
}

export interface LoginResponse {
    success: boolean;
    message: string;
    data: {
        id: number;
        token: string;
    };
}
export interface RegisterRequest {
    name: string;
    email: string;
    password: string;
}
export interface RegisterResponse {
    success: boolean;
    id?: string;
    message?: string;
}

/** The signed-in person's account. */
export interface Profile {
    userId: number;
    name: string;
    email: string;
    createdAt: string | null;
    hasPassword: boolean; // false: signs in with Google only
}

export interface GoogleLoginRequest{
    idToken: string
}
export interface ResetData {
    token: string,
    newPassword: string,
}

/** One payer of an expense and what they paid (#187/#189); the amounts add up to the expense amount. */
export interface ExpensePayment {
  userId: number;
  amount: number;
}

/** Someone's part of an expense: what they paid, or their share. */
export interface ExpensePart {
  userId: number;
  userName: string | null;
  amount: number;
}
/** `data` of GET /api/Expense/{id}. An older API leaves out everything with a question mark. */
export interface ExpenseDetails {
  expenseId: number;
  name: string;
  amount: number;
  category?: ExpenseCategory;
  paidBy: { userId: number; userName: string | null };
  payments?: ExpensePart[];
  splits: ExpensePart[];
  groupId?: number;
  groupName?: string;
  currency?: string;
  createdAt?: string | null; // UTC without Z
  /** The day it counts for, like 2026-12-12. Read it with expenseDay() */
  expenseDate?: string | null;
  note?: string | null;
  addedBy?: { userId: number; userName: string | null } | null; // null: unknown
  /** Only from GET /api/Expense/{id}/deleted: how it was at the end */
  deletedAt?: string | null;
  deletedBy?: { userId: number; userName: string | null };
}
/** What an edit changed. */
export interface Change<T> {
  from: T;
  to: T;
}
/** The API doesn't say what the note was. */
export type NoteChange = 'added' | 'changed' | 'removed';
type Who = Pick<ExpensePart, 'userId' | 'userName'>;
/** Someone's old and new amount; null when they weren't part of it. */
export type PartChange = Who & Change<number | null>;
/** One of `events` of GET /api/Expense/{id}/history (#281). */
export interface ExpenseEvent {
  id: number;
  type: string; // "added", "updated", "deleted" or "restored"
  user: Who;
  createdAt: string | null; // UTC without Z
  name: string;
  amount: number | null;
  /** The expense after it. null: older than the stored history */
  details: { category: ExpenseCategory; payers: ExpensePart[]; shares: ExpensePart[] } | null;
  /** Of an edit; null like details. Empty when it was saved without a change */
  changes: {
    name: Change<string> | null;
    amount: Change<number> | null;
    category: Change<ExpenseCategory> | null;
    paidBy: Change<Who> | null;
    payers: PartChange[];
    shares: PartChange[];
    expenseDate?: Change<string | null> | null;
    note?: NoteChange | null;
  } | null;
}
/** One row of GET /api/Dashboard/recent. An older API leaves out everything with a question mark. */
export interface ActivityItem {
  actor: string; // "You" or a name; of an expense: who paid
  action: string;
  expenseName: string;
  groupName: string;
  createdAt: string | null; // UTC without Z
  impact: { type: 'get_back' | 'owe' | 'info'; amount: number };
  currency?: string; // of the group
  groupId?: number | null;
  expenseId?: number | null;
  /** Of the row of a deletion, when the expense can still be opened: expenseId is null then */
  deletedExpenseId?: number | null;
  /** Of the row of a deleted group, while it is deleted: groupId is null then */
  deletedGroupId?: number | null;
  /** UTC without Z. Of that row, only for those who can restore the group */
  restoreUntil?: string | null;
  category?: ExpenseCategory | null;
  yourShare?: number | null;
  settlementId?: number | null;
  paidToName?: string | null; // "You" or a name
  recordedByName?: string | null; // "You" or a name; null for older payments
  logId?: number | null; // of rows that are neither an expense nor a payment
  logType?: string | null; // tells apart what `action` calls the same
  /** Of the "added" row of an expense edited since: what it was then. Only name and amount for older ones */
  original?: {
    name: string;
    amount: number | null;
    category: ExpenseCategory | null;
    paidBy: string | null; // "You" or a name
    yourShare: number | null;
    impact: ActivityItem['impact'] | null;
  } | null;
  /** Only on the last row, and only when there are older ones: `before` for getRecentActivity */
  next?: string | null;
  /** Of an "updated" row; null: not known */
  changes?: {
    name: Change<string> | null;
    amount: Change<number> | null;
    category: Change<ExpenseCategory> | null;
    payers: boolean;
    shares: boolean;
    added: string[]; // the first three, "You" or names
    addedCount: number;
    removed: string[];
    removedCount: number;
    expenseDate?: Change<string | null> | null;
    note?: NoteChange | null;
  } | null;
}

export interface SettleUpRequest {
  groupId: number;
  paidByUserId: number;
  paidToUserId: number;
  amount: number;
}
/** Everything between two people, in all groups of a currency they share: `amount` is the net that Home shows. */
export type SettlePersonRequest = Omit<SettleUpRequest, 'groupId'> & { currency?: string };
/** `from` owes `to` this much in a group: what the settle-up form opens with. */
export interface Debt {
  groupId: number;
  groupName: string;
  from: { id: number; name: string };
  to: { id: number; name: string };
  amount: number;
  currency?: string;
}
/** Someone's balance in a group, one of `userSummaries` in GetGroupOverview: below 0 they owe, above 0 they are owed. */
export interface MemberBalance {
  userId: number;
  name: string;
  balance: number;
}
export interface AddMembersRequest {
    groupId: number
    userEmails: string[];
}
/** A group's invite link (#236); url and token are null while it is turned off. */
export interface InviteLink {
  enabled: boolean;
  url: string | null;
  token: string | null;
  expiresAt?: string | null; // UTC; missing on an older API
  canManage: boolean;
}

/** What an invite link shows before joining; groupId only for someone already in the group. */
export interface InvitePreview {
  groupName: string;
  creatorFirstName: string | null;
  memberCount: number;
  alreadyMember: boolean;
  groupId: number | null;
  currency?: string;
}

export interface JoinedGroup {
  groupId: number;
  groupName: string;
  alreadyMember: boolean;
}
export type ToastType = 'success' | 'error' | 'info';

/** One button in a toast, e.g. Undo. */
export interface ToastAction {
  label: string;
  run: () => void;
}

export interface Toast {
  id: number;
  message: string;
  type: ToastType;
  duration: number;
  action?: ToastAction;
  timer?: ReturnType<typeof setTimeout>;
}

// ReminderRequest Model 
export interface ReminderRequest {
  owedUserId: number;
  owedToUserId: number;
  amount: number;
  /** The groups it is about; without it those in rupees */
  currency?: string;
}
/** Someone who owes the signed-in person, or is owed by them, over all groups of a currency. */
export interface PersonAmount {
  name: string;
  amount: number;
  id: number;
  /** What makes up the amount: above 0 this person owes, below 0 the signed-in one. Missing in an older API */
  groups?: { groupId: number; groupName: string; amount: number }[];
}
export interface GroupSummary {
  groupId: number;
  groupName: string;
  /** Above 0 the person gets money, below 0 they owe. */
  netBalance: number;
  /** Missing in an older API */
  membersCount?: number;
  currency?: string;
}
interface Balances {
  totalBalance: number;
  youOwe: number;
  youAreOwed: number;
  oweTo: PersonAmount[];
  owedFrom: PersonAmount[];
}
/** What is open in all groups of one currency. Currencies are never added together. */
export type CurrencyBalances = Balances & { currency: string };
/** Groups of the signed-in person and, only of those in rupees, the balances. See DashboardStore. */
export interface Dashboard extends Balances {
  userId: number;
  userName: string;
  groupWiseSummary: GroupSummary[];
  /** Of every currency the person has a group in. Missing in an older API, like the next two */
  currencies?: CurrencyBalances[];
  /** What a new group can have, and what to start with */
  newGroupCurrencies?: string[];
  newGroupCurrency?: string;
}
export interface SplitMember {
  id: number;
  name: string;
  amount: number;
  isSelected: boolean;
  isPending: boolean;
  customAmount?: number;
}

export enum ExpenseCategory {
    Uncategorized = 0,
    Food = 1,
    Travel = 2,
    Utilities = 3,
    Entertainment = 4,
    Housing = 5,
    Healthcare = 6,
    Shopping = 7,
    Transportation = 8,
    Education = 9,
    Personal = 10,
    Other = 11,
}

/** Someone the signed-in person shares a group with */
export interface KnownPerson {
    name: string;
    email: string;
}
