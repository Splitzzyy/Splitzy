# Architecture notes

Design docs explaining what was built and why. The READMEs keep only the essentials and link here.

- [Outage alerts](outage-alerts.md) (OPS-4, OPS-5): the in-cluster watchdog that emails users, and the GitHub owner alert. Covers the design choices, state machine, reliability, security model and limits.
- [Balance repair](balance-repair.md) (#200): why some groups' balances didn't net to zero, and the idempotent startup repair.
- [Recent activity ids](recent-activity.md) (#203, FEED-2): `groupId`/`expenseId` in the feed, and the ExpenseId-based dedupe.
