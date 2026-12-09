using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("BenQPower")]
[assembly: AssemblyDescription("Switches a BenQ display on/off with the Windows console display state.")]
[assembly: AssemblyProduct("BenQPower")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace BenQPower
{
    /// <summary>
    /// Entry point.
    ///
    ///   BenQPower.exe                       run hidden in the background (normal mode)
    ///   BenQPower.exe --test on|off         send one command and print the result
    ///   BenQPower.exe --install [user]      register the "At log on" scheduled task
    ///   BenQPower.exe --uninstall           remove the scheduled task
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

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--config" && i + 1 < args.Length) { configPath = args[++i]; }
                else if (a == "--test") { mode = "test"; modeArg = i + 1 < args.Length ? args[++i].ToLowerInvariant() : null; }
                else if (a == "--install") { mode = "install"; if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) modeArg = args[++i]; }
                else if (a == "--uninstall") { mode = "uninstall"; }
                else if (a == "--maintain") { mode = "maintain"; }
                else if (a == "--usb-update") { mode = "usbupdate"; }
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
                }

                Config cfg = Config.Load(configPath);
                Logger.Init(cfg.ExpandedLogDirectory, cfg.LogMaxSizeKb, cfg.LogKeepFiles, interactive);
                Logger.Info("BenQPower " + Assembly.GetExecutingAssembly().GetName().Version + " (" + mode + "), config " + cfg.SourcePath);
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
                return RunBackground(cfg);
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

        private static int RunBackground(Config cfg)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\BenQPower.Watcher", out createdNew))
            {
                if (!createdNew)
                {
                    Logger.Warn("Another instance is already running in this session; exiting.");
                    return 0;
                }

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
                    Logger.Info("Running. Waiting for display state changes.");
                    Application.Run(new ApplicationContext());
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
            Console.WriteLine("  " + exe + " --maintain           run the ADB display maintenance once (clock, apps)");
            Console.WriteLine("  " + exe + " --usb-update         install a signed update from a stick named " + UsbUpdate.VolumeLabel);
            Console.WriteLine("                                   (normally started by the BenQPowerUpdate task)");
            Console.WriteLine("  " + exe + " --config <path>      use this config file instead of the default");
            Console.WriteLine();
            Console.WriteLine("Config search order: <exe folder>\\config.json, %ProgramData%\\BenQPower\\config.json");
        }
    }
}
