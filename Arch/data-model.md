# Data model

PostgreSQL, through EF Core. The source of truth is `Models/SplitzyContext.cs` and `Migrations/` in the backend.

## Money

```mermaid
erDiagram
  groups ||--o{ expenses : has
  groups ||--o{ settlements : has
  groups ||--o{ group_balances : has
  expenses ||--o{ expense_splits : "shared by"
  expenses ||--o{ expense_payers : "paid by"
  expenses |o--o{ activity_log : about

  groups {
    int group_id PK
    varchar name
    varchar currency "INR, USD, ..."
    int created_by_user_id FK "null: unknown"
    timestamp deleted_at "null: not deleted"
  }
  expenses {
    int expense_id PK
    int group_id FK
    numeric amount
    int paid_by_user_id FK "primary payer"
    int expense_category
    timestamp created_at "when entered"
    date expense_date "when paid, or null"
    varchar note
  }
  expense_splits {
    int expense_id FK
    int user_id FK
    numeric owed_amount
  }
  expense_payers {
    int expense_id PK
    int user_id PK
    numeric paid_amount "above 0"
  }
  settlements {
    int id PK
    int paid_by FK
    int paid_to FK
    int recorded_by FK "null: not known"
    numeric amount
  }
  group_balances {
    int group_id PK
    int user_id PK
    numeric net_balance "plus: gets money"
  }
  activity_log {
    int id PK
    int user_id FK "who did it"
    varchar action_type
    int expense_id FK "null once deleted"
    int expense_ref "stays"
    jsonb details "snapshot"
  }
```

Every `user_id`, `paid_by`, `paid_to` and `recorded_by` refers to `users`. `activity_log` also has the `group_id`.

## People and groups

```mermaid
erDiagram
  users ||--o{ group_members : "is in"
  groups ||--o{ group_members : has
  groups ||--o| group_invite_links : has

  users {
    int user_id PK
    varchar email UK "lowercase"
    text password_hash "or a marker: no password"
    bool is_registered
    bool is_email_verified
    timestamp sessions_revoked_at
  }
  groups {
    int group_id PK
    varchar name
    varchar currency "INR, USD, ..."
    int created_by_user_id FK "null: unknown"
  }
  group_members {
    int group_id FK
    int user_id FK
    bool notifications_muted
  }
  group_invite_links {
    int group_id PK
    uuid link_id
    varchar token_hash UK
    timestamp expires_at
    timestamp disabled_at
  }
```

These belong to one user and go with their account:

| Table | Holds |
|---|---|
| `refresh_tokens` | sessions, as hashes |
| `email_verifications` | links to verify an address |
| `push_devices` | Android installations that get push notifications |
| `notification_settings` | which kinds they want |
| `idempotency_keys` | stored answers for retries, and the last reminder per person. Kept 24 hours |

`group_invites` holds email invites from before placeholder users existed. New invites don't use it.

## Rules the database keeps

- One account per email, whatever its case (`users_email_key`, `users_email_lower_key`).
- One membership per person and group.
- One invite link per group. A reset overwrites the row, so old tokens match nothing.
- Money is `numeric(10,2)`: at most 99,999,999.99, also for a balance. The API refuses a change that would go past it.

## Rules the code keeps

- **The balances of a group add up to zero.** `group_balances` is stored, not computed when read, so every write that touches money must move both sides. See [Expenses and balances](expenses-and-balances.md).
- **`expenses.paid_by_user_id` is one of the payers.** `expense_payers` has everyone who paid. The column stays for older clients and API versions.
- **`expenses.split_per`** is a JSON copy of the shares. `expense_splits` is what counts.

## Times

- `created_at` columns are UTC, some without a time zone. The API sends those without a `Z`, so a client must not read them as local time.
- `expense_date` is a day without a time. Null means the day of `created_at` in India (UTC+5:30), which is `Expense.DayOf` in C# and the same rule in the group overview's query. So older rows didn't need a backfill.

## What a delete takes with it

| Deleted | Goes with it | Stays |
|---|---|---|
| Group | nothing for 30 days: it is hidden (`deleted_at`) and can be [restored](groups-and-invites.md#deleting-and-restoring-a-group). Then everything in it, including history and deleted expenses | the people |
| Expense | its shares and payers | its rows in `activity_log`: `expense_id` becomes null, `expense_ref` keeps the id |
| Account | sessions, devices, settings, memberships, balances (all zero) | the `users` row as "Deleted user", so other people's expenses and payments still add up |

**Never prune `activity_log`** without keeping the latest `DeleteExpense` row of each expense: it is the only copy of a deleted expense, and restoring needs it.
