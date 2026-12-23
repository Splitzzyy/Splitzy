# Outage alerts (OPS-4, OPS-5)

Operator steps (apply, test, pause, logs): [`deploy/k8s/README.md`](../deploy/k8s/README.md).

## Problem

When Splitzy goes down, users find out only when the app fails them, and the owner may not know at all. We want:
- **Users:** one email when an outage is real (not a blip or a deploy), and one when it's over.
- **Owner:** an alert even when the whole home setup is offline. In that case nothing inside the cluster can notice or send mail.

## Design decisions

| Decision | Chosen | Rejected, and why |
| --- | --- | --- |
| Where the user-email check runs | A CronJob in the cluster, every minute | **GitHub Actions:** SMTP credentials and the user list would have to leave the cluster, and GitHub's cron runs 5–15+ min late. It's used only for the owner alert, which needs neither. |
| Where state lives | A JSON file on a 10Mi PVC (`splitzy-watchdog-state`) | **The database:** the watchdog must work while Postgres is down, which is one of the outages it reports. **A ConfigMap:** the pod would need API-server write access every minute, and user emails would sit in an object more roles can read. |
| What runs | The API image with `--watchdog` | **A separate script or image:** it would duplicate `EMailService` (including the SMTP CRL soft-fail, #194), the templates and the EF model, and need its own build and version. The `--watchdog` branch runs before the web host is built, so no web server, queue consumers or migrations start. |
| What "healthy" means | Both probes answer 2xx: the public `/api/AppVersion/android`, and the in-cluster `/health` | **Public `/health`:** nginx forwards only `/api/*` to the API, so `/health` returns the SPA with 200 even when the API is down. The public probe covers Cloudflare, the tunnel, nginx and the API. The in-cluster `/health` adds Postgres. |
| How to test safely | `Watchdog:OnlyTo`: when set, it's the only recipient, and the DB isn't queried | **A test environment:** there's none. **Taking the API down:** real downtime. OnlyTo plus a bad probe URL tests the full path with no downtime. |
| Owner alert channel | A GitHub issue assigned to the owner (`GITHUB_TOKEN`, `issues: write`) | **Email from GitHub:** needs SMTP secrets in GitHub. An issue notifies the owner with no new secret. |

## Components

```mermaid
flowchart LR
  user([Users]) --> cf[Cloudflare]
  cf --> tunnel[cloudflared]
  tunnel --> ui[splitzy-ui<br/>nginx]
  ui -- "/api/*" --> api[splitzy-api]
  api --> pg[(Postgres<br/>ns database)]

  subgraph cluster [k3s, ns splitzy]
    tunnel
    ui
    api
    wd[CronJob splitzy-watchdog<br/>API image --watchdog]
    pvc[(PVC<br/>splitzy-watchdog-state)]
  end

  wd -- "probe 1: public /api/AppVersion/android" --> cf
  wd -- "probe 2: /health :8080<br/>(api-from-watchdog)" --> api
  wd -- "recipients query :5432<br/>(postgres-from-watchdog)" --> pg
  wd <--> pvc
  wd -- "one email per user" --> smtp[SMTP]

  gh[GitHub Actions<br/>uptime.yml, every 5 min] -- "public /api/AppVersion/android" --> cf
  gh -- "open / close" --> issue[Issue 'outage'<br/>assigned to owner]
```

## Decision state machine

`WatchdogPolicy.Decide(state, healthy, now)` is a pure function: no IO, and the time is passed in. Thresholds: down after 5 minutes, 2 passes to recover, at most 3 down emails per UTC day.

```mermaid
stateDiagram-v2
  [*] --> Up
  Up --> Failing: probe fails (FailingSince = now)
  Failing --> Up: probe passes
  Failing --> Failing: fails, under 5 min
  Failing --> Capped: 5 min, 3 down emails already today
  Failing --> Down: 5 min, recipients frozen, SendDown
  Down --> Down: still failing (finish unsent emails only)
  Down --> Recovering: 1st pass
  Recovering --> Down: fails again (passes = 0)
  Recovering --> Up: 2nd pass, SendUp to those who got the down email
  Capped --> Up: passes (nothing sent)
```

Two more cases:
- **No down email sent:** an incident where nobody got the down email (capped, or no cached recipients) closes silently on the first pass.
- **Refused addresses:** they're recorded on the incident. They're never retried and never get the up email.

## One run

```mermaid
sequenceDiagram
  participant K as CronJob pod
  participant F as State file (PVC)
  participant P as Probes
  participant D as Postgres
  participant M as SMTP
  K->>F: load (missing or corrupt means clean state)
  K->>P: both URLs in parallel, 10 s timeout
  alt healthy
    K->>D: 1 query: emails of registered AND verified users
    Note over K,D: on failure, keep the cached list and log a warning
  end
  K->>K: Decide(state, healthy, now)
  K->>F: save (temp file + rename)
  opt SendDown / SendUp
    K->>M: one connection, one message per recipient
    loop each recipient
      M-->>K: sent, or refused for good
      K->>F: append to the journal after every email
    end
  end
  K-->>K: exit 0, or 1 if a send failed (the rest are retried next run)
```

The run stops itself at 45 s. The Job's `activeDeadlineSeconds` is 50, and `concurrencyPolicy: Forbid` means only one run at a time.

## Reliability

- **Record every email at once:** each address is appended to a journal next to the state file (`watchdog.json.journal`), and the next run folds it into the state. A crash, a deadline or an SMTP failure mid-loop never emails anyone twice. The next run sends only to people who haven't had the email.
- **Atomic state file:** it's written to a temp file, then renamed. A missing or unreadable file is treated as a clean state, with a warning.
- **Refused-address skip:** a 5xx on RCPT, or an address that can't be parsed, skips that one recipient. Connection, auth, sender, message and 4xx failures abort the run, and it's retried next minute.
- **Debounce:** 5 minutes of continuous failure before the down email, and 2 passes before the up email. Deploys and blips stay silent.
- **Daily cap:** at most 3 down emails per UTC day, which limits spam during a flapping outage.
- **Recipient snapshot:** the recipient list is frozen when an incident opens, so the up email goes to the same people.

## Security model

- **Recipients:** registered and verified users only (`IsRegistered && IsEmailVerified`). Invited placeholder users and unverified accounts are excluded.
- **Individual sends:** each email has a single recipient, with no CC or BCC lists, so nobody sees another address.
- **Templates:** every value is HTML-encoded, including the site URL in the shared footer. Times are labelled IST.
- **Logs:** counts and exception type names only, never addresses. SMTP error text can contain an address, so it isn't logged.
- **The PVC holds email addresses:** it's node-local (`local-path`), only the CronJob mounts it, the files are `0600`, and nothing exposes it.
- **Network:** `splitzy`, `database` and `messaging` deny ingress by default. Three additive policies admit only pods labelled `app.kubernetes.io/name: splitzy-watchdog`:
  - `api-from-watchdog`: to the API on 8080
  - `postgres-from-watchdog`: to Postgres on 5432
  - `rabbitmq-from-watchdog` (in `messaging`): to RabbitMQ on 5672
- **Egress:** `watchdog-egress` lets the watchdog reach only cluster DNS, the API, Postgres, RabbitMQ, and ports 443, 587 and 80 (mail certificate revocation lists).
- **Pod:** read-only root filesystem, no service account token.
- **RBAC:** Role `deployer` gains `get`/`patch` on `cronjobs/splitzy-watchdog`, by name. That's just enough for CI to keep the image tag in step.
- **Least privilege:** the watchdog mounts its own secret, `splitzy-watchdog-settings`. It holds only `Email`, `App` and a connection string for the Postgres role `splitzy_watchdog`.
  - That role can connect, use schema `public`, and `SELECT` three columns of `users`: `email`, `is_registered` and `is_email_verified`. It can't read password hashes or other tables, and it can't write anything.
  - For the owner alerts it can also hold the owner's address and the RabbitMQ user `splitzy_watchdog`, which can only count dead letters.
  - The API's `splitzy-appsettings` (JWT signing keys, the API's DB account, RabbitMQ, FCM) isn't mounted.
  - Nothing secret is in git. The SQL and the secret's shape are in the [runbook](../deploy/k8s/README.md#least-privilege-settings).
- **Owner alert:** uses only `GITHUB_TOKEN` (`contents: read`, `issues: write`). The owner login is a repo variable, not hardcoded.

## Owner alerts for RabbitMQ

With the broker down or email failing, the site works but emails and push notifications don't arrive, and only the logs knew. The same job now checks RabbitMQ after the outage check and emails the owner only. Steps: [runbook](../deploy/k8s/README.md#owner-alerts-for-rabbitmq).

- **Separate from the outage emails:** it runs after them, has its own state file (`owner-alerts.json`, no addresses in it) and never affects `healthy`.
- **AMQP, not the management API:** a passive queue declare returns the number of waiting messages, so port 15672 stays closed. RabbitMQ asks for one permission on the queue. *Write* gives the least: it allows no reading, publishing or deleting.
- **When it can't count, nothing changes:** an unreachable broker doesn't mean that the queues are empty.

## Failure modes and limits

**Hit during the rollout:**
- **API policy:** the first run logged `healthy=False` while the site was up, because `default-deny-ingress` blocked the in-cluster `/health` probe. The job was suspended, then `api-from-watchdog` was added.
- **Postgres policy (caught in review):** the recipient query was refused too, but quietly. The runner kept its cached list and logged `could not refresh recipients`. After the OnlyTo test the cache would have stayed at the test address, and a real outage would have emailed only the owner. `postgres-from-watchdog` fixed it. The test procedure now checks that this warning is absent.

**Known limits:**
- **Start-up race:** k3s's policy controller admits a new pod's IP about 1 s after it starts. The watchdog probes after about 3 s of startup. A rare failed run is harmless, since only 5 continuous minutes of failure send email.
- **Grant tied to the query:** the role `splitzy_watchdog` can read only `email`, `is_registered` and `is_email_verified` on `users`. If the recipient query starts using another column, production refuses it, and the runner quietly keeps its cached list. Update the GRANT in the runbook with the query: the Postgres integration tests run the query with exactly those grants, but can't see what the cluster has.
- **Policies outside this repo:** the namespace policies are managed by kustomize. If that ever prunes unknown objects, the watchdog policies go with them.
- **SMTP down during an outage:** the down email is retried every minute until it's sent or the incident ends.
- **Owner alert:** GitHub's cron runs late (expect the alert 10–25 min into an outage) and only from `main`. It's paused after 60 days with no repo activity. Cloudflare bot protection could block runners, which would open a false issue.
- **Not covered by user emails:** the ryzen7 node (the control plane), its power, or the home network going down. No job runs, and no mail could leave. Only the GitHub owner alert covers this.
