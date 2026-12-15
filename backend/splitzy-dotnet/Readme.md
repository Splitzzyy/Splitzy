# Splitzy API

ASP.NET Core API (.NET 10) behind the Splitzy web and Android apps: accounts, groups, expenses, balances, settlements and email notifications. Entity Framework Core with PostgreSQL; emails go through a RabbitMQ queue.

## Getting started

Prerequisites: [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned in `global.json`), PostgreSQL, RabbitMQ.

```bash
cd backend/splitzy-dotnet
dotnet run                          # applies pending migrations, then starts; Swagger at /swagger
dotnet test ../spllitzy-dotnet-tests
```

Migrations are applied at startup. To apply them by hand: `dotnet tool restore && dotnet ef database update`.

### Configuration

`appsettings.json` holds placeholders only; never commit real secrets. Put real values in an untracked `appsettings.Development.json` / `appsettings.Production.json` or in environment variables (`__` separates levels, e.g. `Postgres__ConnectionString`).

| Setting | Purpose |
|---|---|
| `Postgres:ConnectionString` | Database |
| `Jwt:Key`, `Jwt:Issuer`, `Jwt:Audience`, `Jwt:ExpiryMinutes` | Access tokens |
| `OtpJwt:Key`, `OtpJwt:ExpiryMinutes` | Password reset links |
| `Google:ClientId`, `Google:AndroidClientId` | Accepted audiences for Google Sign-In ID tokens (web, Android) |
| `Email:Address`, `Email:Token`, `Email:Host` (default `smtp.gmail.com`), `Email:Port` (587), `Email:Name` | SMTP sender |
| `MessagingService:HostName`, `Port`, `UserName`, `Password` | RabbitMQ |
| `MessagingService:MainQueue`, `RetryQueue`, `DeadLetterQueue` | Queue names; one retry queue `{RetryQueue}.{delay}ms` is declared per retry delay |
| `MessagingService:MaxRetryCount`, `RetryDelayTimeoutSeconds` | Retries per email; first delay in **milliseconds** (despite the name), doubled each retry, capped at 15 minutes |
| `App:FrontendBaseUrl` | Base of links in emails (verify email, reset password) |
| `App:AllowedOrigins` | CORS origins. Arrays merge by index across config files, so an override lists every origin |
| `AppVersion:AndroidMinimumVersionCode` | Mandatory Android update, see below; `0` = off |
| `MW:ApiKey`, `MW:TargetUrl`, `MW:ServiceName` | Optional middleware.io telemetry and log export |

**Mandatory Android update**: with `AppVersion:AndroidMinimumVersionCode` set to N, requests carrying `X-Android-Version-Code` below N get `426` and the app shows its update screen. Web and requests without the header are never blocked; `GET /api/AppVersion/android` stays reachable. Publish the release first. An invalid value (`"19.0"`, `-1`) turns the gate off and logs a warning at startup.

## Rules worth knowing

- **Email verification**: password signups verify their email before they can log in (`/api/Auth/verify-email`, `/api/Auth/resend-verification`).
- **Sessions**: login returns a short-lived access token and a 30-day refresh token. Web gets the refresh token as an HttpOnly cookie; mobile clients send `X-Platform: mobile` and get it in the body. `/api/Auth/refresh` rotates it; presenting a rotated token again (after a one-minute grace for concurrent refreshes) ends every session of the user. Password reset ends every session too.
- **Authorization**: group-scoped endpoints (expenses, settle-up, group overview/summary, add members, delete group) return `403` unless the caller is a member. Payers and split users must be members (`400` otherwise).
- **Amounts**: rounded to paise (half away from zero). Shares are adjusted by at most one paisa each so they add up to exactly the amount, which keeps every group's balances summing to zero. Maximum amount and balance: 99,999,999.99.
- **Multiple payers**: `AddExpense` / `UpdateExpense` accept an optional `payments` list (amounts add up to the expense amount; `paidByUserId` must be one of them). Without it, `paidByUserId` paid everything. Clients check `GET /api/Expense/capabilities` (`multiplePayers: true`) first.
- **Concurrency**: writes that change a group's balances or members lock that group's row for the transaction, so parallel requests apply one after another.
- **Idempotency**: write endpoints (add/update/delete expense, settle-up, create group, add members, delete group, reminders) accept an optional `Idempotency-Key` header (max 100 chars, per user, kept 24 hours).
  - The first request with a key runs; a repeat with the same key and payload gets the stored response with `Idempotent-Replayed: true`.
  - A repeat that arrives while the first is still running waits for it (up to 10 s, then `409`).
  - Reusing a key for a different request returns `422`.
  - Only 2xx responses are stored; a failed request releases its key so it can be retried.
- **Rate limits** (per minute): auth endpoints 100 per client IP, login/password reset/verification 5 per IP, refresh 30 per IP, everything else 60 per signed-in user.
- **Development only**: `api/email/*` (sends each email template directly, to test SMTP) and `POST /api/Auth/cleanup-refresh-tokens` return `404` outside the Development environment. A background service cleans up expired refresh tokens and idempotency keys every hour.

### Invited users (placeholder accounts)

Adding an email that has no account (`CreateGroup` or `AddUsersToGroup`) creates a **placeholder user**: a normal `users` row with `is_registered = false` and no password. It becomes a group member immediately, so expenses can be split with them.

- Placeholders cannot log in or reset a password.
- When the person signs up with that email, the same row is claimed, so every expense, split and balance is kept. It becomes registered once the email is verified; Google sign-in claims it immediately.
- Members in `GetGroupOverview` (and the `CreateGroup` / `AddUsersToGroup` responses) include `IsRegistered`, so clients can show a "Pending" badge.
- Emails are stored and compared in lowercase.

## API endpoints (selection)

Swagger (`/swagger`, everywhere except Production) lists every endpoint. To call protected ones there, log in, click **Authorize** and enter `Bearer <token>`.

### Authentication

- **POST** `/api/Auth/signup` – `{ "name": "Alice", "email": "alice@example.com", "password": "..." }` → `201`, sends a verification email.
- **POST** `/api/Auth/login` – `{ "email": "alice@example.com", "password": "..." }`
 ```json
 {
   "success": true,
   "message": "Login successful",
   "data": { "id": 1, "token": "<JWT_TOKEN>", "refreshToken": null }
 }
 ```
- **POST** `/api/Auth/google-login` – `{ "idToken": "<Google ID token>" }`, same response.
- **POST** `/api/Auth/refresh`, **POST** `/api/Auth/logout` – refresh token from the cookie, or `{ "refreshToken": "..." }` with `X-Platform: mobile`.
- **POST** `/api/Auth/forget-password` – `{ "email": "..." }`; always the same `200`. **POST** `/api/Auth/verify` – `{ "token": "...", "newPassword": "..." }` sets the new password.

### Groups

- **POST** `/api/Group/CreateGroup`
 ```json
 { "groupName": "Trip to Goa", "userEmails": ["bob@example.com", "new.friend@example.com"] }
 ```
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
- **GET** `/api/Group/GetAllGroupByUser`, **GET** `/api/Group/GetGroupOverview/{groupId}` – expenses, balances, settlements and members.
- **DELETE** `/api/Group/DeleteGroup/{groupId}` – only when all balances are settled.

### Expenses and settlements

- **POST** `/api/Expense/AddExpense`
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
  Split amounts must add up to `amount`. Optional: `"payments": [{ "userId": 2, "amount": 700 }, { "userId": 1, "amount": 500 }]`.
- **PUT** `/api/Expense/UpdateExpense` – same body plus `expenseId`; `groupId` must be the expense's group.
- **GET** `/api/Expense/{expenseId}`, **DELETE** `/api/Expense/DeleteExpense/{expenseId}`
- **POST** `/api/Settleup/settle-up` – `{ "groupId": 1, "paidByUserId": 1, "paidToUserId": 2, "amount": 600 }`; at most what the payer owes.

### Dashboard

- **GET** `/api/Dashboard/dashboard` – balances across groups, netted per person.
- **GET** `/api/Dashboard/recent` – the 10 latest activities.
- **POST** `/api/Dashboard/reminder` – `{ "owedUserId": 3, "owedToUserId": 1, "amount": 1 }`; the caller must be the person owed, and the email states the amount computed on the server.
- **GET** `/api/User/summary` – the caller's groups and total paid.

## Project structure

| Path | What |
|---|---|
| `Program.cs`, `Application/Startup.cs` | Logging (Serilog), services, middleware, rate limits |
| `Controllers/` | API endpoints |
| `DTO/` | Request and response shapes |
| `Models/` | Entities and `SplitzyContext` |
| `Migrations/` | EF Core migrations (applied at startup) |
| `Services/` | JWT, password hashing, debt simplification, RabbitMQ producer, SMTP |
| `Services/BackgroundServices/` | Email consumer (retries, dead-letter queue), hourly token cleanup |
| `Extensions/` | Settings classes, helpers (rounding, row locks), `[Idempotent]`, `[DevelopmentOnly]`, Android version gate |
| `Templates/` | Email templates (every interpolated value is HTML-encoded) |
| `Docs/BotIntegration.md` | Design notes for a possible AI assistant (not built) |
