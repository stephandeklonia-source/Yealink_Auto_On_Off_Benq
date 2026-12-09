using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace BenQPower
{
    /// <summary>
    /// Update from a USB stick named "BenQUpdate", without logging on as admin.
    ///
    /// 1. The background app (usually the non-admin "Skype" user) polls the
    ///    drives. When a stick with volume label BenQUpdate appears, it starts
    ///    the scheduled task "BenQPowerUpdate". That task runs as SYSTEM; the
    ///    installer gave normal users the right to start it, nothing more.
    /// 2. The task runs "BenQPower.exe --usb-update": it copies
    ///    BenQPowerSetup.exe from the stick to the install folder and starts it
    ///    only when it has a valid Authenticode signature from the same signer
    ///    as the installed BenQPower.exe.
    /// 3. The setup ("--update &lt;stick&gt;") installs silently, keeps the room
    ///    settings, and writes BenQUpdate-&lt;computer&gt;.txt on the stick.
    ///
    /// The same stick content is applied only once (fingerprint in
    /// &lt;install&gt;\update\applied.txt), so leaving the stick in does no harm.
    /// </summary>
    public static class UsbUpdate
    {
        public const string VolumeLabel = "BenQUpdate";
        public const string TaskName = "BenQPowerUpdate";
        public const string SetupName = "BenQPowerSetup.exe";
        private const int PollMs = 5000;

        /// <summary>Files on the stick that make up an update (for the fingerprint).</summary>
        public static readonly string[] UpdateFiles = new string[]
        {
            SetupName, "config.json", "nosignal.apk", "intro.zip", "bootanimation.zip", "bootlogo.jpg"
        };

        // ------------------------------------------------------------------ watcher

        /// <summary>Polls for the stick in the background app; starts the update task on arrival.</summary>
        public sealed class Watcher : IDisposable
        {
            private readonly Timer _timer;
            private string _present;
            private bool _first = true;
            private int _busy;

            public Watcher()
            {
                _timer = new Timer(delegate { Poll(); }, null, 10 * 1000, PollMs);
                Logger.Info("USB update: watching for a stick named " + VolumeLabel + ".");
            }

            private void Poll()
            {
                if (Interlocked.Exchange(ref _busy, 1) == 1) return;
                try
                {
                    string root = FindDrive();
                    // A stick that is already there when the app starts does not count:
                    // the app was just (re)started by an update, or after a reboot.
                    // Taking the stick out and in again starts an update.
                    if (_first)
                    {
                        _first = false;
                        if (root != null) Logger.Info("USB update: stick " + VolumeLabel + " already present at start; reinsert it to update.");
                    }
                    else if (root != null && root != _present)
                    {
                        Logger.Info("USB update: stick " + VolumeLabel + " found at " + root + "; starting task " + TaskName + ".");
                        int rc = TaskInstaller.RunTask(TaskName);
                        if (rc != 0) Logger.Warn("USB update: could not start task " + TaskName + " (exit code " + rc
                            + "). Install once with the new BenQPowerSetup.exe as administrator.");
                    }
                    _present = root;
                }
                catch (Exception ex)
                {
                    Logger.Warn("USB update: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }
            }

            public void Dispose()
            {
                _timer.Dispose();
            }
        }

        /// <summary>Root ("E:\") of a ready, non-system drive labelled BenQUpdate, or null.</summary>
        public static string FindDrive()
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed) continue;
                    if (string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!d.IsReady) continue;
                    if (string.Equals(d.VolumeLabel, VolumeLabel, StringComparison.OrdinalIgnoreCase)) return d.Name;
                }
                catch { }
            }
            return null;
        }

        // ------------------------------------------------------------------ --usb-update (SYSTEM)

        /// <summary>Runs as SYSTEM from the update task: verify and start the setup from the stick.</summary>
        public static int Run()
        {
            string root = FindDrive();
            if (root == null)
            {
                Logger.Info("USB update: no stick named " + VolumeLabel + " found.");
                return 0;
            }
            string source = Path.Combine(root, SetupName);
            if (!File.Exists(source))
            {
                Logger.Warn("USB update: " + source + " not found.");
                WriteResult(root, false, SetupName + " staat niet in de hoofdmap van de stick.");
                return 1;
            }

            string installDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string fingerprint = Fingerprint(root);
            if (fingerprint == ReadApplied(installDir))
            {
                Logger.Info("USB update: this stick content was already applied; nothing to do.");
                return 0;
            }

            // Copy first, then check and run the copy: the stick can be swapped meanwhile.
            string work = Path.Combine(installDir, "update");
            Directory.CreateDirectory(work);
            string setup = Path.Combine(work, SetupName);
            File.Copy(source, setup, true);

            string reason = CheckSignature(setup);
            if (reason != null)
            {
                Logger.Error("USB update refused: " + reason);
                WriteResult(root, false, "Update geweigerd: " + reason);
                try { File.Delete(setup); } catch { }
                return 1;
            }

            Logger.Info("USB update: signature OK, starting " + setup + " --update " + root);
            ProcessStartInfo psi = new ProcessStartInfo(setup, "--update \"" + root + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = work;
            // Do not wait: the setup replaces this BenQPower.exe.
            Process.Start(psi).Dispose();
            return 0;
        }

        /// <summary>Null when the file is validly signed by the signer of this exe, else the reason.</summary>
        public static string CheckSignature(string file)
        {
            string self = Assembly.GetExecutingAssembly().Location;
            string selfSubject = SignerSubject(self);
            if (selfSubject == null || !IsTrusted(self))
                return "de geinstalleerde BenQPower.exe is niet ondertekend, dus er is niets om tegen te controleren";
            if (!IsTrusted(file))
                return Path.GetFileName(file) + " heeft geen geldige digitale handtekening";
            string subject = SignerSubject(file);
            if (!string.Equals(subject, selfSubject, StringComparison.Ordinal))
                return Path.GetFileName(file) + " is ondertekend door " + subject + ", verwacht " + selfSubject;
            return null;
        }

        private static string SignerSubject(string file)
        {
            try
            {
                return X509Certificate.CreateFromSignedFile(file).Subject;
            }
            catch
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ fingerprint / result

        /// <summary>Hash over the update files on the stick (name, size, SHA-256).</summary>
        public static string Fingerprint(string root)
        {
            StringBuilder sb = new StringBuilder();
            using (SHA256 sha = SHA256.Create())
            {
                foreach (string name in UpdateFiles)
                {
                    string p = Path.Combine(root, name);
                    if (!File.Exists(p)) continue;
                    using (FileStream f = File.OpenRead(p))
                        sb.Append(name).Append(':').Append(f.Length).Append(':')
                          .Append(BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "")).Append(';');
                }
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()))).Replace("-", "");
            }
        }

        private static string AppliedPath(string installDir)
        {
            return Path.Combine(Path.Combine(installDir, "update"), "applied.txt");
        }

        private static string ReadApplied(string installDir)
        {
            try { return File.ReadAllText(AppliedPath(installDir)).Trim(); } catch { return null; }
        }

        public static void WriteApplied(string installDir, string fingerprint)
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(installDir, "update"));
                File.WriteAllText(AppliedPath(installDir), fingerprint);
            }
            catch (Exception ex)
            {
                Logger.Warn("USB update: could not write " + AppliedPath(installDir) + ": " + ex.Message);
            }
        }

        /// <summary>Writes BenQUpdate-&lt;computer&gt;.txt on the stick, so the result is visible afterwards.</summary>
        public static void WriteResult(string root, bool ok, string message)
        {
            try
            {
                string p = Path.Combine(root, "BenQUpdate-" + Environment.MachineName + ".txt");
                string text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + Environment.MachineName + "\r\n"
                    + (ok ? "Update GELUKT" : "Update MISLUKT") + "\r\n" + message + "\r\n"
                    + "Log: " + Logger.LogPath + "\r\n";
                File.WriteAllText(p, text, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Logger.Warn("USB update: could not write the result on the stick: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ WinVerifyTrust

        private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

        /// <summary>Authenticode check of the file (chain to a trusted root, file not modified).</summary>
        private static bool IsTrusted(string file)
        {
            WINTRUST_FILE_INFO fi = new WINTRUST_FILE_INFO();
            fi.cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO));
            fi.pcwszFilePath = file;
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
            try
            {
                Marshal.StructureToPtr(fi, pFile, false);
                WINTRUST_DATA d = new WINTRUST_DATA();
                d.cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA));
                d.dwUIChoice = 2;            // WTD_UI_NONE
                d.fdwRevocationChecks = 0;   // WTD_REVOKE_NONE
                d.dwUnionChoice = 1;         // WTD_CHOICE_FILE
                d.pFile = pFile;
                d.dwStateAction = 0;         // WTD_STATEACTION_IGNORE
                d.dwProvFlags = 0x1000;      // WTD_CACHE_ONLY_URL_RETRIEVAL: no network waits
                Guid action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
                int rc = WinVerifyTrust(IntPtr.Zero, ref action, ref d);
                if (rc != 0) Logger.Warn("WinVerifyTrust(" + file + ") = 0x" + rc.ToString("X8"));
                return rc == 0;
            }
            finally
            {
                Marshal.DestroyStructure(pFile, typeof(WINTRUST_FILE_INFO));
                Marshal.FreeHGlobal(pFile);
            }
        }
    }
}
