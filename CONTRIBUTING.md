# Contributing

Thanks for helping. This page takes you from a fresh clone to a merged pull request.

Found a security problem? Don't open an issue, see [SECURITY.md](SECURITY.md).

## Run it on your computer

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download), [Node.js](https://nodejs.org/) 20 or newer, and Docker.

**1. Database and queue**

```bash
docker run -d --name splitzy-db -e POSTGRES_PASSWORD=dev -e POSTGRES_DB=splitzy -p 127.0.0.1:55433:5432 postgres:17-alpine
docker run -d --name splitzy-mq -p 127.0.0.1:55672:5672 rabbitmq:4-alpine
```

**2. Settings.** Create `backend/splitzy-dotnet/appsettings.Development.json`. Git ignores it. Never put real passwords or keys in a file that git tracks.

```json
{
  "Postgres": { "ConnectionString": "Host=127.0.0.1;Port=55433;Database=splitzy;Username=postgres;Password=dev" },
  "Jwt": { "Key": "local-development-only-access-token-key" },
  "OtpJwt": { "Key": "local-development-only-reset-token-key" },
  "MessagingService": {
    "HostName": "127.0.0.1", "Port": 55672, "UserName": "guest", "Password": "guest",
    "MainQueue": "email", "RetryQueue": "email.retry", "DeadLetterQueue": "email.dead"
  },
  "Email": { "Host": "localhost" },
  "App": { "FrontendBaseUrl": "http://localhost:4200" }
}
```

**3. API.** It creates the tables when it starts.

```bash
cd backend/splitzy-dotnet
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5068 dotnet run
```

In PowerShell, set the two variables first: `$env:ASPNETCORE_ENVIRONMENT = "Development"; $env:ASPNETCORE_URLS = "http://localhost:5068"`. Without the first one the API runs as Production and ignores your settings file.

Check: <http://localhost:5068/health> says `Healthy`, and <http://localhost:5068/swagger> lists the endpoints.

**4. Web app.**

> [!WARNING]
> `npm start` uses the **live** API unless you change it: whatever you add or delete is real. Set `apiBaseUrl` in `UI/src/environments/environment.ts` to `http://localhost:5068` first, and don't commit that change.

```bash
cd UI
npm ci
npm start        # http://localhost:4200
```

**5. An account.** Sign up in the web app. No email is sent with these settings, so confirm the address yourself:

```bash
docker exec splitzy-db psql -U postgres -d splitzy -c "UPDATE users SET is_email_verified = true WHERE email = 'you@example.com'"
```

| Problem | Reason |
|---|---|
| `Jwt:Key and OtpJwt:Key must both be set` | `ASPNETCORE_ENVIRONMENT` isn't `Development` |
| `429` at login | At most 5 tries a minute, also on your computer |
| Google sign-in fails | It needs a client id of your own in `Google:ClientId` and in `environment.ts` |

To start over with an empty database: `docker rm -f splitzy-db`, then step 1.

## Make a change

1. Look for an [issue](https://github.com/Splitzzyy/Splitzy/issues), or open one for anything bigger than a small fix.
2. Branch from `beta`.
3. Read the [architecture doc](Arch/README.md) of the part you change. It says what must stay true.
4. Write a test that fails without your change.
5. Update the docs in the same pull request.

| If you | Then also |
|---|---|
| add or change an endpoint | keep old clients working: [API conventions](Arch/tech-choices.md#api-conventions). Add it to the [backend README](backend/splitzy-dotnet/Readme.md), and to `environment.ts` and `environment.e2e.ts` if the web app calls it |
| touch balances, shares or payments | lock the group, and keep its sum at zero: [Expenses and balances](Arch/expenses-and-balances.md) |
| change a table | add a migration, see below |
| store something new about people, or send it somewhere | update the privacy page, and what [deleting an account](Arch/accounts-and-sessions.md#deleting-an-account) removes |
| add a page or a component | use the existing [parts and colors](UI/docs/ui-parts.md), and check both themes, a phone width and the keyboard |

### Migrations

```bash
cd backend/splitzy-dotnet
dotnet tool restore
dotnet ef migrations add AddSomething
```

- The version before must still work with the new tables: [Release](Arch/system-overview.md#release).
- Never edit or delete a migration that is on `beta` or `main`. Add another one.
- Test it against PostgreSQL. The in-memory database of the unit tests skips migrations.

## Test

```bash
dotnet test backend/spllitzy-dotnet-tests                       # from the root
cd UI && npx ng test --watch=false --browsers=ChromeHeadless
```

The tests that need PostgreSQL are skipped without `SPLITZY_TEST_POSTGRES`: [how to run them](backend/splitzy-dotnet/Readme.md#getting-started). End-to-end tests: [UI README](UI/README.md#end-to-end-tests).

## Open a pull request

- Target `beta`. Only `beta` goes to `main`, and `main` is production.
- Say what changes for users, why, and how you tested it. Add screenshots for changes people can see.
- All checks have to pass. Don't skip or delete a test to get there.
- Look through your diff for passwords, keys, tokens and addresses of real people. This repository is public.
