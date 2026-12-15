# Beta environment

Beta runs the `beta` branch next to production on the k3s cluster, so changes can be tried on a copy of real data before they reach `main`.

| | Production | Beta |
|---|---|---|
| Branch | `main` | `beta` |
| URL | https://splitzy.aarshiv.in | https://splitzy-beta.aarshiv.in |
| Database | `splitzy` | `splitzy_beta` (a copy of production), login `splitzy_beta` |
| RabbitMQ queues | `splitzy-main-queue`, `splitzy-retry-queue`, `splitzy-dead-letter-queue` | `splitzy-beta.main-queue`, `splitzy-beta.retry-queue`, `splitzy-beta.dead-letter-queue`, user `splitzy_beta` |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Beta` (Swagger on, Development-only endpoints still off) |
| JWT keys | own | own: production tokens don't work on beta and vice versa |
| Email | sent | **disabled** (beta holds a copy of real users) |

## ⚠️ Rules that keep production safe

1. Beta's API settings must only ever name `Database=splitzy_beta` and queues starting with `splitzy-beta.`. The API applies migrations at startup, so a wrong database name would migrate production.
2. Keep email disabled in beta (e.g. `Email__Host=smtp.invalid`). With real SMTP settings, beta would email real users.
3. The `splitzy_beta` database login has no rights on production tables, and the `splitzy_beta` RabbitMQ user can only use `splitzy-beta.*` queues. Don't widen either.
4. Beta uses its own JWT keys (`Jwt__Key`, `OtpJwt__Key`).

In beta, failed emails (`Name or service not known` and similar) are expected; they end up in `splitzy-beta.dead-letter-queue`.

## How to test

### A. Deployment checks (after every deploy)

- `GET /health` on the beta API answers `Healthy` (it also checks PostgreSQL).
- Beta is on the newest migration: `SELECT max("MigrationId") FROM "__EFMigrationsHistory";` on `splitzy_beta`.
- The beta queues exist and `splitzy-beta.main-queue` has one consumer.
- No `[ERR]` / `[FTL]` lines in the API log (a `Failed executing DbCommand` at startup on a brand-new database is normal).
- Production is untouched: same migration as before on `splitzy`.

### B. Data checks (run on `splitzy_beta` after testing; every query should return no rows)

```sql
-- balances in every group must add up to zero
SELECT group_id, sum(net_balance) FROM group_balances GROUP BY group_id HAVING sum(net_balance) <> 0;
-- nobody is a member of the same group twice
SELECT group_id, user_id, count(*) FROM group_members GROUP BY 1, 2 HAVING count(*) > 1;
-- no duplicate emails ignoring case
SELECT lower(email), count(*) FROM users GROUP BY 1 HAVING count(*) > 1;
-- every expense has payer rows adding up to its amount (legacy expenses with amount <= 0 excepted)
SELECT e.expense_id FROM expenses e LEFT JOIN expense_payers p USING (expense_id)
WHERE e.amount > 0 GROUP BY e.expense_id, e.amount HAVING coalesce(sum(p.paid_amount), 0) <> e.amount;
```

### C. Functional checklist (in the browser at https://splitzy-beta.aarshiv.in)

Use a second browser or a private window for the "other user". Since email is off, verification links come from the database:

```sql
SELECT u.email, 'https://splitzy-beta.aarshiv.in/verify-email?token=' || v.token
FROM email_verifications v JOIN users u USING (user_id) WHERE NOT v.is_used ORDER BY v.id DESC LIMIT 5;
```

| # | Do | Expect |
|---|---|---|
| 1 | Log in with your normal account | Same groups, expenses and balances as production at the time of the copy |
| 2 | Add a member with an email that has no account | Added straight away, shown as pending |
| 3 | Add an expense split with that invited member | Saved; balances update for everyone |
| 4 | Add a member using an existing user's email in different case (e.g. `Bob@Example.com`) | The existing user is added, no duplicate account |
| 5 | Sign up with the invited email from step 2, then try to log in | "Please verify your email before logging in" |
| 6 | Open the verification link (query above), log in | Same account: the group and the expense from step 3 are there, with the right amount owed |
| 7 | Sign up again with that email | "Email already exists" |
| 8 | As a user who is not in the group, open `/swagger`, authorize, call `GET /api/Group/GetGroupOverview/{groupId}` | `403` |
| 9 | Add an expense with several payers; split ₹100 equally between 3 | Shares 33.34 / 33.33 / 33.33; balances still add up to zero |
| 10 | Settle up and double-click the button | Only one settlement recorded; a payment larger than the debt is rejected |
| 11 | Edit an expense, then delete it | Balances follow the edit and return to before when deleted |
| 12 | Delete a group with unsettled balances, then a settled one | First is refused, second is deleted |
| 13 | Google sign-in with an invited Gmail address | Logs in as the invited account with its group data |
| 14 | Stay logged in past the access token's lifetime, with two tabs open | Still logged in in both tabs |
| 15 | Run the data checks (B) | No rows |

If the beta hostname ever changes: add it to the Cloudflare tunnel, to `App:AllowedOrigins` and to the Google OAuth client's *Authorized JavaScript origins*. Open beta over HTTPS: the refresh cookie is `Secure`.

## Refresh beta data from production

Stop the beta API, then recreate `splitzy_beta` from a dump of `splitzy` (`pg_dump -Fc splitzy | pg_restore -d splitzy_beta --no-owner --role=splitzy_beta`; `pg_dump` only reads, production keeps working). Start the beta API again: it re-applies beta's newer migrations to the fresh copy.

## Promote beta to production

1. Back up production: `pg_dump -Fc splitzy > splitzy_pre_release.dump`.
2. Open a pull request from `beta` to `main`. List every issue it closes (`Closes #N`): those keywords in PRs into `beta` don't close issues. CI builds and tests it.
3. Merge. The push to `main` runs **Build and Deploy**: the API rolls out first (its migrations run on startup), then the UI.
4. After the deploy, run the deployment and data checks against production (`splitzy`).
