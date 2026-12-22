# Outage watchdog: runbook

How it works and why it's built this way: [`Arch/outage-alerts.md`](../../Arch/outage-alerts.md).

[`watchdog.yaml`](watchdog.yaml) contains:
- **In `splitzy`:** CronJob `splitzy-watchdog`, PVC `splitzy-watchdog-state` and NetworkPolicies `api-from-watchdog` and `watchdog-egress`.
- **In `database`:** NetworkPolicy `postgres-from-watchdog`.
- **In `messaging`:** NetworkPolicy `rabbitmq-from-watchdog`.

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

## Owner alerts for RabbitMQ

After each outage check, the job connects to RabbitMQ and counts the messages in the email and push dead-letter queues. It emails **only** the owner:
- when RabbitMQ hasn't answered for 5 minutes, and when it is back
- when a message waits in a dead-letter queue, and when both queues are empty again

It is one email per problem: messages that arrive while the first one still waits don't send another. This check never counts as "Splitzy is down" and never emails users. It is off until `Watchdog.OwnerEmail` is set.

**It can't report that email itself is down.** The failure is in the job's log (`could not email the owner`), the job fails, and the email is tried again every minute until it goes out. Emails that users didn't get in the meantime end up in the dead-letter queue, so the owner hears of it once email works again. A broker that accepts connections but no messages (disk or memory alarm) isn't reported either.

Turn it on:

1. Look up the dead-letter queue name, `MessagingService.DeadLetterQueue` in `splitzy-appsettings`. Below it is `<dlq>`; push uses `<dlq>.push`.
2. Create a RabbitMQ user that can only count the messages of those two queues. It can't read, publish or delete them. Put a backslash before every dot in the name:
   ```sh
   kubectl -n messaging exec -it rabbitmq-0 -- rabbitmqctl add_user splitzy_watchdog   # asks for the password
   kubectl -n messaging exec rabbitmq-0 -- rabbitmqctl set_permissions -p / splitzy_watchdog '^$' '^<dlq>(\.push)?$' '^$'
   ```
3. Save the current secret for the rollback, and make a copy to edit. Both files hold passwords:
   ```sh
   umask 077
   kubectl -n splitzy get secret splitzy-watchdog-settings -o jsonpath='{.data.appsettings\.Production\.json}' | base64 -d > old.json
   cp old.json new.json
   ```
   Add these two sections to `new.json`:
   ```json
   "Watchdog": { "OwnerEmail": "<owner address>" },
   "MessagingService": { "HostName": "rabbitmq.messaging.svc.cluster.local", "Port": 5672, "UserName": "splitzy_watchdog", "Password": "...", "DeadLetterQueue": "<dlq>" }
   ```
4. Apply the manifest first (see "Apply or update" and "Test the egress policy"): it opens the way to RabbitMQ. Then update the secret:
   ```sh
   kubectl -n splitzy create secret generic splitzy-watchdog-settings --from-file=appsettings.Production.json=new.json --dry-run=client -o yaml | kubectl replace -f -
   ```
5. Check the log of the next run: no line may start with `Owner check:`, except `queue <dlq>.push does not exist` while push is off.
6. Delete `new.json` now, and `old.json` once everything works.

To see an email without breaking anything, put one test message in the dead-letter queue as an administrator, and remove **only that message** afterwards.

Roll back: run the command of step 4 with `old.json`. The check is off from the next run on. The policy and the RabbitMQ user can stay, or go:

```sh
kubectl -n messaging delete networkpolicy rabbitmq-from-watchdog
kubectl -n messaging exec rabbitmq-0 -- rabbitmqctl delete_user splitzy_watchdog
```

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
| `Owner check: RabbitMQ can't be reached (...)` | RabbitMQ is down, or `rabbitmq-from-watchdog`, `watchdog-egress` or the host name is wrong. `AuthenticationFailureException`: wrong user or password. |
| `Owner check: can't look at queue ... (code 403)` | The RabbitMQ user has no permission for that queue. |
| `Owner check: queue ... does not exist` | Normal for push while it is off. For the email queue, the name in the secret is wrong. |
| `Owner check: could not email the owner` | Email is down or refused. It is tried again every minute. |
| `Cannot load library libgssapi_krb5.so.2` | Harmless. Npgsql probes for Kerberos, and the API logs it too. |

## Owner alert

[`.github/workflows/uptime.yml`](../../.github/workflows/uptime.yml) runs only from `main`. The owner login comes from the repository variable `UPTIME_OWNER`. To check it works, run it from the Actions tab (Run workflow): it should succeed with `up=true` and open no issue.
