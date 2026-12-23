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
