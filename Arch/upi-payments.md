# Paying by UPI (planned)

**Nothing here is built.** This is the design under discussion, with the reasons. External facts were checked on 2026-12-31.

Today Splitzy only records a payment that people made elsewhere, see [Settling up](expenses-and-balances.md#settling-up). The plan is to help with making it: show whom to pay and how much, and open the UPI app.

**Splitzy never touches the money.** The payment runs between the two UPI apps and banks.

## Recommendation

**Build the small version: the UPI ID with a Copy button, and a QR code.** Add the button that opens the UPI app only if the [test](#test-before-building) passes. It is a good feature, but not the next one to build.

For it:

- Splitzy only has rupees, and settling up is where people leave it to pay. This makes that step shorter.
- No fees, and Splitzy never touches the money.
- If UPI apps refuse links, Copy still works.

Against the full version now:

- A "Pay" button that UPI apps refuse looks as if Splitzy is broken.
- The gain is modest. Friends often have each other's number and can already pay with it; this saves asking and typing, not the payment.
- The UPI ID is sensitive and has to be protected for as long as it is stored.

Order:

1. Do the ₹1 test on phones. It costs almost nothing and answers the biggest unknown.
2. Ask 5 to 10 users: "Would you save your UPI ID in Splitzy?" It only helps when the person who is paid has added theirs.
3. Build [one payment across groups (#305)](https://github.com/Splitzzyy/Splitzy/issues/305) first. Home shows one net amount per person, and UPI should pay that in one go.
4. Build the small version, with the identity check before a change and the updated privacy page.
5. Add the button, if the test passed.

**Drop it** if most users don't want to share their UPI ID, or if we don't want to hold that data. Splitzy works without it.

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

| What | Cost |
|---|---|
| UPI link and QR code | Free. No payment gateway, no contract, no fee per payment |
| Making the QR code | Free, but it needs a small library or our own code; neither app has one for this today |
| Server | One more column and one small request; no new service |
| Work | Medium: API, web, Android and privacy page, plus the test on phones |
| Upkeep | UPI apps change their rules without telling us, so the test has to be repeated now and then |
| Users | Payments between people are reported as free |
| Payment gateway, [not chosen](#not-chosen) | Fees, and business verification |

The fee of 0.4% from October 2026 is for merchants, on payments above ₹2,000 ([Terra Insight](https://www.terra-insight.com/insights/will-customers-be-charged-for-upi-payments-india/), [Angel News](https://angelnews.in/indianews/npci-revised-upi-mdr-framework-october-15-2026/)). These are secondary sources; check NPCI's own text before promising anything to users.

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

## Risks

A UPI ID alone can't take money from anyone: a payment always needs the payer's PIN. The likelihood is our estimate, not measured.

### Security

| Risk | Likelihood | Harm | Answer |
|---|---|---|---|
| Someone gets into an account and changes the UPI ID, so that payments go to them | Low | High: the money is gone | Confirm the identity again before a change, email the owner, and tell payers that it changed recently |
| An account with someone else's name | Low | High | Ask the payer to check the name in the UPI app before entering the PIN |
| UPI IDs leak, with the phone numbers in them | Low | High: spam and fraud calls | Store nothing else about payments, show the ID only to someone who owes, keep it out of logs, limit the requests |
| A QR code from another website would give it the UPI ID | Avoidable | Medium | Make the code inside the app |
| A UPI ID with characters that change the link | Low | Medium | Check the format on the server and URL-encode it |

### Payments

| Risk | Likelihood | Harm | Answer |
|---|---|---|---|
| **UPI apps refuse the link.** Developers report declines and warnings for links with a fixed amount to a personal UPI ID ([example](https://github.com/Jakuraa/nightlifez/pull/9), [another](https://github.com/imran786sd/syedsubhani/pull/23)); no official rule was found | High | Medium: the button is useless | Test first, and always offer Copy and the QR code |
| "I paid" without a payment. Splitzy has no proof that one went through | Medium | Medium: a wrong balance | As today: the receiver gets a push on Android and sees it in Activity, and the payment can be taken back. Coming back from the UPI app never records it by itself |
| Paid, but not recorded | Medium | Low: the debt still shows | Ask "Did you pay?" when the person comes back |
| Paid twice, because the first payment is pending or wasn't recorded | Low | Medium | Say to check the UPI app before trying again |
| The UPI ID is wrong or belongs to someone else. Only its format can be checked | Low | High | Show it in full, and ask the payer to check the name |
| The amount is above the limit of UPI or of the bank | Low | Low | The UPI app says so; paying in parts already works in a group |
| It works badly on iPhones, with several UPI apps installed | Unknown | Medium | Test; otherwise only Copy and the QR code there |

### Law and trust

| Risk | Likelihood | Harm | Answer |
|---|---|---|---|
| People expect Splitzy to refund or trace a payment | Medium | Medium | The [terms](https://splitzy.aarshiv.in/terms) already say that Splitzy does not move money. Say it in the form too, and that the bank or the UPI app helps |
| Storing the UPI ID without telling people first | Avoidable | High | Privacy page before the release, see [Personal data](#personal-data) |
| The rules or fees of UPI change | Medium | Low | No contract and no money in between, so the button can be removed at any time |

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
