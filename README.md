<img width="3584" height="1184" alt="splitzy_github_banner_exact_logo" src="https://github.com/user-attachments/assets/9840e40d-797b-4d51-9924-34f2fcc803ee" />


## Overview

Splitzy is a modern expense sharing platform that simplifies splitting bills and managing shared expenses with friends, roommates, and groups. Whether you're sharing dinner costs, splitting rent, or managing group travel expenses, Splitzy makes it easy to track who owes what and settle up seamlessly.

## Free here, paid elsewhere

Splitzy has no premium plan. These are often part of a paid one in other apps:

| Feature | Web | Android |
|---|---|---|
| As many expenses a day as you like | ✅ | ✅ |
| No ads | ✅ | ✅ |
| Search a group's expenses by name or person | ✅ (also by amount) | ✅ |
| Spending graph | ✅ | ✅ |
| Receipt scan: the text is read on the phone, the picture isn't sent to our server | – | ✅ |

Not there yet: currency conversion (rupees only), splitting a receipt item by item, and a default split per group.

## Features

- **👥 Group Management**: Create and manage expense groups with multiple participants
- **✉️ Invite by Email**: Add friends who haven't signed up yet; they can be part of expenses right away and keep everything when they join
- **🔗 Invite by Link**: Share a link to a group; anyone who has it can join after signing in, for 7 days. Members can leave once they are settled up
- **💸 Easy Expense Tracking**: Add expenses with a category, a date and a note, split equally or by amount, paid by one or several people
- **🏷️ Smart Categorisation**: Type "dinner" and the expense is filed under Food; you can always change it
- **🔀 Smart Simplify**: Debts inside a group become fewer payments, by default
- **🧮 In the Android app**: A calculator in the expense form, and splits by percentage
- **📊 Smart Calculations**: Automatic calculation of who owes whom and how much, exact to the paisa
- **🕘 History and Restore**: See who changed what in an expense, and bring back a deleted one
- **💳 Settlement Tracking**: Record payments, in full or in part, and undo a mistake
- **📈 Spending Overview**: What a group spends per month and category, and your share of it
- **📱 Responsive Design**: Made for desktop and phone browsers, in light and dark
- **🔐 Secure Authentication**: Email and password or Google sign-in. Change your password or delete your account at any time
- **📤 Export**: Download a group's expenses as a CSV file that opens in Excel
- **🔔 Reminders**: Remind someone who owes you, by email and push notification, at most once a day
- **📧 Notifications**: Emails when you are added to a group or reminded, and push notifications on Android for new, changed, deleted or restored expenses, settle-ups, being added to a group and reminders (each kind and each group can be muted)

## Technology Stack

| Component | Version | Details |
|-----------|---------|---------|
| **Backend** | .NET 10 (SDK 10.0.100+) | ASP.NET Core Web API |
| **Frontend** | Angular 20 | Standalone Components, Tailwind CSS 4 |
| **Database** | PostgreSQL | Relational DBMS, through EF Core |
| **Messaging** | RabbitMQ | Email and push queues |
| **TypeScript** | 5.8 | Type Safety |
| **Node.js** | 20+ | Build & Runtime |
| **Authentication** | JWT, Google sign-in | Short access tokens, rotating refresh tokens |
| **Containerization** | Docker, k3s | Deployment & Orchestration |
| **CI/CD** | GitHub Actions | Automated Pipelines |

## Getting Started

Use it at [splitzy.aarshiv.in](https://splitzy.aarshiv.in). To run it on your computer, follow [Contributing](CONTRIBUTING.md#run-it-on-your-computer): a database and a queue in Docker, the API and the web app.

## Architecture

```mermaid
flowchart LR
  clients([Web app, Android app]) --> cf[Cloudflare Tunnel]
  cf --> ui[splitzy-ui<br/>nginx]
  ui -- "/api/*" --> api[splitzy-api<br/>ASP.NET Core]
  api --> pg[(PostgreSQL)]
  api <--> mq[[RabbitMQ]]
  api --> out[Email, push notifications]
```

- **Backend:** a REST API on ASP.NET Core 10 with EF Core. It applies migrations at startup and sends queued emails and push notifications in the background
- **Web app:** Angular 20 with standalone components and Tailwind CSS
- **Balances** are stored per person and group and always add up to zero. Every change to a group runs under a lock on that group

How it works and why, in [`Arch/`](Arch/README.md):

| Topic | Doc |
|---|---|
| Parts, requests, releases, rolling back | [System overview](Arch/system-overview.md) |
| API style, database, paging, caching, latency, hosting | [Tech choices](Arch/tech-choices.md) |
| Way in, ports, network policies, timeouts | [Networking](Arch/networking.md) |
| Tables and what a delete takes with it | [Data model](Arch/data-model.md) |
| Shares, payers, settling up, history, restore | [Expenses and balances](Arch/expenses-and-balances.md) |
| Permissions, invites, leaving | [Groups and invites](Arch/groups-and-invites.md) |
| Login, sessions, account deletion | [Accounts and sessions](Arch/accounts-and-sessions.md) |
| Emails, push, queues | [Notifications](Arch/notifications.md) |
| Pages, state, errors, design | [Web app](Arch/web-app.md) |

More there: the activity feed, outage alerts and the balance repair.

## Branching

All work merges into `beta` first. Only `beta` can be merged into `main`: the PR Build check fails for any other source branch. `main` deploys to production, so `beta` collects and tests the changes (every PR runs the build and tests) before it is promoted.

```
feature/fix branch ──PR──▶ beta ──PR (promotion)──▶ main ──▶ production
```

## CI/CD Pipelines

| Pipeline | Trigger | Purpose |
|----------|---------|---------|
| **PR Build** (`pr-build.yml`) | Pull requests to `main` and `beta` | Branch policy (only `beta` → `main`), build and tests of backend and UI, end-to-end tests |
| **Build and Deploy** (`build_and_deploy.yml`) | Push to `main` (production) or `beta` ([beta environment](deploy/k8s/beta.md)), manual | Builds changed images on a self-hosted runner in the cluster, pushes them to Docker Hub and rolls them out with `kubectl set image` (rolled back if the rollout fails) |
| **Uptime** (`uptime.yml`) | Every 5 minutes, manual | Owner-only outage alert from GitHub (see [outage alerts](deploy/k8s/README.md)) |
| **Dependabot Manual Trigger** (`dependabot-manual.yml`) | Manual | Asks Dependabot to rebase or recreate its open pull requests |

## Security

- HTTPS for all traffic from browsers and apps, through Cloudflare
- Passwords are stored as salted PBKDF2 hashes; refresh tokens and invite links only as hashes
- A refresh token works once. Using an old copy ends all sessions of the account
- Email verification for accounts with a password
- Rate limits on every API endpoint, strict ones on login and password reset
- Every change to an expense is recorded: who, when, and the old and new values (of a note only that it changed)

Details: [Accounts and sessions](Arch/accounts-and-sessions.md). What is stored about people: the [privacy page](https://splitzy.aarshiv.in/privacy).

## Deployment

A self-hosted k3s cluster, reached through a Cloudflare Tunnel: Cloudflare → `cloudflared` → `splitzy-ui` (nginx) → `splitzy-api`. Each namespace denies ingress by default and admits only the callers it needs. Details: [Networking](Arch/networking.md).

- `splitzy`: `splitzy-ui` (nginx serving the Angular app and forwarding `/api/*` to the API), `splitzy-api` (ASP.NET Core API), `cloudflared`
- `database`: PostgreSQL (StatefulSet)
- `messaging`: RabbitMQ (StatefulSet)
- `splitzy-beta`: the [beta environment](deploy/k8s/beta.md), with its own UI, API, database and queues

Self-hosted GitHub Actions runners in the cluster build the images and roll them out (see CI/CD above).

**Outage alerts:** a watchdog CronJob emails verified users when Splitzy has been down for 5 minutes and again when it is back, and a GitHub workflow alerts the owner if the whole setup is unreachable. The watchdog can also tell the owner when RabbitMQ is down or an email failed for good. Details, apply steps and the test procedure: [`deploy/k8s/README.md`](deploy/k8s/README.md).

### Beta
- `beta` is the integration and test branch that every PR targets. Merging into it deploys to the [beta environment](deploy/k8s/beta.md)
- Promotion is a `beta` → `main` PR; merging it deploys to production
- Back up the production database before a promotion with migrations: the API applies them at startup
- To go back to an older release, roll back the code and leave the database as it is. Never run a migration's `Down` on production: it can delete the expense history for good. See [Rolling back](Arch/system-overview.md#rolling-back)
- After a promotion, these queries on the production database should return no rows:
  ```sql
  -- balances in every group add up to zero
  SELECT group_id, sum(net_balance) FROM group_balances GROUP BY group_id HAVING sum(net_balance) <> 0;
  -- nobody is in the same group twice
  SELECT group_id, user_id, count(*) FROM group_members GROUP BY 1, 2 HAVING count(*) > 1;
  -- no duplicate emails when case is ignored
  SELECT lower(email), count(*) FROM users GROUP BY 1 HAVING count(*) > 1;
  ```

## Roadmap

- [x] Android app: [download the newest release](https://github.com/Splitzzyy/Splitzy/releases/latest)
- [ ] Percentage and share-based splits on the web (the Android app has percentages)
- [ ] Advanced analytics dashboard
- [ ] Multi-currency support
- [ ] Integration with payment systems
- [ ] Recurring expense automation
- [ ] Expense approval workflows

## Support & Contribution

**Contributing**: [CONTRIBUTING.md](CONTRIBUTING.md)

**Security problems**: in private, see [SECURITY.md](SECURITY.md)

**Issues & Bugs**: [GitHub Issues](https://github.com/Splitzzyy/Splitzy/issues)

**Documentation**: [architecture](Arch/README.md), [API](backend/splitzy-dotnet/Readme.md), [web app](UI/README.md), [outage watchdog](deploy/k8s/README.md)

## License

This project is licensed under the Apache License 2.0 - see the [LICENSE](LICENSE) file for details.

## Acknowledgments

- Inspired by Splitwise and similar expense sharing apps
- Thanks to all contributors who have helped improve Splitzy

---

⭐ If you find Splitzy helpful, please give it a star on GitHub!
