# Networking

How traffic gets in, what may talk to what, and what each hop does with a request. For the parts themselves see the [system overview](system-overview.md).

## The way in

```mermaid
flowchart LR
  c([Browser, Android app]) -- "HTTPS 443" --> cf[Cloudflare]
  cf -- "tunnel, opened from inside" --> t[cloudflared]
  subgraph k [k3s]
    t --> ui["splitzy-ui<br/>nginx :80"]
    ui -- "/api/*, HTTP" --> api["splitzy-api<br/>:8080"]
    api --> pg[("PostgreSQL<br/>:5432")]
    api --> mq[["RabbitMQ<br/>:5672"]]
  end
```

- **No open port.** `cloudflared` opens the connection to Cloudflare from inside.
- **HTTPS ends at Cloudflare**, which also redirects HTTP. The tunnel is encrypted; behind it, nginx and the API speak plain HTTP inside the cluster.
- **One domain.** nginx serves the web app and forwards `/api/*`. So the web app calls its own origin, and the app, the site and the links in emails share one address.
- **`/health` stays inside.** nginx answers it with the web app's page. Kubernetes and the watchdog ask the API directly. From outside, uptime monitors ask `/api/health` and `/api/health/queues`, see [Logs and health](tech-choices.md#logs-and-health).

## What each hop does

| Hop | Does |
|---|---|
| Cloudflare | Ends HTTPS, sets `CF-Connecting-IP` to the client's address |
| nginx | Replaces `X-Forwarded-For` with `CF-Connecting-IP` and passes `X-Forwarded-Proto` on. Compresses text. Refuses bodies over 1 MB (nginx's default) |
| API | Believes those two headers only when the request comes from a private address (`10/8`, `172.16/12`, `192.168/16`, `fc00::/7`, loopback) |

**Why the client's address matters:** rate limits are counted by it, and logs show it. Check after every change to the proxies that the API still sees the real one.

**nginx looks up the API's address again every 10 seconds** (`resolver ... valid=10s`) instead of once at startup. It starts while the API is down, and finds it again when its address changes.

**CORS** (`App:AllowedOrigins`) is only for web pages on other origins. Nothing needs it today: the live site and `ng serve` pass `/api` on themselves, and the Android app isn't a web page. So only the site itself is allowed.

**Content-Security-Policy** (`UI/nginx.conf`): a page may load and run only our own files and Google sign-in. The end-to-end tests use the same policy. **HSTS** makes browsers use https by themselves for a year.

## Who may connect to whom

The namespaces `splitzy`, `database` and `messaging` refuse incoming connections by default. Each allowed way has its own NetworkPolicy:

| To | Port | From |
|---|---|---|
| `splitzy-api` | 8080 | `splitzy-ui`, `splitzy-watchdog` |
| PostgreSQL | 5432 | `splitzy-api`, `splitzy-watchdog` |
| RabbitMQ | 5672 | `splitzy-api`, `splitzy-watchdog` |

- **A new part that needs the API, the database or the queue needs a policy too.** Without one its connections just fail, which looks like the other side is down.
- Policies go by pod label, so keep the labels when you rename or copy something.
- Only the watchdog's policies are in this repository ([`watchdog.yaml`](../deploy/k8s/watchdog.yaml)). The others are managed on the cluster.
- The watchdog is also limited in what it can reach. Test a change to that first, as a blocked probe emails every user: [Test the egress policy](../deploy/k8s/README.md#test-the-egress-policy).

## Outgoing

| To | Port | For | If it is blocked |
|---|---|---|---|
| Mail server | 587, STARTTLS | emails | they wait in the retry queue, then in the dead-letter queue |
| The mail certificate's revocation list | 80 | checking the certificate | the email is still sent, with a warning in the log |
| Google | 443 | checking Google sign-ins | Google sign-in fails; email and password still works |
| Firebase Cloud Messaging | 443 | push notifications | retried like emails |

## Time limits

| Where | Limit |
|---|---|
| Web app, reading or renewing the session | 10 seconds |
| Web app, a change | 30 seconds: the API may finish it after the app gave up, so a retry sends the same `Idempotency-Key` |
| nginx, waiting for the API | 60 seconds, then `504` |
| API, connecting to RabbitMQ | 5 seconds |
| API, one push message | 15 seconds |

## When something doesn't connect

| You see | Look at |
|---|---|
| Cloudflare's error page | `cloudflared`, `splitzy-ui`, or the whole site is down |
| `502` or `504` from nginx, while pages load | `splitzy-api`: is it running, and does the policy let `splitzy-ui` in? |
| `429` for many people at once | the client's address got lost on the way, see above |
| The API doesn't start | PostgreSQL: it applies migrations first |
| Emails and push stop, everything else works | RabbitMQ, or the outgoing ports |
