# Outage watchdog: runbook

How it works and why it's built this way: [`Arch/outage-alerts.md`](../../Arch/outage-alerts.md).

[`watchdog.yaml`](watchdog.yaml) contains:
- **In `splitzy`:** CronJob `splitzy-watchdog`, PVC `splitzy-watchdog-state` and NetworkPolicy `api-from-watchdog`.
- **In `database`:** NetworkPolicy `postgres-from-watchdog`.

Role `deployer` needs `get`/`patch` on `cronjobs/splitzy-watchdog` (apiGroup `batch`), so that "Build and Deploy (production)" can keep the image in step with the API.

## Apply or update

The manifest holds a placeholder image. Always render it with the image the API runs now:

```sh
IMG=$(kubectl -n splitzy get deploy splitzy-api -o jsonpath='{.spec.template.spec.containers[0].image}')
sed "s|docker.io/rghvgrv/splitzy-api:set-on-apply|$IMG|" deploy/k8s/watchdog.yaml > /tmp/watchdog.yaml
kubectl apply --dry-run=server -f /tmp/watchdog.yaml
kubectl apply -f /tmp/watchdog.yaml
```

A plain `kubectl apply -f deploy/k8s/watchdog.yaml` resets the image to the placeholder. If the image is older than the `--watchdog` code, the job starts a full API instead.

## Test without downtime

1. Set `Watchdog__OnlyTo` to your own address before the job's first run. The first healthy run fills the recipient cache: with `OnlyTo` set, the cache holds only that address. Without it, a test incident would email every user.
2. Point the public probe at a missing API path, which returns 404. It must be under `/api/`: other paths get the SPA with 200.
   ```sh
   kubectl -n splitzy set env cronjob/splitzy-watchdog Watchdog__ProbeUrls__0=https://splitzy.aarshiv.in/api/watchdog-test-404
   ```
   After about 5–6 minutes the logs show `SendDown sent to 1`.
3. Restore the probe: `Watchdog__ProbeUrls__0=https://splitzy.aarshiv.in/api/AppVersion/android`. After 2 healthy runs the logs show `SendUp sent to 1`.
4. Clear the test address: `kubectl -n splitzy set env cronjob/splitzy-watchdog Watchdog__OnlyTo=`. The next run must log `healthy=True action=None` with no `could not refresh recipients` warning. A warning means Postgres isn't reachable: check `postgres-from-watchdog`.

A test incident counts toward the daily cap of 3 down emails.

## Pause and resume

```sh
kubectl -n splitzy patch cronjob splitzy-watchdog -p '{"spec":{"suspend":true}}'
kubectl -n splitzy patch cronjob splitzy-watchdog -p '{"spec":{"suspend":false}}'
```

## Logs

```sh
kubectl -n splitzy get jobs | grep splitzy-watchdog
kubectl -n splitzy logs job/<latest splitzy-watchdog job>
```

| Line | Meaning |
| --- | --- |
| `healthy=True action=None` | Normal |
| `healthy=False action=None` while the site is up | A probe is blocked. Check `api-from-watchdog` and the pod label. |
| `could not refresh recipients; keeping N cached` | Postgres refused the query. Emails go to a stale list. |
| `SendDown/SendUp sent to N recipients, M refused` | Emails sent. Refused addresses are skipped for good. |
| `Cannot load library libgssapi_krb5.so.2` | Harmless. Npgsql probes for Kerberos, and the API logs it too. |

## Owner alert

[`.github/workflows/uptime.yml`](../../.github/workflows/uptime.yml) runs only from `main`. The owner login comes from the repository variable `UPTIME_OWNER`. To check it works, run it from the Actions tab (Run workflow): it should succeed with `up=true` and open no issue.
