# Outage alerts (#312)

UptimeRobot watches Splitzy from outside and emails the owner. Users get no email about an outage.

| Monitor | Alert means |
|---|---|
| `/api/health` | Splitzy is down: the API or its database, or something on the way there |
| `/api/health/queues` | emails or push notifications are stuck, or RabbitMQ is down. The site works. What to do: [runbook](../deploy/k8s/README.md) |
| the start page | the web app can't be opened |

The answer about the queues is kept for a minute, also a bad one. So let that monitor alert only after a second bad check or a few minutes, not after a single `503`.

What the two addresses check: [Logs and health](tech-choices.md#logs-and-health).

## Why there is no watchdog any more

Until #312 a CronJob, the watchdog, checked Splitzy every minute and emailed all users about an outage. A GitHub workflow told the owner.

- **It ran on the server it watched**, so it couldn't notice when the server, its power or its network was down.
- **It reported stuck emails by email**, so it couldn't report that email itself was broken.
- **It was a lot for a small app:** a secret, a database role, a RabbitMQ user and network policies of its own, and a stored copy of users' email addresses. A mistake in its setup could tell every user that Splitzy was down.
- **GitHub started the workflow about every 5 hours** instead of every 5 minutes.
