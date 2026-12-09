using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("BenQPower")]
[assembly: AssemblyDescription("Switches a BenQ display on/off with the Windows console display state.")]
[assembly: AssemblyProduct("BenQPower")]
// Bump both for every release; self-update compares AssemblyVersion.
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]

namespace BenQPower
{
    /// <summary>
    /// Entry point.
    ///
    ///   BenQPower.exe                       run hidden in the background (normal mode)
    ///   BenQPower.exe --test on|off         send one command and print the result
    ///   BenQPower.exe --install [user]      register the "At log on" scheduled task
    ///   BenQPower.exe --uninstall           remove the scheduled task
    ///   BenQPower.exe --update              check for, verify and install an update now
    ///   BenQPower.exe --check-update        only report whether an update is available
    ///   BenQPower.exe --keygen <dir>        create the update signing key pair (maintainer)
    ///   BenQPower.exe --keygen-asset <dir>  create the display-file encryption key (maintainer)
    ///   BenQPower.exe --make-release <exe> <privateKey.xml> [url]
    ///                                       write signed update.json for a release (maintainer)
    ///   BenQPower.exe --config <path> ...   use a specific config file
    /// </summary>
    internal static class Program
    {
        private const int ATTACH_PARENT_PROCESS = -1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            string configPath = null;
            string mode = "run";
            string modeArg = null;
            string modeArg2 = null;
            string modeArg3 = null;
            bool afterUpdate = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--config" && i + 1 < args.Length) { configPath = args[++i]; }
                else if (a == "--test") { mode = "test"; modeArg = i + 1 < args.Length ? args[++i].ToLowerInvariant() : null; }
                else if (a == "--install") { mode = "install"; if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) modeArg = args[++i]; }
                else if (a == "--uninstall") { mode = "uninstall"; }
                else if (a == "--maintain") { mode = "maintain"; }
                else if (a == "--usb-update") { mode = "usbupdate"; }
                else if (a == "--update") { mode = "update"; }
                else if (a == "--check-update") { mode = "check-update"; }
                else if (a == "--after-update") { afterUpdate = true; }
                else if (a == "--keygen" && i + 1 < args.Length) { mode = "keygen"; modeArg = args[++i]; }
                else if (a == "--keygen-asset" && i + 1 < args.Length) { mode = "keygen-asset"; modeArg = args[++i]; }
                else if (a == "--make-release" && i + 2 < args.Length)
                {
                    mode = "make-release";
                    modeArg = args[++i];
                    modeArg2 = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) modeArg3 = args[++i];
                }
                else if (a == "--help" || a == "-h" || a == "/?") { mode = "help"; }
                else { mode = "help"; modeArg = "Unknown argument: " + args[i]; break; }
            }

            bool interactive = mode != "run" && mode != "usbupdate";
            if (interactive)
            {
                // This is a WinExe; attach to the calling cmd/PowerShell window so
                // Console.WriteLine output is visible.
                try { AttachConsole(ATTACH_PARENT_PROCESS); } catch { }
                Console.WriteLine();
            }

            // Default log location until the config tells us otherwise.
            Logger.Init(Environment.ExpandEnvironmentVariables(@"%ProgramData%\BenQPower"), 1024, 5, interactive);

            try
            {
                switch (mode)
                {
                    case "help":
                        if (modeArg != null) Console.WriteLine(modeArg);
                        PrintUsage();
                        return modeArg == null ? 0 : 2;
                    case "install":
                        return TaskInstaller.Install(modeArg, configPath);
                    case "uninstall":
                        return TaskInstaller.Uninstall();
                    case "usbupdate":
                        // Runs as SYSTEM from the BenQPowerUpdate task; needs no config.
                        Logger.Info("BenQPower " + Assembly.GetExecutingAssembly().GetName().Version + " (usb-update) as "
                            + System.Security.Principal.WindowsIdentity.GetCurrent().Name);
                        return UsbUpdate.Run();
                    case "keygen-asset":
                        return Updater.KeyGenAsset(modeArg);
                    case "keygen":
                        return Updater.KeyGen(modeArg);
                    case "make-release":
                        return Updater.MakeRelease(modeArg, modeArg2, modeArg3);
                }

                Config cfg = Config.Load(configPath);
                Logger.Init(cfg.ExpandedLogDirectory, cfg.LogMaxSizeKb, cfg.LogKeepFiles, interactive);
                Logger.Info("BenQPower " + Assembly.GetExecutingAssembly().GetName().Version + " (" + mode + "), config " + cfg.SourcePath);
                string[] delivered = cfg.UseDisplayFilesNextToExe();
                if (delivered.Length > 0)
                    Logger.Info("Using display files next to the exe (not set in config.json): " + string.Join(", ", delivered));
                Logger.Info("Settings: " + cfg);
                // Helps to tell a SYSTEM (session 0) run from a user-session run in the log.
                Logger.Info("Running as " + System.Security.Principal.WindowsIdentity.GetCurrent().Name
                    + " in session " + System.Diagnostics.Process.GetCurrentProcess().SessionId);

                if (mode == "test") return RunTest(cfg, modeArg);
                if (mode == "maintain")
                {
                    string r = new DisplayMaintenance(cfg).RunOnce();
                    Logger.Info("Maintenance result: " + r + ". Log: " + Logger.LogPath);
                    return r == "ok" ? 0 : 1;
                }
                if (mode == "update" || mode == "check-update") return RunUpdate(cfg, mode == "update");
                return RunBackground(cfg, afterUpdate);
            }
            catch (Exception ex)
            {
                Logger.Error("Fatal", ex);
                return 1;
            }
        }

        private static int RunTest(Config cfg, string what)
        {
            string value;
            if (what == "on") value = cfg.OnValue;
            else if (what == "off") value = cfg.OffValue;
            else
            {
                Console.WriteLine("Usage: BenQPower.exe --test on|off");
                return 2;
            }

            BenqClient client = new BenqClient(cfg);
            bool ok = client.SendPowerWithRetry(value, what, cfg.RetryCount, null);
            Logger.Info("Test '" + what + "' " + (ok ? "succeeded" : "FAILED") + ". Log: " + Logger.LogPath);
            return ok ? 0 : 1;
        }

        private static int RunUpdate(Config cfg, bool install)
        {
            string why = Updater.WhyNotConfigured(cfg);
            if (why != null)
            {
                Logger.Error("Self-update not possible: " + why + ".");
                return 1;
            }
            Uri manifestUri;
            UpdateManifest m = Updater.CheckForUpdate(cfg, Updater.RunningVersion, out manifestUri);
            if (m == null)
            {
                Logger.Info("Already up to date (" + Updater.RunningVersion + ").");
                return 0;
            }
            Logger.Info("Update available: " + m.Version);
            if (!install) return 0;

            Updater.CleanupOld();
            Updater.DownloadAndInstall(m, manifestUri, cfg);
            Logger.Info("Updated to " + m.Version + ". A running background instance switches to it at its next update check,"
                + " or restart it now: schtasks /End /TN " + TaskInstaller.TaskName + " & schtasks /Run /TN " + TaskInstaller.TaskName);
            return 0;
        }

        private static int RunBackground(Config cfg, bool afterUpdate)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\BenQPower.Watcher", out createdNew))
            {
                if (!createdNew && afterUpdate)
                {
                    // Started by the previous version, which is shutting down.
                    Logger.Info("Waiting for the previous version to exit...");
                    try
                    {
                        createdNew = mutex.WaitOne(60000);
                    }
                    catch (AbandonedMutexException)
                    {
                        createdNew = true; // Previous instance exited without releasing it: we own it now.
                    }
                }
                if (!createdNew)
                {
                    Logger.Warn("Another instance is already running in this session; exiting.");
                    return 0;
                }
                if (afterUpdate) Logger.Info("Running after self-update.");

                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    Logger.Error("Unhandled UI thread exception", e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Exception ex = e.ExceptionObject as Exception;
                    Logger.Error("Unhandled exception (terminating=" + e.IsTerminating + "): " + (ex != null ? ex.ToString() : "unknown"));
                };

                // Display maintenance over ADB: shortly after start (the MCore4 or the
                // display may just have rebooted), then every adbCheckMinutes.
                System.Threading.Timer maintenanceTimer = null;
                if (cfg.AdbEnabled)
                {
                    DisplayMaintenance maintenance = new DisplayMaintenance(cfg);
                    maintenanceTimer = new System.Threading.Timer(delegate { maintenance.RunOnce(); }, null,
                        30 * 1000, cfg.AdbCheckMinutes * 60 * 1000);
                    Logger.Info("ADB maintenance scheduled: first run in 30 s, then every " + cfg.AdbCheckMinutes + " min.");
                }

                // Lets the update thread ask the UI thread to shut down.
                SynchronizationContext ui = new WindowsFormsSynchronizationContext();
                Action requestExit = delegate { ui.Post(delegate { Application.ExitThread(); }, null); };

                UpdateScheduler updater = null;
                using (UsbUpdate.Watcher usb = new UsbUpdate.Watcher())
                using (PowerController controller = new PowerController(cfg))
                using (PowerWindow window = new PowerWindow(controller))
                {
                    InputMonitor input = null;
                    if (cfg.InputDiagnostics)
                    {
                        try { input = new InputMonitor(window.Handle); window.Input = input; }
                        catch (Exception ex) { Logger.Warn("Input diagnostics not available: " + ex.Message); }
                    }
                    if (cfg.UpdateEnabled)
                    {
                        string why = Updater.WhyNotConfigured(cfg);
                        if (why == null) updater = new UpdateScheduler(cfg, requestExit);
                        else Logger.Warn("updateEnabled is true but self-update is off: " + why + ".");
                    }
                    Logger.Info("Running. Waiting for display state changes.");
                    Application.Run(new ApplicationContext());
                    if (updater != null) updater.Dispose();
                    window.Input = null;
                    if (input != null) input.Dispose();
                }
                if (maintenanceTimer != null) maintenanceTimer.Dispose();
                Logger.Info("Stopped.");
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        private static void PrintUsage()
        {
            string exe = Path.GetFileName(Assembly.GetExecutingAssembly().Location);
            Console.WriteLine("BenQPower - switch a BenQ display with the Windows console display state");
            Console.WriteLine();
            Console.WriteLine("  " + exe + "                      run hidden in the background");
            Console.WriteLine("  " + exe + " --test on|off        send one command now and print the result");
            Console.WriteLine("  " + exe + " --install [user]     register the scheduled task");
            Console.WriteLine("                                   (default: current user, e.g. Skype; SYSTEM = at startup as SYSTEM)");
            Console.WriteLine("  " + exe + " --uninstall          remove the scheduled task");
            Console.WriteLine("  " + exe + " --maintain         run the ADB display maintenance once (clock, apps)");
            Console.WriteLine("  " + exe + " --usb-update         install a signed update from a stick named " + UsbUpdate.VolumeLabel);
            Console.WriteLine("                                   (normally started by the BenQPowerUpdate task)");
            Console.WriteLine("  " + exe + " --update             check for, verify and install an update now");
            Console.WriteLine("  " + exe + " --check-update       only report whether an update is available");
            Console.WriteLine("  " + exe + " --keygen <dir>       create the update signing key pair (maintainer)");
            Console.WriteLine("  " + exe + " --keygen-asset <dir> create the display-file encryption key (maintainer)");
            Console.WriteLine("  " + exe + " --make-release <exe> <privateKey.xml> [url]");
            Console.WriteLine("                                   write signed update.json + .sig (maintainer)");
            Console.WriteLine("  " + exe + " --config <path>      use this config file instead of the default");
            Console.WriteLine();
            Console.WriteLine("Config search order: <exe folder>\\config.json, %ProgramData%\\BenQPower\\config.json");
        }
    }
}
