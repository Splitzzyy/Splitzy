# Deploying Splitzy (podman + Cloudflare Tunnel)

```
Internet ─▶ Cloudflare ─▶ cloudflared ─┬─▶ splitzy-ui      (nginx :80) ─┬─ /       Angular app
                                       │                                 └─ /api/* ─▶ splitzy-api (:8080)
                                       └─▶ splitzy-ui-dev  (nginx :80) ── same, dev build of the UI
                        splitzy-api ─▶ postgres, rabbitmq
          all containers: rootless podman, one user, podman network "splitzy"
```

The site and the API share one hostname (`splitzy.aarshiv.in`): the web app, the Android apps and the links in
emails all use it, and nginx in `splitzy-ui` forwards `/api/*` to the API. Nothing else is exposed: Swagger and
`/health` (which queries the database) are only reachable inside the podman network.

Deploys run on a self-hosted GitHub Actions runner on the same server:

| Workflow | Trigger | Does |
|---|---|---|
| `build_and_deploy.yml` | push to `main`, or manual (`all` / `api` / `ui`) | `deploy/deploy.sh api` and/or `ui` for what changed |
| `ui-dev-deploy.yml` | push to `dev` / `grv/dev`, or manual | `deploy/deploy.sh ui-dev` |

`deploy/deploy.sh` builds the image locally (no registry), tags the image that was live as `:previous`, recreates
the container and waits until it is healthy (for the API: `/health`, which also checks the database). If the new
container does not become healthy it restarts the previous image and fails the job.

---

## 1. One-time server setup

Do everything as **one Linux user** (below: `splitzy`). Rootless podman containers and networks belong to the
user that created them, so the runner, Postgres, RabbitMQ and cloudflared must all run as this user.

### 1.1 Keep containers running across reboots

```bash
sudo loginctl enable-linger splitzy
systemctl --user enable --now podman-restart.service   # starts --restart=always containers at boot
```

### 1.2 Network, Postgres, RabbitMQ

```bash
podman network create splitzy
podman network connect splitzy <postgres-container>
podman network connect splitzy <rabbitmq-container>
# both must restart on boot:
podman inspect -f '{{.Name}} {{.HostConfig.RestartPolicy.Name}}' <postgres-container> <rabbitmq-container>
```

If a container is not `always`, recreate it with `--restart=always` (keep its volume). In `APP_SETTINGS`
(section 2) use the container names as hosts, e.g. `Host=<postgres-container>;Port=5432;...` and
`"HostName": "<rabbitmq-container>"`.

### 1.3 cloudflared

Create the tunnel in Cloudflare Zero Trust → Networks → Tunnels (type *Cloudflared*), copy its token, then:

```bash
printf '%s' '<tunnel-token>' | podman secret create cloudflared_token -
podman run -d --name cloudflared --network splitzy --restart=always \
  --secret cloudflared_token,type=env,target=TUNNEL_TOKEN \
  docker.io/cloudflare/cloudflared:latest tunnel --no-autoupdate run
```

Public hostnames of the tunnel:

| Hostname | Service |
|---|---|
| `splitzy.aarshiv.in` | `http://splitzy-ui:80` |
| `splitzy-dev.aarshiv.in` | `http://splitzy-ui-dev:80` |

*cloudflared installed on the host instead of in podman?* It cannot resolve container names. Publish the UI
ports on localhost by adding `SPLITZY_UI_PUBLISH=127.0.0.1:8081:80` and `SPLITZY_UI_DEV_PUBLISH=127.0.0.1:8082:80`
to the runner's `.env` (1.4), and point the hostnames at `http://localhost:8081` / `http://localhost:8082`.

### 1.4 GitHub Actions runner

The server needs only `git` and `podman` (no Docker, Node, .NET or `mc`).

1. GitHub → `Splitzzyy/Splitzy` → Settings → Actions → Runners → **New self-hosted runner** (Linux, x64).
   Run its download commands as `splitzy` in `~/actions-runner`, then:
   ```bash
   ./config.sh --url https://github.com/Splitzzyy/Splitzy --token <token> --labels splitzy --unattended
   ```
2. Rootless podman needs the user's runtime directory and systemd session, which the service does not get by
   default (without them containers are not placed in their own systemd scopes):
   ```bash
   echo "XDG_RUNTIME_DIR=/run/user/$(id -u)" >> ~/actions-runner/.env
   echo "DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/$(id -u)/bus" >> ~/actions-runner/.env
   ```
3. Install and start it as a service running as `splitzy`:
   ```bash
   cd ~/actions-runner && sudo ./svc.sh install splitzy && sudo ./svc.sh start
   ```
4. Check: the runner shows as *Idle* with label `splitzy` in GitHub, and `sudo ./svc.sh status` is active.

Remove the old runner from the runners list if it still appears offline.

---

## 2. GitHub secrets

Repository → Settings → Secrets and variables → Actions:

| Secret | Content |
|---|---|
| `APP_SETTINGS` | The full `appsettings.Production.json` (Postgres, Jwt, Google, Email, MessagingService, MW …) **plus the `App` section below**. Written to `~/.config/splitzy/appsettings.Production.json` on each deploy. |
| `FRONTEND_ENV` | The full `environment.prod.ts`. Written to `~/.config/splitzy/environment.prod.ts`. |
| `FRONTEND_ENV_DEV` | Optional. `environment.prod.ts` for the dev UI; defaults to `FRONTEND_ENV`. |
| `DOCKERHUB_USERNAME`, `DOCKERHUB_TOKEN` | No longer used; delete them. |

`App` section for `APP_SETTINGS` (list **every** origin: arrays in an override file merge by index with the
defaults in `appsettings.json`):

```json
"App": {
  "FrontendBaseUrl": "https://splitzy.aarshiv.in",
  "AllowedOrigins": [
    "https://splitzy.aarshiv.in",
    "https://splitzy-dev.aarshiv.in",
    "http://localhost:4200"
  ]
}
```

`FRONTEND_ENV`: copy `UI/src/environments/environment.ts`, set `production: true` and
**`apiBaseUrl: ''`**. With an empty base URL the browser calls `/api/...` on whatever domain served the page, so
the web build no longer contains any domain and the dev UI works unchanged.

---

## 3. Moving from aarshiv.xyz to aarshiv.in

Code and config defaults already use `aarshiv.in` (`appsettings.json`, `Android/app.json`,
`UI/src/environments/environment.ts`, `Android/native/gradle.properties`). Outside the repo:

1. **DNS**: add `aarshiv.in` to Cloudflare and switch the registrar's nameservers to Cloudflare. Tunnel public
   hostnames (1.3) create the DNS records. Enable SSL/TLS → Edge Certificates → *Always Use HTTPS*.
2. **Google sign-in**: Google Cloud Console → APIs & Services → Credentials → the **web** OAuth client
   (`181191664943-7db5…`) → *Authorized JavaScript origins*: add `https://splitzy.aarshiv.in` and
   `https://splitzy-dev.aarshiv.in`. Android clients are tied to package name + SHA-1, not the domain.
3. **Secrets**: update `APP_SETTINGS` and `FRONTEND_ENV` as in section 2.
4. **Mobile apps**: publish new builds. Installed apps keep calling `splitzy.aarshiv.xyz` and stop working once
   it is gone. While you still own `aarshiv.xyz`:
   - add a tunnel public hostname `splitzy.aarshiv.xyz` → `http://splitzy-ui:80` (same service: old apps keep
     working; do **not** redirect `/api/*`: apps send POSTs, which redirects break);
   - add a Cloudflare Redirect Rule on `aarshiv.xyz`: hostname `splitzy.aarshiv.xyz` **and** path does not start
     with `/api/` → 301 to `https://splitzy.aarshiv.in` + same path, *preserve query string* (keeps
     verification and reset links in emails that were already sent working);
   - add `https://splitzy.aarshiv.xyz` to `AllowedOrigins` only if the old web app must keep calling the API.
5. **Microsoft Clarity** (optional): update the site URL of the project.
6. Users have to sign in again on the new domain (login cookies are per hostname).

---

## 4. First deploy and checks

The new workflows run from `main`, so until this change reaches `main` (via `beta`) deploy by hand from a checkout
on the server:

```bash
mkdir -p ~/.config/splitzy && chmod 700 ~/.config/splitzy
$EDITOR ~/.config/splitzy/appsettings.Production.json   # same content as the APP_SETTINGS secret
$EDITOR ~/.config/splitzy/environment.prod.ts           # same content as the FRONTEND_ENV secret
deploy/deploy.sh api
deploy/deploy.sh ui
```

Afterwards: Actions → *Build and Deploy (production)* → *Run workflow* → `all`.

Checks:

```bash
curl -s -o /dev/null -w '%{http_code}\n' https://splitzy.aarshiv.in/              # 200: web app
curl -s -o /dev/null -w '%{http_code}\n' https://splitzy.aarshiv.in/api/Auth/index # 401: reached the API
podman run --rm --network splitzy docker.io/library/busybox:stable \
  wget -qO- http://splitzy-api:8080/health                                         # Healthy
podman ps --filter name=splitzy                         # api, ui (and ui-dev) Up
podman logs --tail 100 splitzy-api
```

In the browser: sign in with email and with Google, add an expense, settle up, and request a password reset: the
email link must point to `https://splitzy.aarshiv.in/setup-password?...`.

## 5. Operations

| Task | Command |
|---|---|
| Roll back the last deploy | `deploy/deploy.sh rollback api` or `deploy/deploy.sh rollback ui` |
| Logs | `podman logs -f splitzy-api` (also `logs/` inside the container) |
| Restart | `podman restart splitzy-api` |
| Shell in the API container | `podman exec -it splitzy-api bash` |
