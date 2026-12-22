# Recent activity ids (#203, FEED-2)

`GET /api/Dashboard/recent` builds the home feed from two sources in the user's groups and merges them:
- the latest 20 expenses (shown as "added")
- the latest 20 activity log rows (updates, deletes, settle-ups)

## Ids on every row (#203)

Each `RecentActivityDTO` now carries nullable `groupId` and `expenseId`, so clients can open the group or expense from the feed. The fields are additive, and older clients ignore them.

`expenseId` is null for:
- **settle-ups**, which have no expense
- **every log row of a deleted expense**: `activity_log.expense_id` has `ON DELETE SET NULL`, so deleting an expense clears the id on its log rows. The feed then shows the history but has nothing to open.

## Dedupe by ExpenseId (FEED-2)

An expense and its `AddExpense` log row describe the same event, so one of them is skipped.

- **Old rule:** skip an `AddExpense` log row when any "added" row in the feed has the same name and group. This hid a deleted expense's "added" entry whenever another expense in the group had the same name (two "Dinner" expenses, one deleted).
- **New rule:** skip an `AddExpense` log row only when its own `ExpenseId` is among the feed's expenses.

The new rule works because every `AddExpense` log row has been written with its `ExpenseId` since the initial commit. The id is cleared only when the expense is deleted. So a null id means a deleted expense, whose "added" entry is now kept. No time-window heuristic is needed.

```mermaid
flowchart LR
  E[latest 20 expenses] --> M[merge, newest first]
  L[latest 20 log rows] --> S{"AddExpense log whose<br/>ExpenseId is in the expenses?"}
  S -- yes --> X[skip: duplicate]
  S -- "no (other actions, or a deleted expense)" --> M
```

Tests emulate `SET NULL`, because the in-memory provider doesn't apply it to untracked rows.
