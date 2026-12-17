# Outage alerts

Splitzy has two independent alerts:

- **Watchdog (OPS-4):** a CronJob in the cluster that emails users. Defined in [`watchdog.yaml`](watchdog.yaml).
- **Owner alert (OPS-5):** a scheduled GitHub workflow that alerts only the owner. Defined in [`.github/workflows/uptime.yml`](../../.github/workflows/uptime.yml).

## Watchdog

Every minute the CronJob runs the API image as `dotnet splitzy-dotnet.dll --watchdog`. Each run does one check, makes one decision, sends at most one round of emails, and exits. It never starts the web host, RabbitMQ consumers or migrations.

**Healthy** means both of these answer 2xx:
- `https://splitzy.aarshiv.in/api/AppVersion/android` (Cloudflare tunnel, then UI nginx, then the API)
- `http://splitzy-api.splitzy.svc.cluster.local:8080/health` (the API and Postgres)

What happens:
- **Down for 5 minutes in a row:** one "Splitzy is down" email to every registered, verified user.
- **2 passing checks in a row:** one "Splitzy is back up" email to the people who got the down email.
- **Daily cap:** at most 3 down emails per UTC day.
- **Refused addresses:** an address the mail server refuses for good is skipped, and the rest still get the email.

State lives in a JSON file on PVC `splitzy-watchdog-state`. It holds the incident and a cache of recipient emails, so the down email works while Postgres is down. The cache refreshes on every healthy run. Each email is saved as sent right away, so a retry never emails anyone twice.

### Cluster objects in `watchdog.yaml`

| Object | Namespace | Why |
| --- | --- | --- |
| CronJob `splitzy-watchdog` + PVC `splitzy-watchdog-state` | `splitzy` | The job and its state |
| NetworkPolicy `api-from-watchdog` | `splitzy` | `splitzy` denies ingress by default and `api-from-ui` admits only the UI. This admits watchdog pods to the API on 8080. |
| NetworkPolicy `postgres-from-watchdog` | `database` | `database` denies ingress by default and `postgres-clients` admits only the API. This admits watchdog pods to Postgres on 5432 for the recipient query. |

The watchdog pods carry `app.kubernetes.io/name: splitzy-watchdog`, which both policies select. The other policies are managed outside this repo.

If the Postgres policy is missing, nothing fails visibly. The job logs `could not refresh recipients; keeping N cached` and keeps emailing an old list.

SMTP settings and the database connection come from the existing secret `splitzy-appsettings`. The state file holds email addresses: the volume is node-local and only this CronJob mounts it.

### CI and RBAC

Role `deployer` in `splitzy` has this rule:

```yaml
- apiGroups: ["batch"]
  resources: ["cronjobs"]
  resourceNames: ["splitzy-watchdog"]
  verbs: ["get", "patch"]
```

With it, "Build and Deploy (production)" runs `kubectl set image cronjob/splitzy-watchdog` with the same tag as each API rollout. That step only warns if the CronJob is missing, and never fails or rolls back a deploy.

### Apply or update

The manifest holds a placeholder image. Always render it with the image the API runs now:

```sh
IMG=$(kubectl -n splitzy get deploy splitzy-api -o jsonpath='{.spec.template.spec.containers[0].image}')
sed "s|docker.io/rghvgrv/splitzy-api:set-on-apply|$IMG|" deploy/k8s/watchdog.yaml > /tmp/watchdog.yaml
kubectl apply --dry-run=server -f /tmp/watchdog.yaml
kubectl apply -f /tmp/watchdog.yaml
```

A plain `kubectl apply -f deploy/k8s/watchdog.yaml` resets the image to the placeholder. If the API image is older than the `--watchdog` code, the job would start a full API instead.

### Test without downtime

1. Set `Watchdog__OnlyTo` to your own address before the job's first run. The first healthy run fills the recipient cache: with `OnlyTo` set, the cache is only that address. Without it, an early test incident would email every user.
2. Point the public probe at a missing API path, which returns 404. It must be under `/api/`: other paths get the SPA with 200.
   ```sh
   kubectl -n splitzy set env cronjob/splitzy-watchdog Watchdog__ProbeUrls__0=https://splitzy.aarshiv.in/api/watchdog-test-404
   ```
   After about 5–6 minutes the logs show `SendDown sent to 1`.
3. Restore `Watchdog__ProbeUrls__0=https://splitzy.aarshiv.in/api/AppVersion/android`. After 2 healthy runs: `SendUp sent to 1`.
4. Clear the test address: `kubectl -n splitzy set env cronjob/splitzy-watchdog Watchdog__OnlyTo=`. The next run should log `healthy=True action=None`, with no `could not refresh recipients` warning. That run loads every verified user and sends nothing.

A test incident counts toward the daily cap of 3.

### Pause and resume

```sh
kubectl -n splitzy patch cronjob splitzy-watchdog -p '{"spec":{"suspend":true}}'
kubectl -n splitzy patch cronjob splitzy-watchdog -p '{"spec":{"suspend":false}}'
```

Logs of the latest run: `kubectl -n splitzy logs job/<latest splitzy-watchdog job>`. The line `Cannot load library libgssapi_krb5.so.2` is harmless: the API logs it too.

## Owner alert (OPS-5)

[`uptime.yml`](../../.github/workflows/uptime.yml) runs every 5 minutes from GitHub. It runs [`uptime.sh`](../../.github/scripts/uptime.sh), which checks the same public URL.

- **3 failed attempts about a minute apart:** it opens an issue labelled `outage`, assigned to the owner.
- **The next success:** it comments and closes the issue.
- **An issue already open:** it's left alone.

It uses only `GITHUB_TOKEN`, with no SMTP and no user data. To check it works, run it from the Actions tab (Run workflow).

Limits:
- **Late runs:** GitHub's cron often runs 5–15+ minutes late.
- **Default branch only:** it runs only from `main`.
- **60-day pause:** GitHub pauses schedules after 60 days without repository activity.
- **Cloudflare:** bot protection could block GitHub's runners and open a false issue. If it opens one while the site is up, allowlist the probe path or change `UPTIME_URL`.

## Not covered

The watchdog runs on the cluster, and the control plane is on the ryzen7 node. If that node, its power or the home network goes down, no job runs and no email can leave. That case is covered only by the owner alert, not by user emails.
