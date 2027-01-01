# Lab Control

**Language / ভাষা:** [English](README.md) · [বাংলা](README-Bangla.md)

Control your own Windows lab PCs from your phone on the same local network: power on (Wake-on-LAN), unlock, lock, sleep, restart and shut down, and exchange files with each PC — all PCs together with one tap. Completely free, local network control, no account, no subscription.

এক ট্যাপে ল্যাবের সব Windows পিসি ফোন থেকে চালু, আনলক, লক, স্লিপ, রিস্টার্ট ও বন্ধ করুন, ফাইল আদান-প্রদানও করুন। সম্পূর্ণ ফ্রি, শুধু লোকাল নেটওয়ার্কে কাজ করে, ইন্টারনেট বা অ্যাকাউন্ট লাগে না।

**বাংলা গাইড:** [README-Bangla.md](README-Bangla.md) · **Privacy policy / গোপনীয়তা নীতি:** https://qicf23.github.io/Lab-Control/privacy/ · **PC setup / পিসি সেটআপ:** https://qicf23.github.io/Lab-Control/setup/

## How it works

Lab Control has two parts:

1. **Android app** (`android-app/`) — the phone controller. Package name `com.labcontrol.app`, Gradle project, open the `android-app` folder in Android Studio.
2. **Windows companion agent** (`LabControlSetup.exe`, source `LabControlSetup.cs` + `LabControlAgent.cs`) — a single setup app installs a small Windows service on each PC. It listens on the local network (TCP port 8765, local subnet only) and types that PC's own PIN/password on the lock screen when it receives an authenticated command from the phone.

Each PC stores its own sign-in PIN/password encrypted on that PC. The phone and all PCs share one Master password chosen during setup; commands without it are rejected. No personal data is sent anywhere. The only internet use is checking and downloading signed PC-agent update files from this GitHub repository over HTTPS.

## Setup summary

1. On each Windows PC, download and run `LabControlSetup.exe` (one file, nothing to unzip). If Windows shows the blue "Windows protected your PC" warning, first choose **More info**, then the **Run anyway** button will appear - choose it, then choose **Yes** if Windows asks for permission. Type your own Master password (the same on every PC and the phone, at least 6 characters, e.g. `amar lab pc 2027`) plus that PC's own PIN/password exactly as shown on its lock screen, and press **Install**. It is stored only as a strong derived hash.
2. Install the Lab Control app on the phone and join the same Wi-Fi as the PCs.
3. Enter the same Master password in the app's Master password settings, tap "find PCs on the network" to discover and save the PCs (name, IP, MAC).
4. Use the quick actions to power on and unlock all PCs, or control each PC individually.

## PC agent updates from the app

When a PC's agent is out of date, the app shows a red badge on the menu; the menu's **PC update** page shows the state with an **Update all** button. The app checks this repository for the latest agent version, so an agent-only update shows the badge without an app update. The app downloads the new agent source and its RSA signature and posts both to the PC over the local network. The PC verifies the signature against the public key built into the agent before compiling or installing anything, keeps the old agent as a backup, restarts its service into the new version, and rolls back by itself if the new agent does not come up. The Master password and PIN/password are kept. The update code runs on the PC, never on the phone. Installing once with `LabControlSetup.exe` is all a PC ever needs: the installer checks online for the latest signed agent and installs that (falling back to its built-in agent with no internet), and every later update arrives from the app, so the exe never needs to run again. To change the Master password or PIN/password later, open `LabControlSetup.exe` on the PC and use **Save changes**; to remove the agent, use **Uninstall**. The stored Master password and PIN/password are never shown in the installer. Save changes requires typing the current Master password first; Setup again and Uninstall only need Windows administrator permission. If the Master password is forgotten, press Setup again and set a new one, then enter the same password in the app. In the app's Master password page, tick **Change on all PCs** and press Save to change it on every PC at once; unticked, Save changes only the app. The installer window also shows that PC's name, IP and MAC address in the header, each address with its own copy icon. A copy of the installer is kept in `C:\ProgramData\LabControl` and the agent updates that copy itself, signature-verified, after every app-sent update.

Wake-on-LAN power-on additionally needs a LAN cable, BIOS Wake on LAN enabled, and Windows wake settings — details in [README-Bangla.md](README-Bangla.md), the full Bengali guide.

## Building the app

Open `android-app/` in Android Studio and run, or build a signed bundle with your own upload key: copy `android-app/keystore.properties.example` to `keystore.properties`, fill in your keystore path and passwords, then run `bundleRelease`. Never commit `keystore.properties` or any keystore file. Note: `gradle/wrapper/gradle-wrapper.jar` is not in this repository; Android Studio regenerates it on first sync, or run `gradle wrapper` once.

## Security notes

- LAN only by design. Never port-forward port 8765 to the internet.
- Keep the Master password secret from students/users of the lab PCs.
- The stored PC credential never leaves that PC; the phone only sends the authenticated command.

## License

Free to use for your own lab. No warranty.
