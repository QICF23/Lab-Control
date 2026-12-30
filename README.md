# Lab Control

Control your own Windows lab PCs from your phone on the same local network: power on (Wake-on-LAN), unlock, lock, sleep, restart and shut down, and exchange files with each PC — all PCs together with one tap. Completely free, local network only, no internet, no account, no subscription.

এক ট্যাপে ল্যাবের সব Windows পিসি ফোন থেকে চালু, আনলক, লক, স্লিপ, রিস্টার্ট ও বন্ধ করুন, ফাইল আদান-প্রদানও করুন। সম্পূর্ণ ফ্রি, শুধু লোকাল নেটওয়ার্কে কাজ করে, ইন্টারনেট বা অ্যাকাউন্ট লাগে না।

**Privacy policy:** https://qicf23.github.io/Lab-Control/privacy/

## How it works

Lab Control has two parts:

1. **Android app** (`android-app/`) — the phone controller. Package name `com.labcontrol.app`, Gradle project, open the `android-app` folder in Android Studio.
2. **Windows companion agent** (`LabControlAgent.cs` + `install.bat`) — a small Windows service installed on each PC. It listens on the local network (TCP port 8765, local subnet only) and types that PC's own PIN/password on the lock screen when it receives an authenticated command from the phone.

Each PC stores its own sign-in PIN/password encrypted on that PC. The phone and all PCs share one secret token created during setup; commands without the token are rejected. Nothing is sent to the internet.

## Setup summary

1. On each Windows PC, run `install.bat` as administrator and set the same token on every PC, plus that PC's own PIN/password exactly as shown on its lock screen.
2. Install the Lab Control app on the phone and join the same Wi-Fi as the PCs.
3. Enter the token in the app, tap "find PCs on the network" to discover and save the PCs (name, IP, MAC).
4. Use the quick actions to power on and unlock all PCs, or control each PC individually.

## PC agent updates from the app

When a PC's agent is older than the app expects, the PC's card shows "PC update needed" with a **Send update** button. The app downloads the new agent source and its RSA signature from this repository and posts both to the PC over the local network. The PC verifies the signature against the public key built into the agent before compiling or installing anything, keeps the old agent as a backup, restarts its service into the new version, and rolls back by itself if the new agent does not come up. Token and PIN/password are kept. The update code runs on the PC, never on the phone. Installing this version once with `install.bat` enables updates from the app from then on.

Wake-on-LAN power-on additionally needs a LAN cable, BIOS Wake on LAN enabled, and Windows wake settings — details in [README-Bangla.md](README-Bangla.md), the full Bengali guide.

## Building the app

Open `android-app/` in Android Studio and run, or build a signed bundle with your own upload key: copy `android-app/keystore.properties.example` to `keystore.properties`, fill in your keystore path and passwords, then run `bundleRelease`. Never commit `keystore.properties` or any keystore file. Note: `gradle/wrapper/gradle-wrapper.jar` is not in this repository; Android Studio regenerates it on first sync, or run `gradle wrapper` once.

## Security notes

- LAN only by design. Never port-forward port 8765 to the internet.
- Keep the token secret from students/users of the lab PCs.
- The stored PC credential never leaves that PC; the phone only sends the token-authenticated command.

## License

Free to use for your own lab. No warranty.
