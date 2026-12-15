# Splitzy web app

Angular 20 (standalone components, Tailwind CSS 4) front end for the Splitzy API. In production it is served by nginx, which also forwards `/api/*` to the API, so the site and the API share one domain.

## Commands

```bash
npm install
npm start                                              # dev server on http://localhost:4200 (all interfaces)
npm run build                                          # production build into dist/splitz1
npx ng test --watch=false --browsers=ChromeHeadless    # unit tests (Karma + Jasmine)
```

## Configuration

- `src/environments/environment.ts`: API base URL (`apiBaseUrl`), endpoint paths, Google client ID, refresh timing. Used by `ng serve` and tests.
- `src/environments/environment.prod.ts`: empty in git. The production build replaces `environment.ts` with it; the deploy workflow writes it from the `FRONTEND_ENV` secret (same shape, `production: true`, `apiBaseUrl: ''` so the browser calls `/api/...` on the domain that served the page). For a local production build, copy `environment.ts` into it and don't commit it.
- `nginx.conf`: template rendered at container start. `API_UPSTREAM` (default `http://splitzy-api:8080`) is where `/api/*` goes.
- `webpack.config.js`: production builds strip `console.log/info/warn/debug/trace` calls.

## Layout

| Path | What |
|---|---|
| `src/app/app.routes.ts` | Routes; pages behind login sit under `layout/main-layout` |
| `src/app/interceptors/` | Auth (bearer token, refresh on 401, one refresh at a time), request timeout, offline queue |
| `src/app/splitz/services/` | `SplitzService` (API calls, toasts), token storage and refresh (shared across tabs with a Web Lock), API availability, receipt OCR |
| `src/app/splitz/dashboard/` | Dashboard and the group page with the expense, group, member and settle-up modals |
| `src/app/splitz/utils/` | Paise-exact split maths, API error messages, expense categories |
| `src/app/testing/` | Test helpers |

## Docker

`docker build -t splitzy-ui .` builds the app (production configuration) and an nginx image serving it.
