# Balance repair (#200)

## Problem

Some groups' stored balances (`group_balances`) didn't add up to zero. For example, one side owed 30.00 in total while the other was owed 30.01. Every write path today is zero-sum: a randomized test runs 300 adds, edits, deletes and settlements and checks the sum after each step. So the residual is legacy data, written before #186 reached production (2026-12-15). A group with such a residual can never be deleted: there's a paisa nobody can settle.

## Causes of the legacy drift

1. **Shares that missed the amount by rounding.** Older APIs accepted shares off by up to a paisa each, for example 100 / 3 saved as 33.33 × 3 = 99.99. They still credited the payer the full amount, so the group drifted by 0.01. This is exactly the reported shape.
2. **Applied values different from stored values.** Older code applied unrounded client amounts to the balances, then rounded each balance. For custom inputs with more than 2 decimals, the stored splits differ from what was applied.
3. **Expenses older than `group_balances`.** These were created before 2026-01-05 and never backfilled.

## Why only cause 1 is repaired

- **Cause 1** is visible in the rows: an expense's splits don't sum to its amount. It can be fixed exactly by handing out the missing paise the way `Helper.AllocateSplits` does today, and moving the same paise in the balances.
- **Causes 2 and 3** leave no trace in the expense rows. Repairing them would mean recomputing all balances from history, which moves money wherever history and stored balances disagree. That was rejected.

The fix was chosen after a read-only production check.

## The repair

`Helper.RepairSplitRemainders` runs at API startup, after the payer backfill. It isn't fatal: a failure is logged, and the next start continues.

```mermaid
flowchart TD
  A[Startup] --> B["1 query: expenses whose splits don't sum to the amount<br/>(GROUP BY / HAVING)"]
  B --> C{next expense?}
  C -- no --> Z[done: number repaired]
  C -- yes --> D[ChangeTracker.Clear]
  D --> E[begin transaction, lock the group]
  E --> F{re-read: still mismatched?}
  F -- no --> C
  F -- yes --> G{AllocateSplits fits?}
  G -- "no: off by more than rounding" --> H[log a warning, skip] --> C
  G -- yes --> I["move each member's paise in group_balances,<br/>rewrite the splits"] --> J[commit] --> C
```

- **Idempotent:** a repaired expense no longer matches the query, so later starts find nothing.
- **Group lock:** the same lock as the expense endpoints. Each expense is re-read after the lock, because a live pod may have changed it meanwhile.
- **One expense per transaction:** a failure part-way leaves the rest for the next start.
- **ChangeTracker.Clear before each expense:** found in review. Balances tracked from an earlier expense aren't refreshed by a later query, so saving could overwrite a balance a live pod wrote in between, a lost update. The test `Repair_KeepsBalanceWrittenMeanwhileByAnotherPod` fails without the clear.

## Verification in production (2026-12-18, read-only)

All three checks returned 0 rows:
1. Groups whose balances don't sum to zero.
2. Expenses whose splits don't sum to the amount.
3. Ledger check: payers − splits + settlements compared with `group_balances` (full join), across all pairs. This showed no cause-2 or cause-3 drift left either.
