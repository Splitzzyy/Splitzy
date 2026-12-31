# Notifications

Code: `Services/RabbitMQProducer.cs`, `Services/BackgroundServices/`, `Services/Push/`, `Templates/`.

## What is sent

| Event | Email to | Push to |
|---|---|---|
| Sign-up | the person: verify your address | |
| First sign-in with Google | the person: welcome | |
| Forgot password | the person: reset link | |
| Added to a group by email | the added person; an invitation if they have no account | the added person, with an account |
| Reminder | the person who owes | the person who owes |
| Expense added, edited, deleted, restored | | everyone on it, before or after the change |
| Payment recorded | | payer and receiver; one push with the net when it settles all groups with a person |

Nobody gets a push about what they did themselves. Joining by link, leaving, renaming and taking back a payment send nothing.

A person can turn off push by kind (expenses, settlements, groups, reminders) and mute single groups. Emails have no such setting. Push is Android only.

## From the change to the phone

```mermaid
flowchart LR
  A[change is committed] --> P[producer]
  P -- "persistent, confirmed" --> M[[main queue]]
  M --> C[consumer in the API]
  C -- sent --> X([done])
  C -- failed --> R[["retry queue<br/>one per delay"]]
  R -- "after its delay" --> M
  C -- "retries used up, or unreadable" --> D[[dead-letter queue]]
  D -. counted by .-> H["/api/health/queues"]
```

What to do about a message in the dead-letter queue: [runbook](../deploy/k8s/README.md).

Push uses the same setup with `.push` after each queue name, so it needs no settings of its own.

**A queue per delay.** The wait doubles with each retry, up to 15 minutes. RabbitMQ only expires messages at the head of a queue, so different waits can't share one. The delay is part of the queue's name, so changing the settings makes new queues instead of clashing with old ones.

**Lost or twice?** The producer waits for the broker's confirm. A failed message is confirmed in its next queue before it is removed from the old one. So a crash can deliver a message twice but not lose it. Phones collapse duplicates by `eventId`.

**When the broker is down**, a request waits at most a few seconds, and the change stays saved. Emails to people added to a group are tried again from memory for 2 minutes. If the API stops in that time, they are lost; an outbox table would fix that if it ever matters.

## Sending a push

Settings, mutes and membership are read when it is **sent**, not when it is queued: someone who has just left the group or turned it off gets nothing. A retry goes only to the devices that failed. A token Firebase no longer knows is deleted.

Messages carry data, not finished notifications: the app decides whether to show them. It must check `userId`, because a phone that was signed out offline can still be registered for someone else.

**New kinds:** installed apps drop a `type` they don't know. Deleted and restored expenses therefore go out as `ExpenseUpdated`, a deleted one with `deletedExpenseId` instead of `expenseId`.

## Reminders

Only the person who is owed can send one. The API works out the amount itself, as the dashboard shows it, and ignores the one in the request. At most one per pair in 24 hours, for all API pods together. The refusal is a `400`, because the Android app reacts to a `429` by pausing all its requests.

## Privacy

- An expense's note is never in an email, a push or a log.
- Logs have user ids, not addresses. SMTP errors can quote the address, so only the error's type is logged.
- Every value in an email is HTML-encoded: people choose group and user names.
