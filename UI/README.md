# Splitzy web app

Angular 20 (standalone components, Tailwind CSS 4) front end for the Splitzy API. In production it is served by nginx, which also forwards `/api/*` to the API, so the site and the API share one domain.

How the app is designed and why: [`Arch/web-app.md`](../Arch/web-app.md).

## Commands

```bash
npm install
npm start                                              # dev server on http://localhost:4200 (all interfaces), with the LIVE API
npm run build                                          # production build into dist/splitz1
npx ng test --watch=false --browsers=ChromeHeadless    # unit tests (Karma + Jasmine)
```

**`npm start` uses the live API** (`apiBaseUrl` in `environment.ts`), so what you add or delete there is real. To use an API on your computer, see [Contributing](../CONTRIBUTING.md#run-it-on-your-computer).

## End-to-end tests

Playwright drives the built web app against the real API in Chromium (1366 and 412px, with axe on the pages and dialogs it opens), Firefox and WebKit. It needs the .NET SDK and a throwaway PostgreSQL on this computer; the run makes a database `splitzy_e2e` there and drops it at the end.

```bash
npx playwright install                                 # once: the browsers
docker run -d --rm --name splitzy-e2e -p 127.0.0.1:55432:5432 -e POSTGRES_PASSWORD=test postgres:17-alpine
export SPLITZY_TEST_POSTGRES="Host=localhost;Port=55432;Username=postgres;Password=test"
npm run e2e                                            # builds both, then runs everything
npx playwright test -c e2e --project=phone settle      # without building again: one browser, one file
npx playwright show-trace test-results/.../trace.zip   # what happened in a failed test
```

`e2e/setup.ts` starts and stops the API (its log: `test-results/api.log`) and serves the web app; no email is sent. The build uses `environment.e2e.ts`, and `e2e/fixtures.ts` fails a test that asks for any other host, so the live site is never reached. New endpoints in `environment.ts` go into `environment.e2e.ts` too.

## Configuration

- `src/environments/environment.ts`: API base URL (`apiBaseUrl`), endpoint paths, Google client ID, refresh timing. Used by `ng serve` and tests.
- `src/environments/environment.prod.ts`: empty in git. The production build replaces `environment.ts` with it; the deploy workflow writes it from the `FRONTEND_ENV` secret (same shape, `production: true`, `apiBaseUrl: ''` so the browser calls `/api/...` on the domain that served the page). For a local production build, copy `environment.ts` into it and don't commit it.
- `nginx.conf`: template rendered at container start. `API_UPSTREAM` (default `http://splitzy-api:8080`) is where `/api/*` goes. `SITE_URL` (default `https://splitzy.aarshiv.in`) is put in front of the preview picture for shared links (`public/preview.png`): write it without a slash at the end and without quotes. Files with a hash in their name are cached for a year, `index.html` and the manifest are asked for again every time, text is compressed.
- `webpack.config.js`: leaves Angular's development code out of production builds.
- `angular.json`: a production build fails when the first download (JS and CSS, uncompressed) is over 500 kB; it is 426 kB now.

Never print an answer of the API or its error to the console, only the status: they can hold tokens and emails (`console-privacy.spec.ts`). `main.ts` turns off everything but `console.error` in production.

## Layout

| Path | What |
|---|---|
| `src/app/app.routes.ts` | Routes; pages behind login sit under `layout/main-layout` |
| `src/app/interceptors/` | Auth (bearer token, refresh on 401, one refresh at a time), request timeout |
| `src/app/splitz/services/` | `SplitzService` (API calls, toasts), `DashboardStore` (balances and groups for the frame and all pages), token storage and refresh (shared across tabs with a Web Lock), API availability |
| `src/app/shared/`, `src/styles.css` | Shared parts (dialog, icons, tiles, avatars, money) and the colors, light and dark: see [`docs/ui-parts.md`](docs/ui-parts.md) |
| `src/app/layout/main-layout/` | Sidebar, and the bottom bar below 1024px |
| `src/app/splitz/home-page/`, `signed-out/` | Landing page, and the frame of the sign-in, sign-up, password and email pages |
| `src/app/splitz/dashboard/` | Home, and the group page with the expense form, group form, members dialog and settle-up form |
| `src/app/splitz/all-groups/`, `recentactivity/`, `expense-details/`, `profile/` | Groups, Activity, one expense with its history, Profile |
| `src/app/splitz/join-group/`, `legal/` | The page behind an invite link; Terms and Privacy |
| `src/app/splitz/utils/` | Paise-exact split maths, API error messages, expense categories |
| `src/app/testing/` | Test helpers |
| `e2e/` | End-to-end tests; `app.ts` holds the steps they share |

## Docker

`docker build -t splitzy-ui .` builds the app (production configuration) and an nginx image serving it.
