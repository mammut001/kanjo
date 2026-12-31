# Kanjo Pro (iPhone)

The iPhone app stays free to download. **Kanjo Pro** is a one-time, non-consumable
in-app purchase (not a subscription) that unlocks the widgets and a few extras. The
Mac app is unaffected and stays free and open source.

- Product id: `com.lanshuagent.kanjo.ios.pro` (`ProEntitlement.productID`)
- Price: set in App Store Connect (USD 7.99 since 2026-12-30). The app never hard-codes a
  price or currency; it shows `Product.displayPrice` from StoreKit.
- Code: `ios/Shared/ProEntitlement.swift` (shared with the widget, no StoreKit),
  `ios/Kanjo/Data/ProStore.swift` (StoreKit 2), `ios/Kanjo/Views/ProPaywallView.swift`.

## What is gated

| Free | Kanjo Pro |
|---|---|
| Overview with **All time** and **Today** | Home Screen and Lock Screen **widgets** (all of them) |
| Quotas tab | **Widget order** sheet (opening it while locked shows the paywall) |
| Project / agent / model drill-downs | **Usage share card** (share button on Overview) |
| Subscriptions page (totals, renewals, manual entries, renewal reminders, subscription value) | Every other **time range**: 7d, 30d, Last week, Since reset, Billing cycle |

Locked time ranges stay visible in the range menu with a lock symbol; choosing one opens
the paywall and leaves the current range alone. The range menu is one shared component,
so the drill-downs follow the same rule.

Sample mode (`Preview Sample Data`, used by App Review) is **locked too**, so a reviewer sees
the gates. A real purchase unlocks it there as well, so the reviewer can see what they bought.
A grandfathered unlock does not apply in sample mode; the paywall then says to exit the sample
data instead of offering the buy button.

### Widgets when locked

Every widget family renders a calm locked state (Kanjo mark, "Unlock widgets with Kanjo
Pro"). Tapping it opens the app on the paywall through the `kanjo://pro` deep link
(handled in `RootView.handleOpenURL`, next to `kanjo://usage` and `kanjo://overview`).

The widget extension never calls StoreKit. The app writes the result to the App Group
defaults (`proEntitlement.unlocked`, `proEntitlement.source`) and calls
`WidgetCenter.shared.reloadAllTimelines()` when it changes; widgets read it through
`ProEntitlement.isUnlocked()`. When locked, widgets also skip the iCloud fetch.

## Grandfathering

Anyone whose **first install** of the app is a build **before** the first paywall build keeps
everything for free, forever.

- The first install is read from StoreKit 2 `AppTransaction.shared`. On iOS its
  `originalAppVersion` is the build number (`CFBundleVersion`) of the first install, as a
  string.
- `ProEntitlement.isGrandfathered` compares it as an integer with
  `ProEntitlement.firstPaywallBuild` (currently **6**): `originalAppVersion < 6` is
  grandfathered; `6`, `7`, ... are not.
- A value that is not plain digits (the sandbox and TestFlight report `"1.0"`), a result that
  fails signature verification, or a non-production environment is **not** grandfathered.
  Test and review installs therefore never get Pro for free.
- **Release rule:** the paywall must ship in a build number `>= firstPaywallBuild`, and every
  earlier build must have been free (the live 0.6.14 and 0.6.16 build 5 are). Do not raise
  the constant after the paywall has shipped, and never ship a build with a number below it.
  `MARKETING_VERSION` plays no part.

### Never revoke because of a bad network

`ProStore.refreshEntitlement()` runs on launch, on every `Transaction.updates` event and when
the app returns to the foreground. It combines two sources:

1. `Transaction.currentEntitlements`: a verified, non-revoked purchase of the product unlocks.
2. `AppTransaction.shared`: the grandfathering check.

If neither gives a definite answer (offline, `AppTransaction` unavailable or unverified, an
unverified Pro transaction) the cached value is **kept**. The cache is only cleared when the
evidence is complete and says no (for example, a refunded purchase on a build that is not
grandfathered).

## Debug launch arguments (DEBUG builds only)

| Argument | Effect |
|---|---|
| `-unlockPro` | Forces Pro on, without StoreKit. Also wins over sample mode, so sample-data screenshots can show Pro. |
| `-lockPro` | Forces Pro off, without StoreKit. With `-widgetGallery`, every gallery state renders locked. |

Without either, the normal StoreKit path runs. The forced value is written to the App Group so
the widget extension follows it. `-widgetGallery` also appends a "Kanjo Pro locked" row.
Locally, the `Kanjo` scheme runs with `ios/Configuration.storekit`, so the purchase sheet works in
the simulator without App Store Connect (the file is for local testing only and is not part of
the shipped app).

## Create the in-app purchase in App Store Connect

1. App Store Connect > My Apps > Kanjo > **Monetization > In-App Purchases** > **+**.
2. Type: **Non-Consumable**.
3. **Reference Name**: `Kanjo Pro` (internal only).
4. **Product ID**: `com.lanshuagent.kanjo.ios.pro` (must match exactly; it cannot be changed or
   reused later).
5. **Price Schedule**: set the base price to USD 7.99 and keep the automatic worldwide
   prices, or adjust countries as you like.
6. **Availability**: all regions the app is sold in.
7. **Family Sharing**: off (the StoreKit test file also has it off).
8. **App Store Localization**: add a **Display Name** and **Description** for each language
   the app ships: `en`, `zh-Hans`, `fr`, `ja`, `de`, `es`, `hi`. Suggested text:
   - Display name: `Kanjo Pro`
   - Description (en): `Widgets, widget order, the share card and every time range. One purchase, no subscription.`
   Translate the description for the other six languages (the display name can stay `Kanjo Pro`).
9. **Review Information**: upload a **screenshot of the paywall** (open any locked feature, for
   example Widget order, and capture the sheet; 640 x 920 px or larger) and add a note, for
   example: "Tap the widget icon in the top bar, or choose a locked time range, to open the
   paywall." The purchase screenshot is required for the first submission.
10. Save. The product shows **Ready to Submit**. It must go to review **together with the app
    version that contains the paywall**: on that version's page, add it under **In-App
    Purchases and Subscriptions** before **Submit for Review**.
11. Test: add a Sandbox tester (Users and Access > Sandbox), or use TestFlight; the first
    purchase may take a few minutes to appear after creation.
12. Agreements, Tax, and Banking must show **Paid Apps** as active, or the product will not load
    (the paywall then shows "The price can't be loaded right now" with a Retry button).

## Updating from a free build

Widgets can reload after an automatic update and before the user opens the new app. Until the
app has completed its first entitlement check, a widget snapshot cached by the old build keeps
the widgets unlocked. The first check ends this, whatever its result.

## What this change could not verify

A real sandbox or TestFlight purchase, and a real device, need the product to exist in App Store
Connect, so only StoreKit Test (`SKTestSession` with `Configuration.storekit`) and the simulator
were used. Re-check on a TestFlight build after the product exists: buy, delete and reinstall then
Restore, and (from a build below 6) update to confirm that grandfathering fires.
