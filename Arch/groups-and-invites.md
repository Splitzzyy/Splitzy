# Groups and invites

Code: `GroupController`, `GroupMembershipController`, `Models/Group.cs`, `Models/GroupInviteLink.cs`.

## Who may do what

There are two roles: the **creator** and a **member**.

| Action | Member | Creator | No known creator |
|---|---|---|---|
| Add, edit, delete, restore expenses | yes | yes | any member |
| Record a payment, take it back | yes | yes | any member |
| Add people by email, get the invite link | yes | yes | any member |
| Reset or turn off the invite link | no | yes | any member |
| Rename, delete or restore the group | no | yes | any member |
| Remove a member | no | yes | nobody |
| Leave | yes | no, delete the group instead | any member |

"No known creator" is a group older than the column, or one whose creator deleted their account with no other registered member to take over. Any member may delete it then, so that no group is stuck for good. Removing people stays closed.

Deleting, leaving and removing need settled balances: the whole group's for deleting, that person's for the others. The last member can't leave, only delete.

The group overview tells the client what applies: `canDelete`, `canRename`, `canRemoveMembers`.

## Deleting and restoring a group

- **Deleting hides the group** (`groups.deleted_at`). For everyone it is gone: lists, totals, its page, the invite link. Requests for it get the same answer as for a group that the caller isn't in.
- **Every member sees who deleted it** in Activity: `Riya deleted the group "Goa trip"`.
- **Restoring works for 30 days**, from that line, for those who may delete the group. Everything comes back as it was. Balances can't be wrong then, because only settled groups can be deleted and nothing can change in a hidden one.
- **After 30 days** the hourly cleanup erases the group with everything in it, also its line in Activity.
- **Deleting an account** also takes the person out of hidden groups.

The rule is in one place: query filters in `SplitzyContext` leave out deleted groups, their memberships and their invite links. Every read and write goes through the membership, so new code gets it for free. Expenses, payments, balances and the activity log have no filter of their own: a query on them has to start from the caller's memberships, or it also finds what is in deleted groups. Only restoring, the activity feed, account deletion and the cleanup use `IgnoreQueryFilters`.

## Limits

A group has at most 100 members, and one request adds at most 50 emails.

## Adding someone by email

They become a member at once, with or without an account.

```mermaid
stateDiagram-v2
  [*] --> Placeholder: unknown email added to a group
  [*] --> Unverified: signs up
  Placeholder --> Unverified: signs up (same row)
  Placeholder --> Registered: signs in with Google
  Unverified --> Registered: opens the link in the email
  Unverified --> Registered: signs in with Google
  Registered --> Deleted: deletes the account
```

A **placeholder** is a normal `users` row without a password. Expenses can be split with it right away. When the person signs up, the same row becomes their account, so nothing has to be moved. Clients show "Pending" until then.

## Joining with a link (#236)

One link per group, valid for 7 days. Asking for it again doesn't extend it.

```mermaid
sequenceDiagram
  participant P as Person with the link
  participant W as Web app
  participant A as API
  P->>W: opens /join/{token}
  opt not signed in
    W->>W: remember the token for 24 hours
    P->>W: signs in or signs up
  end
  W->>A: join/preview
  A-->>W: group name, creator's first name, member count
  P->>W: Join
  W->>A: join
  A->>A: lock the group, check link and size again
  A-->>W: groupId
```

**The token isn't stored.** The row has a random `link_id` and the SHA-256 of the token. The token is an HMAC of the id with a server key (`InviteLinks:Key`). So any member can be shown the same link again, but a copy of the database isn't enough to join. For the same reason, these answers aren't kept for idempotent replays.

**Changing the key** replaces a group's link the next time a member asks for it.

**Unknown, reset and turned-off links get the same answer**, so guessing tells nothing. An expired link says so.

**Turning the link off** lasts until the creator resets it. It works before a link exists too, so nobody else can create one by asking.
