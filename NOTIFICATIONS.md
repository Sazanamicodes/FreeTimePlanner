# Phone notification setup

The app now supports Web Push through a service worker. This can deliver notifications when the webpage is closed or the phone is locked, subject to browser/OS permissions and delivery policies. The existing in-page popup remains separate and optional.

## What is implemented

- Enable notifications, separate schedule-reminder/free-time-suggestion switches, Save settings, Send test, and Turn off.
- Schedule reminders checked every minute, up to five minutes before an event starts. A stored receipt prevents repeatedly sending the same event reminder to the same device.
- Suggestions checked against actual free time. Successful suggestions are spaced randomly 30-60 minutes apart, within 08:00-23:00 in the configured timezone. Busy periods retry after five minutes.
- Notifications open the planner when tapped. They never schedule an activity automatically.
- Short five-minute delivery lifetime to avoid old reminders arriving much later. Expired browser subscriptions are disabled.
- Priority-weighted random suggestions: higher priority increases selection chances among fitting activities.

## Required before testing on a phone

1. Host the application at a reachable **HTTPS** URL with a trusted certificate. A phone's localhost address refers to the phone, not the Visual Studio PC. The app server must stay running with outbound HTTPS access to browser push providers. Stopping Visual Studio stops the notification scheduler. No hosting or deployment was performed in this change.
2. Configure `Push:Subject` in `appsettings.json` or the `Push__Subject` environment variable to your real HTTPS site URL or a real contact address such as `mailto:you@your-domain.com`. It is a VAPID sender identifier used by push services. This setting is intentionally blank until you supply it. No external notification provider account or Firebase SDK is required.
3. `Push:TimeZone` defaults to `Asia/Tokyo`. Keep the host's local timezone consistent with the calendar, which still stores local wall-clock times.
4. Protect access before exposing this personal planner publicly. The existing app is a single-user app without account authentication. The notification implementation does not turn it into a multi-user service.

VAPID keys are generated once and kept in `App_Data/vapid.json`; the private key is protected with ASP.NET Data Protection. Preserve that file, the Data Protection keys, the planner database, and `Notifications.db` across redeployments. App_Data is excluded from source control. Losing/rotating VAPID keys requires devices to subscribe again.

## Android

Open the HTTPS site in an updated browser that supports Web Push. In Phone notifications, choose your reminder options, tap Enable notifications, and allow the system permission prompt. Tap Send test. Home Screen installation is optional on supported Android browsers.

## iPhone / iPad

Use iOS/iPadOS 16.4 or later. Open the HTTPS site in Safari, use Share > Add to Home Screen, then open that Home Screen icon. Tap Enable notifications and allow the system prompt. Tap Send test. A regular Safari tab is not sufficient for iPhone Web Push. See [Apple's Web Push guidance](https://webkit.org/blog/13878/).

## Permission and testing limits

Permission is requested only from a direct tap on Enable notifications, including on iOS. The app's Send test reports whether the push service accepted the request; this does not prove the phone displayed it. Check notification permissions, Focus/Do Not Disturb, connectivity and the device itself if nothing appears. Delivery is not an exact alarm and can be delayed by the operating system. You may turn off this device from the app or phone/browser settings.

Build, notification policy, storage, and HTTP asset checks were performed locally. Real Android/iPhone background delivery still requires an HTTPS deployment and a subscribed physical device; it has not been verified here.

## Architecture

`Notifications/PushManager.cs` handles persistent VAPID credentials, subscriptions, and encrypted Web Push transport. `Notifications/PushDispatcher.cs` is an ASP.NET hosted background service; it continues independently of Blazor circuits. `Core/NotificationPolicy.cs` contains timing/provider rules. `Infrastructure/NotificationDbContext.cs` stores devices and receipts in a separate database. `wwwroot/service-worker.js` displays notifications; it does not cache pages or make Interactive Server work offline. `wwwroot/notifications.js` handles tap-based permission and browser subscription. The original planner tables remain intact.

Your [MDN link](https://developer.mozilla.org/en-US/docs/Web/API/Notifications_API/Using_the_Notifications_API) covers system notification display and permissions. The Push API and server sender supply the closed-page delivery layer.
