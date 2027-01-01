# Web app

The design since the redesign (#253). Commands, tests and folders: [`UI/README.md`](../UI/README.md). Colors and components, with examples: [`UI/docs/ui-parts.md`](../UI/docs/ui-parts.md).

## Pages

```mermaid
flowchart TD
  W["/welcome"] --> L["/login, /register"]
  L -. "/forgot-password, /setup-password,<br/>/verify-email" .-> L
  L --> H
  J["/join/:token"] --> G

  subgraph frame [signed in: main-layout]
    H["/dashboard<br/>Home"]
    AG["/all-groups<br/>Groups"]
    AC["/recent-activity<br/>Activity"]
    PR["/profile<br/>Account"]
    G["/group/:userId/:groupId"]
  end

  H --> G
  AG --> G
  AC --> E(["expense details"])
  G --> E
  H --> E
```

| Page | Answers |
|---|---|
| Home | What do I owe or get in total, with whom, what happened last? Settle up and remind from here |
| Groups | Where do I stand in each group? With search and a filter |
| Group | What was spent, who pays whom, what does the group spend per month and category? The search looks through the expenses and payments of this group, in the browser: the page has all of them. Its limits: [Paging](tech-choices.md#paging) |
| Activity | What happened in all my groups? Expenses open from here, also deleted ones, to restore them |
| Account | Name, password, theme, deleting the account |

`/terms` and `/privacy` are open to everyone. The `:userId` in a group's address is ignored: a link may come from someone else, and the page shows the signed-in person.

**Forms are dialogs over the page** (add an expense, settle up, members, expense details), not pages of their own. They are loaded when first opened.

## One layout switch, two themes

- **1024px** is the only breakpoint for the layout. From there: a sidebar with the groups, and the sections of a group side by side. Below: a bottom bar with a plus in the middle, and the sections of a group as tabs. Dialogs fill the screen.
- **Light and dark** follow the device until someone chooses on the Account page. The choice stays in that browser. `index.html` sets it before the first paint, so nothing flashes.
- Templates use color names, never hex values, so both themes come for free.

## State

There is no state library.

```mermaid
flowchart LR
  P[page or dialog] -- save --> S[SplitzService]
  S -- request --> A[API]
  A -- answer --> S
  S -- "changed$" --> D[DashboardStore]
  S -- "changed$" --> O[open group, Activity, details]
  D --> F[sidebar, Home, Groups]
```

- **`SplitzService`** makes the API calls. Each one that changes balances, groups or members announces it on `changed$`.
- **`DashboardStore`** keeps the dashboard's answer for the frame and all pages, and loads it again on `changed$`. The numbers come from the server: the app never adjusts a balance itself.
- It also knows which currency Home shows: the one picked last in that browser, otherwise one the person owes in. A person's card says what else is open with them in another currency. People with one currency see no choice.
- During a reload the last numbers stay on the screen. When someone signs in or out, everything is dropped.

## Saving once

- The forms for expenses, groups and payments send an `Idempotency-Key`. The same content gets the same key again, so "try again" after a lost connection doesn't add an expense twice. Changed content gets a new key.
- Reads give up after 10 seconds, writes after 30: the API may finish a write after the app stopped waiting.
- **There is no offline queue.** Offline, a bar says so, and a form keeps what was typed. An earlier version stored requests with their tokens and never sent them.

**Undo** after deleting an expense or recording a payment is a second request (restore, take back), not a delayed first one. So balances are right at once, for everyone.

## When something fails

| What | The person sees |
|---|---|
| A save | the reason inside the form, which stays open |
| A reload of a page that has data | the old numbers, and a note that they may be old |
| The first load of a page | "Splitzy isn't responding", with Try again at the same address |
| 401 | nothing, if the refresh works; otherwise the welcome page |
| A group that is gone or not theirs | "We can't find that group" |

## Older APIs

The web app goes out after the API, but it still has to work with the API before it, for example after a rollback. It asks `capabilities` before offering several payers or a date and note, and leaves out what an answer doesn't have. Amounts without a currency are in rupees.

## Privacy and security

- No ads, no analytics. The only script from elsewhere is Google's sign-in button, on the login and sign-up pages.
- The console never gets an answer of the API or its error, only the status: they can hold tokens and addresses. A test checks this.
- nginx refuses to be framed, and caches only files with a hash in their name.

## What every change is measured by

- Money is right to the paisa, and formatted the way of its currency: ₹1,23,456.00 but $123,456.00. The `money` pipe doesn't compile without a currency, so a dollar can't be shown as a rupee by accident.
- Usable by keyboard and screen reader. The end-to-end tests run axe on the pages and dialogs they open, at 1366px and 412px.
- The first download stays under 500 kB uncompressed; the build fails above it.

Known gap: opening the expense form in a group of about 100 people is slow on slow phones (#276).
