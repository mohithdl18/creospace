> **December 2026 redesign:** the app now has seven screens (Overview, Tasks board, Calendar, Production, Clients, Team, Notifications). Projects, workflows, sprints, reviews, equipment, leave, reports and automations were removed. See **docs/REDESIGN-2027.md** for what's where, the tier rules and how to update. Sections below that describe removed features are kept for history.

# CREO SPACE: Handover

Status as of 14 Dec 2026 (go-live update). **To take it live on your Windows laptop, follow [LAUNCH-RUNBOOK.md](LAUNCH-RUNBOOK.md).** This document covers what is built and verified, how to set it up, and how to finish the rest of the spec. Section numbers (§) refer to the original product brief.

---

## 1. Where things stand

| Area | Status |
|---|---|
| Backend (ASP.NET Core 10, Hot Chocolate GraphQL, EF Core + PostgreSQL, Identity, SignalR, Quartz) | **Built, compiled and tested** |
| Database schema (all §29 entities) + initial migration | **Built**, applied on start-up in dev/compose |
| Security (tiers, tenant isolation, JWT + rotating refresh, lockout, rate limits, audit log, two-step sign-in, instant revocation, security headers) | **Built and tested**; every permission in the matrix checked against the live API for all three tiers |
| Shared Razor UI (MudBlazor, design system from your references) | **21 screens + task detail panel built**, compiled and checked visually |
| .NET MAUI app (Windows, macOS, Android, iOS) | **Project written, not compiled here**: the build machine had no MAUI workload or Android/Xcode SDKs |
| Docker / Compose / CI / backup scripts | **Written**; compose file validated; backup → restore drill passed here with PostgreSQL tools; Docker image not built here (no Docker daemon) |
| Tests | **54 passing**: domain rules, the 18-step acceptance journey, sprints / workflows, team / calendar, files / reviews / notification settings, reports / automations / saved views / workspace settings, invite links, two-step sign-in, revocation, password reset, the full permission matrix, and the file purge job, all against real PostgreSQL |
| Load | **50 concurrent users, 2 minutes, 0 errors** (details in Phase 6 below) |
| Hosting | **Windows laptop + Docker Desktop + ngrok** (free plan, permanent `https://<name>.ngrok-free.app` dev domain) for now. Free-plan caps: 1 GB data out and 20,000 requests a month. The apps send ngrok's skip-warning header (Windows) or a non-browser user agent (Android) so in-app images and videos aren't blocked by ngrok's browser warning page. Upgrade paths: Tailscale Funnel (Appendix A) or Cloudflare Tunnel on a free domain (Appendix B); switching address means reinstalling the apps. creocreators.in stays on Vercel, untouched. (`deploy/windows/*.ps1`, docs/LAUNCH-RUNBOOK.md) |
| App releases & updates | **Release workflow** builds a Windows installer (Velopack) and a signed APK on each push; the server mirrors the latest GitHub release at `/updates/…` and `/download`; the apps show *Update now* (Windows: one click and restart; Android: one tap, then Android's install prompt). The update server is tested; the native app code is written but not compiled here. |

### The acceptance journey (§36) passes end to end

`tests/CreoSpace.Tests/Integration/AcceptanceJourneyTests.cs` runs every step through the real HTTP and GraphQL API against PostgreSQL:

1. Owner registers a workspace.
2. The owner invites a manager, a cinematographer and an editor; they accept from the emailed link.
3. The manager creates a client and a project.
4. The manager creates a production task.
5. The manager checks availability and books a shoot.
6. A clashing shoot is **blocked** (`SCHEDULE_CONFLICT`). A manager **cannot** override it; the owner **can**, with a reason that is written to the audit log.
7. The shoot shows on the master calendar and the cinematographer's calendar, but not on the editor's.
8. The cinematographer moves their task on the board. Creating a task, changing a deadline or approving is refused.
9. The cinematographer completes the shoot.
10. An automation creates **exactly one** editing task, even when completion is triggered twice.
11. The manager assigns the editor (with a capacity check).
12. The editor moves the card.
13. The editor submits v1. The editor **cannot** approve their own work.
14. The manager leaves a time-coded comment and requests changes.
15. The editor submits v2; v1 is kept.
16. The manager approves. The task moves to Approved with revision count 1.
17. Dashboard numbers update from live data.
18. The editor received notifications for the assignment, the revision request and the approval.

It also tests cross-organisation isolation (reads return nothing; writes by id get `NOT_FOUND`), stale drag-and-drop moves (`CONFLICT`, never silently overwritten) and unauthenticated access.

---

## 2. Setup steps

### 2.1 Prerequisites

- **.NET 10 SDK** (10.0.100 or later). `global.json` allows newer 10.0 feature bands.
- **PostgreSQL 16+**, or Docker.
- For the apps: `dotnet workload install maui`.
  - **Android:** Android SDK (installed with Visual Studio, or via `dotnet build -t:InstallAndroidDependencies`).
  - **iOS and macOS:** a Mac with Xcode 26+.
  - **Windows:** Windows 10 1809+ with Visual Studio 2026 (".NET MAUI" workload).

### 2.2 Run the backend locally

```bash
# 1. Database (any local PostgreSQL works)
docker run -d --name creo-db -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:16-alpine

# 2. Restore the pinned local tools (dotnet-ef)
dotnet tool restore

# 3. Run the API. Development settings auto-migrate the database and use a dev-only JWT key.
cd src/CreoSpace.Api
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5199 dotnet run
```

- GraphQL IDE (development only): http://localhost:5199/graphql
- Health check: http://localhost:5199/health
- Emails (invites, password resets) are **written to the API console** until SMTP is configured. Copy the invite link from there during development.

### 2.3 Run the UI without building the apps (fastest way to see it)

```bash
cd src/CreoSpace.DevHost
dotnet run --urls http://localhost:5200
```

Open http://localhost:5200 and choose **Set up a new agency workspace**. The DevHost renders exactly the same Razor UI as the MAUI app. It is a development tool only: one signed-in session per process, so use one tab.

### 2.4 Run the native apps

```bash
dotnet workload install maui
cd src/CreoSpace.App

# Android emulator (reaches your machine's API at 10.0.2.2:5199 in Debug)
dotnet build -t:Run -f net10.0-android

# Windows (run on Windows)
dotnet build -t:Run -f net10.0-windows10.0.19041.0

# macOS (run on a Mac)
dotnet build -t:Run -f net10.0-maccatalyst

# iOS simulator (run on a Mac)
dotnet build -t:Run -f net10.0-ios
```

**Release builds must point at your HTTPS API.** A release build without it refuses to start:

```bash
dotnet publish -f net10.0-android -c Release -p:CreoApiUrl=https://api.yourdomain.com
```

> **First compile of `CreoSpace.App`:** this project was written without a MAUI toolchain, so expect possible small fixes such as a missing `using` or a template file the SDK wants. Everything the app *runs* (`CreoSpace.UI`) is compiled and tested. The App project is a thin host: `MauiProgram.cs`, `MainPage.cs`, `SecureStorageTokenStore.cs` and the platform folders.

### 2.5 Deploy the server (Linux VPS, Docker)

```bash
git clone <your repo> creospace && cd creospace
cp .env.example .env
# Edit .env: POSTGRES_PASSWORD, JWT_SIGNING_KEY (openssl rand -base64 48), APP_PUBLIC_URL, SMTP_*
# APP_PUBLIC_URL is this server's public https address (e.g. https://space.creocreators.in). Invite links,
# password-reset links and email-confirmation links open small pages the API serves itself, so they work on any
# phone or computer, with or without the app installed.
docker compose up -d --build
docker compose logs -f api        # wait for "Now listening on: http://[::]:8080"
curl http://127.0.0.1:8080/health # → Healthy
```

The API binds to `127.0.0.1:8080`. Put HTTPS in front of it. The simplest option is Caddy (`/etc/caddy/Caddyfile`):

```
space.yourdomain.com {
    reverse_proxy 127.0.0.1:8080
}
```

Use the same address for `APP_PUBLIC_URL` and for the apps' `CreoApiUrl`. Compose sets `ReverseProxy__TrustForwardedHeaders=true` so rate limits and audit IPs see the real client rather than Caddy; keep the API port bound to `127.0.0.1` so nothing can bypass the proxy.

Caddy obtains the TLS certificate automatically. SignalR WebSockets pass through without extra configuration.

**Sizing:** a 2 vCPU / 4 GB VPS comfortably runs the API and PostgreSQL for a small agency.

### 2.6 Database migrations

- **Compose:** `MIGRATE_ON_STARTUP=true` applies pending migrations when the API starts.
- **Manual, for a controlled production rollout:** set `MIGRATE_ON_STARTUP=false`, then run:

```bash
dotnet tool restore
CREO_DB="Host=...;Database=creospace;Username=...;Password=..." \
  dotnet ef database update -p src/CreoSpace.Data -s src/CreoSpace.Data
```

- **After changing entities:**

```bash
dotnet ef migrations add <Name> -p src/CreoSpace.Data -s src/CreoSpace.Data -o Migrations
```

### 2.7 Backups and restore

```bash
deploy/backup.sh        # writes deploy/backups/db-<stamp>.dump and files-<stamp>.tar.gz, keeps 14 days
deploy/restore.sh deploy/backups/db-<stamp>.dump deploy/backups/files-<stamp>.tar.gz
```

Add a nightly cron (`crontab -e`) and copy backups off the server, e.g. with `rclone`:

```
30 2 * * * cd /opt/creospace && deploy/backup.sh >> deploy/backups/backup.log 2>&1
```

**Test a restore on a scratch server before you rely on it.** This step was not run in this session.

### 2.8 After changing the GraphQL API

The client is generated from `src/CreoSpace.UI/schema.graphql`. After changing queries or mutations on the server:

```bash
dotnet run --project src/CreoSpace.Api -- schema export --output src/CreoSpace.UI/schema.graphql
```

CI fails if you forget.

### 2.9 Push notifications (FCM / APNs)

In-app notifications (SignalR) work everywhere. The server's Firebase sender is built and switches on when you supply credentials:

1. Create a Firebase project. Add the Android app (`com.creocreators.creospace`) and the iOS app. Upload your APNs key (.p8) to Firebase so it delivers to iOS too.
2. **Server.** Download the service-account JSON from Firebase (Project settings → Service accounts) and save it as `secrets/firebase.json` on the server. Then set `FIREBASE_CREDENTIALS_FILE=/run/secrets/firebase.json` in `.env` and run `docker compose up -d`. Without it, pushes are only logged. Tokens Firebase reports as dead are removed automatically.
3. **App.** Add `Plugin.Firebase` (or the native bindings), request notification permission, and call `registerDevice(platform, pushToken)` after sign-in. Users can mute each category in Notifications → Settings.

---

## 3. Architecture

```
src/
  CreoSpace.Domain        Entities + pure business rules (permission matrix, workflow transitions, conflict detection, ranking).
                          No dependencies, fully unit-tested.
  CreoSpace.Data          EF Core DbContext: tenant query filters, audit stamping, soft delete, version tokens, migrations.
  CreoSpace.Application   One folder per module (Identity, Clients, Projects, Tasks, Scheduling, Reviews, Notifications,
                          Automation, Dashboard, Search, Members). ALL authorisation and business logic lives here.
  CreoSpace.Api           Host: GraphQL (thin resolvers), REST auth endpoints, file upload/download, SignalR hub, Quartz jobs.
  CreoSpace.UI            Shared Razor UI: MudBlazor theme, layout, pages, Strawberry Shake client, SignalR client.
  CreoSpace.App           .NET MAUI Blazor Hybrid host for Windows / macOS / Android / iOS.
  CreoSpace.DevHost       Development-only browser preview of CreoSpace.UI.
tests/CreoSpace.Tests     Domain unit tests + API integration tests against real PostgreSQL.
```

This is a modular monolith. Modules are folders with clear service boundaries rather than separate assemblies; split them into assemblies later if the team grows.

### Key design decisions

- **Tenant isolation is defence in depth.**
  - Every tenant row carries `OrganisationId`.
  - The DbContext applies a global filter (`OrganisationId == current org && !IsDeleted`) and **refuses any write** into, or moving data to, another organisation.
  - With no organisation in context, queries return nothing.
- **Authorisation lives in one place.** `AccessGuard` holds the tier permission matrix plus resource scoping: Creative members see their own and their projects' tasks; Managers see organisation-visible projects. GraphQL fields only call services. Sensitive fields (client contact details and internal notes, member phone, shoot internal comments) are nulled for tiers without the right permission.
- **One record, many views.** Board, list, calendar, editor schedule and dashboard all read the same `Tasks`, `Shoots` and `EditingAssignments` rows. The calendar is a *query* over those rows, not a copy.
- **Concurrency.** Every tenant entity has a `Version` (long). Clients send `expectedVersion`, and a stale update returns `CONFLICT` instead of overwriting. Board ordering uses fractional ranks, so a move touches one row.
- **Automations are idempotent.** A unique (rule, idempotency key) index means a re-run never creates a second editing task. A depth limit of 3 stops loops. Every run is logged and failed runs can be retried.
- **Time.** Everything is stored in UTC; the UI converts to local time. Each organisation stores a time zone for future server-side summaries.
- **Version choices.**
  - Server: Hot Chocolate **15.1.21**. Hot Chocolate 16 has breaking API changes and wasn't needed.
  - Client: Strawberry Shake **16.8.2**, because only 16.x ships a .NET 10 build of its code generator (15.x needs a .NET 9 runtime installed). The client generates from the exported schema, so the version mix is safe.
  - All Microsoft packages are pinned to **10.0.16**. .NET 11 exists, but the brief mandates .NET 10 LTS.
- **Version column.** The brief suggested PostgreSQL `xmin` for concurrency. Hot Chocolate 15 has no unsigned scalar for it, so an app-managed `long Version` is used instead.

### Permission matrix (§5)

The single source of truth is `src/CreoSpace.Domain/Identity/Permissions.cs`. The UI reads the caller's permissions from the `me` query.

| Capability | Owner | Manager | Creative |
|---|:-:|:-:|:-:|
| Workspace settings, security, ownership, audit log, assign Owner tier | ✓ | – | – |
| Invite / deactivate members, change tiers | ✓ | – | – |
| Clients: view all / manage | ✓ | ✓ | own projects only |
| Create / manage projects | ✓ | ✓ | – |
| Delete projects / tasks | ✓ | – | – |
| Create, assign, edit any task, change deadlines | ✓ | ✓ | – |
| Move own task (stages flagged for the execution team) | ✓ | ✓ | ✓ |
| Update own task (blocked, checklist ticks, time, extension request) | ✓ | ✓ | ✓ |
| Workflows, task types, automations | ✓ | – | – |
| Shoots and editor scheduling | ✓ | ✓ | view own; start or complete own shoot |
| Override schedule conflicts and WIP limits (reason is audited) | ✓ | – | – |
| Review / approve deliverables (never your own) | ✓ | ✓ | – |
| Submit work, upload files, comment | ✓ | ✓ | ✓ |
| Organisation calendar, workload, reports | ✓ | ✓ | own only |

---

## 4. What is built, by spec section

| § | Feature | Backend / API | UI |
|---|---|---|---|
| 5 | Three tiers, backend enforcement | ✅ tested | Navigation and actions hidden by permission |
| 6 | Navigation adapts to tier | – | ✅ for the built screens (see §5 below for the rest) |
| 7 | Role dashboards, live metrics, drill-down | ✅ Owner / Manager / Creative metrics, focus tasks, shoots, workload, 6-month production, activity, project health | ✅ Bento overview |
| 8 | Clients | ✅ create / update / archive, codes, team, account manager, scoped visibility | ✅ list, search, create |
| 9 | Projects (keys, members, visibility, milestones, epics, sprints, labels) | ✅ create / update / delete, progress / health, epics | ✅ projects list with health and progress, create / edit form with team, workflow, visibility and the sprints toggle |
| 10 | Kanban | ✅ server-validated transitions, WIP limits, approval stages, ranks, concurrency, SignalR events | ✅ drag-and-drop, "Move to…" menu (touch / accessible), filters, WIP counts, collapsible columns, live updates |
| 11 | Tasks | ✅ create, update (tier-aware), assign, comments with mentions, checklist, time logs, extension requests, watchers, history, blocked, delete | ✅ task detail panel: all fields, stage, checklist, comments + mentions, time, history, watch, extension request, submit work, approve / request changes |
| 12 | Backlog & sprints | ✅ backlog ranking, sprints (create / start / complete with carry-over / delete), single active sprint, nightly snapshots, burndown, velocity; opt-in per project | ✅ drag-and-drop backlog and sprint planning, capacity warning, active-sprint burndown, velocity chart |
| 13 | Calendar | ✅ unified feed (shoots, edits, due dates, leave, meetings) with member / client / department / type filters; meeting create / edit / delete with participant notifications | ✅ month, week, agenda and team (resource) views; click-through to the record; drag-to-reschedule not yet |
| 14 | Shoot scheduling | ✅ full booking model, crew, equipment, reporting time, statuses, conflict detection (double-booking, buffer, leave, equipment, inactive crew), warn or block, audited owner override, crew notifications, completion → automation | ✅ 7-day schedule, booking form with live availability check, start / complete |
| 15 | Editor scheduling | ✅ assignments linked 1:1 to tasks, editor assignment with hours-based overload check, status sync with reviews | ✅ editor board: unassigned queue, drag onto an editor, live capacity bars, overload confirmation |
| 16 | Reviews & approvals | ✅ append-only versions, time-coded threaded comments, resolve / reopen, request changes, approve (not own), client approval recorded by the account manager | ✅ Reviews screen: queue by status, version switcher, inline player (uploaded video, YouTube, Vimeo, direct links), click-to-capture timestamps for uploaded / direct video, jump-to-timestamp, approve / request changes / client approved; submit by link or file upload from the task panel |
| 17 | Team | ✅ profiles, departments, capacity, working days / hours, leave, tier changes (last-owner guard), deactivate, in-app invitations (list / resend / revoke) | ✅ Team screen (members, invites, tiers, profiles, leave), accept-invite page, Workload screen, Equipment screen |
| 18 | Real-time | ✅ hub with permission-checked groups; task, notification, schedule and presence events | ✅ auto-reconnect plus refresh after reconnect; online indicators on Team |
| 19 | Notifications | ✅ categories, dedupe keys, per-category in-app / push preferences, priority, deep links, device registration, FCM / APNs sender (enabled by config) | ✅ list, unread, mark all read, live toasts, settings panel |
| 10 | Workflow configuration (Owner) | ✅ create from template, stages (add / edit / reorder / delete with task migration), default workflow, task types | ✅ Settings screen |
| 20 | Automation engine | ✅ shoot → editing task, review → notify PM, revision → notify assignee, subtasks done → complete parent, **approval → move to stage, blocked-for-N-hours → escalate, scheduled production summary email**; hourly deadline / overdue / shoot reminders; recurring tasks; execution log, retry, loop guard; server-side catalogue of allowed trigger → action pairs | ✅ Automations screen: rule list, enable / disable, form-based editor built from the catalogue, run history with retry |
| 21 | Reports | ✅ projects, production, post-production and people reports with filters; every figure carries its definition; data-completeness notes; nightly stage snapshots for cumulative flow; CSV export (signed link or bearer) | ✅ Reports screen: tabs, period presets and custom dates, filters, KPI tiles, bar chart, cumulative flow chart, tables, Export CSV |
| 22 | Files | ✅ streaming upload with size / type limits, SHA-256, visibility that follows the client / project / task, 10-minute signed download links, version chains, external links, uploader-or-manager delete, storage abstraction | ✅ Files & Assets library (filters, upload, links, versions, history), task-panel attachments (camera / gallery on phones) |
| 23 | Global search | ✅ permission-scoped, trigram-indexed; saved views (personal or shared) | ✅ top-bar search, recent searches, Ctrl/⌘+K, saved views on Board and My Tasks, keyboard shortcuts (`N` new task, `?` list) |
| 28 | Owner administration | ✅ workspace name / time zone, scheduling policy, departments, audit log (workspace changes are now audited too) | ✅ Workspace screen: settings, departments, audit log viewer with filters and change details |
| 24 | AI assistant | Not built, as instructed. A navigation slot is reserved; nothing is shown. | – |
| 25–27 | Design system, desktop and mobile layouts | – | ✅ theme, rail, top bar, bento, mobile bottom navigation, safe areas |
| 31 | Security | ✅ Identity, lockout (5 attempts / 15 min), rotating refresh tokens with reuse detection, rate limits, HTTPS via proxy, secrets from env, audit log | Tokens in OS secure storage |
| 32 | Performance | ✅ server paging, projections (no N+1), indexes, targeted SignalR patches | ✅ card-level updates |
| 33 | Deployment | ✅ Dockerfile, compose, env template, health checks, JSON logs, backup / restore | – |

---

## 5. Remaining work: plan by phase

Order follows your phases. Everything below can build on the services and data model already in place.

### Phase 2: done in this update

Task detail panel, Projects screen, Backlog & Sprints (with burndown and velocity), and the owner Settings screen for workflows and task types.

**Still open from Phase 2:**

1. **List and table views** of the same `tasks` query (toggle on the board page); use `<Virtualize>` for long lists.
2. **Epics UI.** `saveEpic` and the `epics` query exist; add an epic picker in the task panel and an epic filter on the board.
3. **Custom fields.** Add a `CustomFieldDefinition` table (per project or task type); values are already stored on tasks as JSONB.
4. **Board extras.** Swimlanes (group by assignee or epic), saved board views (new `SavedView` table), bulk actions (`bulkUpdateTasks` guarded by `BulkEditTasks`).
5. **Restricted transitions editor.** `Workflow.RestrictTransitions` and `WorkflowTransition` are enforced by the server; the Settings screen doesn't edit them yet.
6. **Attachments in the task panel.** `POST /api/files` with `taskId` already works; add an upload button and list (`taskFiles` query).

### Phase 3: done in this update

Team (in-app invites, accept-invite page, tiers, profiles, leave), Calendar (month / week / agenda / team views, meetings), Editor Schedule (drag-to-assign with overload confirmation), Workload, and Equipment.

Working days are now stored as a list of days. Migration `WorkingDaysList` converts existing rows automatically: Monday–Saturday stays Monday–Saturday.

**Still open from Phase 3:**

1. **Drag-to-reschedule on the calendar.** Shoots → `updateShoot`, due dates → `updateTask(dueDate)`, edits → `updateEditingAssignment(startUtc / deadlineUtc)`.
2. **Shoot detail page.** Brief, shot list, storyboard, references, checklist, transport, talent and an equipment picker. All fields exist on the API.
3. **Hour-grid week view.** The current week view is time-ordered columns.
4. **Leave approval flow.** Leave is currently recorded directly.

### Phase 4: done in this update

Reviews & Approvals screen, Files & Assets library, task-panel attachments and file-based submission, notification settings, presence, and the Firebase push sender.

**Fixes in this update:**

- **New child records were mistaken for existing ones.** Adding a member to an existing project, crew to an existing shoot or team to an existing client was rejected: EF Core treated the new row as existing because its id is generated in code. All ids are now marked "generated by the application" (migration `KeysGeneratedInCode` changes no schema).
- **Uploaded review cuts are detected by content type,** not by file extension.

**Still open from Phase 4:**

1. **YouTube / Vimeo time capture.** Embedded players need their JS APIs to read the playhead. Reviewers type `mm:ss` for those today; uploaded and direct video files capture it with one click.
2. **Push on the device side.** The server sends via Firebase (see §2.9). In the MAUI app, add `Plugin.Firebase` (or native bindings), request permission, and call `registerDevice(platform, token)` after sign-in.
3. **Drawing / annotation on frames,** if wanted.
4. **Storage cleanup job.** Deleted files are soft-deleted; add a Quartz job that removes their bytes after 30 days.

### Phase 5: done in this update

Reports and analytics, the automation rule editor and three new rule types, saved views, recent searches, keyboard shortcuts, and the owner's Workspace screen (settings, departments, audit log).

**How the reports define their numbers** (also shown on every tile and in the CSV):

| Figure | Definition |
|---|---|
| On-time completion | Tasks completed in the period on or before their due date ÷ completed tasks that had a due date |
| Avg completion time | Creation → completion, for tasks completed in the period |
| Bottlenecks | Open tasks per stage and average days since their last stage change |
| Crew utilisation | Crew-hours on shoots ÷ working capacity of that crew (working days × daily hours). Excludes edit and admin time |
| Editor turnaround | Edit created → first approval |
| Editor / people utilisation | Logged hours ÷ capacity hours. Reads low if people don't log time; the report says so |
| Cumulative flow | Nightly count of open top-level tasks per stage category (job `stage-snapshots`, 23:50 server time) |

Reports are Manager + Owner (`ViewReports`), scoped by the same project visibility as everything else, and never cross workspaces. Export uses a 10-minute signed link that re-checks the requester's current tier when it's opened, so a demoted manager's old link stops working.

**New automation rules** (Owner → Automations):

- **Deliverable is approved → move the task to a stage** (e.g. *Scheduled for Delivery*). Runs once per approved version.
- **Task stays blocked for N hours → escalate** to the project manager and owners. Once per blocking.
- **On a schedule → email a production summary** to managers and owners. Day and hour are in the workspace's time zone; one send per slot.

The server only accepts trigger → action pairs in its catalogue (`automationCatalog`), so the form can't build a rule the engine won't run.

**Database:** migration `SavedViewsAndStageSnapshots` adds `SavedViews` and `StageSnapshots`. Recent searches are stored as personal saved views (page `recent-search`, last 8), so they follow the user across devices.

**Fix in this update:** changes to the workspace itself (name, time zone, scheduling policy) were not written to the audit log. They are now.

**Still open from Phase 5:**

1. **Cumulative flow starts empty.** It fills in from the first nightly snapshot after you deploy. History before that can't be reconstructed accurately.
2. **Status filter on reports.** The date, client, project, person and department filters are built; a status filter isn't yet.
3. **Members and invitations** are managed on the Team screen, not on the Workspace screen.
4. **Audit log values** show raw stored values, so enums appear as numbers (for example `Action 6`).
5. **Weekly summary content** is a fixed set of counts. Make it configurable if wanted.

### Phase 6: done in this update

**Invitations you can share any way.** Inviting someone now gives the owner a link to **Copy**, **Copy message** (a ready-to-send note) or send by **WhatsApp**. Email is optional ("Also email the invitation"). Pending invitations have **Copy link** (issues a new link; the old one stops working) and **Resend email**. The link opens a sign-up page served by the API: the person sees the workspace name and their sign-in email, sets a password, then signs in to the app. People who already have a CREO SPACE login enter their existing password instead. Links last 7 days and work once.

**Security**

| What | How it works |
|---|---|
| Two-step sign-in | Account & security → Set up. Scan the QR code with any authenticator app, enter the code, save the 10 recovery codes. After that, sign-in asks for a code. Joining another workspace also asks. A wrong code counts towards the lockout. |
| Instant revocation | Deactivating someone or changing their tier cuts off their current session on the next request (checked on every request, cached 30 s, cleared on change). Previously they kept access for up to 15 minutes. |
| Password reset | "Forgot password?" on the sign-in screen. The emailed link opens a server page to set a new password; all other sessions are signed out. |
| Change password | Account & security. Signs out your other devices. |
| Email confirmation | New workspace owners get a confirmation email; a dismissible banner offers to resend it. People who join by invite are treated as confirmed. |
| Security headers | `nosniff`, `X-Frame-Options: DENY`, no referrer, and a Content-Security-Policy on every response; uploaded files opened in a browser are sandboxed. |
| Keys | The data-protection keys that sign reset and confirmation links now live on a Docker volume (`dpkeys`), so links survive redeploys. |

**Fixes found while testing this phase**

- **Rate limiting behind the proxy.** The per-person limit ran before sign-in was known, so every request was keyed by IP. Behind Caddy that would have put the whole agency in one bucket (about 15 requests a second, and 20 sign-ins a minute for everyone). It now runs after authentication, and forwarded headers are trusted from the proxy.
- **Backups.** The scripts guessed the Docker volume name from the folder name, which Compose lowercases, so the files backup would have failed. They now go through the containers, include the keys volume, and check that each backup can be read.
- **Clients page** crashed with an empty search box. Search is now server-side and case-insensitive (name, contact and email).
- **Dashboard** made about 20 queries one after another; task figures are now one query. Under load its slowest 5% of requests went from 1.8 s to 0.27 s.

**Navigation.** The rail shows the eight everyday screens. Everything else sits under **Additional** and **Admin**, which open automatically when you're on one of their screens.

**Load test** (`deploy/loadtest/`). 50 managers working one 200-card board for 2 minutes, each opening the board, dragging a card, loading the dashboard and searching about once a second. Release build, API and PostgreSQL on the same 2-core machine:

| Operation | Median | Slowest 5% | Slowest 1% |
|---|---|---|---|
| Open board (200 cards) | 22 ms | 72 ms | 214 ms |
| Drag a card | 49 ms | 136 ms | 470 ms |
| Dashboard | 113 ms | 267 ms | 857 ms |
| Search | 55 ms | 151 ms | 317 ms |

18,412 requests, 0 errors. 52 moves returned `CONFLICT` because two people dragged the same card at once, which is the intended behaviour. To repeat against your staging server: `k6 run -e BASE=https://staging… deploy/loadtest/board-load.js` (instructions at the top of the file).

**Restore drill.** Backup, restore into a fresh database, start the API on the restored copy. All 54 tables matched row for row; uploaded files were byte-identical; sign-in worked and downloaded files matched their stored checksums. Repeat it on your server once with the real scripts (`deploy/backup.sh`, `deploy/restore.sh`) before going live.

**Nightly file purge.** Deleted files stay restorable for 30 days (`Storage:DeletedRetentionDays`), then a 03:15 job removes the bytes.

**CI.** Pushes to `main` now also build an installable Android test APK and a Windows x64 build (download them from the Actions run → Artifacts), and compile iOS and Mac Catalyst. Set the repository variable `CREO_API_URL` to your server's https address first.

### Still to do before launch (needs your accounts or devices)

1. **First native builds.** Run the CI workflow once and fix anything the MAUI SDK flags (see §2.4). Then install the APK on a phone and the Windows build on a laptop.
2. **Cross-platform QA** on real phones, tablets, Windows and macOS: keyboard behaviour, offline states and push notifications.
3. **Store distribution:**
   - **Android:** create a keystore, build an AAB and upload it to Play Console.
   - **iOS / macOS:** set up App Store Connect, certificates and provisioning profiles, the push entitlement, and notarisation for macOS.
   - **Windows:** MSIX with a code-signing certificate, or keep the unpackaged build for internal use.
4. **Push:** add the Firebase service account (see `secrets/README.md`) and the APNs key.
5. **Production run-through:** deploy, run `deploy/backup.sh` and `deploy/restore.sh` once on the server, and invite the team.
6. **Optional:** a workspace setting that requires two-step sign-in for owners and managers; it's currently each person's choice.

---

## 5b. Go-live additions (December 2026)

- **Update server.** `/updates/{windows|android}/…` serves the current release from the `updates` volume. `UpdateSyncService` polls GitHub every 10 minutes, downloads into a staging folder, verifies the APK's SHA-256 against `android-latest.json`, then swaps folders. `/download` is the page to send people.
- **Windows app.** Velopack. `Platforms/Windows/Program.cs` replaces the XAML-generated `Main` so `VelopackApp.Build().Run()` runs first. `WindowsAppUpdater` checks `/updates/windows`.
- **Android app.** `AndroidAppUpdater` reads `latest.json`, downloads with progress, verifies SHA-256 and opens the installer through a `FileProvider` (`REQUEST_INSTALL_PACKAGES`). APKs must always be signed with the same key (`deploy/windows/new-android-key.ps1`, GitHub secrets).
- **Versions.** `1.0.<GitHub run number>`; Android `versionCode` = the run number.
- **Workflows.** `.github/workflows/release.yml` builds and publishes. `ci.yml` builds the server and tests; it compiles iOS and Mac only when run by hand.
- **Uploads** are capped at 95 MB per file (`MAX_UPLOAD_BYTES`). Big footage goes in as links.
- **Server address in the apps** comes from the `CREO_API_URL` repository variable; release builds fail without it.

## 6. Known limitations and assumptions

- **App project not compiled here.** `CreoSpace.App` follows the standard .NET 10 MAUI Blazor Hybrid template, but expect a small fix-up on first build. See §2.4.
- **Docker image not built here.** No Docker daemon was available. The Dockerfile follows the standard multi-stage pattern and CI builds it on every push.
- **Open real-time connections.** Deactivation and tier changes apply on the next request. A SignalR connection that is already open keeps receiving live updates until it reconnects; it can't read or change data, because every action goes through the API.
- **Quartz uses an in-memory store.** Jobs are idempotent and safe across restarts. If you ever run two API instances, switch Quartz to its PostgreSQL store and SignalR to a backplane.
- **Client approval** is recorded by the account manager (no client logins), as specified.
- **Recurring tasks.** Supported rules: `FREQ=DAILY|WEEKLY|MONTHLY;INTERVAL=n`.
- **Search** uses PostgreSQL `ILIKE` with trigram GIN indexes (§23 "PostgreSQL first"). Move to `tsvector` full-text search if ranking quality becomes an issue.
- **Large video files** are external links by default. Uploads are capped at 200 MB (configurable). Swap `LocalFileStorage` for S3 / R2 by implementing `IFileStorage`.
- **Dev preview host.** `CreoSpace.DevHost` is single-session by design and is not part of the product.

## 7. Credentials and secrets checklist

| Secret | Where |
|---|---|
| `JWT_SIGNING_KEY` | `.env` on the server only |
| `POSTGRES_PASSWORD` | `.env` |
| Data-protection keys | Docker volume `dpkeys` (included in `deploy/backup.sh`) |
| SMTP credentials | `.env` |
| Firebase service account (when added) | Mounted file and env var; never in Git |
| Android keystore, Apple certificates | Your machine / CI secrets |

`appsettings.Development.json` contains a **development-only** signing key. Production refuses to start without `Jwt__SigningKey` set to 32+ bytes.
