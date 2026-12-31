# Paying by UPI (planned)

**Nothing here is built.** This is the design under discussion, with the reasons. External facts were checked on 2026-12-31.

Today Splitzy only records a payment that people made elsewhere, see [Settling up](expenses-and-balances.md#settling-up). The plan is to help with making it: show whom to pay and how much, and open the UPI app.

**Splitzy never touches the money.** The payment runs between the two UPI apps and banks.

## How it would work

```mermaid
sequenceDiagram
  participant P as Person who owes
  participant S as Splitzy
  participant U as UPI app
  participant R as Person who is owed
  R->>S: saves their UPI ID in the profile (optional)
  P->>S: opens settle up
  S-->>P: UPI ID, amount and QR code
  P->>U: opens the app or scans the code
  U-->>P: shows the name the bank has
  P->>U: enters the PIN
  U->>R: money
  P->>S: "I paid"
  S->>S: records the payment, as today
```

The QR code and the button use the same link:

```
upi://pay?pa=riya@examplebank&pn=Riya&am=500.00&cu=INR&tn=Splitzy
```

| Part | Meaning |
|---|---|
| `pa` | UPI ID of the person who is paid |
| `pn` | their name |
| `am` | amount in rupees; without it the payer types it |
| `cu` | always `INR` |
| `tn` | a short note |

Every value is URL-encoded. Leave out the merchant fields `tr` and `mc`: developers report that they get payments to personal UPI IDs declined ([example](https://github.com/psuvraneel-cyber/LiveDrop/pull/28)).

## Two steps

1. **The base:** the UPI ID with a **Copy** button, the amount and a QR code. This works without links from other apps being allowed.
2. **A button that opens the UPI app:** only if the [test](#test-before-building) passes.

## Cost

- **Splitzy:** nothing. No payment gateway, no contract, no fee per payment.
- **Users:** payments between people are reported as free. The fee of 0.4% from October 2026 is for merchants, on payments above ₹2,000 ([Terra Insight](https://www.terra-insight.com/insights/will-customers-be-charged-for-upi-payments-india/), [Angel News](https://angelnews.in/indianews/npci-revised-upi-mdr-framework-october-15-2026/)). These are secondary sources; check NPCI's own text before promising it to users.

## Personal data

| Data | Stored? |
|---|---|
| UPI ID | Yes, if the person adds it. It is personal data and often contains a phone number |
| UPI PIN, bank account, card, bank balance | Never. They stay in the UPI app |

Rules:

- Optional. It can be changed and removed at any time.
- Shown only to someone who owes that person at that moment, not to the whole group. So it has its own request and isn't part of the group or dashboard answers.
- Never in logs, emails, push notifications, Activity or history.
- Removed when the account is deleted, including from the stored answers of recent requests, see [Accounts and sessions](accounts-and-sessions.md). Backups keep it as long as the [privacy page](https://splitzy.aarshiv.in/privacy) says.
- The privacy page says all this **before** the release.
- India's data protection law (DPDP): the duties about notice and consent are reported to start in May 2027 ([Taxmann](https://www.taxmann.com/post/blog/analysis-indias-dpdp-act-and-rules/)). Asking clearly from the start prepares for it. This is not legal advice.

## Security

A UPI ID alone can't take money from anyone: a payment always needs the payer's PIN. What the design has to cover:

| Risk | Answer |
|---|---|
| Someone gets into an account and changes the UPI ID, so that payments go to them | Confirm the identity again before a change, email the owner, and tell payers that it changed recently |
| An account with someone else's name | Ask the payer to check the name in the UPI app before entering the PIN |
| "I paid" without a payment | As today: the receiver is notified, and the payment can be taken back |
| A QR code from another website would give it the UPI ID | Make the code inside the app |
| A UPI ID with characters that change the link | Check the format on the server and URL-encode it |

## Limits

- **UPI apps may refuse.** Developers report declines and warnings for links with a fixed amount to a personal UPI ID ([example](https://github.com/Jakuraa/nightlifez/pull/9), [another](https://github.com/imran786sd/syedsubhani/pull/23)). No official rule was found, so only a test on real phones can tell.
- **No proof of payment.** Splitzy can't know whether a payment went through. Coming back from the UPI app must never record it by itself.
- **iPhone:** choosing between several UPI apps may not work well. Not tested.
- **A wrong UPI ID:** the format can be checked, but not whose it is.

## Test before building

Pay ₹1 to a friend from Google Pay, PhonePe and Paytm, on Android and on an iPhone. Not done yet.

| Link | Google Pay | PhonePe | Paytm |
|---|---|---|---|
| With amount and note | | | |
| With amount, without note | | | |
| Without amount, with note | | | |
| Without amount and note | | | |
| QR code scanned from a desktop | | | |

## Not chosen

**A payment gateway** (such as Razorpay). It could confirm payments by itself, but brings fees, business verification and more rules, for payments between friends.

## What would change

- **API:** a new nullable column for the UPI ID on `users`, the profile, a request for the UPI ID of someone you owe, and account deletion.
- **Web:** profile, the settle-up form, the QR code and the privacy page.
- **Android:** the same in the app, as an issue in splitzy-android-app.

## Open questions

- [ ] What do the UPI apps allow (the test above)?
- [ ] How does someone who only signs in with Google confirm a change?
- [ ] How long does "changed recently" show?
- [ ] Should a payment also store its method and a note?
- [ ] With [one payment across groups (#305)](https://github.com/Splitzzyy/Splitzy/issues/305): one link with the net amount?
