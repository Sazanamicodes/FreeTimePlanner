# FreeTime Planner

.NET 10 Blazor Web App (Interactive Server), ASP.NET Core, EF Core, and SQLite.

Open `FreeTimePlanner.slnx` in Visual Studio 2026. Set **FreeTimePlanner.Web** as Startup Project, select **http**, then F5. Use the ASP.NET and web development workload and .NET 10 SDK. This workspace includes a local SDK under `../../work/dotnet`; `Open-VisualStudio.ps1` launches the IDE with that SDK, and `Run-Local.ps1` builds/tests/runs from PowerShell. A normal SDK installation is preferable for ongoing development.

```powershell
dotnet restore
dotnet build
dotnet test
dotnet run --project src/FreeTimePlanner.Web --launch-profile http
```

## Structure

- Core: framework-independent models, free-time detection, ranking, weighted random choice, notification timing rules.
- Infrastructure: SQLite EF mappings, application operations, notification storage.
- Web: responsive Blazor components, ASP.NET host, push sender/background dispatcher.
- Tests: interval/ranking/notification policy unit tests and SQLite integration tests.

Web depends on Infrastructure and Core. Each operation creates its own DbContext, avoiding long-lived tracked contexts in Blazor circuits. No microservices or separate API are needed for this personal app. Core can be reused in a future MAUI host. Mobile offline persistence/sync and a shared Razor library remain future work.

## Data

The original HTML supplies the weekly planner and card design. A byte-for-byte copy of the supplied empty database is retained at `src/FreeTimePlanner.Web/Data/FreeTimePlanner.template.db`. First startup copies it into App_Data and inserts a local personal user. Downloads originals are never modified.

Existing Users, Activities, Schedules, Suggestions and AvailabilityRules tables are preserved. EF maps their text IDs and existing column names. Accept/reject decisions use Suggestions. Removing activities archives them via IsActive; schedules can be deleted. An additive DateAvailability table is created when a date-specific availability change is first saved. Notifications use a separate Notifications.db. Keys and mutable databases stay in App_Data, excluded from source control.

## Current behavior

- Saving a want-to-do activity does not schedule it. Find something to do, previews and automatic popups share one suggestion-card design.
- An immediate opening check and a random 5-10 minute page timer can show fitting activities while the page is open. Preview is non-mutating. The server notification scheduler is separate; see NOTIFICATIONS.md.
- Add to today/selected day creates a schedule. Click any scheduled event to edit its date/time. Acceptance checks availability/conflicts and persists the schedule/decision in one transaction.
- Half-open intervals allow back-to-back events. Busy intervals are merged/clipped before finding free time. Ranked suggestions prioritize priority, interest, shorter duration, then ID. Random suggestions use priority as a weight.
- Maybe later increases each displayed activity's priority by one, capped at five, and does not reject it. Close/Escape only closes. Skip today rejects for that date. OneTime accepted activities are not proposed again; Repeatable activities can reappear on later dates.
- Free-time clicks edit availability for the **selected date only**. Yesterday, tomorrow and future same weekdays remain independent. Existing weekly rules are fallback defaults for dates without an override; otherwise default hours are 09:00-23:00.
- Only today's free-time display shrinks with the clock, at minute boundaries. Past/future dates retain their own calculated ranges. Stored availability and schedules are preserved. Manual suggestions avoid scheduling into the past.
- Place in calendar then click a free block explicitly schedules an activity. Placement rejects conflicts, expired gaps and activities too long for a slot.

## Scope and setup

This remains a single-user local-time calendar without account authentication or calendar timezone conversion. Use localhost for local development. HTTPS hosting, access protection, an always-running server and per-device permission are needed for phone Web Push; see [NOTIFICATIONS.md](NOTIFICATIONS.md). No deployment or physical-phone delivery has been performed here.

Activity deadlines/descriptions, recurring schedule generation, and pending/expired suggestion lifecycle remain future work. Baseline and review EF migrations before future changes to the original tables. Existing historical decisions are retained when an accepted schedule is later edited or deleted.
