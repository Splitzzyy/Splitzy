# Splitzy web app

Angular 20 (standalone components, Tailwind CSS 4) front end for the Splitzy API. In production it is served by nginx, which also forwards `/api/*` to the API, so the site and the API share one domain.

## Commands

```bash
npm install
npm start                                              # dev server on http://localhost:4200 (all interfaces)
npm run build                                          # production build into dist/splitz1
npx ng test --watch=false --browsers=ChromeHeadless    # unit tests (Karma + Jasmine)
```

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
- `nginx.conf`: template rendered at container start. `API_UPSTREAM` (default `http://splitzy-api:8080`) is where `/api/*` goes.
- `webpack.config.js`: production builds strip `console.log/info/warn/debug/trace` calls.

## Layout

| Path | What |
|---|---|
| `src/app/app.routes.ts` | Routes; pages behind login sit under `layout/main-layout` |
| `src/app/interceptors/` | Auth (bearer token, refresh on 401, one refresh at a time), request timeout |
| `src/app/splitz/services/` | `SplitzService` (API calls, toasts), token storage and refresh (shared across tabs with a Web Lock), API availability |
| `src/app/splitz/dashboard/` | Dashboard and the group page with the expense, group, member and settle-up modals |
| `src/app/splitz/utils/` | Paise-exact split maths, API error messages, expense categories |
| `src/app/testing/` | Test helpers |
| `e2e/` | End-to-end tests; `app.ts` holds the steps they share |

## Docker

`docker build -t splitzy-ui .` builds the app (production configuration) and an nginx image serving it.
