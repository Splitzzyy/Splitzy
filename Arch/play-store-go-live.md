# Going live on Google Play

What stands between the Android app and the Play Store, and the steps in order. Checked on 2026-12-29 against the released APK (Android 2.3.0, version code 25), the `android-redesign` branch of the Android repository, the live site and Google's help pages. Google changes its rules often: read the linked page again before each step.

**Today: not ready.** Three things in the app or on the website would stop it (B1 to B3), and a new personal developer account needs a test of 14 days before Google even considers the release (B4).

Who does what: **owner** = whoever holds the Play Console, Google Cloud and Firebase accounts. **Android** = the Android repository (`splitzy-android-app`, through issues there). **Web** = this repository.

## Blockers

| # | Blocker | Who | Done |
|---|---|---|---|
| B1 | The package name `com.splitzy.app` belongs to someone else on Play | owner decides, Android | [ ] |
| B2 | The app updates itself from GitHub, which Play forbids | Android | [ ] |
| B3 | No public page to ask for account deletion, and no privacy link in the app | Web, Android | [ ] |
| B4 | No Play developer account yet (assumed), and the test with 12 people for 14 days | owner | [ ] |
| B5 | Google sign-in must know the key that Play signs with | owner | [ ] |
| B6 | The release workflow builds an APK; Play wants an app bundle (AAB) | Android | [ ] |

### B1. The package name is taken

[`com.splitzy.app`](https://play.google.com/store/apps/details?id=com.splitzy.app) is a published app, also called "Splitzy", by dbaydev LLC: a cost splitter for trips. A package name exists once on Play, so ours can't be uploaded under it. Nothing we change in the app gets around that.

**Decide a new package name first.** Everything else (Firebase, Google sign-in, the Play entry) hangs on it, and it can never change after the first upload. Suggestion: `in.aarshiv.splitzy`, from our own domain. No Play page exists for it today; only the Play Console can confirm that it is free.

What a new name changes:

- [ ] `applicationId` in `Android/native/app/build.gradle.kts`, and the Firebase check there that compares with `com.splitzy.app`. The code namespace `com.splitzy.nativeapp` can stay.
- [ ] The release workflow, which also compares with `com.splitzy.app`.
- [ ] Firebase: add an Android app with the new name to the same project, and replace `google-services.json` in the build secrets.
- [ ] Google Cloud: a new Android OAuth client (B5).
- [ ] **People who have the app today.** For Android the new one is a different app: it is installed next to the old one, not over it. Groups and expenses are on the server, so signing in again is enough; home screen widgets have to be added again. See [Moving today's users](#moving-todays-users).

This matters outside Play too. Google is extending [developer verification](https://developer.android.com/developer-verification/guides/distributor-resources) to all ways of installing apps on certified devices, and tells developers to register their package names by March 1, 2027. Its [FAQ](https://developer.android.com/developer-verification/guides/faq) advises a different name if one is already in use. So staying with APKs from GitHub under the old name is not a safe way out.

**The display name.** At least two apps on Play are called "Splitzy" (the other is `com.badoualy.splitzy`), and both split expenses. Names don't have to be unique, but the [impersonation policy](https://support.google.com/googleplay/android-developer/answer/9888374) forbids a title or icon that can be mistaken for another app, and people will find the wrong one. At the least use a longer title and our own icon. Consider a new name while there are few users, and check for trademarks: that is a legal question this page can't answer.

### B2. The app updates itself

The app asks GitHub for a new version, downloads the APK and opens the installer. It has the permission `REQUEST_INSTALL_PACKAGES` for that. Play [doesn't allow](https://support.google.com/googleplay/android-developer/answer/16559646) an app to update itself in any way other than through Play, and [doesn't allow that permission](https://support.google.com/googleplay/android-developer/answer/12085295) for self-updates.

- [ ] Remove the permission from `AndroidManifest.xml`.
- [ ] Remove the update check, the download and the installer (`ui/AppUpdates.kt`, `data/ReleaseSource.kt`), with the banner and "Check for updates" in You.
- [ ] The "Update required" screen (`ui/RequiredAndroidUpdate.kt`) stays, but its button opens our Play page. Play's in-app update library can come later.
- [ ] Check the finished bundle, not only the source: libraries can add permissions.

**Recommendation:** ship through Play only and delete this code. A second build for GitHub would keep both alive, with twice the testing, for a way of installing that few people need.

### B3. Account deletion page and privacy link

The app already deletes accounts (You → Delete account), and so does the website. Two parts are missing:

- [ ] **Web: a public page such as `/delete-account`.** Play [asks for a web address](https://support.google.com/googleplay/android-developer/answer/13327111) where someone who no longer has the app can ask for deletion. It has to load without errors, name the app as in the store, and show the way to delete prominently. Our deletion is in the profile, behind the login, and `/privacy` only describes it far down. The page needs: the steps on the website, `info.splitzy@gmail.com` for people who can't sign in, what is deleted, what stays, and for how long. The texts are on the privacy page already.
- [ ] **Android: links to Terms and Privacy** in You, on sign-in and on sign-up. Written in Android pull request #57 (draft; issue #52), not released. It builds on #53, #51 and #49, so those go first, or the links move to a small pull request of their own.
- [ ] **Owner decides: unsettled balances.** Deletion is refused while a balance is open. The policy expects that a person can get their account deleted, and someone whose group never settles can't. Suggestion: say on the page that they can write to us, and agree on how we then delete by hand.
- [ ] **Web: update the privacy page** with the release (see [Data safety](#data-safety-form)).

### B4. Developer account and the closed test

| | Personal account | Organization account |
|---|---|---|
| Needs | government ID | a registered organization, a website and a D-U-N-S number, which is free but can [take up to 30 days](https://support.google.com/googleplay/android-developer/answer/13628312) |
| Fee | 25 USD, once | 25 USD, once |
| Closed test | [12 testers, opted in for 14 days in a row](https://support.google.com/googleplay/android-developer/answer/14151465) | not required by that rule |
| Shown on Play | your legal name and contact details: check in the form which ones | legal name, address, phone, email, D-U-N-S number |

- [ ] Choose the type. Without a registered organization it is personal.
- [ ] Use an account that the team can keep, with 2-step verification, and add a second person as admin.
- [ ] Find 15 to 18 testers, not 12: whoever leaves starts again at day 0, and below 12 the application isn't possible. They need Google accounts and should really use the app, because Google asks about it.
- [ ] After the 14 days, apply for production. Google says the answer usually takes up to 7 days, and it can ask for more testing.

### B5. Signing and Google sign-in

Play signs what people download. If Google makes that key, its fingerprint is not the one we registered, and Google sign-in fails **only in the version from Play**, which is easy to miss.

- [ ] Let Play create the app signing key. The package is new, so there is nothing to stay compatible with. Our present release key becomes the upload key.
- [ ] In Google Cloud, create an Android OAuth client with the new package name and the SHA-1 of the **app signing key** (Play Console, app signing page), and a second one with the SHA-1 of the **upload key** for builds that don't come from Play. If the Play Console shows more than one app signing fingerprint, register each.
- [ ] Check that the OAuth consent screen is published ("In production"). In "Testing" only listed accounts can sign in.
- [ ] Keep the upload key and its passwords in an encrypted backup, with two people able to get to it.

Push notifications need no fingerprint, only the new `google-services.json`.

### B6. App bundle

- [ ] The release workflow builds `:app:bundleRelease` and hands over the AAB. Upload the first one by hand; automate later, when it hurts.
- [ ] Version codes only go up: the next is at least 26. **Keep counting from today's number even though the package is new**, because the server's minimum version (`AppVersion:AndroidMinimumVersionCode`) is one number for both apps.
- [ ] Run lint and the unit tests in the release workflow. Today it builds without them.

## Already fine

| Rule | State |
|---|---|
| [Target API 36](https://support.google.com/googleplay/android-developer/answer/11926878) for new apps, since August 31, 2026 | Targets 36 |
| [16 KB memory pages](https://developer.android.com/guide/practices/page-sizes) | Both 64-bit libraries of 2.3.0 are aligned |
| 64-bit | Has arm64-v8a and x86_64 |
| Signing | Own release key; debug keys are refused by the build |
| Sensitive permissions | No location, contacts, storage or camera permission. Photos come from the system picker or the camera app |
| Advertising | No ads, no advertising ID |
| Privacy policy and terms | Live at `/privacy` and `/terms`, without a login |
| Deletion in the app | There |

## Steps in order

1. **Decide** (owner): package name, display name, type of account. Start the D-U-N-S request now if it is an organization.
   → verify: the Play Console accepts the package name.
2. **Open the account** and create the app: free, an app and not a game, default language English.
   → verify: identity confirmed.
3. **Change the app** (Android): B1, B2, B6 and the links of B3. Decide whether #49, #51 and #53 belong in the first version (see B3).
   → verify: unit tests and lint pass; the bundle has the new package name and no `REQUEST_INSTALL_PACKAGES`.
4. **Change the website** (Web): `/delete-account` and the new privacy text. Release `beta` to `main`.
   → verify: both open in a private window without a login.
5. **Set up Google Cloud and Firebase** (owner): B5 and the new Firebase app.
   → verify: step 6.
6. **Internal test.** Upload the bundle to the internal track, which has no waiting time, and install it **from Play** on real phones. Go through [the checks on a phone](#checks-on-a-phone).
   → verify: every box there is ticked.
7. **Fill in the store page and the declarations** (below).
   → verify: the dashboard shows nothing open.
8. **Closed test**, 14 days with 15 or more testers. Fix what they find; updates during the test are fine.
   → verify: 12 or more were opted in for 14 days in a row.
9. **Apply for production** and wait for the answer.
10. **Release.** The first production release can't go to a percentage of people; to start small, choose one country, such as India, and add others later. Later updates can go out in stages: 10 %, 50 %, everyone, with a look at Android vitals and the server in between. A version can't be taken back from phones: a fix is a new version with a higher code.
11. **Move today's users**, then switch off the GitHub releases.

**How long:** the fixed waits are 14 days for the test and usually up to 7 for the answer, so at least about three weeks after the closed test starts. Add up to 30 days if a D-U-N-S number is needed. Steps 1 to 7 come before that.

## Checks on a phone

On an installation from Play, on an old Android (7 or 8) and a new one (15 or 16):

- [ ] Sign up with email, confirm the address, sign in
- [ ] Sign in with Google, with an account that never used Splitzy
- [ ] Forgot password, from the email to the new password
- [ ] Create a group, add an expense, edit it, settle up
- [ ] Open an invite link from another app
- [ ] Scan a receipt, with the camera and from the gallery
- [ ] Get a push notification with the app closed, and tap it
- [ ] Refuse the notification permission: the app still works
- [ ] Add each widget, restart the phone, look again
- [ ] No network: messages instead of crashes
- [ ] TalkBack and the largest text size on the main screens
- [ ] Delete the account
- [ ] Set the minimum version above the installed one on a **test server**: the update screen opens our Play page

## Store page

| Item | Needs | State |
|---|---|---|
| Title | up to 30 characters | Draft below, depends on B1 |
| Short description | up to 80 characters | Draft below |
| Full description | up to 4000 characters | Draft below |
| Icon | 512 × 512 PNG | Export from the launcher icon |
| Feature graphic | 1024 × 500, JPEG or PNG without transparency | To make |
| Phone screenshots | [2 to 8](https://support.google.com/googleplay/android-developer/answer/9866151); better 4 or more, 1080 px or larger | To make, with invented names and amounts |
| Category | Finance | |
| Contact | `info.splitzy@gmail.com` and the website | There |
| Privacy policy | `https://splitzy.aarshiv.in/privacy` | Live |

**Title:** Splitzy: Split Group Expenses

**Short description:** Share expenses with friends, see who owes whom, and settle up.

**Full description:**

> Splitzy keeps track of what you share: a trip, a flat, a dinner.
>
> Add what each person paid. Splitzy works out who owes whom, exact to the paisa.
>
> • Groups for trips, flats and friends. Invite people by email or with a link.
> • Split equally or by exact amounts, paid by one person or several.
> • Scan a receipt. The text is read on your phone.
> • Record payments, in full or in part.
> • See what the group spends per month.
> • Notifications for new expenses, payments and reminders. Mute what you don't need.
> • Widgets for your home screen.
>
> No ads. Delete your account at any time once you have settled up.
>
> Splitzy doesn't move money. It isn't a bank or a payment service: it only records what you and your friends paid.

Describe only what is in the version you upload.

## Declarations in the Play Console

Suggested answers. Whoever submits them is responsible for them, so check each against the form.

| Form | Suggested answer |
|---|---|
| App access | "Restricted". Give a test account with email and password, already confirmed, in a group with a few expenses. No Google login and no code by email. It has to work at any time and from any country: make sure that Cloudflare doesn't stop the reviewers |
| Ads | No |
| Advertising ID | No |
| Content rating | Fill in the questionnaire. People can write text that others in their group see, so answer yes where it asks whether users interact |
| Target audience | 18 and over, or 13 and over. Not children: that brings the rules for families. Our terms name no minimum age yet; add the one you choose |
| [Financial features](https://support.google.com/googleplay/android-developer/answer/13849271) | Every app must answer. We hold and move no money and give no loans or advice: probably "My app doesn't provide any financial features". Read the list first, and answer again if payments (UPI) are ever added |
| Government, news, health | No |
| Data safety | Below |

### Data safety form

From the privacy page and the app. "Collected" means that it leaves the phone.

| Data | Collected | Why | Where from |
|---|---|---|---|
| Name, email address | Yes | Account, app functions | Sign-up, Google sign-in |
| User ID | Yes | Account | Our server |
| Other financial info | Yes | App functions | Expenses, shares, payments that people record |
| Other user-generated content | Yes | App functions | Names of groups and expenses, notes |
| Device or other IDs | Yes | Notifications | Installation ID and Firebase address |
| Diagnostics, app and device information | Yes | Analytics of Google's library | The receipt scanner (ML Kit) [reports usage and performance to Google](https://developers.google.com/ml-kit/android-data-disclosure) |
| Photos | No | | Receipts are read on the phone and not sent |
| Location, contacts, messages | No | | |

- Encrypted on the way: **yes**. People can ask for deletion: **yes**, with the address of the page from B3.
- The server logs the IP address of each request. Check in the form's help how to declare that.
- Compare with [Firebase's list](https://firebase.google.com/docs/android/play-data-disclosure) for the version of the library in the build.

The form and the [privacy page](https://splitzy.aarshiv.in/privacy) have to say the same. The page needs two changes, live at the same time as the Play version:

- [ ] The app no longer looks for updates on GitHub; Google Play installs them.
- [ ] The receipt scanner sends Google usage and performance data. The picture still isn't sent to us.

## Moving today's users

1. The new app is on Play in every country where people use the old one.
2. Publish one last GitHub version under the old package name that says: "Splitzy has moved to Google Play", with a button to our Play page. Its "Update required" screen opens that page too.
3. After some weeks, raise `AppVersion:AndroidMinimumVersionCode` above the last old version. **The new app must have a higher code than that**, or it is locked out too.
4. The old app stays on the phone until people remove it. While both are installed, Android can ask which one should open an invite link.

## Risks that don't block

- **Text by other people.** Members see each other's group names, expense names and notes, and anyone can be added by email. Google's rules for user content can ask for a way to report or block someone. Today a person can leave a group, and write to us. Be ready to explain that, or build a report button.
- **The first launch depends on one server.** Check backups and alerts before the release, and keep the time of the review free of server maintenance.
- **Preview library.** The app uses an alpha version of Material 3. Play allows that; test the screens on several phones.
- **Size.** The APK is 58 MB with four processor types in it. The bundle sends each phone only its own part, so the download is smaller.
- **Crash reports.** There is no crash tool in the app. Android vitals shows crashes of Play installations, which is enough to start.

## After the launch

- [ ] Answer reviews and mails to the contact address.
- [ ] Look at Android vitals after each release.
- [ ] Every August: raise the target API, or updates are refused.
- [ ] A new library, permission or kind of data: change the privacy page and the Data safety form **before** the release.
- [ ] Update the roadmap in the [README](../README.md) and this page.
