<img width="3584" height="1184" alt="splitzy_github_banner_exact_logo" src="https://github.com/user-attachments/assets/9840e40d-797b-4d51-9924-34f2fcc803ee" />

## Overview

Splitzy is an expense sharing app for friends, roommates and trips: add shared expenses to a group, see who owes whom, and settle up.

- Web app: https://splitzy.aarshiv.in (this repository)
- Android app: [Splitzzyy/splitzy-android-app](https://github.com/Splitzzyy/splitzy-android-app) (separate repository, same API)

## Features

- **Groups**: create groups and add people by email
- **Invite by email**: people without an account become members right away; when they sign up with that email they keep every expense and balance
- **Expenses**: split equally or by exact amounts, with one or several payers; amounts are kept exact to the paisa
- **Balances**: per group and across groups, with debts simplified
- **Settle up**: record payments between members
- **Reminders**: email a reminder to someone who owes you
- **Receipt scanning** (web): reads the total and merchant from a receipt photo, in the browser (tesseract.js)
- **Export** (web): download a group's expenses as CSV
- **Activity feed** and a monthly spending chart per group
- **Sign-in**: email and password (with email verification) or Google

## Repository layout

| Path | What |
|---|---|
| [`backend/splitzy-dotnet`](backend/splitzy-dotnet) | ASP.NET Core API (.NET 10, EF Core, PostgreSQL, RabbitMQ). Setup, configuration and API notes in its [README](backend/splitzy-dotnet/Readme.md) |
| [`backend/spllitzy-dotnet-tests`](backend/spllitzy-dotnet-tests) | NUnit tests for the API |
| [`UI`](UI) | Angular 20 web app, served by nginx, which also forwards `/api/*` to the API. See its [README](UI/README.md) |
| [`.github/workflows`](.github/workflows) | CI and deployment |
| [`BETA.md`](BETA.md) | Beta environment: rules, test checklist, promotion to production |

## Technology

| Part | Stack |
|---|---|
| API | ASP.NET Core (.NET 10), Entity Framework Core 10 + Npgsql, Swagger (not in production) |
| Database | PostgreSQL; migrations run when the API starts |
| Email | RabbitMQ queue with retries and a dead-letter queue, sent over SMTP (MailKit) |
| Auth | JWT access tokens, rotating refresh tokens (HttpOnly cookie on web, body on mobile), Google Sign-In |
| Web | Angular 20 (standalone components), Tailwind CSS 4, TypeScript 5.8 |
| Hosting | k3s cluster behind a Cloudflare Tunnel; images on Docker Hub |
| CI/CD | GitHub Actions |

## Running locally

Prerequisites: .NET 10 SDK, Node.js 20, PostgreSQL, RabbitMQ.

```bash
# API: configure Postgres, JWT keys, RabbitMQ and SMTP first (see backend README)
cd backend/splitzy-dotnet
dotnet run                                  # Swagger at /swagger

# Tests
dotnet test ../spllitzy-dotnet-tests

# Web app
cd ../../UI
npm install
npm start                                   # http://localhost:4200
npx ng test --watch=false --browsers=ChromeHeadless
```

The web app calls the API at `apiBaseUrl` in `UI/src/environments/environment.ts`.

## Security

- Passwords hashed with PBKDF2 (ASP.NET Core `PasswordHasher`); older SHA-256 hashes are upgraded on login
- Refresh tokens are stored hashed, rotated on every use, and reuse of a rotated token ends all of the user's sessions
- Single-use password reset links; email verification before password login
- Group data is only visible to group members; rate limits per client IP and per user
- Idempotency keys on write endpoints, so retried requests are not applied twice

## Branching

All work merges into `beta` first. Only `beta` can be merged into `main`: the PR Build check fails for any other source branch. `main` deploys to production, so `beta` is tested in the [beta environment](BETA.md) before it is promoted.

```
feature/fix branch ──PR──▶ beta ──PR (after testing)──▶ main ──▶ production
```

## CI/CD

| Workflow | Trigger | What it does |
|---|---|---|
| **PR Build Validation** (`pr-build.yml`) | Pull requests to `main` and `beta` | Branch policy (only `beta` → `main`); backend build and tests when `backend/` changed; UI build when `UI/` changed |
| **Build and Deploy** (`build_and_deploy.yml`) | Push to `main`, or manual (`all` / `api` / `ui`) | Builds the changed images on the self-hosted runner `splitzy-build`, pushes them to Docker Hub (`rghvgrv/splitzy-api`, `rghvgrv/splitzy-ui`, tagged with the commit), then the runner `splitzy-deploy` runs `kubectl set image` in namespace `splitzy`. The API rolls out first (it applies migrations before it reports healthy), the UI after it; a failed rollout is undone |
| **Dependabot Manual Trigger** (`dependabot-manual.yml`) | Manual | Asks Dependabot to recreate or rebase its open PRs |

Dependabot checks GitHub Actions, NuGet (`/backend`) and npm (`/UI`) weekly.

## Production

- `splitzy-ui`: nginx serving the Angular app and forwarding `/api/*` to the API; the site, the Android app and email links all use `splitzy.aarshiv.in`
- `splitzy-api`: the ASP.NET Core API; `/health` (checks PostgreSQL) and Swagger are not reachable from outside
- PostgreSQL and RabbitMQ in the cluster, reachable only by the API

API settings (connection strings, keys, SMTP, `App:FrontendBaseUrl`, `AppVersion:AndroidMinimumVersionCode`) are described in the [backend README](backend/splitzy-dotnet/Readme.md#configuration).

## Support

Issues and bugs: [GitHub Issues](https://github.com/Splitzzyy/Splitzy/issues)

## License

MIT, see [LICENSE](LICENSE).
