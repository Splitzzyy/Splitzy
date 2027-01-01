# Shared parts of the web app

Colors, font and button classes are in `src/styles.css`, the components in `src/app/shared`. Import a component in `imports: [...]`.

**One breakpoint: 1024px.** Below it is the phone layout, from it the desktop layout: `flex-col lg:flex-row`. Dark mode is `data-theme="dark"` on `<html>`, from `ThemeService` (`theme.dark()`: the choice on the profile page, otherwise the device), and the color names below switch by themselves: no `dark:` and no hex values in new templates.

## Colors, corners, text

Use the names as Tailwind classes: `bg-card`, `text-owe`, `border-line`. In component CSS: `var(--card)`.

| Name | For |
|---|---|
| `bg` `card` `soft` | page, cards, row hover |
| `ink` `mute` | text, secondary text |
| `line` `edge` | dividers and card borders, outline buttons |
| `brand` `on-brand` | main button and links, text on it |
| `tint` `on-tint` | active item, soft button |
| `hero` `on-hero` `on-hero-2` | the first card on Home |
| `get` `get-bg` / `owe` `owe-bg` | money you get / money you owe |
| `err` `on-err` `err-bg` | errors, delete |
| `track` `segment` `scrim` | inputs, grey buttons (`btn bg-track text-ink`) and bar background, selected option, behind dialogs |
| `food` `travel` `transport` `utilities` `housing`, each also with `-bg` | category colors, e.g. for a chart; `app-tile` uses them |

Corners: `rounded-card` (26px), `rounded-field` (14px), `rounded-dialog` (32px), first card on Home `rounded-[26px_26px_64px_26px]`. People and icons are round.

```html
<section class="rounded-card border border-line bg-card p-5 text-[15px] text-ink">
  <h2 class="text-lg font-bold tracking-[-.03em]">People</h2>
  <label for="name" class="font-medium">Name</label>
  <input id="name" class="h-[50px] w-full rounded-field bg-track px-4 aria-[invalid=true]:border-2 aria-[invalid=true]:border-err">
</section>
```

An input that says what is wrong once it is left (`touched`) gets `appLeftAfterPress`: the error then waits until the mouse button is up, so the page doesn't move under the press. `app-form-field` has it.

Every field has the limit of the API: `maxlength`, or a validator with a message where cutting off would go unnoticed (passwords). Browsers ignore `maxlength` on `type="number"`: import `AmountLimitDirective` there.

The font is Inter in the weights 400 to 800 (`font-normal` to `font-extrabold`), with ₹ − → • … and accented Latin letters.

## Buttons

`btn` plus one of `btn-main`, `btn-outline`, `btn-soft`, `btn-text`, `btn-danger`. 50px high, `btn-sm` 44px. They also work on `<a>`. Long texts wrap; add `flex-none` if a neighbour should shrink instead.

```html
<button type="button" class="btn btn-main"><app-icon name="plus" [size]="18" />Add expense</button>
<button type="button" class="btn btn-soft btn-sm">Remind</button>
<button type="button" class="btn btn-text text-err"><app-icon name="trash-2" />Delete group</button>
<!-- While saving: disabled, busy, and the text says so -->
<button class="btn btn-main" [disabled]="saving" [attr.aria-busy]="saving">{{ saving ? 'Saving expense' : 'Add expense' }}</button>
```

## Icons: `app-icon`

```html
<app-icon name="search" />                       <!-- 20px, line width 1.8 -->
<app-icon name="check" [size]="18" [stroke]="2.6" class="text-get" />
<button type="button" aria-label="Copy link"><app-icon name="copy" /></button>
```

Always hidden from screen readers, so a button with only an icon needs an `aria-label`. Names, checked by the compiler:

chevron-left, chevron-right, x, plus, house, activity, arrow-up, arrow-down, arrow-right, arrow-left-right, calendar, wallet, user-round, users, user-plus, search, search-x, utensils, luggage, car, zap, shopping-bag, receipt-text, cloud-off, link, unlink, refresh-cw, download, bell, check, circle-check, info, trash-2, pencil, log-out, copy, share-2, hand-coins, key-round, heart.

Another one: add its Lucide path to `src/app/shared/icons.ts`. All icons are in the first download, because the landing page is.

## Category icon: `app-tile`

```html
<app-tile [category]="expense.category" />       <!-- ExpenseCategory -->
<app-tile category="payment" />
<app-tile [category]="ExpenseCategory.Travel" [size]="36" />
<app-tile icon="users" />                        <!-- own icon, common color -->
```

| `ExpenseCategory` | Icon | Colors |
|---|---|---|
| Food | utensils | `food` |
| Travel | luggage | `travel` |
| Transportation | car | `transport` |
| Utilities | zap | `utilities` |
| Housing | house | `housing` |
| Shopping | shopping-bag | `tint` |
| Uncategorized, Entertainment, Healthcare, Education, Personal, Other, missing or unknown | receipt-text | `tint` |
| `'payment'` | arrow-left-right | `get` |

Groups have no type, so their icon and colors come from the name, everywhere the same. A name without a known word gets the common icon and one of six colors:

```html
<app-tile [look]="look(group.groupName)" />      <!-- readonly look = groupLook; from shared/group-look.ts -->
```

The header of a group and its spending have the same colors. For a bar or a dot: `strongColor(groupLook(name))` with `bg-current`, from `shared/tile.component.ts`.

`groupBalance(group.netBalance)` from the same file gives the words and the color: "You get ₹5,950.00", "You owe ₹2,180.50" or "Settled". `<app-start-with-group (create)="..." />` is what someone without a group sees.

## Person: `app-avatar`

```html
<app-avatar [name]="member.memberName" [userId]="member.memberId" [size]="36" />
```

The color comes from the user id: always pass it, so a person looks the same everywhere. Hidden from screen readers: show the name next to it.

## Money: `money` pipe

```html
<span class="tabular-nums">{{ amount | money }}</span>            <!-- ₹1,23,456.00, −₹2,180.50 -->
<span class="tabular-nums">{{ balance | money:'signed' }}</span>  <!-- +₹5,950.00, −₹2,180.50, ₹0.00 -->
```

`null` and `undefined` give an empty text. The minus is `−` (U+2212), not the hyphen: mind that in tests. In TypeScript: `new MoneyPipe().transform(amount)`.

## Dialog: `app-dialog`

A card of at most `maxWidth` from 1024px, full screen below. It is open as long as it exists: show it with `@if`, remove it on `(closed)`.

```html
@if (settling) {
  <app-dialog title="Settle up" maxWidth="460px" [busy]="saving" (closed)="settling = false" #dialog>
    <form id="settle-form" [formGroup]="form" (ngSubmit)="save()">
      <label for="amount">Amount</label>
      <input id="amount" formControlName="amount" autofocus>
      @if (error) { <p role="alert" class="text-err">{{ error }}</p> }
    </form>
    <div footer class="flex flex-col gap-3">
      <button form="settle-form" class="btn btn-main" [disabled]="saving" [attr.aria-busy]="saving">
        {{ saving ? 'Recording payment' : 'Record payment' }}</button>
      <button type="button" class="btn btn-outline" [disabled]="saving" (click)="dialog.close()">Cancel</button>
    </div>
  </app-dialog>
}
```

- **Body and footer:** everything goes into the scrolling body, except the element with the attribute `footer`, which stays at the bottom. No such element, no footer. The footer is outside the `<form>`, so its button needs `form="id of the form"`; then Enter works too.
- **Before the title:** an element with the attribute `lead`, such as an icon. Example: `members-dialog`.
- **A large amount:** `big-amount` from `styles.css` keeps ₹ and the field in the middle and makes long amounts smaller. Examples: `settleup`, `expense-modal`.
- **A choice from a list:** a plain `<select>`. `styles.css` gives its list our look; an option may start with an `<app-icon>`. Browsers that can't do that show their own list, without the icons.
- **A date:** `<app-date-picker [max]="latestDate" [(value)]="date" />`, with days like "2026-12-12" from 2000 on. Example: `expense-modal`.
- **Closing:** Escape, Back on Android, a click next to the card, the close button and `close()` send `(closed)` once. After saving, just set your flag to false; that doesn't send `(closed)`.
- **`busy`:** while true none of these closes it. The button that was disabled gets the focus back when `busy` ends.
- **`steady`:** while true, content that loads scrolls instead of making the card taller, so the buttons don't move away from under a click. Example: `expense-details`, while it asks about deleting or shows the history.
- **Focus** starts on the element with `autofocus`, otherwise on the close button, and returns to what opened the dialog.
- **Errors** belong into the dialog, with `role="alert"`. A toast is shown above it, below the title, but it can't be clicked and isn't read out while the dialog is open.
- **A question:** `small` makes it a box in the middle at every width, without a close button: put `autofocus` on the safe button. It can be shown over another `app-dialog`; Escape closes only the box. While the box is busy, make the dialog behind it busy too, otherwise Escape closes that one. Example: `members-dialog`.
- **In tests:** `(closed)` arrives a moment after the click (`await until(...)`). `expectSavedOnce` works with an `app-dialog`.

## Frame, balances and groups

`main-layout` draws the sidebar and the bottom bar. A page fills `<main>`: it brings its own padding, and no space for the bottom bar, which `<main>` keeps free (`--bottom-bar` is its height). `/group/...` has no bottom bar, so that page can have its own footer.

`DashboardStore` holds the dashboard's answer for the frame and all pages. Call `load()` when a page opens: it joins a request that is running.

```ts
readonly store = inject(DashboardStore);
readonly groups = computed(() => this.store.data()?.groupWiseSummary);  // data() is null until the first answer
ngOnInit() { this.store.load(); }                                        // store.failed(): offer to try again
```

Never reload it after saving: every method of `SplitzService` that changes balances, groups or members does (`changing(...)`, also for new ones), and pages with other data can listen to `changed$`. It is emptied when someone signs in or out.

## Expense details and activity rows

```ts
providers: [ExpenseDetailsStore],  // of the page: keeps what was opened until something changes
```
```html
@if (openId) {                     <!-- a dialog, or with [panel]="true" a card in the page -->
<app-expense-details [expenseId]="openId" [group]="{ groupId, groupName }" (close)="openId = null" (deleted)="openId = null" />
}
<li><app-activity-row [row]="row" (open)="openId = row.expenseId!" /></li>   <!-- one of activityRows(items), the items of getRecentActivity() -->
```

It loads, edits and deletes by itself. Reload your own data on `changed$` as usual, there is no output for an edit. `group` is only needed with an older API; with its `members` Edit opens without a request. On the page of the group itself add `[onGroupPage]="true"`, so that the group's name closes the details instead of leading there.

A row with `row.payment` opens a payment instead: `<app-payment-details [row]="row" [group]="row" (close)="..." (undone)="..." />`, with the same `[panel]` and `[onGroupPage]`. It shows what the row has and loads nothing. `target(row)` says what a row opens, "expense=23" or "payment=5".

From 1024px an expense has tabs: Receipt, History, and People when more than 5 share it. Below that the history follows the receipt.

Both look like a receipt to tear off, `app-receipt`: `<app-receipt title="Dinner" day="Thu 31 Dec 2026" [amount]="400" [category]="1">`. The category gives it its icon and colors, "payment" those of a payment. Plain `<dl>`, `<section>` and `<ul>` in it get the look of its lines; they need no classes.

In a list without days as headings, `showDay` on the row shows the day before the group; Home does that, with `getRecentActivity(false, 4)`.

`dayLabel(serverTime)` from `utils/day-label.util.ts` gives "Today", "Yesterday", "Sat 12 Dec" or "Sat 13 Dec 2025", in India's calendar. Don't use `new Date(...)` on a server time: it has no `Z`.
## When the server doesn't answer

A failed request never replaces the page: show the error where it was started, and keep the form open. Only a page that has nothing to show without its data is replaced by "Splitzy isn't responding". Its request says so, and only while the page is empty, not when it loads again after a change:

```ts
this.splitzService.onFetchGroupData(this.groupId, !this.overview());   // sets FILLS_PAGE, see api-availability.service.ts
```

This covers no connection, a timeout, a 5xx and a 429, not 400, 401, 403 and 404: a page handles those itself. "Try again" builds the page again at the same address, without reloading the browser. A dialog that is open stays; the page is replaced once it is closed.

## A page that only says something: `app-message-page`

```html
<app-message-page title="We can't find that group" text="It was deleted, or you're no longer a member.">
  <app-icon icon name="search-x" [size]="26" />
  <a routerLink="/dashboard" replaceUrl class="btn btn-main">Go to home</a>
</app-message-page>
```

It fills the window. Everything without the attribute `icon` comes below the card.

## Offline bar

`network-status-banner` is part of the page, at the top, and stays there while scrolling. It moves the page down, so something `sticky top-0` in a page goes below it (`z-index` under 45).

## Toast

```ts
splitzService.show('Expense added', 'success');                      // 2.5 seconds, 'error' 5
splitzService.show('You paid Riya ₹300.00', 'success', undefined, {       // 8 seconds, with Undo and Dismiss
  label: 'Undo', run: () => this.undo(settlementId)
});
```

It stays while the pointer or the focus is on it. `run` is called at most once, and the toast is gone by then.

With an action, the next Tab goes to its button. Signing out removes toasts with an action.

Short words without "successfully" or "!": "Expense added", "Changes saved". Errors say what to do: "Could not add the expense. Please try again."
