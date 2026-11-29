<p align="center"><img src="docs/img/logo.png" width="128" alt="BITS Autologin logo"></p>

<h1 align="center">BITS Wi-Fi Autologin</h1>

<p align="center">
  <a href="https://github.com/sam4rth/bits-wifi-autologin/releases/latest/download/BITS-Autologin.exe"><img src="docs/img/download-button.png" width="420" alt="Download for Windows"></a>
</p>

Never type your BITS Hyderabad Wi-Fi login again. This small Windows app logs you in to the campus captive portal (the "CCIT – Gateway to your web experience!" page) automatically, every time, and logs you back in if the portal kicks you out while you're still connected.

## Install (30 seconds)

1. **[Download BITS-Autologin.exe](https://github.com/sam4rth/bits-wifi-autologin/releases/latest/download/BITS-Autologin.exe)**
2. Double-click it.
   If Windows says **"Windows protected your PC"**, click **More info → Run anyway**. This appears because the app isn't signed by a big company; the full source code is right here in this repo.
3. Type your Wi-Fi username and password, click **Add & Log in**.
4. Close the window. That's it. You can delete the downloaded file.

It starts by itself whenever you turn on your laptop and updates itself when a new version is released here.

**Code signing:** this project uses the SignPath Foundation for code signing (application in progress). Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). See the [code signing policy](CODE_SIGNING_POLICY.md).

## What it does

- Logs you in whenever you join BITS Wi-Fi (or hostel LAN), after waking from sleep, and within about 10 seconds if you get logged out while still connected.
- **Several logins**: add more than one; they're tried top to bottom. A login that fails with a wrong password is skipped for 24 hours, and if one is full (login limit), the next is used.
- Keeps the session alive with the same "keepalive" ping the portal page sends.
- If the login page ever moves to a new address, it finds the new one automatically.
- If the app ever crashes, it restarts itself, and a background check every 15 minutes makes sure it's running.

**Icon near the clock** (may be hidden under `^`): green = logged in · orange = logging in · red = login failed · grey = not on BITS Wi-Fi.
Double-click it, or open **BITS Autologin** from the Start menu, to add, remove or reorder logins.

> Windows may keep showing "No internet, action needed" on BITS Wi-Fi even while you're online. That's because the campus network blocks Microsoft's connectivity-check site. If web pages load, you're fine.

## Privacy

- Your passwords are stored only on your PC, encrypted with Windows (DPAPI), so only your Windows account can read them.
- They're sent only to the campus login page, and only on private campus addresses (never to a public Wi-Fi that imitates it).
- The only other connections are tiny connectivity checks (`gstatic.com/generate_204`, `cp.cloudflare.com/generate_204`) and a once-a-day update check to GitHub.

## Uninstall

Open the app and click **Uninstall**. This removes the app, its startup entries and your saved logins.

## Build it yourself

No tools needed beyond Windows: run `build.cmd`. It compiles `BITSAutologin.cs` with the C# compiler built into Windows (.NET Framework 4.x) into `BITS-Autologin.exe`.

Official releases are built from this source by GitHub Actions ([release.yml](.github/workflows/release.yml)), never on a personal PC. To release: bump `AssemblyVersion` in `BITSAutologin.cs`, then push a tag like `v1.2.0`. See the [code signing policy](CODE_SIGNING_POLICY.md).

To test without touching the real portal, run the fake portal in `test/fake-portal.ps1` and start the exe with `BITS_AUTOLOGIN_TEST=1`, `BITS_AUTOLOGIN_PORTAL=http://localhost:8099` and `BITS_AUTOLOGIN_PROBE=http://localhost:8099/probe`.

Files the app uses: `%LOCALAPPDATA%\Programs\BITS Autologin\` (app), `%APPDATA%\BITS Autologin\` (encrypted logins, `log.txt`).

*Unofficial student project, not affiliated with BITS Pilani or CCIT.*
