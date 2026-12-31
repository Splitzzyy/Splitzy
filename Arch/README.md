# Architecture notes

Design docs: what was built and why. The other READMEs say how to set up, call and run things, and link here for the reasons.

New here? Read the [system overview](system-overview.md) and the [tech choices](tech-choices.md), then the [data model](data-model.md) and [expenses and balances](expenses-and-balances.md).

## How it works today

| Doc | Read it before you change |
|---|---|
| [System overview](system-overview.md) | anything: the parts, the path of a request, what runs in the background, the release order |
| [Tech choices](tech-choices.md) | the API style, paging, caching, a dependency. Also: hosting, latency, tests |
| [Networking](networking.md) | nginx, the tunnel, a port, a network policy, a timeout |
| [Data model](data-model.md) | a table, a migration or what a delete takes with it |
| [Expenses and balances](expenses-and-balances.md) | anything with money: shares, payers, settling up, history, restore |
| [Groups and invites](groups-and-invites.md) | who may do what, adding by email, invite links, leaving |
| [Accounts and sessions](accounts-and-sessions.md) | sign-up, login, token refresh, password reset, account deletion |
| [Notifications](notifications.md) | emails, push notifications, the queues |
| [Web app](web-app.md) | pages, shared state, saving, errors, the design |
| [Recent activity](recent-activity.md) (#203, #281, #288) | the activity feed: its rows, ids and paging |
| [Outage alerts](outage-alerts.md) (OPS-4, OPS-5) | the watchdog that emails users, and the owner alerts |

## Planned

- [Paying by UPI](upi-payments.md): not built. How it would work, cost, personal data, security and what to test first.

## Past work

- [Balance repair](balance-repair.md) (#200): why some groups' balances didn't net to zero, and the idempotent repair at startup.

## Reference and runbooks

- Setup on your computer, and how to get a change merged: [`CONTRIBUTING.md`](../CONTRIBUTING.md)
- API setup, settings and endpoints: [`backend/splitzy-dotnet/Readme.md`](../backend/splitzy-dotnet/Readme.md)
- Web app commands, tests and layout: [`UI/README.md`](../UI/README.md)
- Web components, colors and their usage: [`UI/docs/ui-parts.md`](../UI/docs/ui-parts.md)
- Watchdog runbook: [`deploy/k8s/README.md`](../deploy/k8s/README.md)

## Keeping this up to date

- A change that alters a rule, a table, a queue or a page updates its doc in the same pull request.
- Each fact has one home. Link to it instead of repeating it.
- Write down the reason and what was rejected; the code already says what it does.
- This repository is public. No secrets, no real addresses of people, nothing about where the servers are or how much they can take, and no open weaknesses.
