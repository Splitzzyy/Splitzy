# Expenses and balances

Code: `ExpenseController`, `SettleupController`, `Extensions/Helper.cs`, `Services/ExpenseSimplifier.cs`, `Models/ExpenseSnapshot.cs`.

## The idea

Each member of a group has one stored number, `group_balances.net_balance`. Positive: they get money back. Negative: they owe.

| Event | Change |
|---|---|
| Expense added | each payer `+ what they paid`, each person sharing it `− their share` |
| Expense deleted | the same, reversed |
| Expense edited | the old one reversed and the new one applied, in one step |
| Expense restored | applied again, from its snapshot |
| Payment recorded | payer `+ amount`, receiver `− amount` |
| Payment taken back | the same, reversed |

Every row adds up to zero, so the group always does too. That is the invariant to protect: if a group drifts by a paisa, nobody can settle it and it can't be deleted (this happened, see [Balance repair](balance-repair.md)).

## Currency (#328)

Each group has one currency, `groups.currency`, and every amount in it is in that currency. There are no exchange rates.

- **Currencies are never added together.** Inside a group nothing can go wrong. Everything that sums over groups does it per currency: the totals on Home, settling with a person, and reminders. Riya can owe you ₹500 while you owe her $20, and neither changes the other.
- **It can change until the first expense or payment**, by whoever can rename the group. Deleted expenses count too: restoring ₹500 must not bring back $500. The change takes the group lock, like every write of money.
- **An expense can say which currency it means** (`currency` in `AddExpense`). If the group has another one by now, the answer is `409` with `CURRENCY_CHANGED`. The web app always sends it.
- **Older clients** know only rupees. The old fields of the dashboard therefore count only groups in rupees; `currencies` has all. A request to settle or remind without a currency means rupees. In a group with another currency an old Android app would still show ₹, so raise `AppVersion:AndroidMinimumVersionCode` before other currencies are allowed.
- **Which currencies a new group can have** is the setting `Currencies`. Groups that have one keep it when it is taken off the list. Only currencies with two decimals are known (`Extensions/Currency.cs`), because all rounding is to two.

## Writing an expense

```mermaid
sequenceDiagram
  participant C as Client
  participant A as API
  participant D as PostgreSQL
  participant Q as RabbitMQ
  C->>A: AddExpense + Idempotency-Key
  A->>D: caller in the group? (no lock yet)
  A->>D: begin, lock the group
  A->>D: read the members again
  A->>A: check payers and shares, hand out paise
  A->>D: balances, expense, shares, payers, log with snapshot
  A->>D: commit
  A->>Q: push event (best effort)
  A-->>C: expenseId
```

**Shares** are amounts, never percentages: the client works them out and the API stores them. The API rounds each to paise, and hands out what is left one paisa at a time, largest shares first (`Helper.AllocateSplits`). Shares that are off by more than rounding explains are refused with `Split total mismatch`.

For an equal split, the web app decides who gets the extra paise. It rotates with the amount, so it isn't always the same person (#280).

**Payers** (#187) can be several. Their amounts must match the total exactly: there is no rounding to hand out. An edit without `payments` of an expense that has several payers gets a `409`, because an older client would silently turn it into one payer.

**People who left** block edits, deletes and restores of expenses they were part of. Otherwise they would get a balance in a group they can't open. Adding them back lifts it. For a deleted account it is permanent.

## Who pays whom

`ExpenseSimplifier` turns the balances into transfers: the largest debtor pays the largest creditor, and so on until everyone is at zero. This gives few transfers, not always the fewest possible.

- Nothing is stored. The dashboard and the group page both compute it, with members sorted by id, so equal amounts are paired the same way in both.
- The dashboard nets a person's transfers across the groups of each currency and lists the part of each group. A payment always belongs to one group; settling with a person records one in each (below).

## Settling up

A payment goes from someone who owes to someone who is owed, and is at most the smaller of the two balances. Two people who record the same payment at once: the second is refused, because the group lock makes it see the first.

Any member can take a payment back (`DELETE /api/Settleup/{id}`). The web app offers this as **Undo** right after recording, and later in the details of the payment, which open from Activity, Home and the group page.

Any member can record a payment, also between two others, so `settlements.recorded_by` keeps who did, and the details show it. It is null for payments from before it was stored, and for those that an older API writes.

### With a person, in all groups (#305)

You owe Riya 500 in *Flat*, and she owes you 200 in *Goa*. Home says that you owe her 300. `POST /api/Settleup/settle-person` records that one payment of 300 as what it settles: you to Riya 500 in *Flat*, Riya to you 200 in *Goa*. So each group still adds up to zero, and Activity shows a row per group. It is always about the groups of one currency.

- **All groups or none.** They are locked together, in the order of their ids, so two requests can't wait for each other.
- **Only the full net.** For a part it wouldn't be clear which group it reduces. A part can still be paid in one group.
- **The amount is what the person saw.** The debts are worked out again under the locks, with the same code as the dashboard (`ExpenseSimplifier.DebtsWithEachPerson`). If the net or its direction is another one now, nothing is recorded and the answer is `409` with `BALANCE_CHANGED` and the current debts. Clients show those and ask again; they never send the new amount by themselves.
- **A group they come to share while the request is running** isn't part of it. The person hadn't seen it, and its debt stays on Home.
- **Only the two people** can do it. The other one gets one push with the net. It has no group, so muting a group doesn't stop it.
- **Undo** (`settle-person/undo`) takes the list of payments, which must be between the same two people, and takes back all of them or none. A payment in a group that the caller isn't in is answered like one that doesn't exist (`404`), as for a single payment.

People whose debts cancel out to exactly 0 aren't listed on Home, so they settle group by group.

In a group of five or more, the two can owe each other something again right after a full payment, in one group or in all. The transfers are worked out anew from the balances, and may pair them again. Nobody owes more in total because of that.

## Date and note (#286)

- `expense_date` is when it was paid, `created_at` when it was entered. The group page, monthly spending and the CSV go by the first, Activity by the second. Balances don't depend on either.
- Days before 2000 are refused as typing mistakes, and so are future ones. "Today" is that of UTC+14, so nobody is refused their own.
- The note is for the members of the group. Keep it out of logs and push notifications. The history says only that it was added, changed or removed.

## History, delete and restore (#281, #282)

Every add, edit, delete and restore writes a row to `activity_log` with a JSON **snapshot** of the expense in `details`. For a deletion it is the state before. An edit also has the old and new value of whatever changed.

- **Ids only, no names.** Names are looked up when it is read, so nothing has to be cleaned up when someone deletes their account.
- **Versioned.** A snapshot that the running code doesn't understand is shown as an event without details, never guessed.
- **`expense_ref` keeps the expense's id** after the foreign key `expense_id` is cleared by the deletion.
- **The note is only in the snapshot of a deletion**, to restore it. Restoring removes it from there, so that a note somebody removes later is really gone.

```mermaid
stateDiagram-v2
  [*] --> Live: add
  Live --> Live: edit
  Live --> Deleted: delete (balances reversed, rows removed)
  Deleted --> Live: restore (same id, balances applied again)
```

**Why the row is deleted for real:** with a `deleted_at` column, every query over expenses would have to leave out deleted ones, and one that forgets gives wrong totals (#272). With the copy in the log, no other query needs to know.

Limits: any member may restore, without a time limit. An expense deleted before #281 has no snapshot and can't be restored.

## Limits

- An expense or a balance: at most 99,999,999.99 in any currency
- Name 255 characters, note 500
- No conversion, and no several currencies in one group.
