# Phone notifications (Android)

## What the app does now
- On first launch the Android app asks for notification permission. **It can't be used until notifications are allowed.** If someone taps "Don't allow", the app shows **Open settings**, and continues by itself once notifications are switched on.
- Notifications use a high-priority channel called "Shoots, tasks and reminders" (sound, vibration, CREO icon). Tapping one opens the right screen.
- **Without Firebase:** a notification reaches the phone while the app is open or running in the background. Once Android closes the app, nothing arrives until it's opened again (the Notifications tab still has everything).
- **With Firebase (below):** notifications reach the phone even when the app is closed. This is the setup that makes phone notifications reliable.

Every reminder goes to the person it's about **and** to every owner and manager. A manager's copy ends with "for <name>".

## Turning on Firebase (one time, free, about 10 minutes)

### 1. Create the Firebase project
1. Open https://console.firebase.google.com and sign in with the agency Google account.
2. **Create a project**, name it `CREO SPACE`. Google Analytics isn't needed.
3. In the project, click the **Android** icon ("Add app"):
   - Android package name: `com.creocreators.creospace` (exactly this)
   - App nickname: `CREO SPACE`
   - Click **Register app**, then **Download google-services.json**. Skip the remaining steps in that wizard.

### 2. Give the app its config (GitHub secret)
In PowerShell, in the folder where you downloaded the file:
```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("google-services.json")) | Set-Clipboard
```
On GitHub: **mohithdl18/creospace → Settings → Secrets and variables → Actions → New repository secret**
- Name: `GOOGLE_SERVICES_JSON_BASE64`
- Secret: paste (Ctrl+V)

Don't put `google-services.json` in the project folder or commit it. The release workflow writes it during the build.

### 3. Give the server its key
1. Firebase console → ⚙ **Project settings → Service accounts → Generate new private key → Generate key**.
2. Save the downloaded file as `D:\CREO PROJECTS\CreoSpace\CreoSpace\secrets\firebase.json`. The `secrets` folder is never committed.
3. In the same folder's `.env` file, set:
   ```
   FIREBASE_CREDENTIALS_FILE=/run/secrets/firebase.json
   ```
4. Restart the server:
   ```powershell
   docker compose up -d
   ```

### 4. Build and install
Push any commit (or re-run the release workflow). The Android job log should say **"Phone push: on (Firebase)"**. Everyone gets the update in the app. After it installs and they open it once, their phone is registered and notifications arrive even with the app closed.

## Checking it works
- Server log after a reminder goes out: no "Push (not configured)" lines. You'll see FCM lines only if a delivery fails.
- On a phone: Settings → Apps → CREO SPACE → Notifications should be **on**, with the "Shoots, tasks and reminders" channel listed.
- Some phones (Xiaomi, Oppo, Vivo, Realme, OnePlus) stop background apps aggressively. If notifications arrive late, set Battery for CREO SPACE to **Unrestricted / No restrictions**.
