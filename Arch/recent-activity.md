# Recent activity (#203, #281, #288, FEED-2)

`GET /api/Dashboard/recent` builds the feed from three sources in the user's groups and merges them, newest first:
- expenses (shown as "added")
- activity log rows (updates, deletes, members and so on, but not settle-ups)
- payments, from `settlements`

It reads one row more of each than the page has (`limit`, 1 to 50), to know whether there are older ones.

## Ids on every row (#203)

Each `RecentActivityDTO` now carries nullable `groupId` and `expenseId`, so clients can open the group or expense from the feed. The fields are additive, and older clients ignore them.

`expenseId` is null for:
- **settle-ups**, which have no expense. They have `settlementId` instead, and `recordedByName`, which is null for older payments.
- **every log row of a deleted expense**: `activity_log.expense_id` has `ON DELETE SET NULL`, so deleting an expense clears the id on its log rows. The feed then shows the history; only the "deleted" row can still open the expense, with `deletedExpenseId`.

Restoring an expense sets the id on those rows again, see [Expenses and balances](expenses-and-balances.md#history-delete-and-restore-281-282).

## Deleted groups

Of a deleted group the feed has one row for every member: the last `DeleteGroup`, for the 30 days in which the group can be restored.

- `groupId` is null, because installed apps open the group of a row. `deletedGroupId` has the id.
- `restoreUntil` (UTC) is only there for those who may restore it, see [Groups and invites](groups-and-invites.md#deleting-and-restoring-a-group).

After restoring, all rows of the group are back, with a `RestoreGroup` row on top.

## Edited expenses (#281)

- The "added" row shows the expense as it is **now**, because installed apps rely on that. Once it was edited, `original` has what it was like when it was added.
- An "updated" row has a short summary in `changes`: old and new name, total, category and day, whether payers or shares changed, and the first three people added or removed. `GET /api/Expense/{id}/history` has every value.
- For edits from before #281 the values weren't stored: `changes` is null, and `original` has only the name and the total.

## Older entries (#288)

The last row of an answer carries `next` when there is more. The client sends it back as `before`.

- **A position, not a page number.** The cursor is the time, the kind of row and its id. New entries at the top don't shift what comes after it, so nothing is shown twice or skipped.
- **All three sources use the same order:** time, then kind, then id. Rows without a time come last.
- **It grants nothing.** Membership is checked on every request, whatever the cursor says.
- **Opaque for clients:** its format can change. Anything the API didn't write is a `400`.
- **On the last row, not around the list:** the answer stays an array, as installed apps read it.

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
