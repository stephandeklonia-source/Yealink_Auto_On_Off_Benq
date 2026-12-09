using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace BenQPower
{
    /// <summary>Result of one adb.exe call.</summary>
    public sealed class AdbResult
    {
        public int ExitCode;
        public string Output;
        public bool TimedOut;

        public bool Ok { get { return !TimedOut && ExitCode == 0; } }
    }

    /// <summary>
    /// Thin wrapper around Google's adb.exe (platform-tools).
    ///
    /// The ADB key lives in %ProgramData%\BenQPower\adb\adbkey instead of the
    /// user profile, so the setup wizard (admin) and the scheduled task
    /// (Skype or SYSTEM) use the same key and the display only has to
    /// authorize it once ("Allow USB debugging? / Always allow").
    /// </summary>
    public sealed class AdbClient
    {
        private readonly string _adbPath;
        private readonly string _serial;

        public AdbClient(string adbPath, string host, int port)
        {
            _adbPath = adbPath;
            _serial = host + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        public string Serial { get { return _serial; } }

        public static string KeyDirectory
        {
            get { return Environment.ExpandEnvironmentVariables(@"%ProgramData%\BenQPower\adb"); }
        }

        /// <summary>
        /// Shared key, passed to adb.exe as an extra key (ADB_VENDOR_KEYS).
        /// adb.exe always also loads the key from the real user profile
        /// (it ignores USERPROFILE/ANDROID_* for that), so the shared key is
        /// added to the display's authorized keys by AuthorizeSharedKey().
        /// </summary>
        public static string KeyFile
        {
            get { return Path.Combine(KeyDirectory, "adbkey"); }
        }

        public static string PublicKey()
        {
            try { return File.ReadAllText(KeyFile + ".pub").Trim(); } catch { return null; }
        }

        public bool Exists { get { return File.Exists(_adbPath); } }

        /// <summary>Creates the shared key pair if it does not exist yet.</summary>
        public void EnsureKey()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KeyFile));
            if (File.Exists(KeyFile) && File.Exists(KeyFile + ".pub")) return;
            AdbResult r = Run("keygen \"" + KeyFile + "\"", 20000);
            Logger.Info("ADB key created in " + KeyDirectory + " (exit " + r.ExitCode + ").");
        }

        public AdbResult Shell(string command)
        {
            return Run("-s " + _serial + " shell \"" + command.Replace("\"", "\\\"") + "\"", 20000);
        }

        public AdbResult Device(string args)
        {
            return Run("-s " + _serial + " " + args, 20000);
        }

        public AdbResult Connect()
        {
            return Run("connect " + _serial, 15000);
        }

        /// <summary>"device", "unauthorized", "offline" or "" (not connected).</summary>
        public string State()
        {
            AdbResult r = Run("devices", 10000);
            foreach (string raw in (r.Output ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith(_serial + "\t") || line.StartsWith(_serial + " "))
                {
                    string[] parts = line.Split(new char[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    return parts.Length > 1 ? parts[1] : "";
                }
            }
            return "";
        }

        public void KillServer()
        {
            Run("kill-server", 10000);
        }

        /// <summary>
        /// Runs adb.exe. Output is collected through events and the call does
        /// not wait for end-of-stream: "adb connect" starts the adb server,
        /// which inherits the pipes and would otherwise block forever.
        /// </summary>
        public AdbResult Run(string args, int timeoutMs)
        {
            AdbResult result = new AdbResult();
            StringBuilder sb = new StringBuilder();
            object sync = new object();

            ProcessStartInfo psi = new ProcessStartInfo(_adbPath, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.WorkingDirectory = Path.GetDirectoryName(_adbPath);
            psi.EnvironmentVariables["ADB_VENDOR_KEYS"] = KeyFile;

            using (Process p = new Process())
            {
                p.StartInfo = psi;
                DataReceivedEventHandler h = delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (sync) sb.AppendLine(e.Data);
                };
                p.OutputDataReceived += h;
                p.ErrorDataReceived += h;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    result.TimedOut = true;
                    try { p.Kill(); } catch { }
                }
                Thread.Sleep(150); // Let the last output lines arrive.
                result.ExitCode = result.TimedOut ? -1 : p.ExitCode;
            }
            lock (sync) result.Output = sb.ToString().Trim();
            return result;
        }
    }

    /// <summary>
    /// Brings the display's Android into the wanted state:
    /// clock, time zone, 24-hour format and disabled screen-sharing apps.
    /// Only what differs is changed. Needs root (adb root works on the
    /// RM5501K's userdebug firmware); without root it does what it can.
    ///
    /// Tested on RM5501K firmware "aosp_benq_en_k8c-userdebug 5.0.1":
    ///  - the clock resets to 2007-01-01 after every restart of the display
    ///    (no battery-backed clock), the other settings survive;
    ///  - "pm hide" on the persistent EShare app makes it crash in a loop,
    ///    so only "pm disable" is used.
    /// </summary>
    public sealed class DisplayMaintenance
    {
        /// <summary>Never touched: it serves the LAN control port 4660.</summary>
        private const string ControlPackage = "com.example.mda_tv";

        private readonly Config _cfg;
        private readonly AdbClient _adb;
        private static readonly object RunLock = new object();

        public DisplayMaintenance(Config cfg)
        {
            _cfg = cfg;
            _adb = new AdbClient(cfg.ResolvedAdbPath, cfg.DisplayHost, cfg.AdbPort);
        }

        public AdbClient Adb { get { return _adb; } }

        /// <summary>
        /// One maintenance run. Returns "ok", "unauthorized", "unreachable",
        /// "noadb" or "partial". Never throws.
        /// </summary>
        public string RunOnce()
        {
            lock (RunLock)
            {
                try
                {
                    return RunLocked();
                }
                catch (Exception ex)
                {
                    Logger.Error("ADB maintenance failed", ex);
                    return "partial";
                }
                finally
                {
                    try { if (_adb.Exists) _adb.KillServer(); } catch { }
                }
            }
        }

        private string RunLocked()
        {
            if (!_adb.Exists)
            {
                Logger.Warn("ADB: adb.exe not found at " + _cfg.ResolvedAdbPath + "; maintenance skipped.");
                return "noadb";
            }
            _adb.EnsureKey();

            string state = ConnectAndGetState();
            if (state == "unauthorized")
            {
                Logger.Warn("ADB: display " + _adb.Serial + " has not authorized this PC. Confirm \"Allow USB debugging\" "
                    + "(Always allow) on the display.");
                return "unauthorized";
            }
            if (state != "device")
            {
                Logger.Warn("ADB: display " + _adb.Serial + " not reachable (state '" + state + "').");
                return "unreachable";
            }

            bool root = EnsureRoot();
            bool allOk = root;
            if (root && !AuthorizeSharedKey()) allOk = false;

            if (_cfg.TimeZone.Length > 0 && !CheckTimeZone()) allOk = false;
            if (_cfg.Use24HourClock && !Check24Hour()) allOk = false;
            if (!CheckClock(root)) allOk = false;
            if (!CheckPackages(root)) allOk = false;
            if (!CheckBootAnimation(root)) allOk = false;
            if (!CheckBootLogo(root)) allOk = false;
            if (!CheckBootSound(root)) allOk = false;
            if (!CheckNoSignalApp()) allOk = false;

            Logger.Info("ADB maintenance " + (allOk ? "done, display is as configured." : "finished with warnings."));
            return allOk ? "ok" : "partial";
        }

        private string ConnectAndGetState()
        {
            string state = "";
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                AdbResult c = _adb.Connect();
                Logger.Info("ADB connect " + _adb.Serial + ": " + OneLine(c.Output));
                state = _adb.State();
                if (state == "device" || state == "unauthorized") return state;
                Thread.Sleep(2000);
            }
            return state;
        }

        private bool IsRoot()
        {
            AdbResult r = _adb.Shell("id");
            return r.Output != null && r.Output.StartsWith("uid=0(");
        }

        private bool EnsureRoot()
        {
            if (IsRoot()) return true;
            AdbResult r = _adb.Device("root");
            Logger.Info("ADB root: " + OneLine(r.Output));
            for (int i = 0; i < 6; i++)
            {
                Thread.Sleep(2000);
                _adb.Connect();
                if (_adb.State() == "device" && IsRoot())
                {
                    Logger.Info("ADB: running as root.");
                    return true;
                }
            }
            Logger.Warn("ADB: root not available; the clock and apps cannot be changed on this display.");
            return false;
        }

        /// <summary>
        /// Adds the shared BenQPower key to /data/misc/adb/adb_keys, so every
        /// Windows account on this PC (admin in the wizard, Skype or SYSTEM
        /// for the task) is accepted without a new prompt on the display.
        /// </summary>
        private bool AuthorizeSharedKey()
        {
            string pub = AdbClient.PublicKey();
            if (string.IsNullOrEmpty(pub))
            {
                Logger.Warn("ADB: shared public key missing in " + AdbClient.KeyDirectory + ".");
                return false;
            }
            string blob = pub.Split(' ')[0];
            foreach (char ch in blob)
            {
                if (!(char.IsLetterOrDigit(ch) || ch == '+' || ch == '/' || ch == '='))
                {
                    Logger.Warn("ADB: unexpected characters in the public key; not adding it.");
                    return false;
                }
            }
            string keys = _adb.Shell("cat /data/misc/adb/adb_keys").Output ?? "";
            if (keys.Contains(blob))
            {
                Logger.Info("ADB: shared key is authorized on the display.");
                return true;
            }
            _adb.Shell("echo '" + blob + " benqpower@shared' >> /data/misc/adb/adb_keys");
            bool ok = (_adb.Shell("cat /data/misc/adb/adb_keys").Output ?? "").Contains(blob);
            if (ok) Logger.Info("ADB: shared key added to the display's authorized keys.");
            else Logger.Warn("ADB: could not add the shared key to the display.");
            return ok;
        }

        private bool CheckTimeZone()
        {
            string current = OneLine(_adb.Shell("getprop persist.sys.timezone").Output);
            if (current == _cfg.TimeZone)
            {
                Logger.Info("ADB: time zone " + current + " OK.");
                return true;
            }
            // AlarmManager.setTimeZone (Android 5.0 IAlarmManager transaction 3). Unlike
            // setprop this updates the framework and notifies all apps.
            _adb.Shell("settings put global auto_time_zone 0");
            AdbResult r = _adb.Shell("service call alarm 3 s16 " + _cfg.TimeZone);
            string now = OneLine(_adb.Shell("getprop persist.sys.timezone").Output);
            bool ok = now == _cfg.TimeZone;
            if (ok) Logger.Info("ADB: time zone changed from '" + current + "' to " + now + ".");
            else Logger.Warn("ADB: could not set time zone " + _cfg.TimeZone + " (" + OneLine(r.Output) + ").");
            return ok;
        }

        private bool Check24Hour()
        {
            string current = OneLine(_adb.Shell("settings get system time_12_24").Output);
            if (current == "24")
            {
                Logger.Info("ADB: 24-hour clock OK.");
                return true;
            }
            _adb.Shell("settings put system time_12_24 24");
            _adb.Shell("am broadcast -a android.intent.action.TIME_SET");
            bool ok = OneLine(_adb.Shell("settings get system time_12_24").Output) == "24";
            if (ok) Logger.Info("ADB: 24-hour clock switched on (was '" + current + "').");
            else Logger.Warn("ADB: could not switch on the 24-hour clock.");
            return ok;
        }

        private long DisplayEpoch()
        {
            string s = OneLine(_adb.Shell("date +%s").Output);
            long v;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        private static long PcEpoch()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private bool CheckClock(bool root)
        {
            long display = DisplayEpoch();
            if (display < 0)
            {
                Logger.Warn("ADB: could not read the display clock.");
                return false;
            }
            long drift = display - PcEpoch();
            if (Math.Abs(drift) <= _cfg.MaxClockDriftSeconds)
            {
                Logger.Info("ADB: clock OK (difference " + drift + " s).");
                return true;
            }
            if (!root)
            {
                Logger.Warn("ADB: display clock is off by " + drift + " s, but setting it needs root.");
                return false;
            }
            string utc = DateTime.UtcNow.ToString("yyyyMMdd.HHmmss", CultureInfo.InvariantCulture);
            _adb.Shell("TZ=UTC date -s " + utc);
            // Tell the apps (launcher clock etc.) that the time changed.
            _adb.Shell("am broadcast -a android.intent.action.TIME_SET");
            long after = DisplayEpoch() - PcEpoch();
            bool ok = Math.Abs(after) <= _cfg.MaxClockDriftSeconds;
            if (ok) Logger.Info("ADB: clock set (was off by " + drift + " s, now " + after + " s).");
            else Logger.Warn("ADB: setting the clock failed (still off by " + after + " s).");
            return ok;
        }

        private bool CheckPackages(bool root)
        {
            // EZWrite's boot receiver is always disabled, also with an older config.json:
            // it opens the whiteboard app instead of HDMI after every power-up.
            System.Collections.Generic.List<string> list = new System.Collections.Generic.List<string>();
            if (_cfg.DisablePackages != null) list.AddRange(_cfg.DisablePackages);
            if (!list.Contains(EzWriteBootReceiver)) list.Add(EzWriteBootReceiver);
            string installed = _adb.Shell("pm list packages").Output ?? "";
            string disabled = _adb.Shell("pm list packages -d").Output ?? "";
            bool ok = true;
            foreach (string pkg in list)
            {
                if (string.IsNullOrEmpty(pkg)) continue;
                if (pkg.IndexOf('/') > 0)
                {
                    if (!CheckComponent(pkg, installed, root)) ok = false;
                    continue;
                }
                if (pkg == ControlPackage)
                {
                    Logger.Warn("ADB: refusing to disable " + pkg + ": it provides the LAN control port.");
                    continue;
                }
                if (!ContainsPackage(installed, pkg))
                {
                    Logger.Info("ADB: " + pkg + " is not installed.");
                    continue;
                }
                if (ContainsPackage(disabled, pkg))
                {
                    Logger.Info("ADB: " + pkg + " is disabled.");
                    continue;
                }
                if (!root)
                {
                    Logger.Warn("ADB: " + pkg + " is enabled, but disabling it needs root.");
                    ok = false;
                    continue;
                }
                AdbResult r = _adb.Shell("pm disable " + pkg);
                bool done = (r.Output ?? "").Contains("disabled");
                if (done) Logger.Info("ADB: disabled " + pkg + ". It stops listening after the next restart of the display.");
                else { Logger.Warn("ADB: could not disable " + pkg + ": " + OneLine(r.Output)); ok = false; }
            }
            return ok;
        }

        /// <summary>
        /// Disables one component ("package/.Class"), e.g. EZWrite's BootReceiver,
        /// which otherwise opens the whiteboard app over HDMI after every power-up.
        /// The app itself stays usable.
        /// </summary>
        public const string EzWriteBootReceiver = "com.benq.ifp.ezwrite_lite/.service.BootReceiver";

        private bool CheckComponent(string component, string installed, bool root)
        {
            int slash = component.IndexOf('/');
            string pkg = component.Substring(0, slash);
            string cls = component.Substring(slash + 1);
            if (cls.StartsWith(".")) cls = pkg + cls;
            if (!ContainsPackage(installed, pkg))
            {
                Logger.Info("ADB: " + pkg + " is not installed.");
                return true;
            }
            string dump = _adb.Shell("dumpsys package " + pkg).Output ?? "";
            int d = dump.IndexOf("disabledComponents:", StringComparison.Ordinal);
            if (d >= 0 && dump.IndexOf(cls, d, StringComparison.Ordinal) >= 0)
            {
                Logger.Info("ADB: " + component + " is disabled.");
                return true;
            }
            if (!root)
            {
                Logger.Warn("ADB: " + component + " is enabled, but disabling it needs root.");
                return false;
            }
            AdbResult r = _adb.Shell("pm disable " + pkg + "/" + cls);
            if ((r.Output ?? "").Contains("disabled"))
            {
                Logger.Info("ADB: disabled " + component + ".");
                return true;
            }
            Logger.Warn("ADB: could not disable " + component + ": " + OneLine(r.Output));
            return false;
        }

        private const string BootAnimationPath = "/system/media/bootanimation.zip";
        private const string BootAnimationBackup = "/system/media/bootanimation_bak.zip";

        /// <summary>
        /// Keeps /system/media/bootanimation.zip equal to the configured zip
        /// (compared by MD5). The original is kept as bootanimation_bak.zip;
        /// an existing backup is never overwritten.
        /// </summary>
        private bool CheckBootAnimation(bool root)
        {
            string local = _cfg.ResolvedBootAnimation;
            if (local == null) return true;
            if (!File.Exists(local))
            {
                Logger.Warn("ADB: boot animation " + local + " not found.");
                return false;
            }
            string want;
            using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
            using (FileStream fs = File.OpenRead(local))
            {
                want = BitConverter.ToString(md5.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
            string have = FirstWord(_adb.Shell("md5 " + BootAnimationPath).Output);
            if (have == want)
            {
                Logger.Info("ADB: boot animation OK.");
                return true;
            }
            if (!root)
            {
                Logger.Warn("ADB: boot animation differs, but replacing it needs root.");
                return false;
            }

            AdbResult push = _adb.Device("push \"" + local + "\" /data/local/tmp/benqpower_boot.zip");
            if (!push.Ok)
            {
                Logger.Warn("ADB: upload of the boot animation failed: " + OneLine(push.Output));
                return false;
            }
            // /system is mounted rw on the RM5501K; remount for firmwares where it is not.
            _adb.Shell("mount -o remount,rw /system");
            _adb.Shell("[ -f " + BootAnimationBackup + " ] || cp " + BootAnimationPath + " " + BootAnimationBackup);
            _adb.Shell("cp /data/local/tmp/benqpower_boot.zip " + BootAnimationPath + "; chmod 644 " + BootAnimationPath
                + "; rm /data/local/tmp/benqpower_boot.zip; sync");
            bool ok = FirstWord(_adb.Shell("md5 " + BootAnimationPath).Output) == want;
            if (ok) Logger.Info("ADB: boot animation replaced (shown at the next restart of the display).");
            else Logger.Warn("ADB: replacing the boot animation failed.");
            return ok;
        }

        private const string BootLogoPath = "/tvconfig/boot0.jpg";
        private const string BootLogoBackup = "/tvconfig/boot0_bak.jpg";
        private const string BootIniPath = "/tvconfig/boot.ini";

        private static string LocalMd5(string path)
        {
            using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                return BitConverter.ToString(md5.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>
        /// Uploads a local file to a path on /tvconfig (MStar config partition):
        /// remount rw, keep a one-time backup, copy, verify, remount ro.
        /// </summary>
        private bool PutTvconfigFile(string local, string remote, string backup)
        {
            string want = LocalMd5(local);
            AdbResult push = _adb.Device("push \"" + local + "\" /data/local/tmp/benqpower_tvc.tmp");
            if (!push.Ok)
            {
                Logger.Warn("ADB: upload to " + remote + " failed: " + OneLine(push.Output));
                return false;
            }
            _adb.Shell("mount -o remount,rw /tvconfig");
            if (backup != null) _adb.Shell("[ -f " + backup + " ] || cp " + remote + " " + backup);
            _adb.Shell("cp /data/local/tmp/benqpower_tvc.tmp " + remote + "; chmod 644 " + remote
                + "; rm /data/local/tmp/benqpower_tvc.tmp; sync");
            bool ok = FirstWord(_adb.Shell("md5 " + remote).Output) == want;
            _adb.Shell("mount -o remount,ro /tvconfig");
            return ok;
        }

        /// <summary>
        /// The first logo (before Android) is /tvconfig/boot0.jpg, read by the
        /// MStar boot loader. Use a 1920x1080 baseline JPEG like the original.
        /// </summary>
        private bool CheckBootLogo(bool root)
        {
            string local = _cfg.ResolvedBootLogo;
            if (local == null) return true;
            if (!File.Exists(local))
            {
                Logger.Warn("ADB: boot logo " + local + " not found.");
                return false;
            }
            if (FirstWord(_adb.Shell("md5 " + BootLogoPath).Output) == LocalMd5(local))
            {
                Logger.Info("ADB: boot logo OK.");
                return true;
            }
            if (!root)
            {
                Logger.Warn("ADB: boot logo differs, but replacing it needs root.");
                return false;
            }
            bool ok = PutTvconfigFile(local, BootLogoPath, BootLogoBackup);
            if (ok) Logger.Info("ADB: boot logo replaced (original kept as " + BootLogoBackup + ").");
            else Logger.Warn("ADB: replacing the boot logo failed.");
            return ok;
        }

        /// <summary>Switches the start-up jingle with MUSIC_ON in /tvconfig/boot.ini.</summary>
        private bool CheckBootSound(bool root)
        {
            if (_cfg.BootSound.Length == 0) return true;
            string want = _cfg.BootSound == "on" ? "1" : "0";
            string tmp = Path.Combine(Path.GetTempPath(), "benqpower_boot.ini");
            try
            {
                AdbResult pull = _adb.Device("pull " + BootIniPath + " \"" + tmp + "\"");
                if (!pull.Ok || !File.Exists(tmp))
                {
                    Logger.Warn("ADB: could not read " + BootIniPath + ".");
                    return false;
                }
                string ini = File.ReadAllText(tmp, Encoding.ASCII);
                System.Text.RegularExpressions.Regex rx =
                    new System.Text.RegularExpressions.Regex(@"(MUSIC_ON\s*=\s*)(\d)");
                System.Text.RegularExpressions.Match m = rx.Match(ini);
                if (!m.Success)
                {
                    Logger.Warn("ADB: no MUSIC_ON line in " + BootIniPath + ".");
                    return false;
                }
                if (m.Groups[2].Value == want)
                {
                    Logger.Info("ADB: start-up sound " + _cfg.BootSound + " OK.");
                    return true;
                }
                if (!root)
                {
                    Logger.Warn("ADB: start-up sound differs, but changing it needs root.");
                    return false;
                }
                string changed = ini.Substring(0, m.Groups[2].Index) + want + ini.Substring(m.Groups[2].Index + 1);
                File.WriteAllText(tmp, changed, Encoding.ASCII);
                bool ok = PutTvconfigFile(tmp, BootIniPath, "/tvconfig/boot_bak.ini");
                if (ok) Logger.Info("ADB: start-up sound switched " + _cfg.BootSound + ".");
                else Logger.Warn("ADB: changing the start-up sound failed.");
                return ok;
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        private const string NoSignalPackage = "com.benqpower.nosignal";
        private const string NoSignalImagePath = "/data/local/tmp/benqpower_nosignal.jpg";
        private const string IntroPath = "/data/local/tmp/benqpower_intro.zip";

        /// <summary>
        /// Starts the power-on intro on the display (called just before "on" is
        /// sent over LAN). Quick: at most a few seconds, never waits for a running
        /// maintenance. Returns true when the intro was started.
        /// </summary>
        public bool StartIntro()
        {
            if (!Monitor.TryEnter(RunLock))
            {
                Logger.Info("ADB: maintenance is running; intro skipped.");
                return false;
            }
            try
            {
                if (!_adb.Exists) return false;
                _adb.EnsureKey();
                _adb.Run("connect " + _adb.Serial, 4000);
                if (_adb.State() != "device")
                {
                    Logger.Warn("ADB: display " + _adb.Serial + " not reachable; intro skipped.");
                    return false;
                }
                AdbResult r = _adb.Shell("am startservice -n " + NoSignalPackage + "/.OverlayService --ez intro true");
                if (OneLine(r.Output).IndexOf("Error") >= 0)
                {
                    Logger.Warn("ADB: intro not started: " + OneLine(r.Output));
                    return false;
                }
                Logger.Info("ADB: power-on intro started.");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("ADB: intro not started: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (_adb.Exists) _adb.KillServer(); } catch { }
                Monitor.Exit(RunLock);
            }
        }

        /// <summary>
        /// Installs or updates the no-signal overlay app (android\nosignal), puts
        /// its background image on the display and (re)starts its service with
        /// the configured text. The app itself watches BenQ's TV app.
        /// </summary>
        private bool CheckNoSignalApp()
        {
            string apk = _cfg.ResolvedNoSignalApp;
            if (apk == null) return true;
            if (!File.Exists(apk))
            {
                Logger.Warn("ADB: no-signal app " + apk + " not found.");
                return false;
            }
            bool ok = true;

            string installed = "";
            string path = OneLine(_adb.Shell("pm path " + NoSignalPackage).Output);
            if (path.StartsWith("package:"))
                installed = FirstWord(_adb.Shell("md5 " + path.Substring(8).Trim()).Output);
            if (installed == LocalMd5(apk))
            {
                Logger.Info("ADB: no-signal app OK.");
            }
            else
            {
                // -d: the APK next to BenQPower.exe always wins, also when it is older
                // (going back to a previous version).
                AdbResult r = _adb.Run("-s " + _adb.Serial + " install -r -d \"" + apk + "\"", 60000);
                string outp = OneLine(r.Output);
                if (outp.IndexOf("INCONSISTENT_CERTIFICATES") >= 0 || outp.IndexOf("UPDATE_INCOMPATIBLE") >= 0)
                {
                    // Built on another PC (other signing key): replace it.
                    _adb.Device("uninstall " + NoSignalPackage);
                    r = _adb.Run("-s " + _adb.Serial + " install \"" + apk + "\"", 60000);
                    outp = OneLine(r.Output);
                }
                if (outp.IndexOf("Success") >= 0) Logger.Info("ADB: no-signal app " + (installed.Length > 0 ? "updated." : "installed."));
                else
                {
                    Logger.Warn("ADB: installing the no-signal app failed: " + outp);
                    return false;
                }
            }

            string image = _cfg.ResolvedNoSignalImage;
            if (image == null && _cfg.ResolvedIntroFrames != null)
            {
                // The no-signal background is the last intro frame.
            }
            else if (image != null && File.Exists(image))
            {
                if (FirstWord(_adb.Shell("md5 " + NoSignalImagePath).Output) != LocalMd5(image))
                {
                    AdbResult push = _adb.Device("push \"" + image + "\" " + NoSignalImagePath);
                    _adb.Shell("chmod 644 " + NoSignalImagePath);
                    if (push.Ok) Logger.Info("ADB: no-signal background updated.");
                    else { Logger.Warn("ADB: upload of the no-signal background failed: " + OneLine(push.Output)); ok = false; }
                }
            }
            string introLocal = _cfg.ResolvedIntroFrames;
            string introRemote = "";
            if (introLocal != null)
            {
                if (!File.Exists(introLocal))
                {
                    Logger.Warn("ADB: intro " + introLocal + " not found.");
                    ok = false;
                }
                else
                {
                    introRemote = IntroPath;
                    if (FirstWord(_adb.Shell("md5 " + IntroPath).Output) != LocalMd5(introLocal))
                    {
                        AdbResult push = _adb.Run("-s " + _adb.Serial + " push \"" + introLocal + "\" " + IntroPath, 120000);
                        _adb.Shell("chmod 644 " + IntroPath);
                        if (push.Ok) Logger.Info("ADB: power-on intro updated.");
                        else { Logger.Warn("ADB: upload of the intro failed: " + OneLine(push.Output)); ok = false; }
                    }
                }
            }

            // Fallback for "is the TV app in front" when the process list is restricted.
            _adb.Shell("appops set " + NoSignalPackage + " GET_USAGE_STATS allow");
            AdbResult start = _adb.Shell("am startservice -n " + NoSignalPackage + "/.OverlayService"
                + " --es text '" + _cfg.NoSignalText + "' --es image " + NoSignalImagePath
                + " --es intro_file '" + introRemote + "' --ei intro_delay " + _cfg.IntroDelayMs);
            if (OneLine(start.Output).IndexOf("Error") >= 0)
            {
                Logger.Warn("ADB: starting the no-signal app failed: " + OneLine(start.Output));
                ok = false;
            }
            return ok;
        }

        private static string FirstWord(string s)
        {
            s = OneLine(s);
            int i = s.IndexOf(' ');
            return (i > 0 ? s.Substring(0, i) : s).ToLowerInvariant();
        }

        private static bool ContainsPackage(string list, string pkg)
        {
            foreach (string raw in list.Split('\n'))
            {
                if (raw.Trim() == "package:" + pkg) return true;
            }
            return false;
        }

        private static string OneLine(string s)
        {
            if (s == null) return "";
            return s.Replace("\r", " ").Replace("\n", " ").Trim();
        }
    }
}
