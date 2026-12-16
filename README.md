<img width="3584" height="1184" alt="splitzy_github_banner_exact_logo" src="https://github.com/user-attachments/assets/9840e40d-797b-4d51-9924-34f2fcc803ee" />


## Overview

Splitzy is a modern expense sharing platform that simplifies splitting bills and managing shared expenses with friends, roommates, and groups. Whether you're sharing dinner costs, splitting rent, or managing group travel expenses, Splitzy makes it easy to track who owes what and settle up seamlessly.

## Features

- **👥 Group Management**: Create and manage expense groups with multiple participants
- **✉️ Invite by Email**: Add friends who haven't signed up yet; they can be part of expenses right away and keep everything when they join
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
- **📸 Smart Receipt Scanning**: AI-powered OCR to automatically extract expense details from receipts
- **📤 Export to Excel**: Download group expenses to CSV/Excel for offline records
- **🔔 Smart Reminders**: Send gentle notifications to remind friends about pending settlements
- **📧 Notifications**: Email reminders for pending expenses and settlements, and push notifications on Android for new or changed expenses, settle-ups, being added to a group and reminders (each kind and each group can be muted)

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

### Backend Services
- RESTful API built on ASP.NET Core 10
- Entity Framework Core for data persistence (migrations applied at startup)
- RabbitMQ queues for email and push notifications (push is sent through Firebase Cloud Messaging)
- JWT-based authentication with refresh token support
- Comprehensive logging and error handling

### Frontend Application
- Angular 20 with standalone components
- Tailwind CSS for responsive UI
- Service Worker for offline support
- IndexedDB for client-side caching

### Data Storage
- PostgreSQL with Entity Framework migrations
- Normalized schema for financial data integrity
- Audit logging for compliance

## Branching

All work merges into `beta` first. Only `beta` can be merged into `main`: the PR Build check fails for any other source branch. `main` deploys to production, so `beta` is tested in the [beta environment](BETA.md) before it is promoted.

```
feature/fix branch ──PR──▶ beta ──PR (after testing)──▶ main ──▶ production
```

## CI/CD Pipelines

| Pipeline | Trigger | Purpose |
|----------|---------|---------|
| **PR Build** (`pr-build.yml`) | Pull requests to `main` and `beta` | Branch policy (only `beta` → `main`), backend build and tests, UI build |
| **Build and Deploy** (`build_and_deploy.yml`) | Push to `main`, manual | Builds changed images with podman on the server and restarts their Quadlet units |
| **Dev Deploy** (`ui-dev-deploy.yml`) | Push to `dev` / `grv/dev`, manual | Builds and restarts the dev web UI |

## Security

- Industry-standard encryption for data at rest and in transit
- OAuth 2.0 for secure authentication
- Comprehensive audit logging for all transactions
- Email verification for user accounts

## Deployment

Rootless podman on a self-hosted server, with every container a systemd service defined as a Quadlet unit, reached through a Cloudflare Tunnel. A self-hosted GitHub Actions runner builds images locally and restarts the units with [`deploy/deploy.sh`](deploy/deploy.sh); the app units live in [`deploy/quadlet/`](deploy/quadlet/). Server setup, configuration and the domain migration are documented in [`deploy/README.md`](deploy/README.md).

- `splitzy-ui`: nginx serving the Angular app and forwarding `/api/*` to the API
- `splitzy-api`: ASP.NET Core API
- `splitzy-ui-dev`: dev build of the web UI, deployed from the `dev` branch
- PostgreSQL and RabbitMQ on an internal podman network shared only with the API

### Beta Environment
- `beta` branch, served at https://splitzy-beta.aarshiv.in next to production
- Own database (`splitzy_beta`, a copy of production) and RabbitMQ queues on the shared servers
- Setup, testing checklist and promotion steps: [BETA.md](BETA.md)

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
