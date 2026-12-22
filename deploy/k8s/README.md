# Outage watchdog: runbook

How it works and why it's built this way: [`Arch/outage-alerts.md`](../../Arch/outage-alerts.md).

[`watchdog.yaml`](watchdog.yaml) contains:
- **In `splitzy`:** CronJob `splitzy-watchdog`, PVC `splitzy-watchdog-state` and NetworkPolicies `api-from-watchdog` and `watchdog-egress`.
- **In `database`:** NetworkPolicy `postgres-from-watchdog`.

Role `deployer` needs `get`/`patch` on `cronjobs/splitzy-watchdog` (apiGroup `batch`), so that "Build and Deploy (production)" can keep the image in step with the API.

## Least-privilege settings

The CronJob mounts the secret `splitzy-watchdog-settings`, not the API's `splitzy-appsettings`. The secret holds key `appsettings.Production.json` with this shape:

```json
{
  "Email": { "Address": "...", "Token": "..." },
  "App": { "FrontendBaseUrl": "...", "AllowedOrigins": "..." },
  "Postgres": { "ConnectionString": "Host=...;Port=5432;Database=splitzy;Username=splitzy_watchdog;Password=..." }
}
```

`Email` and `App` are copied from `splitzy-appsettings`. The connection string is the API's, with only the username and password changed.

Set up the database role once, as a superuser. Set its password without putting it on a command line or in a log, for example as a SCRAM verifier:

```sql
CREATE ROLE splitzy_watchdog LOGIN PASSWORD '<SCRAM-SHA-256 verifier>';
GRANT CONNECT ON DATABASE splitzy TO splitzy_watchdog;
GRANT USAGE ON SCHEMA public TO splitzy_watchdog;
GRANT SELECT (email, is_registered, is_email_verified) ON public.users TO splitzy_watchdog;
```

Create the secret from a file, then delete the file:

```sh
kubectl -n splitzy create secret generic splitzy-watchdog-settings --from-file=appsettings.Production.json=<file>
```

If the recipient query in `Services/Watchdog.cs` changes, update the GRANT to match. Otherwise production refuses the query and the job logs `could not refresh recipients`.

To roll back, point the CronJob's `appsettings` volume back at `splitzy-appsettings`.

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

## Test the egress policy

`watchdog-egress` limits what the job can reach. If it blocks a probe, the job sees an outage and emails every user after 5 minutes, so apply it with the job suspended:

1. Suspend the job (see below), then apply the manifest. The job stays suspended: the manifest doesn't set `suspend`.
2. Run it once: `kubectl -n splitzy create job --from=cronjob/splitzy-watchdog watchdog-egress-test`. Its log must show `healthy=True action=None` and no `could not refresh recipients` warning. That covers DNS, both probes and Postgres.
3. Check SMTP with "Test without downtime" above. Do it once: it needs the job resumed.
4. Resume the job and delete the test: `kubectl -n splitzy delete job watchdog-egress-test`.

If step 2 shows `healthy=False`, remove the policy: `kubectl -n splitzy delete networkpolicy watchdog-egress`.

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
| `healthy=False action=None` while the site is up | A probe is blocked. Check `api-from-watchdog`, `watchdog-egress` and the pod label. |
| `could not refresh recipients; keeping N cached` | Postgres refused the query. Emails go to a stale list. |
| `SendDown/SendUp sent to N recipients, M refused` | Emails sent. Refused addresses are skipped for good. |
| `Cannot load library libgssapi_krb5.so.2` | Harmless. Npgsql probes for Kerberos, and the API logs it too. |

## Owner alert

[`.github/workflows/uptime.yml`](../../.github/workflows/uptime.yml) runs only from `main`. The owner login comes from the repository variable `UPTIME_OWNER`. To check it works, run it from the Actions tab (Run workflow): it should succeed with `up=true` and open no issue.
