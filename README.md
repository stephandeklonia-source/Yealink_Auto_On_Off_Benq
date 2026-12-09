# BenQPower (Yealink_Auto_On_Off_Benq)

A small Windows tool that turns a **BenQ RM5501K** interactive display on and off when the
display state of a **Yealink MCore4** Microsoft Teams Rooms (Windows) PC changes.

> ℹ️ Port, frame and power values are now confirmed by BenQ's
> *RM5501K/RM6501K/RM7501K/RM8601K RS232/LAN Protocol Installation Guide* (2021/07/15).
> The behaviour on the real display still has to be tested, see
> [Must be verified on the real device](#must-be-verified-on-the-real-device).

### What the RM5501K protocol guide says

* LAN control: TCP port **4660**, on the display's **wired** LAN IP ("Find the Wired LAN IP
  address of the connected display from the OSD menu").
* TV ID is **"01" for LAN control**.
* Frame: length `8`, ID, `s`, command, 3-byte value, CR, e.g. `801s!001<CR>`.
  The display answers `+`/`-` + CR (the guide's examples show it as `401+<CR>`; both are
  accepted, because only the `+`/`-` is checked).
* Power (`!` = 0x21) over **LAN: only `000` monitor off and `001` monitor on**. `002`
  (Android off) exists only for RS232.
* **"LAN commands work only when the monitor is powered on (Android on)."** So the display
  must never go to standby on its own, otherwise "on" cannot be sent anymore:
  set **Power Save** to **Off** or **Low** (High = standby after 5 minutes without signal).

## The problem

When the MCore4 stops sending video (display off / sleep), the BenQ shows **"No signal"**
instead of going to standby. A Yealink BLE motion sensor wakes the room and puts it to sleep
through the Teams Rooms app. The PC often **stays on** while only the *display state*
changes, so Kernel-Power sleep events alone are not enough.

## How it works

```
Teams Rooms / motion sensor
        │  Windows turns the console display off/on
        ▼
GUID_CONSOLE_DISPLAY_STATE  ──►  BenQPower.exe (hidden window, user session)
   0 = off, 1 = on, 2 = dimmed (ignored)        │  debounce, skip duplicates, retry
                                                ▼
                                   TCP  801s!000<CR> / 801s!001<CR>  ──►  BenQ RM5501K
                                   reply "+"<CR> = OK, "-"<CR> = rejected (logged)
```

* A hidden top-level window registers for `GUID_CONSOLE_DISPLAY_STATE`
  `{6fe69556-704a-47a0-8f24-c28d936fda47}` with `RegisterPowerSettingNotification`.
* **Off** is delayed by `offDelaySeconds` (default 10 s). An "on" during that time cancels it,
  so a flapping motion sensor does not toggle the display.
* **On** is sent right away (`onDelaySeconds` = 0).
* Duplicate states are skipped. A failed send is forgotten, so the next event tries again.
* Every command is retried (`retryCount` × `retryDelayMs`) with connect and reply timeouts,
  because the network may need a few seconds after resume. A newer state stops a running
  retry loop.
* On a **full system suspend** (`PBT_APMSUSPEND`) "off" is sent at once in one fast attempt,
  because Windows only waits about 2 s. After resume the cached state is reset.
* Windows sends the current state when the app starts. By default that state is sent to the
  display (`sendStateOnStartup`).
* It runs in the logged-on user's session (Task Scheduler "At log on"), **not** as a SYSTEM
  service. That keeps it in the same console session as the Teams Rooms app and keeps it simple
  (a plain window message loop, no service control handler).
* Every frame and reply is logged, e.g. `Sent 801s!001<CR>` / `Reply +<CR>`.

## Requirements

* Windows 10/11 with .NET Framework 4.x (installed on Teams Rooms images by default).
* No Visual Studio and no NuGet packages. Only framework assemblies are used:
  `System.Windows.Forms` and `System.Runtime.Serialization` (for `DataContractJsonSerializer`).

## Build

On the target PC (or any Windows machine):

```bat
build.cmd
```

It runs the C# 5 compiler that ships with .NET Framework (`csc.exe`) twice:
`bin\BenQPower.exe` from `src\*.cs`, then `bin\BenQPowerSetup.exe` from `src\*.cs` +
`setup\*.cs` with `BenQPower.exe` embedded as a resource and the elevation manifest.
If the Android SDK (build-tools + a platform) and a JDK are present (Android Studio installs
both), it also builds `bin\nosignal.apk` with `android\nosignal\build-apk.cmd`; without them
that step is skipped. The APK is signed with a key created once per build PC in
`%USERPROFILE%\.benqpower\nosignal.keystore`.

`BenQPower.csproj` is for development in Visual Studio / MSBuild. It is pinned to
`LangVersion 5` so the code keeps compiling with the old csc.exe. Do not use newer C# features
(string interpolation, `?.`, `nameof`, auto-property initializers, …).

## Configuration

Copy `config.sample.json` to `config.json` **next to `BenQPower.exe`**
(or to `%ProgramData%\BenQPower\config.json`) and edit it. `build.cmd` does this for you on
the first build. JSON does not allow comments, so the fields are explained here:

| Key | Default | Meaning |
|---|---|---|
| `displayHost` | *(required)* | IP address of the BenQ. Use a static IP or a DHCP reservation. |
| `displayPort` | `4660` | RS232-over-LAN TCP port. **Unverified for RM5501K.** |
| `displayId` | `"01"` | Two-digit display ID as set in the OSD. **Unverified.** |
| `onValue` | `"001"` | Power value for "on". |
| `offValue` | `"000"` | `"000"` = monitor off (Android and LAN stay on). Keep this: `"002"` (Android off) is RS232-only according to the protocol guide. |
| `inputValue` | `""` | Input selected after every successful "on" (command `0x22`, `801s"001<CR>`): `"001"` HDMI1, `"002"` HDMI2, `"021"` HDMI3, `"022"` HDMI4, `"101"` Android, `"102"` OPS. Empty = do not change. A failure is only logged. |
| `inputDelayMs` | `1500` | Pause between "on" and the input command. The RM5501K takes about 6 s to actually show the new input. |
| `adbEnabled` | `false` | Display maintenance over ADB, see [Display maintenance over ADB](#display-maintenance-over-adb). |
| `adbPath` | `platform-tools\adb.exe` | Google's adb.exe; relative to the folder of `BenQPower.exe`. |
| `adbPort` | `5555` | ADB port of the display. |
| `adbCheckMinutes` | `30` | Maintenance interval. The first run is 30 s after the app starts. |
| `timeZone` | `Europe/Amsterdam` | Time zone of the display. Empty = do not touch. |
| `use24HourClock` | `true` | Force the 24-hour clock. |
| `maxClockDriftSeconds` | `60` | The display clock is set to the PC clock when it differs more than this. |
| `disablePackages` | EShare, EAirPlay, EDLNA, EZWrite boot receiver | Android apps (`package`) or single components (`package/.Class`) that must stay disabled. `com.example.mda_tv` is always refused (it serves port 4660). `com.benq.ifp.ezwrite_lite/.service.BootReceiver` is always disabled: it opens the EZWrite whiteboard instead of HDMI about a minute after every power-up. EZWrite itself stays usable. |
| `bootAnimation` | `""` | Boot animation zip to keep on the display, relative to the exe folder. Empty = do not touch. |
| `bootLogo` | `""` | First boot logo (`/tvconfig/boot0.jpg`), 1920x1080 baseline JPEG. Empty = do not touch. |
| `bootSound` | `""` | Start-up jingle: `"off"`, `"on"` or `""` (do not touch). |
| `noSignalApp` | `""` | No-signal overlay app (`nosignal.apk`, relative to the exe folder). Empty = not installed. |
| `noSignalImage` | `""` | Background JPEG for the no-signal screen when there is no intro. Empty = the `bootLogo` image. |
| `noSignalText` | `"No signal"` | White text top right (no quotes or backslashes). |
| `introFrames` | `""` | Power-on intro: frame zip from `tools\mp4-to-frames.cmd` (e.g. `intro.zip`). Empty = no intro. |
| `introDelayMs` | `1000` | How long the intro holds its first frame while the backlight comes on. |
| `offDelaySeconds` | `10` | Debounce before "off" is sent. |
| `onDelaySeconds` | `0` | Debounce before "on" is sent. |
| `retryCount` | `6` | Attempts per command. |
| `retryDelayMs` | `3000` | Pause between attempts. |
| `connectTimeoutMs` | `3000` | TCP connect timeout. |
| `replyTimeoutMs` | `2000` | How long to wait for `+`/`-`. |
| `requireAck` | `false` | `true`: a missing reply counts as a failure and is retried. Turn this on once you know the RM5501K replies. |
| `sendStateOnStartup` | `true` | Send the current state when the app starts. |
| `sendOffOnSuspend` | `true` | Send "off" right away when Windows suspends. |
| `inputDiagnostics` | `false` | Diagnostics: log every burst of input in the session with its source: `touch` (HID digitizer, e.g. the MTouch), `mouse`, `mouse-from-touch`, `mouse-injected` / `keyboard-injected` (software, no device) and `no-raw-input`. Used to see whether the Yealink motion sensor wakes the room with simulated input, before a "screen on only after a touch" option is built. Only works when the task runs as the user, not as SYSTEM. |
| `logDirectory` | `%ProgramData%\BenQPower` | Log folder (environment variables are expanded). |
| `logMaxSizeKb` / `logKeepFiles` | `1024` / `5` | Rotation: `log.txt` → `log.1.txt` … `log.5.txt`. |
| `updateEnabled` | `true` | Check for updates daily and install them. Also on when the field is missing (configs from 0.1.x). Set `false` to opt out. See [Self-update](#self-update). |
| `updateManifestUrl` | latest GitHub release of this repo | HTTPS URL of the signed `update.json`. `update.json.sig` must be next to it. |
| `updateTimeOfDay` | `"22:30"` | Daily check at this local time (`HH:mm`, 24-hour), outside meeting hours. Empty = use the interval below. |
| `updateCheckHours` | `24` | Hours between checks (1–720), only when `updateTimeOfDay` is empty. |
| `updateInitialDelayMinutes` | `5` | First check this many minutes after start (1–1440), only when `updateTimeOfDay` is empty. |
| `assetKey` | `""` | Key for the encrypted display files in an online update (from `--keygen-asset`). Empty: encrypted display files are skipped. |

Use `--config <path>` to load a different file.

## Install with the setup wizard (recommended)

`build.cmd` also creates **`bin\BenQPowerSetup.exe`**: one file with `BenQPower.exe` embedded.
Copy it to the MCore4, sign in as an administrator and start it (it asks for elevation).

1. **BenQ display**: enter the IP address, TCP port (4660), display ID (01) and the input to
   select when the display turns on (*do not change*, HDMI 1, HDMI 2 or HDMI 3). Off is always
   `000` (monitor off). The default IP is `192.168.1.15`. Values are filled in from a
   `config.json` next to `BenQPowerSetup.exe` (e.g. on the USB stick, the template for all
   rooms); without one, from `C:\BenQPower\config.json` if it exists. All other settings in
   that file (time zone, packages, ADB, ...) are carried over into the installed config.
2. **Test**: *Test connection* (TCP connect only), *Display OFF* and *Display ON* send the real
   commands and show the reply (`+`, `-`, no reply or no connection) plus the log lines.
   *Next* only becomes available once OFF and ON were both sent successfully **and** you tick
   that you saw the display go off and on again.
3. **Install**: install folder (default `C:\BenQPower`), how the task starts (*at log on of a
   user*: `Skype` if that account exists, otherwise the current user; or *as SYSTEM at Windows
   startup*, see [Running as SYSTEM](#running-as-system)), *start now*, and *requireAck* (ticked
   automatically when the display confirmed both test commands with `+`).
   The wizard stops a running instance, copies `BenQPower.exe`, writes `config.json` (other
   settings from an existing config are kept), sets the display **volume to 0** (the room
   uses the Yealink speakers) and registers the scheduled task. Over LAN the RM5501K has no
   absolute volume command: the wizard reads the volume (`801gf000\r` → `801rf###`) and steps
   it down with `801s5200\r` (`801s5300\r` = up) until it reads 0.
4. **Result**: success or failure with the full log.

If the task already exists, page 1 also has *Remove existing installation*: it removes the
task and deletes `BenQPower.exe` and `config.json` from the install folder (logs are kept).

### Running as SYSTEM

Optional, and **not yet verified on an MCore4**. `--install SYSTEM` (or the SYSTEM option in
the wizard) registers the task with a *At startup* trigger (30 s delay) as `NT AUTHORITY\SYSTEM`
instead of *At log on*. It then also runs when nobody is logged on, or while the Teams Rooms
account logs off and on again.

The process runs in **session 0**, separate from the Teams Rooms session. Windows should still
send the console display state there, but check it: after installing, let the room go idle and
look in the log for `Running as NT AUTHORITY\SYSTEM in session 0` followed by
`Console display state: OFF` / `ON`. If those state lines do not appear, install for the user
again (default).

### Update with a USB stick (no admin log on)

The setup also registers the task **BenQPowerUpdate** (runs as SYSTEM, on demand only; normal
users may start it, not change it). The background app looks for a stick with the volume label
**`BenQUpdate`** every 5 seconds; when one is inserted, it starts that task.

1. Name the stick `BenQUpdate` and put on it (root folder): the **signed**
   `BenQPowerSetup.exe`, and optionally `config.json`, `nosignal.apk`, `intro.zip`,
   `bootanimation.zip`, `bootlogo.jpg` (and `platform-tools\` for a first ADB install).
2. Insert it into the MCore4 while Teams Rooms is running. Wait about a minute.
3. Take it out and read `BenQUpdate-<computer name>.txt` on the stick: *Update GELUKT* or
   *Update MISLUKT* with the reason.

What it does and does not do:

* The setup on the stick only runs when its Authenticode signature is valid **and** from the
  same signer as the installed `BenQPower.exe`. An unsigned or modified setup is refused.
* The room settings stay: `displayHost`, `displayPort`, `displayId` and the task user come from
  the existing installation. Everything else comes from `config.json` on the stick, if present.
* Files on the stick replace the installed ones; `platform-tools` is only taken from the stick
  when it is not installed yet. ADB maintenance pushes the new display files about 30 s later.
* The same stick content is applied once (fingerprint in `<install>\update\applied.txt`).
  A stick that is already in when the app starts is ignored: take it out and in again.
* Rooms installed with an older setup need one manual install with this setup first.

## Display maintenance over ADB

Optional. The RM5501K runs Android 5.0.1 (`aosp_benq_en_k8c-userdebug`) and has ADB open on
port 5555. BenQPower uses it to keep the display tidy:

* **Clock**: the display has no battery-backed clock and starts at **2007-01-01** after every
  restart (power cut). BenQPower sets it to the MCore4's clock (UTC) when it differs more than
  `maxClockDriftSeconds`.
* **Time zone** (`Europe/Amsterdam`) through Android's AlarmManager, so the apps pick it up,
  and the **24-hour clock**. Both survive a restart.
* **Screen-sharing apps off**: EShare (= InstaQShare, ports 80/8000), EAirPlay and EDLNA are
  disabled with `pm disable`. EShare is a persistent system app: it only stops listening
  after the next restart of the display. **Never use `pm hide`** on it: it then crashes in a
  loop ("InstaQShare has stopped").
* **Boot animation** (`bootAnimation`): keeps `/system/media/bootanimation.zip` equal to the
  configured zip (MD5 compare). The original stays as `bootanimation_bak.zip` (created if
  missing, never overwritten). The wizard takes a `bootanimation.zip` from next to
  `BenQPowerSetup.exe`. Format: a **stored** (uncompressed) zip with `desc.txt`
  (`1920 1080 20`, `p 1 0 part0`, `p 0 0 part1`) and PNG frames in `part0/` (played once)
  and `part1/` (looped until Android has started). Create it with
  `7z a -tzip -mx0 bootanimation.zip desc.txt part0 part1`; .NET's "NoCompression" still
  writes deflate entries, which Android does not accept.
* **First boot logo** (`bootLogo`): the logo shown before Android is not inside the boot
  loader but a plain file, `/tvconfig/boot0.jpg` (found in the v1.0.0.12 firmware package;
  configured in `/tvconfig/boot.ini`). BenQPower replaces it with the configured JPEG and
  keeps the original as `boot0_bak.jpg`. Use a **1920x1080 baseline JPEG, 4:2:0** like the
  original (System.Drawing's JPEG encoder writes exactly that). The wizard takes a
  `bootlogo.jpg` from next to `BenQPowerSetup.exe`.
* **Start-up sound** (`bootSound`: `"off"`/`"on"`/`""`): sets `MUSIC_ON` in
  `/tvconfig/boot.ini` (the jingle `boot0.mp3`). The wizard sets it to `"off"`.
* **No-signal screen** (`noSignalApp`, `noSignalImage`, `noSignalText`): BenQ's own
  no-signal message is a floating text in the TV app (`com.mstar.tv.tvplayer.ui`,
  `RootActivity.mNoSignalView`). That app sets the system property `ktc.status.signal` to `0`
  while it shows the message and to `1` when there is a picture. Instead of changing BenQ's app
  (a system app; a broken copy means no HDMI picture), BenQPower installs a small app of its
  own, `android\nosignal` (`com.benqpower.nosignal`). Its service checks every second; while
  `ktc.status.signal` is `0` and the TV app is in front, it shows a full-screen overlay: a
  dark background with `noSignalText` (default "No signal") in white in the top right corner.
  The background is the last frame of the intro (below), else `noSignalImage`, else the
  `bootLogo` image, else black. The overlay takes no touches and the text moves a few pixels
  every 3 minutes against burn-in. BenQPower installs/updates the APK (MD5 compare), copies the
  files to `/data/local/tmp/benqpower_*` and starts the service; the app also starts itself
  after a reboot. The wizard takes a `nosignal.apk` from next to `BenQPowerSetup.exe`.
  Test on the display (shows it for 20 s):
  `adb shell am startservice -n com.benqpower.nosignal/.OverlayService --ez preview true`.
  Remove: `adb uninstall com.benqpower.nosignal`. *Not yet tested on a real display.*
* **Power-on intro** (`introFrames`, `introDelayMs`): an MP4 (e.g. 8 s) that plays every time
  BenQPower switches the display on. Just before it sends "on" over LAN, BenQPower starts the
  intro over ADB (`am startservice ... --ez intro true`, a few seconds at most; skipped when
  the display does not answer or the maintenance is running). The app holds the first frame
  for `introDelayMs` (backlight coming on), plays the intro to the end, and then shows
  "No signal" on the last frame if HDMI is still missing, or disappears. The MP4 is converted
  once into a zip of JPEG frames: `tools\mp4-to-frames.cmd intro.mp4 bin\intro.zip`
  (1280x720, 25 fps, Windows' own media stack). The app draws the frames itself instead of
  using Android's video player, because on this MStar display that player shares the video path
  with the HDMI input. The wizard takes an `intro.zip` from next to `BenQPowerSetup.exe`.
  Test: `adb shell am startservice -n com.benqpower.nosignal/.OverlayService --ez intro true`.
* It runs 30 s after BenQPower starts (so after every MCore4 restart) and then every
  `adbCheckMinutes`. Only what differs is changed, and every step is logged with `ADB:`.
  Power and input over port 4660 never depend on ADB.
* Root comes from `adb root` (works on this userdebug firmware; needed for clock and apps).
* Run it by hand: `BenQPower.exe --maintain`.

**adb.exe** is Google's *Android SDK Platform-Tools* for Windows. It is not part of this
repository. Put the `platform-tools` folder next to `BenQPowerSetup.exe` (e.g. on the USB
stick). The wizard copies it to `<install folder>\platform-tools`.

**Authorization**: the first connection shows *"Allow USB debugging?"* on the display. Tick
*Always allow* and press *Allow* (wizard step 2, button *4. Scherm inrichten (ADB)*, then press
it again). adb.exe always also uses the key from the current Windows profile, so BenQPower
keeps a **shared key** in `%ProgramData%\BenQPower\adb\adbkey` (passed as `ADB_VENDOR_KEYS`)
and adds it to the display's `/data/misc/adb/adb_keys` once it has root. After that the task
works as `Skype` or `SYSTEM` without a new prompt. Tested by removing the admin key from the
display: the shared key alone was accepted.

## Install by hand on the MCore4

1. On the MCore4, sign in as an administrator (Teams Rooms: *More → Settings → Windows Settings*
   → admin account).
2. Copy the files to a fixed folder, e.g. `C:\BenQPower\` (`BenQPower.exe` + `config.json`).
3. Test from an **elevated** command prompt:

   ```bat
   C:\BenQPower\BenQPower.exe --test off
   C:\BenQPower\BenQPower.exe --test on
   ```

   The exit code is 0 on success. The output is also written to `%ProgramData%\BenQPower\log.txt`.
4. Register the scheduled task for the Teams Rooms user account (on standard images it is
   `Skype`):

   ```bat
   C:\BenQPower\BenQPower.exe --install Skype
   ```

   This creates the task **BenQPower** with an *At log on* trigger (15 s delay),
   *Run only when user is logged on* (interactive token), least privilege, **no execution time
   limit** (the schtasks default of 72 h would otherwise stop the app) and restart on failure.
   It also gives the built-in *Users* group modify access on the log folder, so the non-admin
   task user can write the log.
   Without a user name the current user is used.
5. Restart the device (or `schtasks /Run /TN BenQPower`) and check the log.

Remove it with `BenQPower.exe --uninstall`.

Only one instance runs per session (named mutex). A second start exits right away.

## BenQ RM5501K OSD settings

Exact menu names depend on the firmware, so check them on the device:

* **Static IP** (or a DHCP reservation) on the display's Ethernet port, on the same VLAN as the
  MCore4, or with a route and firewall rule for the control port.
* **Network control / LAN control / RS232 over LAN** enabled, if the menu has such an option.
* **Display ID / Set ID** = the value in `displayId`.
* **Standby / power-saving behaviour**: make sure the LAN interface stays powered in the state
  you use for "off". Look for options such as *Network standby*, *Wake on LAN*,
  *LAN control in standby* or *Eco / Smart Eco off*. With `offValue: "000"` the display stays on
  internally, so this mostly matters if you use `"002"`.
* **No-signal behaviour**: set *Auto power off on no signal* / *Power saving* the way you want
  as a fallback. Be aware that the display may also change state on its own.
* **HDMI-CEC**: see [Troubleshooting](#troubleshooting).
* **Auto source / input search**: may wake the panel or switch inputs when the MCore4 starts
  sending video again. Pin the input to the MCore4's HDMI port.

## Must be verified on the real device

**Tested on a real RM5501K on 2026-11-20** (direct cable, display at `169.254.10.2`):
`BenQPower.exe --test off|on` switched the panel off and on twice in a row; every command
was answered with `401+<CR>` within about 0.2 s, also with `requireAck: true`. The read-only
query `801gl000<CR>` (get power) answers `801rl000<CR>` (off) or `801rl001<CR>` (on).
Input switching `801s"001<CR>` (HDMI1) is answered with `401+<CR>`; the query `801gj000<CR>`
(get input) changed from `801rj101` (Android) to `801rj001` (HDMI1) about 6 s later.

Notes from that test:

* Port 4660 is served by BenQ's **MDA-TV** service on the display's Android, which DMS
  Local also uses. A full port scan made it crash once ("MDA-TV has stopped"). Normal
  commands did not. Do not port-scan the display.
* Ports 80/443 (InstaQShare) and 8000 (EShare HTTP server) are screen-sharing apps, not
  control interfaces. 5555 is ADB.
* If 4660 is closed: check the OSD setting *System > Network Setting > Standby Mode* (named in
  the DMS Local manual) and restart the display completely.

| # | Item | Status | Where it matters |
|---|---|---|---|
| 1 | Does the RM5501K support RS232 commands over LAN (TCP)? | **tested: yes** | whole tool |
| 2 | TCP port | **tested: `4660`** | `displayPort` |
| 3 | Frame format: ASCII, length char `"8"`, 2-digit ID, type `s`, command `!` (0x21), 3-char value, CR | **tested: `801s!001\r`** | `BenqClient.BuildPowerFrame` |
| 4 | Length field = bytes after the length char, excluding CR (= 8) | **confirmed** in the guide | `BuildPowerFrame` |
| 5 | Display ID | **`"01"` for LAN** (guide) | `displayId` |
| 6 | Power values: `000` monitor off, `001` on, `002` standby | **confirmed**: LAN supports only `000`/`001` | `onValue`/`offValue` |
| 7 | Is the network still reachable in `000`, and does `001` wake the display from it? | **tested: yes** | choice of `offValue` |
| 8 | Reply format | **tested: `401+`CR** | `requireAck`, reply parsing |
| 9 | Connection handling | **tested**: one short connection per command works | `BenqClient.SendOnce` |
| 10 | Does "monitor off" (`000`) stop the "No signal" OSD, or does the panel wake when the HDMI signal changes? | stops it | real-world behaviour |
| 11 | Is a password / login needed for LAN control? | **tested: no** | `BenqClient` |

Still open: item 10 (does `000` stop the "No signal" OSD in daily use), and whether the
Windows display-state events on the MCore4 arrive as expected (see
[Troubleshooting](#troubleshooting)).

If the RM5501K uses a different protocol (for example a binary/hex frame), only
`BenqClient.BuildPowerFrame` and the reply parsing in `BenqClient.SendOnce` need to change.

## Troubleshooting

**Check the log first:** `%ProgramData%\BenQPower\log.txt`. Every display-state event, every
frame sent and every reply is logged.

| Symptom | Check |
|---|---|
| No log file | Is the task running (`schtasks /Query /TN BenQPower /V /FO LIST`)? Is the log folder writable for the task user? Run `BenQPower.exe --test on` by hand. |
| `ConnectionRefused` | The IP answers but nothing listens on 4660. Is it the **wired** LAN IP of the display (not Wi-Fi, not the OPS PC, not the MCore4)? Is the display on (Android on, not standby)? Restart the display after changing network settings. |
| `Connect … timed out` | IP, port, VLAN/firewall, LAN control enabled in the OSD, LAN still powered in the current standby mode. `Test-NetConnection <ip> -Port 4660` in PowerShell. |
| `Reply -<CR>` | Wrong ID, command or value for this model. See the verification table. |
| `No reply` but the display reacts | The display does not reply (or uses a different terminator). Keep `requireAck: false`. |
| "On" fails after the room was idle for a long time | Network drops in standby: use `offValue: "000"`, or enable network standby / Wake-on-LAN on the display. Increase `retryCount`. |
| Display toggles too often | Increase `offDelaySeconds`. |

### Teams Rooms turns the screen off via HDMI-CEC or signal loss, without a Windows display-state change

BenQPower only reacts to **Windows** display-state changes. If the log shows **no
`Console display state: OFF`** line when the room goes idle, Windows did not change its display
state. The Teams Rooms app (or the MCore4 firmware/GPU driver) then probably switches the screen
another way, e.g. by sending an HDMI-CEC standby command or by just stopping the video signal.
The app sees no event in that case. Options, roughly in order:

1. **Confirm it.** Let the room go idle and look at the log. Also check *Event Viewer → Windows
   Logs → System* for `Kernel-Power` events, and run `powercfg /requests` and `powercfg /a`.
   Check whether your Teams Rooms app version and the MCore4 have display-power or HDMI-CEC
   options (Teams Admin Center, Yealink device management, `SkypeSettings.xml`). These
   options differ between versions, so check the current documentation for your build.
2. **Let Windows handle display sleep.** Turn off the CEC-based display control in Teams Rooms
   and use the Windows power plan instead ("Turn off display after …" for the `Skype` user).
   Then Windows changes `GUID_CONSOLE_DISPLAY_STATE` and BenQPower works as designed. Check that
   the motion sensor still wakes the room in this setup.
3. **Use CEC directly.** If the BenQ supports HDMI-CEC standby/wake from the MCore4, enabling CEC
   on the BenQ may fix the "No signal" problem without this tool. CEC between Windows PCs and
   displays is often unreliable, so test it well.
4. **Use the display's own no-signal timer** as a fallback (*Auto power off on no signal*).
   BenQPower still sends "on" when the Windows display comes back.
5. **Use a different trigger.** Possible event sources, not implemented here: the Teams Rooms
   app's own event log entries, the Yealink device management platform/API for the motion
   sensor, or (if the GPU driver reports it) monitor power events. Ask before such a change is
   added, because it would need new dependencies or APIs.

## Self-update

BenQPower can update itself from the **GitHub Releases** of this (public) repository. It checks
`https://github.com/stephandeklonia-source/Yealink_Auto_On_Off_Benq/releases/latest/download/update.json`.

### How it stays safe

Downloading code from the internet to a meeting-room PC needs more than HTTPS. Anyone who
can publish a release on the repo (or a compromised GitHub account) could otherwise push code
to every room. That is why:

* `update.json` must be **signed** with an RSA-3072 private key that you keep **offline**.
  The signature is in `update.json.sig`.
* The matching **public key is compiled into the exe** (`src/UpdateKey.cs`). It is not read
  from `config.json`, so editing the config cannot change who is trusted.
* The signed manifest contains the **SHA-256** and the **version** of the new exe. Both are
  checked after the download. It also pins the SHA-256 of every display file in the release.
* An update may only write `BenQPower.exe` and the display files `bootanimation.zip`,
  `bootlogo.jpg`, `intro.zip` and `nosignal.apk` (fixed names, no paths). `config.json`
  is never changed by an online update.
* Display files are published **encrypted** (AES-256, `<name>.enc`) when the maintainer has a
  display-file key. That key is in `config.json` (`assetKey`) on the room PCs, **not** in the
  exe or the repository, so the files on GitHub cannot be opened without it. A room without
  the key skips encrypted display files (the log says so) and still gets the exe update.
  Anyone with admin access to a room PC can read `config.json`, and the files end up
  unencrypted on the display.
* Only a **newer** version is installed. An old signed manifest cannot be used to downgrade.
* Without a compiled-in public key, self-update is off and the log says why.

### Install flow

1. Every day at `updateTimeOfDay` (default 22:30 local time) it downloads `update.json` + `.sig` and verifies the signature.
2. If the version is newer, it downloads the exe and checks the SHA-256 and the assembly version.
   It also downloads every display file from the manifest that differs from the copy next to
   the exe, and checks its SHA-256. Nothing is replaced unless all downloads check out.
3. It puts the display files next to the exe. ADB maintenance then copies them to the display
   (compared by MD5). An empty `bootAnimation`, `bootLogo`, `noSignalApp` or `introFrames`
   in `config.json` uses the file with the standard name next to the exe, so a file that a
   room did not have before is used too (only with `adbEnabled`).
4. It renames the running `BenQPower.exe` to `BenQPower.exe.old` (Windows allows renaming a
   running exe) and moves the new file into place.
5. It starts the new exe with `--after-update` and exits. The new instance waits for the old one
   to release the single-instance mutex. At the next check it deletes `BenQPower.exe.old`.

If anything fails, the current version keeps running and it tries again at the next check.
To roll back by hand: end the task, rename `BenQPower.exe.old` back to `BenQPower.exe`, and
start the task again.

The task user (e.g. `Skype`) must be able to write to the program folder. `--install` grants
**only that user** Modify on the folder of `BenQPower.exe`, and only when `updateEnabled` is
`true` in the config. Run `--install` again after turning updates on. A task that runs as
SYSTEM needs no extra rights. The setup wizard has a checkbox for automatic updates (on by
default), and both the wizard and the USB-stick update keep the update settings.

### One-time setup (maintainer)

```bat
rem 1. Create the signing key pair, on your own PC, outside the repository
bin\BenQPower.exe --keygen C:\BenQPowerKeys
```

2. Paste the printed `PublicKeyXml` line into `src\UpdateKey.cs`, rebuild, and install **that**
   build on the room PCs by hand. Older builds without the key cannot verify updates.
3. Keep `benqpower-private.xml` offline and backed up (e.g. in a password manager).
   Never commit it; `.gitignore` excludes `*private*.xml`. If you lose it, you have to install
   a build with a new public key by hand on every room PC.
4. Updates are on by default (`updateEnabled`). For a room that was installed with
   `updateEnabled: false`, set it to `true` and run `--install` again (folder permissions).
5. Create the display-file key, in the same folder as the private key:

   ```bat
   bin\BenQPower.exe --keygen-asset C:\BenQPowerKeys
   ```

   Put the printed `"assetKey": "..."` line in the template `config.json` next to
   `BenQPowerSetup.exe` (USB stick). The setup and the USB update copy it to every room; a
   stick template without a key keeps the key a room already has. Keep
   `benqpower-asset.key` with the private key; `.gitignore` excludes `*.key`.

### Publishing a release (maintainer)

1. Bump `AssemblyVersion` **and** `AssemblyFileVersion` in `src/Program.cs` (e.g. `0.3.0.0`).
   Also for a release that only changes an animation: rooms only install a newer version.
2. Run `build.cmd` and have `BenQPower.exe` Authenticode-signed (and `BenQPowerSetup.exe`
   for the USB stick, built after the exe is signed).
3. Put the display files that every room should have next to the exe in `bin\`
   (`bootanimation.zip`, `bootlogo.jpg`, `intro.zip`, `nosignal.apk`). Leave out a file to
   keep what the rooms have now.
4. Create the signed manifest (after signing, because it hashes the signed exe):

   ```bat
   bin\BenQPower.exe --make-release bin\BenQPower.exe C:\BenQPowerKeys\benqpower-private.xml
   ```

   This writes `bin\update.json` and `bin\update.json.sig`. With `benqpower-asset.key` next to
   the private key it also writes an encrypted `<name>.enc` for every display file. It lists
   every asset to upload.
5. On GitHub: **Releases → Draft a new release**, tag `v0.3.0`, and upload `BenQPower.exe`,
   `update.json`, `update.json.sig` and every `.enc` file the command listed (never the
   unencrypted display files). Publish it as
   the **latest** release. Do not mark it as a pre-release, because `releases/latest` skips
   pre-releases.

Rooms pick it up at the next `updateTimeOfDay` (22:30). If the PC was asleep at that time,
the check runs as soon as it wakes up. To force it on one room PC, run
`BenQPower.exe --update` from a prompt (the background instance restarts into the new exe at
its next check). Run `BenQPower.exe --check-update` to only see whether an update is available.

## Command line

```
BenQPower.exe                      run hidden in the background
BenQPower.exe --test on|off        send one command now, print the result, exit 0/1
BenQPower.exe --install [user]     register the "At log on" scheduled task
                                   (user SYSTEM: "At startup" as SYSTEM instead)
BenQPower.exe --uninstall          remove the scheduled task
BenQPower.exe --maintain           run the ADB display maintenance once
BenQPower.exe --usb-update         install a signed update from the BenQUpdate stick
                                   (normally started by the BenQPowerUpdate task, as SYSTEM)
BenQPower.exe --update             check for, verify and install an update now
BenQPower.exe --check-update       only report whether an update is available
BenQPower.exe --keygen <dir>       create the update signing key pair (maintainer)
BenQPower.exe --keygen-asset <dir> create the display-file encryption key (maintainer)
BenQPower.exe --make-release <exe> <privateKey.xml> [url]
                                   write signed update.json + update.json.sig (maintainer)
BenQPower.exe --config <path>      use a specific config file (works with all modes)
BenQPower.exe --help
```

## Project layout

```
src/Program.cs          entry point, command line, single instance
src/PowerWindow.cs      hidden window, RegisterPowerSettingNotification, WM_POWERBROADCAST
src/PowerController.cs  debounce, duplicate skip, background sender, suspend/resume
src/BenqClient.cs       frame builder, TCP send, reply parsing, retries
src/Config.cs           config.json loading (DataContractJsonSerializer) and validation
src/Logger.cs           rotating file log
src/DisplayMaintenance.cs  adb.exe wrapper and display maintenance (clock, time zone, apps)
src/TaskInstaller.cs    scheduled task XML + schtasks.exe (main task and BenQPowerUpdate)
src/UsbUpdate.cs        BenQUpdate stick watcher, signature check, update result on the stick
src/Updater.cs          signed self-update from GitHub Releases, --keygen, --make-release
src/UpdateKey.cs        compiled-in public key for update verification
setup/SetupProgram.cs   entry point of BenQPowerSetup.exe (admin check)
setup/SetupWizard.cs    WinForms wizard: settings, test, install, uninstall
setup/setup.manifest    requireAdministrator manifest for the setup
android/nosignal/       overlay app for the display: power-on intro + no-signal (Java, Android 5)
tools/mp4-to-frames.cmd converts an MP4 into the intro frame zip (tools/Mp4ToFrames.cs)
build.cmd               csc build of BenQPower.exe and BenQPowerSetup.exe (+ nosignal.apk)
BenQPower.csproj        optional MSBuild/Visual Studio project
config.sample.json      sample configuration
```

## License

MIT, see [LICENSE](LICENSE).
