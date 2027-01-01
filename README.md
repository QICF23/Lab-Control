# Lab Control

**Language:** English · [বাংলা](README-Bangla.md)

Control your lab Windows PCs from your phone on the same local network: power on (Wake-on-LAN), unlock, lock, sleep, restart, shut down, and file share. Free, no account, no subscription.

PC setup: https://qicf23.github.io/Lab-Control/setup/ · Privacy policy: https://qicf23.github.io/Lab-Control/privacy/

## How it works

1. **Android app** (`android-app/`, package `com.labcontrol.app`) — the phone is the controller. No master PC.
2. **Windows agent** — one setup app, `LabControlSetup.exe` (source `LabControlSetup.cs` + `LabControlAgent.cs`), installs a small Windows service on each PC. It listens on the local network only (TCP 8765, local subnet) and types that PC's PIN/password on the lock screen for authenticated commands.

Each PC keeps its own sign-in PIN/password encrypted on that PC (Windows DPAPI). Phone and PCs share one Master password chosen at setup; commands without it are rejected. No personal data is collected or shared. Internet is used only to fetch signed PC-agent update files from this GitHub repository over HTTPS.

## Files

- `LabControlSetup.exe` — PC setup app: install, update, change password, uninstall
- `LabControlAgent.cs` / `.sig` — agent source and its digital signature
- `android-app/` — app source code
- The phone app is distributed separately, not in this package

The agent compiles on the PC with the .NET Framework already in Windows 10/11. Nothing else to download.

## Setup (once per PC)

1. Download and run `LabControlSetup.exe`. One file, nothing to unzip.
2. If the blue warning appears: **More info**, then **Run anyway**, then **Yes**.
3. Type your Master password (same on every PC and the phone, at least 6 characters), then this PC's sign-in PIN or password, whichever the lock screen asks for. Press **Install**.
4. In the app, open Master password, type the same password, press **Save**.
5. Join the lab Wi-Fi and tap **Find PCs on network**. PCs are saved with name, IP and MAC.

To change the Master password or PIN/password later, open the exe and use **Save changes** (current Master password required). **Setup again** and **Uninstall** need only Windows administrator permission. Forgot the Master password? Press **Setup again**, set a new one, and enter it in the app. In the app, tick **Change on all PCs** and Save to change it everywhere at once; unticked, only the app changes. Stored passwords are never shown in the installer, which also shows this PC's name, IP and MAC with copy icons.

## PC updates from the app

When an agent is out of date, a red badge shows on the menu. Menu, **PC update**, **Update all**: the signed update installs itself on each PC, verified by RSA signature, with automatic rollback on failure. Passwords are kept. The app checks this repository for the latest agent, so agent-only updates need no app update. Install once with the exe and never run it again for updates; the installer itself fetches the latest signed agent online, and the copy kept on the PC updates itself too.

## Wake-on-LAN

- LAN cable to the switch/router; Wi-Fi wake usually fails.
- Enable Wake on LAN (Power On by PCI-E / Resume by LAN) in BIOS; disable ErP/EuP if present.
- Keep mains power on while PCs are off.

## Daily use

- **Power on and unlock all** wakes off PCs and unlocks everything; each PC card also works alone. Multi-select sends one command or file to many PCs.
- **File share:** browse a PC's drives and folders, download to the phone's Downloads, send files to the PC user's Downloads. No delete option. Max 200 MB.
- **Schedule:** daily auto power on, unlock and shutdown. The phone must be on the lab Wi-Fi at that time.
- **Master password:** set or change it in the menu; delete it to require entering it again.
- Interface in English and Bengali, switchable in the menu.

## Requirements

1. Setup credential must match the lock screen prompt: PIN box needs the PIN, password box the password.
2. PCs must stay connected while locked. Enable "Connect automatically" on Wi-Fi; wired LAN is more reliable.
3. Reserve IPs in the router (DHCP reservation), or rediscover PCs after an IP change.
4. Sleep makes a PC unresponsive; disable Sleep or lengthen its timer.
5. If a PC's PIN/password changes, update it there with **Save changes**.

## Security

- Anyone with the Master password on the same network can control the PCs. Keep it strong and secret.
- LAN only. Never port-forward 8765.
- Wrong-password replies are delayed to slow guessing.
- Administrator or SYSTEM access on a PC can recover its stored password. Do not give lab users Administrator accounts.
- If antivirus flags the service, allow `C:\ProgramData\LabControl`.

## Troubleshooting

- **PC not shown:** same network? Is Lab Control Agent Running in `services.msc`?
- **Wrong password:** same Master password on phone and PC? Fix it with **Save changes** or in the app.
- **Online but not unlocking:** PIN or password prompt, and does setup match it?
- **Service not starting:** run the exe, press **Setup again**; the log names the cause.
- **Details:** `C:\ProgramData\LabControl\agent.log` on each PC.

## Building the app

Open `android-app/` in Android Studio, or copy `android-app/keystore.properties.example` to `keystore.properties`, fill in your keystore, and run `bundleRelease`. Never commit keystore files. `gradle-wrapper.jar` is not in this repository; Android Studio regenerates it, or run `gradle wrapper` once.

## License

Free to use for your own lab. No warranty.
