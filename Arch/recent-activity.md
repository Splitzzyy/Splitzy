# Recent activity ids (#203, FEED-2)

`GET /api/Dashboard/recent` builds the feed from three sources in the user's groups and merges them, newest first:
- expenses (shown as "added")
- activity log rows (updates, deletes, members and so on, but not settle-ups)
- payments, from `settlements`

It reads one row more of each than the page has (`limit`, 1 to 50), to know whether there are older ones.

## Ids on every row (#203)

Each `RecentActivityDTO` now carries nullable `groupId` and `expenseId`, so clients can open the group or expense from the feed. The fields are additive, and older clients ignore them.

`expenseId` is null for:
- **settle-ups**, which have no expense
- **every log row of a deleted expense**: `activity_log.expense_id` has `ON DELETE SET NULL`, so deleting an expense clears the id on its log rows. The feed then shows the history; only the "deleted" row can still open the expense, with `deletedExpenseId`.

## Dedupe by ExpenseId (FEED-2)

An expense and its `AddExpense` log row describe the same event, so one of them is skipped.

- **Old rule:** skip an `AddExpense` log row when any "added" row in the feed has the same name and group. This hid a deleted expense's "added" entry whenever another expense in the group had the same name (two "Dinner" expenses, one deleted).
- **New rule:** skip an `AddExpense` log row only when it still has its `ExpenseId`: that expense has a row of its own, on this page or another one.

The new rule works because every `AddExpense` log row has been written with its `ExpenseId` since the initial commit. The id is cleared only when the expense is deleted. So a null id means a deleted expense, whose "added" entry is now kept. No time-window heuristic is needed.

```mermaid
flowchart LR
  E[expenses] --> M[merge, newest first]
  P[payments] --> M
  L[log rows without settle-ups] --> S{"AddExpense log<br/>with an ExpenseId?"}
  S -- yes --> X[skip: duplicate]
  S -- "no (other actions, or a deleted expense)" --> M
```

Tests emulate `SET NULL`, because the in-memory provider doesn't apply it to untracked rows.
