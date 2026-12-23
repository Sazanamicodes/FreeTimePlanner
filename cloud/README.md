# FreeTimePlanner cloud edition

This .NET 10 Blazor WebAssembly edition reuses the original planner UI and Core scheduling policies. The Interactive Server/SQLite projects remain in the repository root.

## Implemented

- Email/password account creation, sign in and sign out through Supabase Auth.
- Weekly calendar, date/time editing and deletion of scheduled events.
- Activity CRUD, repeatable/one-time activities, drag placement and tap-to-place for touch devices. Adding an activity never schedules it automatically.
- Overall weekly hours for weekdays/weekends, date-specific overrides and dynamic remaining free time for today. Daily overrides take priority and can be reset to overall hours. Past/future dates retain their own full availability.
- Goals, linked activity creation, short-term weekly hours and the original weighted popup policy. No progress percentage UI.
- Manual suggestions and automatic in-page popups, accept, skip today and maybe-later priority increases.
- Supabase persistence for activities, schedules, availability, decisions and goals. Acceptance writes a schedule and its decision in one transactional REST batch. Goal links are embedded in the goal record, so links and goal save together.

## Run and configure

The owner has run supabase/schema.sql successfully. The browser publishable key and project URL are configured in src/FreeTimePlanner.Client/wwwroot/appsettings.json. Never put privileged keys or database passwords in client files.

Open FreeTimePlanner.Cloud.sln in Visual Studio and set FreeTimePlanner.Client as the startup project. Create a planner account separately from your Supabase dashboard account; confirm the email if requested. Sign in with the same planner account on other devices to use its cloud records.

Sign-in is stored in sessionStorage for the current tab and survives refresh. Five minutes without user activity clears it and returns to sign-in. The app is published on GitHub Pages; local SQLite data is intentionally not imported.

## Verification

The client builds with zero errors using .NET SDK 10.0.403 and the scratch-only in-process WebAssembly task override in work/inprocess-wasm.targets. Ordinary builds in this agent environment still fail with MSB4216 when launching an external task host; the workaround is not shipped in the project. A package-audit warning remains because the environment cannot access the audit cache/feed.

All 42 .NET tests and 10 browser session tests passed. Tests cover activity/schedule separation, date independence, scheduling conflicts, date moves, atomic acceptance requests, skip behavior, one-time acceptance, priority caps, weekly goal weights, future suggestion boundaries, stale availability and archiving. They use an in-memory JSON record adapter, not a live database.

The development server responded HTTP 200, and the updated account screen was verified in the browser. Authenticated calendar/goal workflows still need a browser check after the owner signs in. An anonymous table read returned HTTP 401; authenticated isolation between two accounts remains unverified.

## Remaining limitations

- The cloud version has automatic in-page suggestions but no connected background push sender. Closed-page phone notifications remain to be migrated.
- GitHub Pages deployment is configured in `.github/workflows/pages.yml`. Old local data is intentionally not imported.
- Conflict checks refresh cloud records and serialize writes within one browser service. Simultaneous changes from multiple devices can still race; database-enforced conflict checks are needed before relying on concurrent editing. Two-device concurrency is not claimed by these tests.

## GitHub Pages

Public URL after successful deployment: https://sazanamicodes.github.io/FreeTimePlanner/

The GitHub Actions workflow tests and publishes only this browser app, sets the repository base path, writes `.nojekyll` and a fallback `404.html`, then deploys the resulting static files. The public browser key is intentional; per-user privacy depends on the Supabase RLS policy in `supabase/schema.sql`. No database files or push credentials are published.

In GitHub repository Settings > Pages, choose **GitHub Actions** as the source before the first deployment. Pushes to master/main affecting cloud or shared Core trigger a deployment. The workflow can also be started manually from Actions.

Supabase Authentication > URL Configuration: set Site URL to the public URL above and allow that URL for email confirmation redirects. Existing confirmed users can sign in directly. This hosting does not need your PC to stay running.

The Blazor Release build and all 42 .NET tests and 10 browser session tests passed locally. The prepared artifact passed local HTTP checks for its repository base path, fallback page, CSS, configuration, Blazor loader and WebAssembly MIME type. A final browser automation check was unavailable. Simultaneous cross-device edits still need database-level conflict protection; background push notifications are not connected.

### Overall and daily availability

Use **Edit overall hours** above the selected day's agenda to set Monday–Friday and Saturday–Sunday ranges. Initial defaults are 18:00–23:00 on weekdays and 09:00–23:00 on weekends. **Edit this day**, or clicking a green free-time block, saves an override for that date only. **Use overall hours** removes the selected date's override. Changing the defaults preserves existing overrides and scheduled events. Suggestions and activity placement use the same effective range.

Weekly groups and daily overrides use separate IDs in the existing `availability` record kind. Both weekly groups are saved in one transaction. Existing date-only records remain readable; no SQL migration is required.

### Time selection

Overall hours and daily overrides use large From/Until buttons. Tap a time to open separate hour and minute columns, then choose Set. Cancel or Escape discards that picker draft. Save the surrounding form afterward to persist the range. Arrow keys, Home/End and Tab navigation are supported.

### Manual calendar placement and suggestion history

Place in calendar / dragging is an explicit choice and may reuse an activity at another available time. Prior accept/skip decisions do not block manual placement; duration, availability, active-activity and conflict checks still apply. A schedule and its acceptance record are saved together.

Automatic/manual suggestion cards exclude skipped activities for that day, one-time activities with an existing linked calendar entry, and repeatable activities already scheduled on that day. Eligibility follows current calendar entries, so deleting or moving an event does not leave a stale accepted decision blocking its old date. Historical decision records remain available without requiring a database migration.

### Suggestion dialog after calendar changes

Accepting an activity closes the suggestion dialog and returns to the calendar. Skipping the last suggestion also closes it. Successful edits/placements and dismissals defer automatic popups for five minutes; Find something to do remains available immediately. Automatic requests that started before an editor opened are discarded, so a stale response cannot interrupt the user afterward.

### Browser sign-in session

The app restores access/refresh tokens from tab-scoped sessionStorage before loading the planner. Passwords are never saved. Pointer, keyboard, wheel and touch interaction renew a five-minute idle window. Reloading and background API calls/token renewal do not renew that window. Expiry is checked on each API request and when a backgrounded tab becomes visible again, in addition to a timer.

Logout/expiry removes local session data immediately and makes a best-effort Supabase sign-out for the current session only. Refresh-token rotation is serialized; an expired request cannot restore sign-in or write an old operation into a different signed-in account. This is a browser-enforced idle timeout, not a change to Supabase's JWT lifetime or paid server-side session settings. Tab storage is normally cleared on close; browser tab/session restoration behavior varies, but the saved idle deadline is always checked before restoring sign-in.

Session checks run with `dotnet test tests/FreeTimePlanner.Cloud.Tests` and `node --test tests/browser-session.test.mjs` from this folder. They use mocked auth/JS services and a controlled browser clock; no real credentials or accounts are needed. The automated interactive browser check was unavailable.
