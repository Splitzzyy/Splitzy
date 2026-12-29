# System overview

Splitzy is one API, one database and two clients: the web app in this repository, and an Android app in a repository of its own.

## Parts

```mermaid
flowchart LR
  web([Web app<br/>in the browser]) --> cf[Cloudflare]
  android([Android app]) --> cf
  cf --> tunnel[cloudflared]

  subgraph cluster [k3s]
    subgraph s [ns splitzy]
      tunnel --> ui[splitzy-ui<br/>nginx: web files, /api proxy]
      ui -- "/api/*" --> api[splitzy-api<br/>ASP.NET Core]
      wd[splitzy-watchdog<br/>CronJob]
    end
    subgraph d [ns database]
      pg[(PostgreSQL)]
    end
    subgraph m [ns messaging]
      mq[[RabbitMQ]]
    end
    api --> pg
    api -- "queue, consume" --> mq
    wd --> api
    wd --> pg
    wd --> mq
  end

  api -- emails --> smtp[SMTP]
  api -- push --> fcm[Firebase Cloud Messaging]
  api -- "check sign-in tokens" --> google[Google]
```

| Part | Job | Code |
|---|---|---|
| Web app | Angular 20, standalone components, Tailwind CSS 4 | [`UI/`](../UI/README.md) |
| `splitzy-ui` | nginx: serves the web app, forwards `/api/*` | `UI/nginx.conf` |
| `splitzy-api` | ASP.NET Core on .NET 10, EF Core. It also sends the queued emails and push notifications | [`backend/splitzy-dotnet/`](../backend/splitzy-dotnet/Readme.md) |
| PostgreSQL | All data. The API migrates it at startup | [Data model](data-model.md) |
| RabbitMQ | Email and push queues, with retries | [Notifications](notifications.md) |
| `splitzy-watchdog` | Tells users and the owner about outages | [Outage alerts](outage-alerts.md) |

**One domain for the site and the API.** nginx forwards `/api/*`, so the web app, the Android app and the links in emails share an address. `/health` isn't forwarded: it queries the database and has no rate limit.

## The path of a request

The order in `Startup.Configure` matters:

1. **Forwarded headers.** Takes the client's IP from `X-Forwarded-For`, only when the request comes from a private network. Rate limits and logs use this address.
2. **Exception handler.** Anything unhandled becomes a 500 without internals.
3. **Correlation id.** Accepts a short, plain `X-Correlation-Id` or makes one. It is in the answer and in every log line of the request.
4. **Android version gate.** An outdated app gets `426` before anything else, so it shows its update screen instead of a login error.
5. **CORS, authentication, authorization.** A token of an ended session is refused here, see [Accounts and sessions](accounts-and-sessions.md).
6. **Request log.** After authentication, so it knows the user id.
7. **Rate limits**, then the controller.

| Rate limit | Counted per | Per minute | Used for |
|---|---|---|---|
| `login` | IP | 5 | login, sign-up, reset, verification, changing the password, deleting the account |
| `refresh` | IP | 30 | token refresh |
| `global` | IP | 100 | the other auth endpoints, the minimum Android version |
| `per-user` | user, else IP | 60 | everything else |

They are counted in the memory of each API pod.

## Rules for every write

- **Lock the group first.** Every write that changes an existing group, its balances or its members takes a row lock on the group for its transaction, then reads what it needs. So changes to one group run one after another, across all API pods. Membership is checked before the lock, so outsiders can't hold up a group, and again under it.
- **Lock order:** groups by ascending id, then the user. Account deletion needs both.
- **Safe to retry.** Write endpoints on groups, expenses and payments accept an `Idempotency-Key`. The first request runs, and a repeat gets the stored answer. The key is claimed in its own transaction, before the action. Only successful answers are stored; anything else releases the key.
- **Queue after the commit.** Emails and push notifications are best effort: a broker failure is logged and doesn't undo a change that was saved. The exception is a reminder, which *is* the email, so it fails.

## In the background

Every API pod runs these:

| Service | Does |
|---|---|
| `EmailConsumer` | Sends queued emails |
| `PushConsumer` | Sends queued push notifications, only with `Push:Enabled` |
| `RefreshTokenBackgroundCleanupService` | Hourly: deletes expired sessions, and idempotency keys older than 24 hours |

At startup, before it serves requests, the API applies migrations (a failure stops it), gives expenses without payer rows one, and runs the [balance repair](balance-repair.md). The last two aren't fatal: the next start tries again.

## Release

```
feature/fix branch ──PR──▶ beta ──PR (promotion)──▶ main ──▶ production
```

A push to `main` builds the images that changed and rolls them out: **the API first, the web app after it is healthy**. So a new web app never talks to an older API that would silently ignore new fields. If a rollout fails, it is rolled back.

During a rollout, and with installed Android apps always, old and new versions run side by side. So:

- **API changes only add.** New fields are optional, and existing ones keep their meaning. A new *kind* of something can be a break too: installed apps drop a push type they don't know, so deleting an expense is sent as `ExpenseUpdated` with an extra field.
- **Ask before using something new.** `GET /api/Expense/capabilities` says what the server supports. Without it, an older API would ignore several payers and save one.
- **Migrations must suit the version before**, which still runs while they are applied, and after a rollback.

## Rolling back

Roll back the code and leave the database as it is: older versions ignore newer columns.

- Never run the `Down` of `AddExpenseHistory` or `AddExpenseDateAndNote`: it deletes the history, dates and notes for good.
- An API older than #286 that deletes or restores an expense loses its date and note. Avoid both after such a rollback.
- Once people have logged in, a version older than the salted password hashes (#179) can't read their passwords.
