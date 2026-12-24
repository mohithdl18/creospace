# CREO SPACE: December 2026 redesign

The app was cut down to what Creo actually uses. The look is unchanged; the screens, the server rules and the database underneath them are new.

## What's in the app now

| Menu | Who sees it | What it does |
|---|---|---|
| Overview | Everyone | Today's numbers, this week's due work, upcoming shoots, board summary, a manager's reminders for today |
| Tasks board | Everyone (tier 3 sees only their own cards) | Two boards behind a toggle. **Production:** Schedule → Moodboard → Done → Data handover. **Post-production:** Assigned → Editing → Review → Ready to post → Done. Managers add, edit and delete cards; everyone drags their own cards along. |
| Calendar | Everyone (tier 3: own items only) | Month view (60% calendar, 40% the chosen day's list), Week, Agenda. Colours: **purple = Production** (shoots and production cards), **orange = Post-production**, **teal = Managerial** (reminders, calendar-only, tiers 1–2). |
| Production | Everyone (tier 3: shoots they film) | Schedule shoots (client, date, time, location, cinematographer, moodboard link, notes). After a shoot, **Record data** (footage link, size, cards, backup) moves its cards to Data handover and can create the editing card on the Post-production board. **Shoot calendar** opens a view-only month with a colour per cinematographer. |
| Clients | Tiers 1–2 | Name, primary POC, phone, email, industry, address, Instagram / Facebook / YouTube / LinkedIn / website / other link, brand guidelines link, notes, **logo and brand assets** (uploads or links), and the client's shoots and tasks. |
| Team | Tiers 1–2 | Invite and manage members. Managers invite and deactivate tier 3; only owners create managers/owners or change tiers. |
| Notifications | Everyone | Shoot scheduled / changed / cancelled, **shoot tomorrow**, **shoot in 3 hours**, **hand over footage**, new task for you, **editing due tomorrow / today / overdue**, ready for review, footage handed over, managerial reminders. |

### The three tiers (enforced by the server, not just hidden buttons)

- **Tier 1 · Owner:** everything, including tiers and the workspace.
- **Tier 2 · Manager:** clients, every task and shoot, reminders, inviting/managing tier 3.
- **Tier 3 · Team:** sees the tasks assigned to them and the shoots they film; moves their own cards, adds links and notes to them, records footage for their shoots. Can't create or delete tasks, can't see client contact details, can't see managerial reminders.

### Automatic steps

1. Scheduling a shoot puts **"Shoot: …"** on the Production board in *Moodboard*, assigned to the cinematographer, due on the shoot date, and notifies the cinematographer and all managers.
2. Marking a shoot as shot moves its card to *Done*.
3. Recording the footage moves it to *Data handover*. A manager can tick **Create an editing task**, which adds **"Edit: …"** to Post-production *Assigned*, with the footage link, editor and due date.
4. Moving a card into *Review* notifies the manager who created it.
5. Reminders (from the server, every 30 minutes, after 9 am workspace time) go to Notifications and as phone pushes if push is set up.

## What happened to the data

The database upgrade (migration `Redesign2027`) runs by itself when the new server starts.

- **Kept:** clients, team members and their logins, invites, client files.
- **Removed:** projects, workflows, sprints, epics, reviews/deliverables, equipment, leave, automations, saved views, and the old tasks, shoots and notifications (they belonged to projects and can't be carried over).

**Take a backup first** (`deploy\windows\backup.ps1`); see "How to update" below.

## How to update (Windows laptop)

In PowerShell, in the project folder:

```powershell
# 1. Back up the current database (restore with deploy\windows\restore.ps1 if anything goes wrong)
powershell -ExecutionPolicy Bypass -File deploy\windows\backup.ps1

# 2. Replace the code (your .git, .env, backups and Android key folder are untouched)
Remove-Item -Recurse -Force src, tests
Expand-Archive "$HOME\Downloads\CreoSpace-redesign.zip" -DestinationPath . -Force
git status

# 3. Rebuild and restart the server. It upgrades the database on start.
docker compose up -d --build
docker compose logs --tail 30 api     # look for "Applying migration '…_Redesign2027'"

# 4. Save to GitHub; this builds the new Windows and Android apps
git add -A
git commit -m "Redesign: tasks board, calendar, production, clients, team, notifications"
git push
```

After about 15–20 minutes the installed apps show **Update now**. Until everyone has updated, older apps will show errors on screens that no longer exist; updating fixes that.

To try it in a browser first (with the server running in Docker):

```powershell
$env:ApiBaseUrl = "http://localhost:8080"
dotnet run --project src/CreoSpace.DevHost
# open http://localhost:5200
```

## Team roles

Everyone added to the team gets a role. Inviting without one isn't allowed.

| Role | Tier | Can be given |
|---|---|---|
| Production | 3 | Production-board tasks; can film shoots |
| Post-production | 3 | Post-production-board tasks; can receive editing work |
| Production + Post-production | 3 | Both boards |
| Manager | 2 | Anything; manages clients, tasks, shoots and team |
| Owner | 1 | Everything |

- The server checks the role on every assignment: task create/update, the shoot's cinematographer, and the editor chosen when footage is handed over. A wrong pick is refused with a message naming the person and their role.
- The pickers in the app list only the people whose role fits.
- Managers can invite tier 3 people and switch them between Production, Post-production and both. Only the owner can make someone a manager or owner. Nobody can change their own role.
- Existing tier 3 members start as "Production + Post-production" after the update. Set each person's exact role on the Team page.

## Tasks (24 Dec update)

- **New task** creates post-production tasks only. Production cards come from shoots, so the Production board shows **Schedule a shoot** instead.
- A task can have **several people** (the + button) and **several links** (Add link). Every person is checked against their role on the server. Only newly added people get the "New task" notification.
- **Priority P1–P4**: P1 urgent (red), P2 high (orange), P3 normal (yellow), P4 low (green). Each card shows the colour as its left border plus the P-code. Old priorities were converted: Urgent→P1, High→P2, Medium→P3, Low→P4.
- Cards and the task window show **when the task was created**.
- Task numbers come **before the title**: T01 … T99, then T100, T101 … Existing T-001 style numbers were renamed (T-007 → T07). A rejected task never uses up a number.

## Shoots, post dates and phones (24 Dec, second update)

**Tasks**
- Optional **post date** on post-production tasks. On that day (from the daily reminder hour, 9 am by default) everyone on the task and whoever created it get "Post today: …". Cards show "Post 30 Dec" / "Post today".

**Shoots**
- Numbered **P01, P02 …** (P100 after P99), shown before the title everywhere. Existing shoots were numbered in the order they were created.
- **Several cinematographers** (the + button). Each one's role is checked on the server; each one is notified and can mark the shoot shot and record footage.
- **1–7 days** from the start date. A multi-day shoot shows on every day in the calendars ("day 2/3").
- **Start time only** (call time on each day). The end time is gone.
- **Several moodboard links.**
- **No priority** on shoots or their Production cards.
- Reminders:
  - the **day before** → its cinematographers, owners and managers
  - **1 hour before** the call time, on each shoot day → its cinematographers
  - **2 days before**, if no moodboard link is attached → the person who scheduled it (managers if that person has left)
  - after the last day, if no footage is recorded → its cinematographers, daily

**Phones**
- No side rail on phones, only the bottom bar. Toolbars stack neatly, boards swipe one column at a time, and forms open full-screen with the buttons pinned at the bottom. Production rows put the actions underneath, Overview tiles go two across, and filters scroll sideways.

## Numbers, colours and phone notifications (24 Dec, third update)
- **Numbers:** shoots P01…, tasks T01…, reminders R01… (each workspace counts separately). Existing reminders were numbered in the order they were created.
- **Colours everywhere:** shoots (Production) **dark blue**, tasks (Post-production) **light blue**, reminders **purple**. Priority tags on tasks stay red → green.
- **Month calendar:** no text in the day boxes, just a coloured badge per kind with how many fall on that day. Tap a day for the list. The Production shoot calendar does the same per cinematographer.
- **Reminders reach the person and every owner/manager** (shoot day before, 1 hour before, missing moodboard, footage overdue, due/overdue tasks, post day, managerial reminders). A manager's copy ends with "for <name>". Overdue tasks with nobody assigned now reach the managers too.
- **Phone notifications are compulsory on Android:** the app asks for permission and can't be used until it's allowed. See docs/PHONE-NOTIFICATIONS.md to switch on Firebase so they arrive even when the app is closed.
