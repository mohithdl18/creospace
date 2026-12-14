# Running CREO SPACE on a new laptop

This guide takes a laptop that only has **VS Code** (and maybe some C# bits) to a running copy of CREO SPACE in your browser. It takes about 30–45 minutes, mostly downloads.

By the end you will have three things running:

| What | Address | Purpose |
|---|---|---|
| PostgreSQL | `localhost:5432` | The database |
| CREO SPACE API | http://localhost:5199 | The backend server |
| CREO SPACE UI (preview) | http://localhost:5200 | The app screens, in your browser |

Commands are given for **Windows (PowerShell)**. Where macOS is different, it's shown separately.

---

## Step 1: Install the .NET 10 SDK

CREO SPACE needs the **.NET 10 SDK**. Older versions (6, 7, 8, 9) won't build it.

1. Go to **https://dotnet.microsoft.com/download/dotnet/10.0**
2. Under **SDK**, download the installer for your system:
   - Windows: **x64** (or **Arm64** on Snapdragon laptops)
   - Mac: **Arm64** for M-series Macs, **x64** for Intel Macs
3. Run the installer and click through with the defaults.
4. **Close and reopen** any terminal or VS Code window so it picks up the new install.

**Check it worked.** Open a new terminal and run:

```powershell
dotnet --list-sdks
```

You should see a line starting with `10.0.`. If you only see other versions, the install didn't finish; run it again.

---

## Step 2: Install PostgreSQL (the database)

### Windows

1. Go to **https://www.postgresql.org/download/windows/** and click **Download the installer** (EDB).
2. Choose **version 16 or 17** for Windows x86-64 and run it.
3. During setup:
   - **Components:** keep the defaults (PostgreSQL Server, pgAdmin, Command Line Tools).
   - **Password:** type **`postgres`**. This is the simplest option for a dev laptop. If you choose a different password, see the note below.
   - **Port:** leave it at **5432**.
   - **Locale:** default.
   - At the end, **untick** "Launch Stack Builder". You don't need it.
4. PostgreSQL now runs in the background automatically, including after restarts.

### macOS

1. Download **Postgres.app** from **https://postgresapp.com**, drag it to Applications and open it.
2. Click **Initialize**. It runs on port 5432.
3. Postgres.app has no password by default and your Mac username is the user. Follow the note below so CREO SPACE can connect.

> **Used a different password or username?** The project expects username `postgres` and password `postgres`. If yours differ, you'll set one extra line in Steps 6 and 9; it's shown there.

---

## Step 3: Install the VS Code extension

1. Open VS Code.
2. Open the Extensions panel (`Ctrl+Shift+X`, or `Cmd+Shift+X` on Mac).
3. Search for **C# Dev Kit** (by Microsoft) and click **Install**. It also installs the C# extension.
4. If asked, sign in with a Microsoft account. It's free for individuals and small teams.

---

## Step 4: Unzip the project

1. Unzip **CreoSpace.zip** somewhere simple, **not inside OneDrive** (e.g. not `Desktop` if OneDrive syncs it), with **no spaces in the path**. OneDrive locks build files while syncing and causes random build errors. For example:
   - Windows: `C:\dev\CreoSpace`
   - Mac: `~/dev/CreoSpace`
2. In VS Code, choose **File → Open Folder…** and pick the `CreoSpace` folder. It should contain `README.md`, `src`, `tests`, `docs` and so on.
3. If VS Code asks whether you **trust the authors**, click **Yes**.
4. Open a terminal inside VS Code: **Terminal → New Terminal** (or ``Ctrl+` ``). All the commands below run here, starting in the `CreoSpace` folder.

---

## Step 5: Download the project's packages and tools (one time)

In the VS Code terminal, from the `CreoSpace` folder, run:

```powershell
dotnet tool restore
dotnet restore CreoSpace.Server.slnf
```

The first time, this downloads packages from the internet and takes a few minutes. It's finished when you see the prompt again with no red errors.

> We use `CreoSpace.Server.slnf` (not the full solution) because the full solution also includes the mobile/desktop app project, which needs extra tools. That's covered in the optional Step 11.

---

## Step 6: Start the API (backend)

In the same terminal (Windows and Mac are the same):

```powershell
dotnet run --project src/CreoSpace.Api
```

The project's launch settings automatically run it in **Development** mode on **http://localhost:5199**.

> **Different database password or username?** Set this in the terminal *before* `dotnet run`, replacing `YOUR_USER` and `YOUR_PASSWORD`:
>
> - Windows: `$env:ConnectionStrings__Default = "Host=localhost;Port=5432;Database=creospace;Username=YOUR_USER;Password=YOUR_PASSWORD"`
> - Mac: `export ConnectionStrings__Default="Host=localhost;Port=5432;Database=creospace;Username=YOUR_USER;Password=YOUR_PASSWORD"`
>
> For Postgres.app on Mac, use your Mac username and leave the password empty: `...;Username=yourmacname;Password=`

**What you should see:** after building, the log shows the database being created and migrated, then:

```
Now listening on: http://localhost:5199
```

**Leave this terminal running.** Closing it stops the API.

**Quick check:** open http://localhost:5199/health in a browser. It should say **Healthy**.

---

## Step 7: Start the UI (in a second terminal)

1. In VS Code, open a **second** terminal: click the **+** in the terminal panel.
2. Make sure you're in the `CreoSpace` folder, then run:

```powershell
dotnet run --project src/CreoSpace.DevHost
```

When you see `Now listening on: http://localhost:5200` and `Hosting environment: Development`, it's ready, and your browser may open automatically. Leave this one running too.

> If the log says **"Static Web Assets are not enabled"**, it's running in Production mode and the page will hang. Make sure the file `src/CreoSpace.DevHost/Properties/launchSettings.json` exists (it's in the updated zip), and don't add `--urls` or `--no-launch-profile` to the command.

---

## Step 8: Open CREO SPACE and create your workspace

1. Open **http://localhost:5200** in Chrome or Edge.
2. Click **Set up a new agency workspace**.
3. Fill in:
   - **Agency name** (e.g. Creo Creators)
   - **Your name**
   - **Work email**: any email works locally
   - **Password**: at least 10 characters, with an uppercase letter and a number (e.g. `Creospace2026`)
4. Click **Create workspace**. You're now signed in as the **Owner**.

### Inviting teammates (to try the Manager and Creative views)

1. In the left menu, open **Additional → Team** and click **Invite teammate**.
2. Enter a name and email and pick the tier (Creative / Manager / Owner). Untick **Also email the invitation** (emails aren't really sent on a dev laptop), then click **Create invite link**.
3. Click **Copy link**.
4. Sign out of CREO SPACE (left menu → sign-out icon).
5. Paste the link into the browser. Set a password and join, then sign in as that person.

> **Important:** the preview UI keeps **one** signed-in person at a time for the whole browser. Use one tab, and sign out before switching users.

---

## Step 9: Run the automated tests (optional, recommended)

**Start Docker Desktop first** (wait for "Engine running"). Then, from the project folder:

```powershell
dotnet test tests/CreoSpace.Tests
```

Expected result: **`Passed! - Failed: 0, Passed: 55`**. The first run takes a minute longer because it downloads a small PostgreSQL image.

How the tests find a database, in this order:

1. `CREO_TEST_DB`, if you set it (e.g. `$env:CREO_TEST_DB = "Host=localhost;Username=postgres;Password=YOUR_PASSWORD"`).
2. Your local PostgreSQL, if its `postgres` user's password is `postgres`.
3. Otherwise, a temporary PostgreSQL in Docker that's created for the run and removed afterwards. This is why your local database password doesn't matter.

If every database test fails with `password authentication failed`, then `CREO_TEST_DB` is set to a wrong password. Clear it with `Remove-Item Env:CREO_TEST_DB` and run again.

---

## Step 10: Daily use: starting and stopping

**To start working:**
- PostgreSQL starts by itself on Windows. On Mac, open Postgres.app.
- Terminal 1: `dotnet run --project src/CreoSpace.Api`
- Terminal 2: `dotnet run --project src/CreoSpace.DevHost`
- Open http://localhost:5200.

**To stop:** press `Ctrl+C` in each terminal.

Your data stays in the `creospace` database between runs.

**To wipe everything and start fresh:** open pgAdmin, right-click the `creospace` database and choose **Delete**. It's recreated empty the next time the API starts.

---

## Step 11 (optional): Run it as a real Windows / Android / Mac app

The browser preview shows exactly the same screens as the app. Only do this step when you want to try the native app.

This part needs much bigger downloads. The app project hasn't been compiled yet, so expect to fix small build errors the first time (see `docs/HANDOVER.md` §2.4).

### Windows desktop app

1. Install **Visual Studio 2026 Community** (free) from https://visualstudio.microsoft.com
2. In the installer, tick the **.NET Multi-platform App UI development** workload, then install.
3. With the API running (Step 6), run in a terminal from the `CreoSpace` folder:

```powershell
dotnet workload install maui
dotnet build -t:Run -f net10.0-windows10.0.19041.0 src/CreoSpace.App
```

### Android (emulator)

1. Do the Visual Studio install above. It includes the Android SDK.
2. In Visual Studio, open **Tools → Android → Android Device Manager** and create an emulator, e.g. Pixel 7.
3. Start the emulator, then run:

```powershell
dotnet build -t:Run -f net10.0-android src/CreoSpace.App
```

The emulator reaches your laptop's API automatically.

### Mac / iPhone

These need a Mac with **Xcode** installed from the App Store. Then run:

```bash
dotnet workload install maui
dotnet build -t:Run -f net10.0-maccatalyst src/CreoSpace.App   # Mac app
dotnet build -t:Run -f net10.0-ios src/CreoSpace.App           # iPhone simulator
```

---

## Updating to a new version of the zip

Unzip the new version **somewhere else**, then copy its contents over your existing `CreoSpace` folder. Your `.git` folder (your commit history) is left untouched. Don't delete your folder and replace it, or you'll lose that history. Database changes apply automatically the next time you start the API.

## Troubleshooting

| Problem | Fix |
|---|---|
| `dotnet` is not recognised | Restart VS Code (or the laptop) after installing the SDK in Step 1. |
| `A compatible .NET SDK was not found` / `requires .NET 10` | Install the **.NET 10 SDK** (Step 1); a runtime alone isn't enough. |
| API error: `password authentication failed for user "postgres"` | Your database password isn't `postgres`. Use the connection-string line in Step 6. |
| API error: `Failed to connect to localhost:5432` / `Connection refused` | PostgreSQL isn't running. **Windows:** press Win+R, run `services.msc`, find **postgresql-x64-16** and click **Start**. **Mac:** open Postgres.app. |
| `Jwt:SigningKey must be set`, or the page hangs with "Static Web Assets are not enabled" in the log | The app started in Production mode. Use the exact commands in Steps 6–7 with the updated zip, which includes `Properties/launchSettings.json` for both projects. Or run `$env:ASPNETCORE_ENVIRONMENT = "Development"` in **that** terminal first; each terminal needs it separately. |
| `warning NU1903 ... Microsoft.Extensions.Validation` | Fixed in the updated zip (the package is pinned to a patched version). |
| Random "file in use" / access-denied build errors | The project is inside OneDrive. Move it to e.g. `C:\dev\CreoSpace`. |
| `address already in use` / port 5199 or 5200 busy | An old copy is still running. Close the old terminal, or use another port, e.g. `--urls http://localhost:5299`. If you change the **API** port, also change `ApiBaseUrl` in `src/CreoSpace.DevHost/appsettings.json`. |
| UI shows "Can't reach the CREO SPACE server" | The API (Step 6) isn't running, or it's on a different port. |
| UI is stuck on a grey loading block | Refresh the browser tab. If it continues, check the UI terminal for red errors. |
| Restore errors like `Unable to load the service index for source` | No internet, or a company network blocking `api.nuget.org`. Try another network. |
| Error building, mentioning `CreoSpace.App` / `maui` | You built the full solution. Use `CreoSpace.Server.slnf`, or the `--project` commands above, unless you've done Step 11. |
| Windows Firewall pop-up when the API starts | Click **Allow** (private networks). |

---

## What's where (for when you start changing things)

| Folder | What it is |
|---|---|
| `src/CreoSpace.Api` | Backend server. Settings are in `appsettings.json` / `appsettings.Development.json`. |
| `src/CreoSpace.Application` | All business rules and permissions, one folder per feature. |
| `src/CreoSpace.Domain` | Data models (tasks, shoots, clients…). |
| `src/CreoSpace.UI` | All screens (`Pages/`), layout, and the design system (`wwwroot/css/creo.css`, `Theme/CreoTheme.cs`). |
| `src/CreoSpace.DevHost` | The browser preview you ran in Step 7. |
| `src/CreoSpace.App` | The Windows/Mac/Android/iOS app wrapper. |
| `docs/HANDOVER.md` | Architecture, server deployment, and the remaining-work plan. |
