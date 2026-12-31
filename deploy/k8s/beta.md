# Beta environment: runbook

Branch `beta` runs at `https://splitzy-beta.aarshiv.in`, in the namespace `splitzy-beta`.

| | Production | Beta |
|---|---|---|
| Namespace | `splitzy` | `splitzy-beta` |
| Deployed from | `main` | `beta` |
| Database and login | `splitzy` | `splitzy_beta`, not a superuser |
| Queues and RabbitMQ user | `splitzy-*` | `splitzy-beta-*`, `splitzy_beta` |
| JWT, OTP and invite keys | its own | its own, so a login of one doesn't work on the other |
| Push notifications, outage watchdog, database backup | on | none |

Shared: the PostgreSQL and RabbitMQ servers, the Cloudflare tunnel, the deploy runner, the Google client ID and the mail account.
**Beta sends real emails** (from "Splitzy Beta"). It starts with an empty database: never copy production's data into it.

## Set up once

Do this before the workflow change reaches `beta`. Otherwise its deploy job waits for a runner it may not use.

### 1. Database, RabbitMQ user and settings

Run the whole block in **one** shell: the generated passwords live only in its variables and in the secret.

```sh
set -euo pipefail; umask 077
PG=$(openssl rand -hex 24); MQ=$(openssl rand -hex 24)

kubectl -n database exec -i postgres-0 -- psql -v ON_ERROR_STOP=1 -U splitzy -d postgres <<SQL
CREATE ROLE splitzy_beta LOGIN PASSWORD '$PG' CONNECTION LIMIT 30;
CREATE DATABASE splitzy_beta OWNER splitzy_beta;
REVOKE ALL ON DATABASE splitzy_beta FROM PUBLIC;
-- Production: only its owner and roles with a grant of their own (splitzy_watchdog) may connect
REVOKE ALL ON DATABASE splitzy FROM PUBLIC;
SQL

echo "$MQ" | kubectl -n messaging exec -i rabbitmq-0 -- rabbitmqctl add_user splitzy_beta
kubectl -n messaging exec rabbitmq-0 -- rabbitmqctl set_permissions -p / splitzy_beta \
  '^splitzy-beta-' '^(splitzy-beta-.*|amq\.default)$' '^splitzy-beta-'

kubectl create namespace splitzy-beta
kubectl -n splitzy get secret splitzy-appsettings -o jsonpath='{.data.appsettings\.Production\.json}' | base64 -d |
  jq --arg pg "$PG" --arg mq "$MQ" \
     --arg jwt "$(openssl rand -hex 48)" --arg otp "$(openssl rand -hex 48)" --arg invite "$(openssl rand -hex 48)" '
    .Postgres.ConnectionString = "Host=postgres.database.svc.cluster.local;Port=5432;Database=splitzy_beta;Username=splitzy_beta;Password=\($pg);Maximum Pool Size=20"
    | .Jwt += {Key: $jwt, Issuer: "splitzy-beta", Audience: "splitzy-beta-users"}
    | .OtpJwt.Key = $otp
    | .InviteLinks.Key = $invite
    | .Email.Name = "Splitzy Beta"
    | .MessagingService += {MainQueue: "splitzy-beta-main-queue", RetryQueue: "splitzy-beta-retry-queue",
        DeadLetterQueue: "splitzy-beta-dead-letter-queue", UserName: "splitzy_beta", Password: $mq}
    | .App = {FrontendBaseUrl: "https://splitzy-beta.aarshiv.in", AllowedOrigins: ["https://splitzy-beta.aarshiv.in"]}
    | .Push = {Enabled: false}' |
  kubectl -n splitzy-beta create secret generic splitzy-appsettings --from-file=appsettings.Production.json=/dev/stdin

# Docker Hub login for pulling the images
kubectl -n splitzy get secret dockerhub -o json | jq '{apiVersion, kind, type, data, metadata: {name: "dockerhub"}}' |
  kubectl -n splitzy-beta create -f -
```

The RabbitMQ user can read and create only its own queues. It could still *publish* to production's queues by name, because
RabbitMQ has one permission for its default exchange. Only a virtual host would close that; the API has no setting for one yet.

### 2. The app

See "Apply or update" below.

### 3. Address

- **Cloudflare** → Zero Trust → Networks → the tunnel → public hostname `splitzy-beta.aarshiv.in` →
  `http://splitzy-ui.splitzy-beta.svc.cluster.local:80`. Keep it one level deep: the free certificate doesn't cover
  `beta.splitzy.aarshiv.in`.
- **Google Cloud console** → the web client ID → authorized JavaScript origins → add `https://splitzy-beta.aarshiv.in`.

### 4. Deploy runner

Beta uses production's runner, `splitzy-deploy`. Its account can change production too, whichever branch the workflow runs on.
What keeps unwanted code off it is the ruleset `beta-rule`: a pull request with 1 approval. Repository admins can merge without
one, so they should look closely at changes under `.github/`.

1. Organization settings → Actions → Runner groups → `splitzy-deploy` → Workflow access: keep the entry for `main` and add
   `Splitzzyy/Splitzy/.github/workflows/build_and_deploy.yml@refs/heads/beta`.
2. Check the account after applying the manifest:
   ```sh
   SA=system:serviceaccount:arc-runners:splitzy-deployer
   kubectl auth can-i patch deploy/splitzy-api -n splitzy-beta --as=$SA   # yes
   kubectl auth can-i get secrets -n splitzy-beta --as=$SA                # no
   ```

From then on every push to `beta` that changes `backend/` or `UI/` is rolled out.

## Apply or update

The manifest holds placeholder images. Render it with the images beta runs now, or production's the first time:

```sh
NS=splitzy-beta; kubectl -n $NS get deploy splitzy-api >/dev/null 2>&1 || NS=splitzy
API=$(kubectl -n $NS get deploy splitzy-api -o jsonpath='{.spec.template.spec.containers[0].image}')
UI=$(kubectl -n $NS get deploy splitzy-ui -o jsonpath='{.spec.template.spec.containers[0].image}')
sed -e "s|docker.io/rghvgrv/splitzy-api:set-on-apply|$API|" -e "s|docker.io/rghvgrv/splitzy-ui:set-on-apply|$UI|" \
  deploy/k8s/beta.yaml > /tmp/beta.yaml
kubectl apply --dry-run=server -f /tmp/beta.yaml
kubectl apply -f /tmp/beta.yaml
kubectl -n splitzy-beta rollout status deploy/splitzy-api --timeout=5m
```

After a change to the secret: `kubectl -n splitzy-beta rollout restart deploy/splitzy-api`.

## Start over with an empty database

```sh
kubectl -n splitzy-beta scale deploy/splitzy-api --replicas=0
kubectl -n database exec -i postgres-0 -- psql -v ON_ERROR_STOP=1 -U splitzy -d postgres <<'SQL'
DROP DATABASE splitzy_beta WITH (FORCE);
CREATE DATABASE splitzy_beta OWNER splitzy_beta;
REVOKE ALL ON DATABASE splitzy_beta FROM PUBLIC;
SQL
kubectl -n splitzy-beta scale deploy/splitzy-api --replicas=1   # applies the migrations
```

If beta ran a migration that was then changed or dropped before the release, do this too.
