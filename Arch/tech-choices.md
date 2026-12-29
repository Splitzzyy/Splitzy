# Tech choices

What a developer should know before writing code here: which technology, which conventions, and what is deliberately not there. State of December 2026.

## At a glance

| Question | Answer |
|---|---|
| API style | REST-style JSON over HTTP. No GraphQL, no gRPC, no WebSockets |
| Backend | ASP.NET Core on .NET 10, one service (a monolith) |
| Database | PostgreSQL 17, through EF Core and Npgsql |
| Cache | None shared, **no Redis**. A little in the API's memory, see [Caching](#caching) |
| Queue | RabbitMQ 4, for emails and push notifications only |
| Paging | Cursor for feeds, optional limit and offset in two older endpoints, see [Paging](#paging) |
| Login | JWT access token and a rotating refresh token, see [Accounts and sessions](accounts-and-sessions.md) |
| Web app | Angular 20, standalone components, signals, Tailwind CSS 4. No server-side rendering |
| Hosting | Self-hosted k3s on two small machines at home, behind Cloudflare. No cloud region |
| Copies running | One each of the API, the web server, PostgreSQL and RabbitMQ. No autoscaling |
| Live updates | None. The web app loads again after its own changes; Android gets push notifications |

## API conventions

- **Routes:** `/api/<Controller>/...`. Older ones have the action in the name (`POST /api/Expense/AddExpense`), newer ones name the thing (`POST /api/Expense/{id}/restore`). Write new ones the second way, and leave the old ones: installed apps call them.
- **No version in the address.** Changes only add, and a feature that an older API would ignore is announced by `GET /api/Expense/capabilities`. An Android app that is too old gets `426`. See [Release](system-overview.md#release).
- **Signed in by default:** `Authorization: Bearer <access token>`. The user always comes from the token, never from the body.
- **Safe to retry:** send an `Idempotency-Key` with a write. See [Rules for every write](system-overview.md#rules-for-every-write).
- **Money** is a decimal number with two places, in rupees. `decimal` in C#, `numeric` in the database, never a floating point type. See [Expenses and balances](expenses-and-balances.md).
- **Swagger** lists every endpoint, except in production.

| Status | Means |
|---|---|
| `400` | The input is wrong |
| `401` | No valid session: refresh or log in |
| `403` | Signed in, but not allowed, such as not in the group |
| `404` | Not there |
| `409` | Clashes with the current state, or a repeat of a request that is still running |
| `422` | An `Idempotency-Key` was used again for a different request |
| `426` | The Android app is too old |
| `429` | Too many requests. Only for the rate limits: the Android app then stops all its requests for a minute, so a rule like "one reminder a day" answers `400` |

Error bodies aren't uniform: some endpoints answer with text, others with `{ "message" }`, and unhandled errors with problem details. Clients have to cope with all three.

## Backend code

- **Controllers use `SplitzyContext` directly.** There is no repository or mediator layer. Logic that several places need is in `Services/` and `Extensions/`.
- **EF Core, code first.** The API applies migrations at startup. Raw SQL only for what LINQ can't say, such as row locks, and always with parameters.
- **Reading:** `AsNoTracking()` and a `Select` of the needed columns. Don't load whole entities to show a name.
- **Writing:** a transaction with a row lock on the group (`SELECT ... FOR NO KEY UPDATE`). The isolation level is PostgreSQL's default, read committed. The group summary reads in a repeatable read transaction, so that its queries agree with each other.
- **Slow or unreliable work goes on the queue** (email, push), not into the request.

## Paging

| List | Kind | Size |
|---|---|---|
| `GET /api/Dashboard/recent` | Cursor: `next` of the last row goes back as `before` | `limit` 1 to 50, default 10 |
| `GET /api/Expense/{id}/history` | Cursor: the id of the last event goes back as `before`; `more` says whether there are older ones | 20 |
| `GET /api/Group/GetGroupOverview/{id}` | Optional `limit` and `offset`, for its expenses and payments | everything without them, else at most 200 |
| `GET /api/User/GetAllUsers` | Optional `limit` and `offset` | everything without them, else at most 200 |

The dashboard and the list of groups always answer everything.

- **Use a cursor for a new list.** With an offset, a new entry at the top shifts the rest, so a row shows up twice; and the database still reads everything it skips. How the feed's cursor works: [Recent activity](recent-activity.md#older-entries-288).
- **Sort by something unique at the end**, such as the id. Otherwise rows with the same time can change places between pages.
- **The web app loads a group completely**, without `limit`, and searches and adds up in the browser. So the answer grows with the group. This is the first place to look when a big group gets slow.

## Caching

| What | Where | How long |
|---|---|---|
| When a user's sessions were ended | API memory | 1 minute |
| Last reset or verification email per account | API memory | 2 minutes |
| Rate limit counters | API memory | 1 minute |
| Scripts and styles with a hash in their name | Browser, Cloudflare | 1 year; a new version has a new name |
| `index.html` | Nowhere: asked for every time | |
| Balances, groups, the feed | Not on the server. The web app keeps what it loaded while it is open | |

**Why no Redis:** nothing needs it yet. One API pod runs, so its memory is shared by all requests. Balances are stored ready to read instead of being added up from all expenses. And what must be right across pods is already in PostgreSQL: locks, idempotency keys, sessions.

**When a second API pod is added**, each pod has its own memory:
- rate limits count per pod, so the real limit is higher
- the pause between two emails counts per pod
- an ended session can be used on the other pod for up to a minute

Only the first needs fixing before it matters, and that is when a shared store such as Redis would earn its place.

## Latency

Every request goes client → Cloudflare's nearest location → tunnel → the machines at home. So the distance from Cloudflare to the server is part of every API request, and there is no copy elsewhere. Only scripts and styles come from Cloudflare's cache.

Measured on 2026-12-29 with `curl` from one client in India, 8 requests each, with a new connection every time:

| Request | Median | Slowest |
|---|---|---|
| `GET /api/AppVersion/android` (no database) | 120 ms | 143 ms |
| `GET /welcome` (the page from nginx) | 128 ms | 145 ms |

About 60 ms of that is opening the connection, which a browser does once. **This is a small sample, not a target.** Requests that use the database haven't been measured, there is no load test, and nobody has agreed on a limit.

What keeps it fast, so keep it that way:
- **Few round trips.** The dashboard and the group overview each answer everything for their page at once.
- **Small downloads.** Text is compressed, dialogs load when first opened, and the build fails above the size limit in `UI/angular.json`.
- **Indexes** on the foreign keys that lists filter by: group, user and expense. A new filter on a big table needs one too.
- **Short locks.** No email, push or other network call while a group is locked.

To find a slow query in development, use MiniProfiler. Every request's log line has its duration.

## Limits of the setup

- **One machine room.** If the power or the internet at home fails, Splitzy is down. Users and the owner are told, see [Outage alerts](outage-alerts.md).
- **One database**, with no replica. There is a backup job.
- **Memory limits per pod:** API 768 MB, PostgreSQL 1 GB, RabbitMQ 1 GB.
- **100 members per group.**

## Logs and health

- Serilog writes to the console, so `kubectl logs` shows it. In development also to `logs/`.
- Each request has a correlation id, in the answer (`X-Correlation-Id`) and in all its log lines. Start there with a bug report.
- `/health` checks the database. Only inside the cluster.
- Export to middleware.io is optional and off without its settings.

## Tests

| What | With |
|---|---|
| Backend | NUnit. Most run on EF's in-memory database |
| Backend, with locks and real SQL | NUnit against PostgreSQL 17, only with `SPLITZY_TEST_POSTGRES` set. The PR build sets it |
| Web app | Karma and Jasmine |
| End to end | Playwright, with the real API and PostgreSQL |

The in-memory database has no locks, constraints or raw SQL, so test anything about those against PostgreSQL. Commands: [backend](../backend/splitzy-dotnet/Readme.md), [web app](../UI/README.md).

## Not there, on purpose or not yet

Redis, GraphQL, WebSockets, microservices, server-side rendering, a second region, autoscaling, several currencies. Before adding one, write down here which problem it solves that the current setup can't.
