# BenQPower (Yealink_Auto_On_Off_Benq)

A small Windows tool that turns a **BenQ RM5501K** interactive display on and off when the
display state of a **Yealink MCore4** Microsoft Teams Rooms (Windows) PC changes.

> ⚠️ **The BenQ protocol details below come from manuals for related BenQ series (RE/BH etc.).
> None of them has been checked on an RM5501K yet.** See
> [Must be verified on the real device](#must-be-verified-on-the-real-device) before you rely on this.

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

That is just this csc one-liner (the C# 5 compiler that ships with .NET Framework):

```bat
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /optimize+ /out:bin\BenQPower.exe /r:System.Windows.Forms.dll /r:System.Runtime.Serialization.dll src\*.cs
```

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
| `offValue` | `"000"` | `"000"` = monitor off (backlight off + mute; network should stay up). `"002"` = standby (Android off; network may drop and "on" may then fail). |
| `offDelaySeconds` | `10` | Debounce before "off" is sent. |
| `onDelaySeconds` | `0` | Debounce before "on" is sent. |
| `retryCount` | `6` | Attempts per command. |
| `retryDelayMs` | `3000` | Pause between attempts. |
| `connectTimeoutMs` | `3000` | TCP connect timeout. |
| `replyTimeoutMs` | `2000` | How long to wait for `+`/`-`. |
| `requireAck` | `false` | `true`: a missing reply counts as a failure and is retried. Turn this on once you know the RM5501K replies. |
| `sendStateOnStartup` | `true` | Send the current state when the app starts. |
| `sendOffOnSuspend` | `true` | Send "off" right away when Windows suspends. |
| `logDirectory` | `%ProgramData%\BenQPower` | Log folder (environment variables are expanded). |
| `logMaxSizeKb` / `logKeepFiles` | `1024` / `5` | Rotation: `log.txt` → `log.1.txt` … `log.5.txt`. |
| `updateEnabled` | `false` | Check for updates periodically and install them. See [Self-update](#self-update). |
| `updateManifestUrl` | latest GitHub release of this repo | HTTPS URL of the signed `update.json`. `update.json.sig` must be next to it. |
| `updateTimeOfDay` | `"22:30"` | Daily check at this local time (`HH:mm`, 24-hour), outside meeting hours. Empty = use the interval below. |
| `updateCheckHours` | `24` | Hours between checks (1–720), only when `updateTimeOfDay` is empty. |
| `updateInitialDelayMinutes` | `5` | First check this many minutes after start (1–1440), only when `updateTimeOfDay` is empty. |

Use `--config <path>` to load a different file.

## Install on the MCore4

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

Nothing below is confirmed for the RM5501K. Check each point in the **RM5501K RS232/LAN
control manual**, then test with `--test on|off` and read the log.

| # | Item | Assumed here | Where it matters |
|---|---|---|---|
| 1 | Does the RM5501K support RS232 commands over LAN (TCP) at all, or only over a physical RS232 port / a separate management tool? | TCP | whole tool |
| 2 | TCP port | `4660` (RE/BH series) | `displayPort` |
| 3 | Frame format: ASCII, length char `"8"`, 2-digit ID, type `s`, command `!` (0x21), 3-char value, CR | `801s!001\r` | `BenqClient.BuildPowerFrame` |
| 4 | Is the length field the count of bytes **after** the length char, including CR (= 8)? | yes | `BuildPowerFrame` |
| 5 | Display ID format and range; is there a broadcast ID (e.g. `"99"` or `"00"`)? | `"01"` | `displayId` |
| 6 | Power values: `000` monitor off, `001` on, `002` standby | as listed | `onValue`/`offValue` |
| 7 | Is the network still reachable in `000` and in `002`, and can `001` wake the display from both? | yes for `000`, maybe not for `002` | choice of `offValue` |
| 8 | Reply: `+`CR / `-`CR? Is there a reply at all, does it echo the command, or does it return a longer status frame? | `+`/`-` + CR | `requireAck`, reply parsing |
| 9 | Does the display close the TCP connection after each command, allow several connections, or need a pause between commands? | one short connection per command | `BenqClient.SendOnce` |
| 10 | Does "monitor off" (`000`) stop the "No signal" OSD, or does the panel wake when the HDMI signal changes? | stops it | real-world behaviour |
| 11 | Is a password / login needed for LAN control (some newer IFP firmwares have this)? | no | `BenqClient` |

If the RM5501K uses a different protocol (for example a binary/hex frame), only
`BenqClient.BuildPowerFrame` and the reply parsing in `BenqClient.SendOnce` need to change.

## Troubleshooting

**Check the log first:** `%ProgramData%\BenQPower\log.txt`. Every display-state event, every
frame sent and every reply is logged.

| Symptom | Check |
|---|---|
| No log file | Is the task running (`schtasks /Query /TN BenQPower /V /FO LIST`)? Is the log folder writable for the task user? Run `BenQPower.exe --test on` by hand. |
| `Connect … timed out` / `ConnectionRefused` | IP, port, VLAN/firewall, LAN control enabled in the OSD, LAN still powered in the current standby mode. `Test-NetConnection <ip> -Port 4660` in PowerShell. |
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
  checked after the download.
* Only a **newer** version is installed. An old signed manifest cannot be used to downgrade.
* Without a compiled-in public key, self-update is off and the log says why.

### Install flow

1. Every day at `updateTimeOfDay` (default 22:30 local time) it downloads `update.json` + `.sig` and verifies the signature.
2. If the version is newer, it downloads the exe and checks the SHA-256 and the assembly version.
3. It renames the running `BenQPower.exe` to `BenQPower.exe.old` (Windows allows renaming a
   running exe) and moves the new file into place.
4. It starts the new exe with `--after-update` and exits. The new instance waits for the old one
   to release the single-instance mutex. At the next check it deletes `BenQPower.exe.old`.

If anything fails, the current version keeps running and it tries again at the next check.
To roll back by hand: end the task, rename `BenQPower.exe.old` back to `BenQPower.exe`, and
start the task again.

The task user (e.g. `Skype`) must be able to write to the program folder. `--install` grants
**only that user** Modify on the folder of `BenQPower.exe`, and only when `updateEnabled` is
`true` in the config. Run `--install` again after turning updates on.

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
4. Set `"updateEnabled": true` in `config.json` and run `--install` again (folder permissions).

### Publishing a release (maintainer)

1. Bump `AssemblyVersion` **and** `AssemblyFileVersion` in `src/Program.cs` (e.g. `0.3.0.0`).
2. Run `build.cmd`.
3. Create the signed manifest:

   ```bat
   bin\BenQPower.exe --make-release bin\BenQPower.exe C:\BenQPowerKeys\benqpower-private.xml
   ```

   This writes `bin\update.json` and `bin\update.json.sig`.
4. On GitHub: **Releases → Draft a new release**, tag `v0.3.0`, and upload the three assets
   `BenQPower.exe`, `update.json` and `update.json.sig`. Publish it as the **latest** release.
   Do not mark it as a pre-release, because `releases/latest` skips pre-releases.

Rooms pick it up at the next `updateTimeOfDay` (22:30). If the PC was asleep at that time,
the check runs as soon as it wakes up. To force it on one room PC, run
`BenQPower.exe --update` from a prompt (the background instance restarts into the new exe at
its next check). Run `BenQPower.exe --check-update` to only see whether an update is available.

## Command line

```
BenQPower.exe                      run hidden in the background
BenQPower.exe --test on|off        send one command now, print the result, exit 0/1
BenQPower.exe --install [user]     register the "At log on" scheduled task
BenQPower.exe --uninstall          remove the scheduled task
BenQPower.exe --update             check for, verify and install an update now
BenQPower.exe --check-update       only report whether an update is available
BenQPower.exe --keygen <dir>       create the update signing key pair (maintainer)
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
src/TaskInstaller.cs    scheduled task XML + schtasks.exe
src/Updater.cs          signed self-update from GitHub Releases, --keygen, --make-release
src/UpdateKey.cs        compiled-in public key for update verification
build.cmd               csc one-liner build
BenQPower.csproj        optional MSBuild/Visual Studio project
config.sample.json      sample configuration
```

## License

MIT, see [LICENSE](LICENSE).
