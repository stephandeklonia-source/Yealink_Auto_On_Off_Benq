using System;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace BenQPower.Setup
{
    /// <summary>
    /// Entry point of BenQPowerSetup.exe. The manifest (setup\setup.manifest)
    /// requests elevation, because the installer writes to the install folder,
    /// to %ProgramData% and registers a scheduled task for another user.
    /// </summary>
    internal static class SetupProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Logger.Init(Environment.ExpandEnvironmentVariables(@"%ProgramData%\BenQPower"), 1024, 5, false);
            Logger.Info("BenQPowerSetup started.");

            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                Logger.Error("Setup UI error", e.Exception);
                MessageBox.Show(e.Exception.Message, "BenQPower Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };

            // "--update <stick>": silent update started by BenQPower.exe --usb-update (as SYSTEM).
            if (args.Length >= 2 && string.Equals(args[0], "--update", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsAdministrator())
                {
                    Logger.Error("--update needs administrator rights.");
                    return 1;
                }
                return SetupWizard.RunUnattendedUpdate(args[1]);
            }

#if !SETUP_UI_TEST
            // SETUP_UI_TEST: developer-only build without manifest to click through the UI.
            if (!IsAdministrator())
            {
                MessageBox.Show(
                    "Start BenQPowerSetup.exe als administrator (rechtermuisklik → Als administrator uitvoeren).",
                    "BenQPower Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
#endif

            Application.Run(new SetupWizard());
            return 0;
        }

        private static bool IsAdministrator()
        {
            try
            {
                return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }
}
