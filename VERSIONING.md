# Lab Control versioning

Lab Control uses semantic versioning: **MAJOR.MINOR.PATCH** (for example 7.0.0).

## When each number changes

- **MAJOR** (7.0.0 → 8.0.0): a breaking change or a new core system.
  Examples: the phone app replacing the web controller, a package or
  Windows service rename that needs a fresh install, the signed direct
  PC-update system, the single-file GUI installer replacing bat files,
  Master password replacing the token input.
- **MINOR** (7.0.0 → 7.1.0): a new feature that does not break existing
  setups. Examples: file share, daily schedule, bilingual interface,
  update badge, a new command.
- **PATCH** (7.0.0 → 7.0.1): bug fixes, security hardening and small UI
  corrections with no new feature. Examples: ACL repair, self-test fix,
  typing guard, badge counting fix.

When MAJOR changes, MINOR and PATCH reset to 0. When MINOR changes,
PATCH resets to 0.

## Rules

- Every release build gets a new version, including test builds.
- The Android `versionCode` only ever increases, whatever the version name.
- One release, one number. Before a release is published, these must all
  show the same version: the app `versionName`, the agent `AgentVersion`,
  the installer `AgentVersion`, the `updates/<version>/` folder and
  `updates/latest.json`. A release that changes only the app still gets a
  new number, and the agent and installer are re-signed under it, so no part
  is ever left on an older number than the app.
- The Android `versionCode` goes up by one for every release (7.4.1 = 76).
- Old `updates/<version>/` folders stay in the repository so older apps
  can still fetch their matching signed agent.

## How 7.0.0 was reached

Earlier builds used a simple 4.x / 5.x / 6.0 counter. Recounting the
whole history by the rules above gives seven major steps:

| Version | Change |
|---|---|
| 1.0.0 | First system: PC service plus phone web page unlock |
| 1.1.0 | Auto-discover, lock, sleep, restart, shutdown |
| 2.0.0 | Native Android app is the controller, Wake-on-LAN, no master PC |
| 3.0.0 | Play-ready app: target SDK 36, new signing key, app lock |
| 3.1.0 | Multi-select, groups, Wi-Fi-scoped PC list, history |
| 3.2.0 | Daily schedule, IP update by MAC, fingerprint lock |
| 4.0.0 | Full rename to Lab Control: new package and Windows service |
| 4.1.0 | Bengali and English interface |
| 4.2.0 | File share between phone and PC |
| 5.0.0 | Signed direct PC-agent updates from the app, with rollback |
| 5.1.0 | GitHub latest-version check and update badges |
| 6.0.0 | Single-file GUI installer replacing bat setup |
| 6.1.0 | Installer credential protection, stored installer refresh |
| 6.1.1 | Security hardening and update/ACL bug fixes |
| 7.0.0 | Master password replaces token input, reset from the phone |
| 7.0.1 | Android audit bug fixes (status bar, schedule, dialogs, PIN lockout) |
| 7.1.0 – 7.3.1 | Not recorded in this file. Add the changes from each release here. |
| 7.4.1 | Installer UI polish, PC PIN verification on Setup/Save/Uninstall, privacy link in app, setup file merged into guide, clearer update errors. |
| 7.4.0 | Signed PC requests with a one-time nonce: the Master password is no longer sent to 7.4.0+ PCs, old phones still work. Master password minimum 10 characters. Exact-alarm permission removed (inexact schedule). Uninstall asks before deleting saved passwords; Ctrl+Alt+Del setting restored on uninstall. Install stops instead of closing another program on port 8765. |

So the current correct version is **7.4.1**.
