# CREO SPACE launch runbook: 15 steps, in order

Do the steps **in order**. Don't start a step until the previous one's **✅ Check** passes. Every step ends with a check, so you always know where you are.

**Setup:**

- **Server:** your Windows laptop, running Docker Desktop.
- **Address:** a free, permanent **https://something-random.ngrok-free.app**, through ngrok (fine for a small group; see step 7 for the caps). Your website on creocreators.in (Vercel) is **not touched**.
- **Apps:** built for free by GitHub on every push, and they update themselves.

**Cost: ₹0.**

**Time:** about 3 hours. Waiting for the first app builds (steps 11–12) takes most of it.

Run every command in **PowerShell**, in the project folder (`C:\dev\CreoSpace`) unless the step says otherwise.

| # | Step | Takes |
|---|---|---|
| 1 | Install WSL 2 | 10 min |
| 2 | Install Docker Desktop | 15 min |
| 3 | Dockerize the project | 15 min |
| 4 | Configure PostgreSQL inside Docker | 10 min |
| 5 | Run and test the application locally | 20 min |
| 6 | Install the tunnel (ngrok) | 10 min |
| 7 | Know the free plan's limits | 5 min |
| 8 | Test remote API access | 10 min |
| 9 | Point the Windows and Android apps at the hosted URL | 15 min |
| 10 | Production security and authentication | 30 min |
| 11 | Build and package the Windows release (.exe installer) | 30 min (mostly waiting) |
| 12 | Build and sign the Android release (.apk) | 30 min (mostly waiting) |
| 13 | Install and test both apps on your devices | 45 min |
| 14 | Distribute to your friends | 15 min |
| 15 | Collect feedback and fix bugs | ongoing |

---

## Step 1: Install WSL 2

Docker Desktop on Windows runs on WSL 2, the Windows Subsystem for Linux.

1. Open **PowerShell as Administrator**: Start → type *PowerShell* → right-click → *Run as administrator*.
2. Run:
   ```powershell
   wsl --install --no-distribution
   wsl --update
   wsl --set-default-version 2
   ```
3. **Restart the laptop.**

**✅ Check:** `wsl --status` shows **Default Version: 2**.

**If it fails:** the error mentions virtualization. Turn on **Virtualization / SVM / VT-x** in the BIOS, then search Windows for *Turn Windows features on or off* and tick **Virtual Machine Platform**. Restart and try again.

---

## Step 2: Install Docker Desktop

1. Download it from https://www.docker.com/products/docker-desktop/ and install. Keep **Use WSL 2 instead of Hyper-V** ticked.
2. Start Docker Desktop. Accept the terms; you can skip signing in. Wait for **Engine running** at the bottom left.
3. Docker Desktop → **Settings → General**: turn **Start Docker Desktop when you sign in to your computer** on.
4. **Settings → Resources**: give it at least **4 GB** of memory if the slider is there.

**✅ Check:** `docker run --rm hello-world` prints *Hello from Docker!*

---

## Step 3: Dockerize the project

The project already includes everything Docker needs: `src/CreoSpace.Api/Dockerfile` and `docker-compose.yml`, which runs the database, the API and the tunnel. This step puts the project in the right place and builds it.

1. **Move the project out of OneDrive.** OneDrive locks files while it syncs, which breaks builds, and it would upload your server secrets. Unzip the latest version to:
   ```
   C:\dev\CreoSpace
   ```
   If you already have a Git folder, copy the new files over it so your `.git` history stays.
2. Build the server image. This is a test build: setup does the real one in step 4.
   ```powershell
   cd C:\dev\CreoSpace
   docker build -f src/CreoSpace.Api/Dockerfile -t creospace-api .
   ```
   The first build takes 5–10 minutes.

**✅ Check:** the build ends without a red **ERROR**, and `docker images` lists `creospace-api`.

---

## Step 4: Configure PostgreSQL inside Docker

The database runs in its own container with a strong random password, on a Docker volume (`pgdata`) that survives restarts and rebuilds. It's **not** reachable from outside: only the API container can talk to it.

1. Run the setup script:
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\setup.ps1
   ```
2. Answer the two questions: **Stop this PC from sleeping:** **y**, and **Nightly backup:** **y**. The public address and GitHub settings come later, in steps 6, 7 and 9.

It creates `.env` with a random database password and signing key, then starts the database and the API. Database tables are created automatically on first start.

3. **Back up `.env` now.** Copy it to a USB drive or your password manager. It's not in Git, and it holds your database password.

**✅ Check:**
```powershell
docker compose ps                                  # db and api are "running" / "healthy"
docker compose exec db psql -U creospace -d creospace -c "select count(*) from information_schema.tables where table_schema='public';"
```
The second command prints a number around **55**. That's the app's tables, created automatically.

---

## Step 5: Run and test the application locally

1. **Health:** open **http://127.0.0.1:8080/health** → `Healthy`.
2. **Automated tests:** Docker Desktop provides the test database.
   ```powershell
   dotnet test tests/CreoSpace.Tests
   ```
   You should see **Passed: 55**.
3. **Click through it.** Run the preview UI against your Docker server:
   ```powershell
   $env:ApiBaseUrl = "http://localhost:8080"
   dotnet run --project src/CreoSpace.DevHost
   ```
   Open **http://localhost:5200** → **Set up a new agency workspace**.
   > This is your **real** database now. Use your real agency name and email; this becomes your live workspace.

   Then try it out:
   - Create a client, a project and a task.
   - Drag the card on the board.
   - Book a shoot.
   - Open **Account & security**.

   Stop the preview with `Ctrl+C` when you're done.

**✅ Check:** all 55 tests pass, and you can sign in and create things in the preview.

---

## Step 6: Install the tunnel (ngrok)

ngrok runs as the `ngrok` container next to the API; there's nothing to install on Windows. Its free plan gives your account **one permanent address** like `https://something-random.ngrok-free.app`, which survives restarts.

1. Sign up at https://dashboard.ngrok.com/signup (free, no card), then turn on **two-factor authentication** (Account → Security).
2. Dashboard → **Getting Started → Your Authtoken** → copy it. Treat it like a password.
3. Dashboard → **Universal Gateway → Domains** (or "Domains" in the left menu). Copy your **dev domain**, e.g. `something-random.ngrok-free.app`. On the free plan it's assigned to you and can't be renamed.
4. Connect both at once (put `https://` in front of the domain):
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -NgrokAuthToken "PASTE_THE_AUTHTOKEN" -PublicUrl "https://something-random.ngrok-free.app"
   ```
   From here on, **YOUR ADDRESS** means that https address.

**✅ Check:** the end of the script's output shows `started tunnel` with your URL and no `ERR` lines. If it doesn't, run `docker compose logs ngrok`.

---

## Step 7: Know the free plan's limits

creocreators.in stays on Vercel, untouched. ngrok's free plan has **monthly caps**, and when one runs out the app stops working until the 1st of next month:

| Cap (resets on the 1st) | What uses it |
|---|---|
| **1 GB data out** | Opening files and review videos, downloading the apps, **app updates** (each Android update is a full APK) |
| **20,000 requests** | Every screen and action in the app. A small team can use these up quickly |

So, while you're on ngrok:
1. **Send your friend the .exe and .apk directly** (WhatsApp or Google Drive) in step 14, rather than the download page. That saves your 1 GB.
2. **Don't upload videos** for review. Paste Google Drive, YouTube or Vimeo links in the app instead.
3. **Release updates in batches** (e.g. weekly), not every small fix. Every update is downloaded by every device.
4. **Check usage** on the ngrok dashboard → **Usage** after the first few days, then weekly.

**When to move off ngrok:** when more than 2–3 people use it daily, or usage passes half a cap mid-month. Move to **Appendix A** (Tailscale) or **Appendix B** (Cloudflare with a free domain), neither of which has these caps. Moving changes YOUR ADDRESS, so you'll rebuild the apps (step 9.2 with the new address, then steps 11–12) and **everyone reinstalls once**.

**About ngrok's warning page:** ngrok shows a one-time "You are about to visit…" page when someone opens YOUR ADDRESS **in a web browser**: the download page, invite or password-reset links. Click **Visit Site**; it's remembered for 7 days. The apps themselves are set up to skip it.

**✅ Check:** **YOUR ADDRESS/health** opens in a browser (after the warning page) and shows `Healthy`, and creocreators.in still shows your normal website.

---

## Step 8: Test remote API access

Test from **outside** your home network.

1. On your **phone, with Wi-Fi off** (mobile data), open:
   - YOUR ADDRESS/health → `Healthy` (click **Visit Site** on ngrok's warning page first)
   - YOUR ADDRESS/download → the download page (buttons disabled until step 11)
2. On the laptop, check the security headers and that the API refuses anonymous access. Put your address in the first line:
   ```powershell
   $addr = "https://something-random.ngrok-free.app"   # YOUR ADDRESS
   (Invoke-WebRequest -UseBasicParsing "$addr/health").Headers['X-Frame-Options']      # → DENY
   Invoke-RestMethod -Method Post -Uri "$addr/graphql" -ContentType 'application/json' -Body '{"query":"{ me { member { id } } }"}' | ConvertTo-Json -Depth 5
   ```
   The second command returns an **error** (not signed in). That's correct.
3. **Full remote test, including live updates.** Run the preview against the public address:
   ```powershell
   $env:ApiBaseUrl = $addr
   dotnet run --project src/CreoSpace.DevHost
   ```
   Sign in at http://localhost:5200 and open the board. In a second terminal, run `docker compose logs -f api`. You should see requests arriving. Press `Ctrl+C` in both terminals when you're done.

**✅ Check:** all three pass from mobile data.

---

## Step 9: Point the Windows and Android apps at the hosted URL

The apps get your address built in when GitHub compiles them; release builds refuse to build without it. In this step the code goes to GitHub, the build learns YOUR ADDRESS, and the server learns where releases come from.

1. **GitHub repository.** On github.com, create a **private** repository, e.g. `creospace`. Then:
   ```powershell
   git init                       # skip if this folder is already a Git repo
   git add -A
   git commit -m "CREO SPACE launch"
   git branch -M main
   git remote add origin https://github.com/YOUR_USER/creospace.git   # skip if already set
   git push -u origin main
   ```
   Check that `.env`, `secrets\` and `deploy\backups\` were **not** uploaded; Git ignores them.
2. **Required: set the address the apps connect to.** GitHub → repo → **Settings → Secrets and variables → Actions → Variables** tab → **New repository variable**.
   - Name: `CREO_API_URL`.
   - Value: YOUR ADDRESS, e.g. `https://something-random.ngrok-free.app`. No slash at the end.
3. **Let the server read releases.** Because the repo is private, make a read-only token: GitHub → your photo → **Settings → Developer settings → Fine-grained personal access tokens → Generate new token**.
   - Repository access: **only `creospace`**.
   - Permissions: **Contents: Read-only**.
   - Expiration: **1 year**. Put a reminder in your calendar to renew it.

   Then:
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -GitHubRepo "YOUR_USER/creospace" -GitHubToken "github_pat_..."
   ```
4. Pushing in step 9.1 started a first build before `CREO_API_URL` existed, so it stops with *"Set the repository variable CREO_API_URL"*. That's expected; step 11 runs it again.

**✅ Check:**
- GitHub shows your code.
- `docker compose logs api | Select-String "App update sync|No published release"` shows the server checked GitHub. "No published release yet" is fine for now.

---

## Step 10: Production security and authentication

Work through this list once. Most items take a minute.

**Server (already done for you; just confirm):**
- [ ] The API runs in **Production** mode inside Docker. Error details are hidden and the GraphQL test page is off. Check: YOUR ADDRESS/graphql in a browser should **not** show a query editor.
- [ ] Passwords are hashed (ASP.NET Identity), sign-in locks after repeated failures, sign-in endpoints are rate-limited, and every permission is checked on the server.
- [ ] Ports: the API is bound to `127.0.0.1` only and the database has no port at all. **Don't** forward any ports on your router; the tunnel only connects outwards.
- [ ] `.env` has random secrets (made by setup) and is backed up off the laptop (step 4).

**Your accounts:**
- [ ] **Two-step sign-in for you:** in the app, **Account & security → Set up two-step sign-in**. Scan with Google Authenticator or Microsoft Authenticator, then **save the 10 recovery codes** somewhere safe.
- [ ] **Email**, so password resets and confirmations work. A Gmail app password is free: Google Account → Security → 2-Step Verification → **App passwords**. Then:
  ```powershell
  powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -SmtpHost smtp.gmail.com -SmtpUser "you@gmail.com" -SmtpPassword "the 16-letter app password" -SmtpFrom "CREO SPACE <you@gmail.com>"
  ```
  Then click **Send link** on the "Confirm your email" banner in the app, and confirm.
- [ ] **GitHub:** turn on two-factor authentication (github.com → Settings → Password and authentication).
- [ ] **ngrok:** two-factor sign-in on (step 6.1). Never share the authtoken; if it leaks, reset it in the dashboard and run step 6.4 again.

**ngrok usage:**
- [ ] A weekly reminder to check **Usage** on the ngrok dashboard (step 7).
- [ ] Videos for review go in as **links**, not uploads, while on ngrok.

**The laptop:**
- [ ] Windows has a password or PIN, and the screen locks after a few minutes. The server keeps running while locked.
- [ ] **Device encryption / BitLocker** on (Settings → Privacy & security → Device encryption), so a stolen laptop doesn't leak the database.
- [ ] Windows Update → **Active hours** set to your working day, so automatic restarts happen at night. After any restart, **sign in to Windows** so Docker starts.
- [ ] Backups: check `deploy\backups` has a file from last night, and set a weekly reminder to **copy that folder to Google Drive or a USB drive**.

**✅ Check:** every box ticked, you can sign in with a code from your authenticator, and the password-reset email arrives (try "Forgot password?" in the app).

---

## Step 11: Build and package the Windows release (.exe installer)

The release workflow builds a **self-contained Windows installer** (`CreoSpace-win-Setup.exe`, made with Velopack). It needs no .NET installed on the friend's PC, and it's what makes one-click updates work.

> **Why .exe, not MSIX:** an MSIX outside the Microsoft Store only installs if the PC trusts a code-signing certificate. That means a paid certificate, or a manual certificate install on every PC. The .exe installs anywhere; Windows only shows a "More info → Run anyway" warning.

1. GitHub → **Actions → Release apps → Run workflow** on `main`. The earlier run from step 9 stopped because `CREO_API_URL` wasn't set yet; this one has it.
2. Wait about 25 minutes. The **windows** job builds the installer. The **android** job shows a yellow warning, "No Android signing key yet"; that's expected until step 12. **publish** creates release **v1.0.N**.
3. Within 10 minutes your server downloads it.

**✅ Check:**
- GitHub → **Releases** shows `CREO SPACE 1.0.N` with `CreoSpace-win-Setup.exe`.
- YOUR ADDRESS/download shows **Latest version 1.0.N**, with the Windows button enabled.

**If a job fails:** this is the first time the native app is compiled, so a small fix may be needed. Open the failed job, click the red step, copy about the last 50 lines, and send them to me. After I send a fix, push it and the workflow runs again.

---

## Step 12: Build and sign the Android release (.apk)

Android apps must be signed, and **every update must use the same key**, or phones refuse it.

1. Create the key once, using Docker:
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\new-android-key.ps1
   ```
   It saves the key to `secrets\android\` and prints four values. **Back up `secrets\android\`** to a password manager and a USB drive. If you lose it, every Android user has to uninstall and reinstall.
2. GitHub → repo → **Settings → Secrets and variables → Actions → New repository secret**. Add all four:

   | Name | Value |
   |---|---|
   | `ANDROID_KEYSTORE_BASE64` | everything in `secrets\android\keystore-base64.txt` |
   | `ANDROID_KEYSTORE_PASSWORD` | from `secrets\android\github-secrets.txt` |
   | `ANDROID_KEY_ALIAS` | `creospace` |
   | `ANDROID_KEY_PASSWORD` | from `secrets\android\github-secrets.txt` |

3. **Actions → Release apps → Run workflow**. This time the **android** job builds `CreoSpace-1.0.N.apk`, signed with your key.

**✅ Check:**
- The new release has both the `.exe` and the `.apk`.
- YOUR ADDRESS/download has **both buttons** enabled.

---

## Step 13: Install and test both apps on your devices

**Install:**
- **Windows:** YOUR ADDRESS/download → **Windows: download installer** → run it. On "Windows protected your PC", click **More info → Run anyway**. The app opens and appears in the Start menu.
- **Android:** open the same page on your phone → **Android: download app** → open the file → allow your browser to **install unknown apps** → **Install**. If Play Protect warns, choose **Install anyway**.

**Test checklist** (both devices, signed in as you):

| ✓ | Test | Expected |
|---|---|---|
| | Sign in (with your 2-step code) | Overview loads with your data from step 5 |
| | Drag a card on the **laptop** | It moves on the **phone** within a second or two, without refreshing |
| | Create a task on the phone | It appears on the laptop |
| | Upload a photo from the phone to a task | It opens on the laptop |
| | Book a shoot that clashes with another | You're warned about the conflict |
| | Submit work, then request changes with a comment | The comment and notification arrive |
| | Close the app on both, reopen | You're still signed in |
| | Turn the phone's data off and open a screen, then turn it back on | A "can't reach the server" message appears; **Retry** works once you're back online |

**Test updates.** This proves the one-click update works.
1. Make a tiny visible change, e.g. in `src/CreoSpace.UI/Pages/Account.razor` change `Account & security` to `Account and security`.
2. `git commit -am "Test update" ; git push`
3. Wait about 35 minutes: 25 to build, up to 10 for the server. Open **Account → Check for updates**, or just reopen the app.
4. **Windows:** click **Update now**; the app restarts on the new version. **Android:** tap **Update now** → the first time, allow "install from this source" → tap again → **Install**.

**✅ Check:** every row works, and both devices show the new version under **Account → App**.

---

## Step 14: Distribute the installation files to your friends

1. **Invite each friend** from the app: **Additional → Team → Invite teammate**.
   - Enter their name and email (the email becomes their sign-in) and pick a tier. Most people should be **Creative**; **Manager** only if they plan work.
   - Untick "Also email" if you'd rather send it yourself → **Create invite link** → **WhatsApp**.
2. **While on ngrok, send the installers directly** to save your 1 GB: download `CreoSpace-win-Setup.exe` and the `.apk` once from the GitHub release (step 11/12) and share them on WhatsApp or Google Drive. Then send this message:

   > Hi! Install CREO SPACE from the file I sent
   > • **Windows:** if you see "Windows protected your PC", click **More info → Run anyway**.
   > • **Android:** allow your browser to install apps when asked. If Play Protect warns, tap **Install anyway**.
   > Then open the invite link I sent (if you see an ngrok "You are about to visit" page, tap **Visit Site**), set your password, and sign in to the app with your email. The app updates itself; just tap **Update now** when you see it.

**✅ Check:** **Additional → Team** shows each friend as **Active**, and their invitations have left **Pending invitations**.

---

## Step 15: Collect feedback and fix bugs

**Collect:**
- Make a **WhatsApp group** ("CREO SPACE testers") for quick reports.
- For anything you want to track, use **GitHub → Issues → New issue**. There are **Bug report** and **Feedback / idea** templates.
- Every report needs: **app version** (Account → App), **device**, **what they did**, **what happened**, a **screenshot** and **the time**.
- For bugs, add the server log from around that time:
  ```powershell
  docker compose logs api --since 2h > api-log.txt
  ```

**Fix and ship:**
1. Send me the bug report, screenshot and `api-log.txt`. I'll send back a fix.
2. Apply it: unzip somewhere else and copy over your folder (your `.git` stays). Run `dotnet test tests/CreoSpace.Tests`.
3. **App changes** (`src/CreoSpace.UI`, `src/CreoSpace.App`): `git commit` and `git push`. In about 35 minutes everyone sees **Update now**.
4. **Server changes** (`src/CreoSpace.Api`, `Application`, `Data`, `Domain`): also run `docker compose up -d --build` on the laptop. Database changes apply automatically, and it takes about a minute.
5. **Something broke after an update?** Undo the last commit with `git revert HEAD` and `git push`. That ships the previous behaviour as a *newer* version, which apps accept. For the server, also run `docker compose up -d --build`.

**Weekly routine:**

| When | Task |
|---|---|
| Every week | Copy `deploy\backups` off the laptop; skim the WhatsApp group and Issues |
| Every month | Check `deploy\backups\backup.log` has a line for every night. Run `docker compose pull`, then `docker compose up -d` for security updates |
| Every 3 months | Prove the backups restore: on a **spare PC** with this project and Docker, run `setup.ps1`, copy in a backup, then run `restore.ps1`. **Never** test a restore on the live laptop: it replaces the live data |
| Every year | Renew the GitHub read-only token (step 9.3) |

---

## Quick reference

| I want to… | Command |
|---|---|
| See if everything is running | `docker compose ps` |
| Watch the server log | `docker compose logs -f api` |
| Restart everything | `docker compose restart` |
| Update the server after pulling code | `docker compose up -d --build` |
| Change tunnel / address / GitHub / email settings | `deploy\windows\configure.ps1 -…` |
| Check the tunnel | `docker compose logs ngrok` |
| Back up now | `deploy\windows\backup.ps1` |
| Restore | `deploy\windows\restore.ps1 db-XXXX.dump files-XXXX.tar.gz` |
| Stop the server | `docker compose stop` |

**If something isn't working:**

| Symptom | Fix |
|---|---|
| The app says it can't reach the server | Is the laptop on, awake and online, and is Docker Desktop running? Run `docker compose ps`. |
| YOUR ADDRESS doesn't load, but 127.0.0.1:8080 does | Run `docker compose logs ngrok`. Does the URL there match YOUR ADDRESS exactly? Has a monthly cap run out (ngrok dashboard → Usage)? If a cap ran out, wait for the 1st or move to Appendix A or B. |
| ngrok says the endpoint is already online | Another ngrok on some computer is using your dev domain. Stop it, then run `docker compose restart ngrok`. |
| The download page has no new version | `docker compose logs api \| Select-String "App update sync"`. Check the repo and token (step 9.3). |
| Android says "App not installed" when updating | The APK was signed with a different key. Always use `secrets\android`. |

---

## Appendix A: No domain at all (Tailscale Funnel)

Use this **instead of steps 6 and 7** when you outgrow ngrok and don't want a domain. It has no monthly caps, but **Tailscale's free plan is for personal, non-commercial use**. It changes YOUR ADDRESS, so afterwards: update `CREO_API_URL` (step 9.2), build again (step 11.1), and everyone reinstalls once.

**Tailscale Funnel** gives the server a free, permanent HTTPS address instead: `https://creospace.<your-tailnet>.ts.net`.

- Nothing to install on Windows: Tailscale runs as the `funnel` container next to the API.
- Your friends **don't** need Tailscale; it's a normal public HTTPS address.
- Tailscale's free Personal plan is meant for non-commercial use. If you outgrow it, the same setup can switch to Cloudflare Tunnel with a domain later.

### A.1: Connect Tailscale

1. **Sign up** at https://login.tailscale.com/start. Use a Google, Microsoft or GitHub account that has **two-factor sign-in on**, because whoever controls that account controls your server's address.
2. **Pick your address now.** In the admin console, go to **DNS** → **Tailnet name** → **Rename tailnet…** and choose a name you like from the options; you can't type a fully custom name. Your address becomes `https://creospace.<that-name>.ts.net`.
   > **Do this before A.2, and never rename it afterwards.** The apps have the address built in, so changing it means reinstalling every app.
3. Still on **DNS**:
   - Make sure **MagicDNS** is **enabled**.
   - Scroll to **HTTPS Certificates** → **Enable HTTPS**.
4. **Allow Funnel.** Go to **Access controls**, open the policy in the JSON editor, and make sure it contains this block. Add it if it's missing; if a `"nodeAttrs"` section already exists, add the line inside it.
   ```json
   "nodeAttrs": [
     { "target": ["autogroup:member"], "attr": ["funnel"] }
   ],
   ```
   Click **Save**.
5. **Create a one-time key**: **Settings → Keys → Generate auth key**.
   - **Reusable: off.**
   - **Ephemeral: off.**
   - Pre-approved: on, if shown.
   - No tags.

   Copy the key (`tskey-auth-…`).
6. Connect the server:
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -TailscaleAuthKey "tskey-auth-PASTE"
   ```
   At the end it prints the Funnel status with your address.
7. **Stop the key expiring.** In the admin console go to **Machines** → `creospace` → **⋯** → **Disable key expiry**. Otherwise the server drops off the internet after about six months.

**✅ Check:**
- **Machines** shows **creospace: Connected**.
- `docker compose exec funnel tailscale funnel status` shows `https://creospace.<your-tailnet>.ts.net (Funnel on)`.

**If it fails:**
- *"Funnel not available"* or *"HTTPS disabled"*: redo A.1 items 3–4.
- The machine shows up as **creospace-1**: an older `creospace` machine still exists. Delete the old one in **Machines**, create a new key, and run A.1 item 6 again.

---

### A.2: Set the permanent address

1. Write your address down. From here on, **YOUR ADDRESS** means it:
   ```
   https://creospace.<your-tailnet>.ts.net
   ```
2. Tell the server its public address, so invite, password-reset and download links use it:
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -PublicUrl "https://creospace.<your-tailnet>.ts.net"
   ```
3. Open **YOUR ADDRESS/health** in a browser. The very first visit can take up to a minute while Tailscale gets the HTTPS certificate.

**✅ Check:** **YOUR ADDRESS/health** shows `Healthy`, with a padlock in the browser. creocreators.in still shows your normal website.

Also with Funnel:
- **Step 10:** use two-factor sign-in on the account you signed up to Tailscale with, and keep **key expiry disabled**.
- **Never run `docker compose down -v`.** It deletes the `tsstate` volume, the server's Tailscale identity, and the address could change to `creospace-1`. If that happens, delete the old machine in the Tailscale admin console and repeat A.1 items 5–6.
- Check it's on with `docker compose exec funnel tailscale funnel status`.

---

## Appendix B: Cloudflare Tunnel on a free domain (no monthly caps)

Use this **instead of steps 6 and 7** when you outgrow ngrok. It changes YOUR ADDRESS, so afterwards: update the `CREO_API_URL` variable (step 9.2), run the build again (step 11.1), and everyone reinstalls the apps once.

### B.1: Create the tunnel

You don't install anything on Windows. Cloudflare's `cloudflared` runs as the `tunnel` container next to the API. Here you create the tunnel in Cloudflare and connect it. The public address comes in B.2.

1. Sign up at https://dash.cloudflare.com/sign-up (free), then turn on **two-factor authentication** (My Profile → Authentication).
2. Left menu → **Zero Trust**. The first time, choose a team name and the **Free** plan. It may ask for a card; the free plan isn't charged.
3. **Networks → Tunnels → Create a tunnel** → **Cloudflared** → name it `creospace` → **Save tunnel**.
4. Under "Install and run a connector" choose **Docker**. Copy the long token, the text after `--token`. Don't run their command.
5. Connect it:
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -TunnelToken "PASTE_THE_TOKEN"
   ```
6. In Cloudflare, leave the tunnel page open; B.2 adds the hostname.

**✅ Check:**
- Cloudflare → Networks → Tunnels shows **creospace: HEALTHY**.
- `docker compose logs tunnel` shows `Registered tunnel connection`.

---

### B.2: Get a free domain and point it at the tunnel

creocreators.in stays on Vercel, untouched. The app gets **its own free domain**, put on Cloudflare. That's what a tunnel needs.

**B.2a. Get a free domain.** DigitalPlat FreeDomain gives out free names such as `creospace.dpdns.org`.
1. Go to https://dash.domain.digitalplat.org and sign up. Signing in with GitHub is quickest.
2. Register a name under **.dpdns.org**, for example `creospace.dpdns.org`. It's the extension most reliably accepted by Cloudflare.
3. Be ready for extra steps:
   - They **may ask for identity verification (KYC)** before activating, and in some cases a small one-time fee. If they ask for payment and you want to stay at ₹0, use **Appendix A** (no domain needed).
   - Free names must be **renewed** on their dashboard. Renewal is free and opens when under 180 days remain. **Put a calendar reminder** every 5 months to check, because an expired domain takes the app offline.

**B.2b. Put the domain on Cloudflare.**
1. Cloudflare home → **Add a domain** → `creospace.dpdns.org` → **Free** plan → continue. There are no records to import.
2. Cloudflare shows **two nameservers**, like `xxx.ns.cloudflare.com`.
3. In the DigitalPlat dashboard → your domain → **Nameservers** → enter both → save.
4. Wait for Cloudflare's "**creospace.dpdns.org is now active**" email. This usually takes minutes to a few hours.

**B.2c. Point the app's address at the tunnel.**
1. Zero Trust → **Networks → Tunnels → creospace → Edit → Public Hostname** (sometimes called "Published application routes") → **Add**:
   - Subdomain `app`, domain `creospace.dpdns.org`.
   - Type **HTTP**, URL `api:8080`.
   - Save.

   Your address is now **`https://app.creospace.dpdns.org`**. From here on, **YOUR ADDRESS** means it.
2. Cloudflare → your domain → **SSL/TLS → Edge Certificates**: turn **Always Use HTTPS** on and set **Minimum TLS Version** to **1.2**.
3. Tell the server its address, so invite, reset and download links use it:
   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\configure.ps1 -PublicUrl "https://app.creospace.dpdns.org"
   ```



**✅ Check:** **YOUR ADDRESS/health** shows `Healthy` with a padlock, and creocreators.in still shows your normal website.

**If Cloudflare won't accept the domain**, or it never becomes active: try another name under `.dpdns.org` or `.us.kg`. If that still fails, use **Appendix A** instead.

Also with Cloudflare:
- **Security (step 10):** two-factor sign-in on the Cloudflare and DigitalPlat accounts; set a reminder to renew the domain.
- **Don't** turn on *Bot Fight Mode* or *I'm Under Attack* for this domain. They block the apps' requests.
- Cloudflare's free plan isn't meant for serving lots of video. Occasional review clips are fine.
- If the address doesn't load: Cloudflare → Tunnels, is it **HEALTHY**? Does the hostname point to `http://api:8080`? Run `docker compose logs tunnel`. Has the domain expired at DigitalPlat?
- Switch the server over with `configure.ps1 -TunnelToken …` (B.1) and `-PublicUrl …` (B.2c). That replaces ngrok automatically.
