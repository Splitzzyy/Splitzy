<img width="3584" height="1184" alt="splitzy_github_banner_exact_logo" src="https://github.com/user-attachments/assets/9840e40d-797b-4d51-9924-34f2fcc803ee" />


## Overview

Splitzy is a modern expense sharing platform that simplifies splitting bills and managing shared expenses with friends, roommates, and groups. Whether you're sharing dinner costs, splitting rent, or managing group travel expenses, Splitzy makes it easy to track who owes what and settle up seamlessly.

## Features

- **👥 Group Management**: Create and manage expense groups with multiple participants
- **✉️ Invite by Email**: Add friends who haven't signed up yet; they can be part of expenses right away and keep everything when they join
- **🔗 Invite by Link**: Share a link to a group; anyone who has it can join after signing in, for 7 days. Members can leave once they are settled up
- **💸 Easy Expense Tracking**: Add expenses with customizable splitting options
- **📊 Smart Calculations**: Automatic calculation of who owes whom and how much
- **🔄 Multiple Split Types**:
  - Equal splits
  - Custom amounts
  - Percentage-based splits
  - Share-based splits
- **📱 Responsive Design**: Works seamlessly on desktop and mobile devices
- **💳 Settlement Tracking**: Keep track of payments and settle debts
- **📈 Expense Analytics**: Visual insights into spending patterns
- **🔐 Secure Authentication**: Safe and secure user authentication
- **📤 Export to Excel**: Download group expenses to CSV/Excel for offline records
- **🔔 Smart Reminders**: Send gentle notifications to remind friends about pending settlements
- **📧 Notifications**: Email reminders for pending expenses and settlements, and push notifications on Android for new, changed, deleted or restored expenses, settle-ups, being added to a group and reminders (each kind and each group can be muted)

## Technology Stack

| Component | Version | Details |
|-----------|---------|---------|
| **Backend** | .NET 10 (SDK 10.0.100+) | ASP.NET Core Web API |
| **Frontend** | Angular 20.1.3 | Standalone Components |
| **Database** | PostgreSQL | Relational DBMS |
| **TypeScript** | 5.8.3 | Type Safety |
| **Node.js** | 20+ | Build & Runtime |
| **Authentication** | OAuth 2.0 | Identity Management |
| **Containerization** | Docker | Deployment & Orchestration |
| **CI/CD** | GitHub Actions | Automated Pipelines |

## Architecture

Design notes (outage alerts, balance repair, recent activity): [`Arch/`](Arch/README.md).

### Backend Services
- RESTful API built on ASP.NET Core 10
- Entity Framework Core for data persistence (migrations applied at startup)
- Startup balance repair (`Helper.RepairSplitRemainders`): fixes legacy split rounding so every group's balances net to zero; idempotent, so it is a no-op once repaired (#200)
- Recent activity entries carry `groupId` and `expenseId`, so clients can open the item (#203)
- Expense history: `activity_log.details` holds the state after every add, edit and delete, by user id only (`GET /api/Expense/{id}/history`). To go back to an older release, roll back the code and leave the two columns: it ignores them, while the migration's `Down` deletes the history for good (#281). It is also the only copy of deleted expenses, which `POST /api/Expense/{id}/restore` brings back (#282): never prune the table without keeping the latest `DeleteExpense` log of each
- The note of an expense stays out of logs, push notifications and the history. Only the `DeleteExpense` log of a deleted expense has its text, until it is restored (#286). An older release that deletes or restores an expense loses its date and note, so avoid that after a rollback
- RabbitMQ queues for email and push notifications (push is sent through Firebase Cloud Messaging)
- JWT-based authentication with refresh token support
- Comprehensive logging and error handling

### Frontend Application
- Angular 20 with standalone components
- Tailwind CSS for responsive UI

### Data Storage
- PostgreSQL with Entity Framework migrations
- Normalized schema for financial data integrity
- Audit logging for compliance

## Branching

All work merges into `beta` first. Only `beta` can be merged into `main`: the PR Build check fails for any other source branch. `main` deploys to production, so `beta` collects and tests the changes (every PR runs the build and tests) before it is promoted.

```
feature/fix branch ──PR──▶ beta ──PR (promotion)──▶ main ──▶ production
```

## CI/CD Pipelines

| Pipeline | Trigger | Purpose |
|----------|---------|---------|
| **PR Build** (`pr-build.yml`) | Pull requests to `main` and `beta` | Branch policy (only `beta` → `main`), build and tests of backend and UI |
| **Build and Deploy** (`build_and_deploy.yml`) | Push to `main`, manual | Builds changed images on a self-hosted runner in the cluster, pushes them to Docker Hub and rolls them out with `kubectl set image` (rolled back if the rollout fails) |
| **Uptime** (`uptime.yml`) | Every 5 minutes, manual | Owner-only outage alert from GitHub (see [outage alerts](deploy/k8s/README.md)) |

## Security

- Industry-standard encryption for data at rest and in transit
- OAuth 2.0 for secure authentication
- Comprehensive audit logging for all transactions
- Email verification for user accounts

## Deployment

A two-node k3s cluster on self-hosted hardware, reached through a Cloudflare Tunnel: Cloudflare → `cloudflared` → `splitzy-ui` (nginx) → `splitzy-api`. Each namespace denies ingress by default and admits only the callers it needs.

- `splitzy`: `splitzy-ui` (nginx serving the Angular app and forwarding `/api/*` to the API), `splitzy-api` (ASP.NET Core API), `cloudflared`
- `database`: PostgreSQL (StatefulSet)
- `messaging`: RabbitMQ (StatefulSet)

Self-hosted GitHub Actions runners in the cluster build the images and roll them out (see CI/CD above).

**Outage alerts:** a watchdog CronJob emails verified users when Splitzy has been down for 5 minutes and again when it is back, and a GitHub workflow alerts the owner if the whole setup is unreachable. The watchdog can also tell the owner when RabbitMQ is down or an email failed for good. Details, apply steps and the test procedure: [`deploy/k8s/README.md`](deploy/k8s/README.md).

### Beta
- `beta` is the integration and test branch that every PR targets; there is no deployed beta site
- Promotion is a `beta` → `main` PR; merging it deploys to production
- Back up the production database before a promotion with migrations: the API applies them at startup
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

- [ ] Mobile application
- [ ] Advanced analytics dashboard
- [ ] Multi-currency support
- [ ] Integration with payment systems
- [ ] Recurring expense automation
- [ ] Expense approval workflows

## Support & Contribution

**Issues & Bugs**: [GitHub Issues](https://github.com/Splitzzyy/Splitzy/issues)

**Documentation**: [Wiki](https://github.com/Splitzzyy/Splitzy/wiki)

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.

## Acknowledgments

- Inspired by Splitwise and similar expense sharing apps
- Thanks to all contributors who have helped improve Splitzy

---

⭐ If you find Splitzy helpful, please give it a star on GitHub!
