# Accounts and sessions

Code: `AuthController`, `UserController`, `Services/JWTService.cs`, `Services/UserSessions.cs`, `Services/SessionRevocation.cs`. In the web app: `token-refresh.service.ts`, `auth.interceptor.ts`.

The states of an account (placeholder, unverified, registered, deleted) are in [Groups and invites](groups-and-invites.md#adding-someone-by-email).

## Signing in

- **Email and password.** Salted PBKDF2. Older SHA-256 hashes still work once and are replaced at that login. The email has to be verified first.
- **Google.** The client sends Google's ID token, and the API checks it. Google has proven the address, so this also claims a placeholder or an unverified sign-up, and discards the password someone may have set there.

Login takes the same time and gives the same answer whether or not the account exists. "Forgot password" and "resend verification" always answer the same.

## A session is two tokens

| | Access token | Refresh token |
|---|---|---|
| What | JWT, signed | 64 random bytes; the database has only the hash |
| Lives | `Jwt:ExpiryMinutes` | 30 days, renewed at every refresh |
| Web keeps it in | `localStorage` | an `HttpOnly` cookie that scripts can't read |
| Android gets it in | the answer | the answer, with `X-Platform: mobile` |

An Android request must also *send* the refresh token in the body. If the cookie were accepted there, a script on a web page could set the header and read the new token from the answer.

## Refresh and reuse

Each refresh token works once and is replaced.

```mermaid
flowchart TD
  A[Refresh] --> L[lock the user, read the token again]
  L --> K{token}
  K -- unknown or expired --> R[401, cookie deleted]
  K -- valid --> N[mark as used, give out a new pair]
  K -- "used, less than 1 minute ago" --> G[401, cookie kept]
  K -- "used, longer ago" --> X["a copy is in other hands:<br/>end every session of the user"]
```

The minute is for two tabs or a retry that refresh at the same moment. The loser keeps its cookie, because the winner's answer has just replaced it.

**In the web app only one refresh runs at a time**, also across tabs, through a Web Lock. A tab that had to wait uses the token the other one stored. Only a rejected refresh (401 or 403) signs the person out. No connection, a timeout or a server error says nothing about the session.

## Ending sessions

| Event | This device | Other devices |
|---|---|---|
| Log out | ends | stay |
| Change password | gets a new session | end |
| Reset password | ends | end |
| Reuse of a refresh token | ends | end |
| Delete account | ends | end |

Logging out deletes this session's refresh token; its access token just runs out. Ending all sessions deletes the refresh tokens and push devices, and sets `users.sessions_revoked_at`. Access tokens issued before that are refused: at once on the API pod that did it, within a minute on others, which cache the time.

## Reset links

A signed token (`OtpJwt:ExpiryMinutes`) with its own key, so it can't be used as an access token. It contains a keyed digest of the current password hash, so it stops working as soon as the password changes. That makes it single-use without a table.

At most one reset or verification email per account every 2 minutes, counted per API pod.

## Deleting an account

Refused with `409` and the list of groups while a balance is open. Then, in one transaction:

1. Groups with nobody else in them are deleted.
2. Groups the person created pass to the registered member who has been there longest.
3. The person leaves every group.
4. Sessions, devices, settings and stored answers are deleted.
5. The `users` row becomes "Deleted user" with the email `deleted-<id>@deleted.invalid`.

The row stays because expenses and payments of other people refer to it. The old email can sign up again, as a new account.

What people are told is on the privacy page (`UI/src/app/splitz/legal/privacy.component.html`). A change to what is stored, for how long, or who gets it needs a change there too.
