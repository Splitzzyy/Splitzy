# Splitzy .NET Backend

Splitzy is a group expense management API built with ASP.NET Core (.NET 10) and Entity Framework Core, using PostgreSQL as the database. It supports JWT and Google authentication, groups, expenses, settlements, and email and push notifications.

This file is the reference: setup, settings, rules and endpoints. How it works and why: [`Arch/`](../../Arch/README.md).

---

## Features

- **Authentication**: Email/password signup with email verification, Google sign-in, JWT access tokens with refresh tokens.
- **Group Management**: Create groups and add people by email, including people who have not signed up yet (see [Invited users](#invited-users-placeholder-accounts)).
- **Expense Tracking**: Add, update, delete and restore expenses split by exact amounts between group members, with one or several payers, a date and a note. Every change is kept in the expense's history.
- **Settlement**: Record payments between members and take them back; balances are kept per group.
- **Notifications**: Emails and Android push notifications, sent asynchronously through RabbitMQ (`EmailConsumer`, `PushConsumer`).
- **Swagger API Documentation**: Interactive API testing with JWT support.

---

## Technologies Used

- ASP.NET Core (.NET 10)
- Entity Framework Core 10 + Npgsql (PostgreSQL)
- RabbitMQ (email and push queues)
- JWT Authentication
- Swagger (OpenAPI)
- NUnit + Moq (tests)

---

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned in `global.json`)
- [PostgreSQL](https://www.postgresql.org/download/)
- [RabbitMQ](https://www.rabbitmq.com/) for emails and push notifications

### Setup

The quickest way, with a ready settings file: [Contributing](../../CONTRIBUTING.md#run-it-on-your-computer). In detail:

1. **Clone the repository**
```
git clone https://github.com/Splitzzyy/Splitzy.git
cd Splitzy/backend/splitzy-dotnet
```

2. **Configure settings** (environment variables or a local, untracked settings file; never commit real secrets)
   - `Postgres:ConnectionString`
   - `Jwt:Key`, `Jwt:Issuer`, `Jwt:Audience`, `Jwt:ExpiryMinutes`
   - `OtpJwt:Key` (outside Development both keys must be different and at least 32 bytes, or the API does not start)
   - `InviteLinks:Key` (optional): the secret group invite links are made with, e.g. from `openssl rand -base64 48`. Outside Development it must be at least 32 bytes and differ from the two keys above, or the API does not start. Without it the links are made with `Jwt:Key` and the API logs a warning. Changing the key in use replaces a group's link the next time a member opens it.
   - `MessagingService:*` (RabbitMQ host, port, credentials and queue names)
   - `Email:Address`, `Email:Token` (SMTP sender), `Email:Host`, `Email:Port` (default Gmail, 587), `Email:UserName` (optional: the SMTP login if it is not the address, e.g. `resend`), `Email:Name` (sender name, default `Splitzy`), and `Google:ClientId`
   - `OtpJwt:ExpiryMinutes`: how long a password reset link works
   - `LOG_FILE` (optional): also write the log to this file, a new one each day. Development does it by itself, in `logs/`
   - `Push:*` (optional, push notifications to the Android app through Firebase Cloud Messaging): `Push:Enabled` (default `false`), `Push:ProjectId` (Firebase project id) and `Push:CredentialsFile` (path of the Firebase service account key; a secret, mount it). When enabled, startup fails unless the project id is set and the key file exists.
   - `Google:AndroidClientId` (optional): also accept Google sign-in tokens issued to the Android app
   - `MW:ApiKey`, `MW:TargetUrl`, `MW:ServiceName` (optional): middleware.io telemetry and log export. Before you switch it on, the privacy page (`UI/src/app/splitz/legal/privacy.component.html`) has to name middleware.io: the logs have the user id, IP address, browser and path of each request.
   - `AppVersion:AndroidMinimumVersionCode` (default `0`, off): mandatory Android update. Requests whose `X-Android-Version-Code` is below it get `426` and the app shows its update screen; web and requests without the header are unaffected. Publish the matching release first. An invalid value turns the gate off and logs a warning at startup.
   - `Currencies` (default empty: only INR): what a new group can have besides INR, like `USD,EUR`. Known are USD, EUR, GBP, AED, THB and SGD; others are ignored with a warning at startup. It is read for each request. Android apps without currencies show every amount in rupees, so first publish the app that has them and raise `AppVersion:AndroidMinimumVersionCode`.
   - Set the frontend URLs under `App`: `FrontendBaseUrl` (used for links in emails) and `AllowedOrigins` (CORS: other sites whose pages may call the API as the signed-in user, so only ones you control). They can also be set with environment variables, e.g. `App__FrontendBaseUrl=https://splitzy.example.com` and `App__AllowedOrigins__0=https://splitzy.example.com`. Note that arrays merge by index across config files, so an override file should list every origin.

   Environment variables use `__` as the separator, e.g. `Postgres__ConnectionString`.

3. **Run the application**
```
dotnet run
```
   It runs as Development on `http://localhost:5068` (`Properties/launchSettings.json`). The published app runs as Production unless `ASPNETCORE_ENVIRONMENT` says otherwise: no Swagger, and `appsettings.Development.json` isn't read.

   Pending EF Core migrations are applied automatically at startup. To apply them manually:
```
dotnet tool restore
dotnet ef database update
```

4. **Access Swagger UI**
- Navigate to `/swagger` in your browser for interactive API documentation, everywhere except in production.

5. **Run the tests**
```
dotnet test ../spllitzy-dotnet-tests
```
   The integration tests (`PostgresTests`) are ignored unless `SPLITZY_TEST_POSTGRES` holds a connection string of a PostgreSQL superuser; each run creates and drops its own database. CI always runs them. Locally:
```bash
docker run -d --rm --name splitzy-test-pg -e POSTGRES_PASSWORD=test -p 127.0.0.1:55432:5432 postgres:17-alpine
SPLITZY_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Username=postgres;Password=test" dotnet test ../spllitzy-dotnet-tests
```

---

## Invited users (placeholder accounts)

Adding an email that has no account (`CreateGroup` or `AddUsersToGroup`) creates a **placeholder user**: a normal `users` row with `is_registered = false` and no password. The placeholder becomes a group member immediately, so expenses can be split with them and they appear in the group.

- Placeholders cannot log in or reset a password.
- When the person signs up with that email, the same row is claimed, so every expense, split and balance recorded for them is kept. It becomes registered once the email is verified. Google sign-in claims it immediately.
- Members in `GetGroupOverview` (and `CreateGroup` / `AddUsersToGroup` responses) include `IsRegistered`, so clients can show a "Pending" badge.
- Emails are stored and compared in lowercase.

## Rules worth knowing

- **Email verification**: password signups must verify their email before they can log in (`POST /api/Auth/verify-email` with `{ "token": "..." }`, `POST /api/Auth/resend-verification` with `{ "email": "..." }`). Both still accept the value in the query string (`GET` for `verify-email`) for older app versions; don't use that in new code, it ends up in proxy logs.
- **Authorization**: group-scoped endpoints (expenses, settle-up, group overview/summary, add members, rename or delete group) return `403` unless the caller is a member of the group. Payer and split users must be group members (`400` otherwise). Only the group's creator can rename (`PUT /api/Group/{id}/name`) or delete it (`403` with a message otherwise); groups older than `groups.created_by_user_id` have no known creator, so any member can. `canRename` and `canDelete` in `GetGroupOverview` tell which applies to the caller.
- **Concurrency**: writes that change a group's balances or members lock that group's row for the duration of the transaction, so parallel requests apply one after another.
- **Idempotency**: write endpoints (add/update/delete/restore expense, settle-up and taking it back, create, rename, delete or restore group, add or remove members, join or leave a group, reminders) accept an optional `Idempotency-Key` header (max 100 chars, scoped per user, kept 24 hours).
  - The first request with a key runs; repeats with the same key and payload get the stored response with `Idempotent-Replayed: true` instead of running again.
  - A repeat that arrives while the first is still running waits for it (up to 10 s, then `409`).
  - Reusing a key for a different request returns `422`.
  - Only successful (2xx) responses are stored; a rejected or failed request releases its key, so it can be retried.
  - Requests without the header behave as before. Clients opt in by sending a key and reusing it when they resend the same request.
- **Push notifications** (when `Push:Enabled`): after the change is saved, the API queues an event on RabbitMQ (the email queues of `MessagingService` with a `.push` suffix, same retries and dead-letter queue as emails), and a consumer on every replica sends it through FCM. RabbitMQ hands each event to one replica, so it is sent once; a retry goes only to the devices whose delivery failed.
  - Events: an expense added, changed, deleted or restored (to everyone on it, before or after the change), a settle-up (to both parties; one with the net for `settle-person`), being added to a group (to added users with an account) and a payment reminder (to the person who owes). Never to the person who did it.
  - Recipients' settings and group mutes are checked when the event is sent; former members of the group get nothing.
  - Messages are FCM data messages with `eventId`, `type`, `userId`, `title`, `body` and, where they apply, `groupId` and `expenseId`. A deleted or restored expense has the type `ExpenseUpdated`; a deleted one has `deletedExpenseId` instead of `expenseId`. `eventId` is the same on every delivery, so the app can collapse a notification delivered twice.
  - A password change or reset, a detected refresh-token reuse and deleting the account end every session: that deletes the user's devices and records when (`users.sessions_revoked_at`). Every endpoint answers `401` to an access token issued before that, at once on the replica that ended the session and within a minute on others (the time is cached); registering a device is refused at once, so an ended session can't start receiving notifications again. Access tokens carry `iat` for this.
  - What the app must do: register on sign-in and whenever the token changes, call `DELETE` before signing out, show a notification only if its `userId` is the signed-in user (a phone can stay registered when it signed out offline), and collapse notifications with the same `eventId`.
  - Registering a token takes it over from any account that had it (one row per token, for account switches on a shared phone). FCM tokens are never returned by the API.

---

## API Endpoints (selection)

### Authentication

- **POST** `/api/Auth/signup` – `{ "name": "Alice", "email": "alice@example.com", "password": "..." }` → `201`, sends a verification email.
- **POST** `/api/Auth/login` – `{ "email": "alice@example.com", "password": "..." }`
- Response:
 ```json
 {
   "success": true,
   "message": "Login successful",
   "data": { "id": 1, "token": "<JWT_TOKEN>", "refreshToken": null }
 }
 ```
  Mobile clients send `X-Platform: mobile` to receive the refresh token in the body, and must send it in the body of `/api/Auth/refresh`; web clients get it as an HTTP-only cookie.
- **POST** `/api/Auth/google-login` – `{ "idToken": "..." }`, the ID token from Google → the same answer as login. Creates the account if there is none.
- **POST** `/api/Auth/refresh` – a new access token and refresh token. Each refresh token works once, see [Accounts and sessions](../../Arch/accounts-and-sessions.md#refresh-and-reuse).
- **POST** `/api/Auth/logout` – ends this session. Mobile clients send `{ "refreshToken": "..." }`.
- **POST** `/api/Auth/forget-password` – `{ "email": "..." }` → always the same answer. Sends a link if there is an account.
- **POST** `/api/Auth/verify` – `{ "token": "...", "newPassword": "..." }`, with the token from that link. Password: 8 to 128 characters. Ends every session.
- **GET** `/api/AppVersion/android` – `{ "minimumVersionCode": 0 }`, the oldest Android version the API accepts. No login needed.

### Health

For uptime monitors, with `GET` or `HEAD` and without a login. `200` with `Healthy`, or `503` with `Unhealthy`; the reason is only in the log.

- `/api/health` – the API and its database.
- `/api/health/queues` – RabbitMQ answers, and no email or push notification waits in a dead-letter queue. The answer can be a minute old.

### Profile

Refusals are `{ "success": false, "message": "..." }`, also for an invalid body.

- **GET** `/api/User/me` → `{ "userId": 1, "name": "Alice", "email": "alice@example.com", "createdAt": "2026-01-01T10:00:00Z", "hasPassword": true }`. `hasPassword` is `false` for accounts made with Google that never set a password (except those made between #188 and this endpoint, which can't be told apart).
- **PUT** `/api/User/me` – `{ "name": "Alice B" }` → the same object.
- **POST** `/api/User/change-password` – `{ "currentPassword": "...", "newPassword": "..." }` → a new session, like login. Every other session ends and all push devices are removed, so the app must register its device again. Wrong password: `400`.
- **POST** `/api/User/delete-account` – `{ "password": "..." }`, or `{ "confirmEmail": "..." }` for an account without a password. `409` with `groups: [{ groupId, name }]` while a balance is open.
  - The `users` row stays, as "Deleted user" with the email `deleted-<id>@deleted.invalid` and no password, so expenses, settlements and other people's balances don't change. Such an email can't be signed up with or invited. The old email can sign up again as a new account.
  - The user leaves every group. Groups they created pass to the longest-standing registered member; without one the group has no creator, so any member can delete it or manage its invite link and nobody can remove members. Groups with nobody else in them are erased at once. All of this includes deleted groups that can still be restored.
  - Expenses the user was part of can't be changed or deleted any more.

### Group Management

- **POST** `/api/Group/CreateGroup`
- Request:
 ```json
 {
   "groupName": "Trip to Goa",
   "userEmails": ["bob@example.com", "new.friend@example.com"]
 }
 ```
- Response:
 ```json
 {
   "groupId": 1,
   "name": "Trip to Goa",
   "members": [
     { "userId": 1, "name": "Alice", "email": "alice@example.com", "isRegistered": true },
     { "userId": 2, "name": "Bob", "email": "bob@example.com", "isRegistered": true },
     { "userId": 3, "name": "new.friend", "email": "new.friend@example.com", "isRegistered": false }
   ]
 }
 ```

- **POST** `/api/Group/AddUsersToGroup/{groupId}` – `{ "userEmails": ["..."] }`. Unknown emails are invited as placeholders and listed in `invitedEmails`.
- **GET** `/api/Group/GetGroupOverview/{groupId}` – expenses, balances, settlements and members. `debts` lists the transfers that settle the group (`fromUserId` pays `toUserId`), the same as on the dashboard and independent of paging; an expense's `yourShare` is the caller's split, 0 when they aren't part of it.
- **DELETE** `/api/Group/DeleteGroup/{groupId}` – only when all balances are settled. Hides the group for everyone; it is erased after 30 days.
- **POST** `/api/Group/{groupId}/restore` – brings a deleted group back within 30 days, for those who may delete it (`403` for other members) → `{ groupName, restored }`; `restored: false` when it wasn't deleted. `404 GROUP_NOT_FOUND` once it is too late, and for everyone else.

Older reads, not used by the web app:

- **GET** `/api/Group/GetAllGroupByUser` – id, name and join date of the caller's groups.
- **GET** `/api/Group/GetGroupSummary/{groupId}` – names, expenses and payments of a group.
- **GET** `/api/User/summary` – the caller's groups and what they paid in total.
- **GET** `/api/User/GetAllUsers` – the people the caller shares a group with.

Invite links, joining and leaving (#236). Refusals are `{ "success": false, "code", "message" }`; a token that isn't 22 base64url characters gets a plain validation 400.

- **POST** `/api/Group/{groupId}/invite-link` – any member: `{ enabled, url, token, expiresAt, canManage }`. A link works for 7 days (`expiresAt`, UTC). Creates the first link and replaces an expired one; asking again doesn't extend it. `enabled: false` after a disable, with `url`, `token` and `expiresAt` null.
- **POST** `/api/Group/{groupId}/invite-link/reset` – new link for 7 days, the old one stops working. Creator only (any member if the group has no recorded creator).
- **DELETE** `/api/Group/{groupId}/invite-link` – turns the link off. Same people as reset.
- **POST** `/api/Group/join/preview` – `{ "token" }` → `{ groupName, creatorFirstName, memberCount, alreadyMember, groupId }`
- **POST** `/api/Group/join` – `{ "token" }` → `{ groupId, groupName, alreadyMember }`. At most 100 members per group.
- **POST** `/api/Group/{groupId}/leave` – only with a settled balance; not the creator, not the last member.
- **DELETE** `/api/Group/{groupId}/members/{userId}` – creator only, only with a settled balance.

An expense that includes someone who left can't be changed or deleted until they are back in the group.

### Expense Management

- **POST** `/api/Expense/AddExpense`
- Request:
 ```json
 {
   "groupId": 1,
   "name": "Dinner",
   "amount": 1200,
   "paidByUserId": 2,
   "category": 0,
   "splitDetails": [
     { "userId": 1, "amount": 600 },
     { "userId": 2, "amount": 600 }
   ]
 }
 ```
  Split amounts must add up to `amount`. `category`: 0 none, 1 food, 2 travel, 3 utilities, 4 entertainment, 5 housing, 6 healthcare, 7 shopping, 8 transportation, 9 education, 10 personal, 11 other. Optional:
  - `payments`: `[{ "userId", "amount" }]`, for several payers. They must add up to exactly `amount`, and `paidByUserId` must be one of them. Without it, `paidByUserId` paid everything.
  - `expenseDate`: the day it was paid, `"2026-12-24"`. From 2000 on, not in the future. Without it, the day it is entered, in India.
  - `note`: at most 500 characters. Everyone in the group can read it.
- **PUT** `/api/Expense/UpdateExpense` – same body plus `expenseId`; `groupId` must be the expense's group. Without `expenseDate` or `note` they stay as they are; an empty `note` removes it. `409` without `payments` when the expense has several payers.
- **DELETE** `/api/Expense/DeleteExpense/{expenseId}`
- **POST** `/api/Expense/{expenseId}/restore` – brings a deleted expense back under its id, for any member: `{ message, expenseId, restored }`. `restored: false` when it is there already. `404` when it was deleted before the history existed (#281), `400` while someone in it isn't in the group.
- **GET** `/api/Expense/{expenseId}` – one expense with payers, shares, date, note and who added it. `404` for a deleted one.
- **GET** `/api/Expense/{expenseId}/deleted` – a deleted expense as it was, plus `deletedAt` and `deletedBy`.
- **GET** `/api/Expense/{expenseId}/history` – `{ events, more }`, 20 at a time, newest first; send the id of the last one as `before` for older ones. `type` is `added`, `updated`, `deleted` or `restored`. `details` and `changes` are null for events from before their values were stored.
- **GET** `/api/Expense/capabilities` – `{ "multiplePayers": true, "expenseDateAndNote": true }`. Ask it before sending `payments`, `expenseDate` or `note`: an older API ignores them.
- **POST** `/api/Settleup/settle-up` – `{ "groupId": 1, "paidByUserId": 1, "paidToUserId": 2, "amount": 600 }` → `{ success, message, amount, settlementId }`
- **POST** `/api/Settleup/settle-person` – `{ "paidByUserId": 1, "paidToUserId": 2, "amount": 300 }` → `{ success, message, amount, settlementIds }`. Settles everything between the caller and one person, in all groups they share, or nothing. `amount` is the full net that the dashboard shows.
  - `409` when that isn't the net any more: `{ success, code: "BALANCE_CHANGED", message, balance, groups: [{ groupId, groupName, amount }] }` with the current debts, below 0 where the caller owes. `403` unless the caller is one of the two.
- **POST** `/api/Settleup/settle-person/undo` – `{ "settlementIds": [7, 8] }`: takes back all of these payments or none, by the rules of the next one. `400` unless they are all between the same two people.
- **DELETE** `/api/Settleup/{settlementId}` – takes a payment back: both balances are as if it was never recorded. Any member can; `404` once it is gone and for anyone who isn't in its group, so that nobody can find out which ids exist. `400` while the payer or receiver isn't in the group.

### Dashboard and activity

- **GET** `/api/Dashboard/dashboard` – the caller's balances: in total, per person across groups (`oweTo`, `owedFrom`, each with the part of every group) and per group.
- **POST** `/api/Dashboard/reminder` – `{ "owedUserId": 2, "owedToUserId": 1, "amount": 600 }`. The caller must be `owedToUserId`. The API works out the amount itself; the one sent only has to be above 0. `400` when nothing is owed, or within 24 hours of the last reminder to this person.

- **GET** `/api/Dashboard/recent?limit=10` – newest first, `limit` 1 to 50 (default 10). Payments (`action: "settleup"`) carry `settlementId` and `paidToName`; rows with an expense carry `expenseId`, `category` and `yourShare`. When there are older entries, the last row carries `next`: send it back unchanged as `before` (`?limit=10&before=<next>`) to get them. It is opaque text whose format can change; any other `before` is a `400`. Entries without a time come last. Of a deleted group there is one row, `logType: "DeleteGroup"`: `groupId` is null, `deletedGroupId` has the id, and `restoreUntil` (UTC) is there for those who may restore it.

### Notifications

- **PUT** `/api/Notifications/devices/{installationId}` – `{ "token": "<FCM registration token>" }`. Registers this app installation (a GUID the app keeps) for the caller, or updates its token. An installation or token registered by another account before now belongs to the caller. `401` when the access token was issued before the user's sessions were ended (sign in again); `409` when another account registered the same installation or token at the same moment (retry).
- **DELETE** `/api/Notifications/devices/{installationId}` – stop notifications to this installation (call it before signing out).
- **GET** `/api/Notifications/settings` – `{ "expenses": true, "settlements": true, "groups": true, "reminders": true, "mutedGroupIds": [] }`; everything is on until changed.
- **PUT** `/api/Notifications/settings` – same body; `mutedGroupIds` is ignored.
- **PUT** `/api/Notifications/groups/{groupId}/mute` – `{ "muted": true }`; `404` unless the caller is a member.

---

## Authentication in Swagger

1. Login via `/api/Auth/login` to get your JWT token.
2. Click the **Authorize** button in Swagger UI.
3. Enter your token as:
```
Bearer <your_token>
```
4. Now you can access protected endpoints.

---

## Project Structure

- `Controllers/` - API endpoints
- `Models/` - Entity models and `SplitzyContext`
- `DTO/` - Data transfer objects
- `Migrations/` - EF Core migrations (applied at startup)
- `Services/` - JWT, sessions, hashing, expense simplification, RabbitMQ producer/consumers, push, queue health check
- `Extensions/` - Balance and split maths, locks, idempotency, Android version gate, settings
- `Templates/` - Email templates
- `Application/Startup.cs` - Service and middleware configuration
- `Program.cs` - Entry point
