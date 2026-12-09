using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace BenQPower
{
    /// <summary>
    /// Registers / removes the "At log on" scheduled task via schtasks.exe.
    /// An XML definition is used because the plain schtasks command line
    /// cannot disable the default 72-hour execution time limit, which would
    /// otherwise kill this long-running app after three days.
    /// </summary>
    public static class TaskInstaller
    {
        public const string TaskName = "BenQPower";

        public static int Install(string userId, string configPath)
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            if (string.IsNullOrEmpty(userId))
                userId = WindowsIdentity.GetCurrent().Name;

            string arguments = string.IsNullOrEmpty(configPath)
                ? ""
                : "--config \"" + Path.GetFullPath(configPath) + "\"";

            Config cfg = null;
            try
            {
                cfg = Config.Load(configPath);
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not read config (" + ex.Message + "); using defaults for folder permissions.");
            }

            EnsureLogDirectoryWritable(cfg);
            if (cfg != null && cfg.UpdateEnabled)
                EnsureInstallDirectoryWritable(Path.GetDirectoryName(exe), userId);

            string xml = BuildTaskXml(exe, arguments, Path.GetDirectoryName(exe), userId);
            string xmlPath = Path.Combine(Path.GetTempPath(), "BenQPower-task.xml");
            // schtasks expects UTF-16 for XML task definitions.
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);

            Logger.Info("Installing scheduled task '" + TaskName + "' for user " + userId + ": " + exe + " " + arguments);
            int rc = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + xmlPath + "\" /F");
            try { File.Delete(xmlPath); } catch { }

            if (rc == 0)
            {
                Logger.Info("Scheduled task installed. It starts at the next log on of " + userId
                    + " (or run: schtasks /Run /TN " + TaskName + ").");
            }
            else
            {
                Logger.Error("schtasks /Create failed with exit code " + rc
                    + ". Creating a task for another user requires an elevated (administrator) prompt.");
            }
            return rc;
        }

        public static int Uninstall()
        {
            Logger.Info("Removing scheduled task '" + TaskName + "'.");
            // Stop a running instance first; ignore the result (may not be running).
            RunSchtasks("/End /TN \"" + TaskName + "\"");
            int rc = RunSchtasks("/Delete /TN \"" + TaskName + "\" /F");
            if (rc == 0) Logger.Info("Scheduled task removed.");
            else Logger.Error("schtasks /Delete failed with exit code " + rc + ".");
            return rc;
        }

        /// <summary>
        /// The task usually runs as a non-admin user (e.g. "Skype" on Teams
        /// Rooms) while --install runs elevated. A folder created under
        /// %ProgramData% by an admin is not writable for normal users by
        /// default, so grant the built-in Users group Modify on the log folder.
        /// </summary>
        private static void EnsureLogDirectoryWritable(Config cfg)
        {
            string dir = cfg != null
                ? cfg.ExpandedLogDirectory
                : Environment.ExpandEnvironmentVariables(@"%ProgramData%\BenQPower");

            try
            {
                Directory.CreateDirectory(dir);
                DirectoryInfo di = new DirectoryInfo(dir);
                DirectorySecurity sec = di.GetAccessControl();
                SecurityIdentifier users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
                sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                di.SetAccessControl(sec);
                Logger.Info("Granted Users modify access on " + dir);
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not set permissions on " + dir + " (" + ex.Message + "). "
                    + "If logging fails for the task user, run: icacls \"" + dir + "\" /grant *S-1-5-32-545:(OI)(CI)M");
            }
        }

        /// <summary>
        /// Self-update replaces BenQPower.exe in place, so the task user needs
        /// Modify on the program folder. Only that user is granted access (not
        /// all Users), and only when updateEnabled is true.
        /// </summary>
        private static void EnsureInstallDirectoryWritable(string dir, string userId)
        {
            try
            {
                SecurityIdentifier sid = (SecurityIdentifier)new NTAccount(userId).Translate(typeof(SecurityIdentifier));
                DirectoryInfo di = new DirectoryInfo(dir);
                DirectorySecurity sec = di.GetAccessControl();
                sec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                di.SetAccessControl(sec);
                Logger.Info("Granted " + userId + " modify access on " + dir + " (needed for self-update).");
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not grant " + userId + " access on " + dir + " (" + ex.Message + "). "
                    + "Self-update will fail until you run: icacls \"" + dir + "\" /grant \"" + userId + "\":(OI)(CI)M");
            }
        }

        private static string BuildTaskXml(string exe, string arguments, string workingDir, string userId)
        {
            string u = SecurityElement.Escape(userId);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <RegistrationInfo>");
            sb.AppendLine("    <Description>Switches the BenQ display on/off together with the Windows console display state.</Description>");
            sb.AppendLine("  </RegistrationInfo>");
            sb.AppendLine("  <Triggers>");
            sb.AppendLine("    <LogonTrigger>");
            sb.AppendLine("      <Enabled>true</Enabled>");
            sb.AppendLine("      <UserId>" + u + "</UserId>");
            sb.AppendLine("      <Delay>PT15S</Delay>");
            sb.AppendLine("    </LogonTrigger>");
            sb.AppendLine("  </Triggers>");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            sb.AppendLine("      <UserId>" + u + "</UserId>");
            sb.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            sb.AppendLine("      <RunLevel>LeastPrivilege</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
            sb.AppendLine("    <StartWhenAvailable>true</StartWhenAvailable>");
            sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.AppendLine("    <IdleSettings>");
            sb.AppendLine("      <StopOnIdleEnd>false</StopOnIdleEnd>");
            sb.AppendLine("      <RestartOnIdle>false</RestartOnIdle>");
            sb.AppendLine("    </IdleSettings>");
            sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.AppendLine("    <Enabled>true</Enabled>");
            sb.AppendLine("    <Hidden>false</Hidden>");
            sb.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
            sb.AppendLine("    <WakeToRun>false</WakeToRun>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <Priority>7</Priority>");
            sb.AppendLine("    <RestartOnFailure>");
            sb.AppendLine("      <Interval>PT1M</Interval>");
            sb.AppendLine("      <Count>999</Count>");
            sb.AppendLine("    </RestartOnFailure>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendLine("      <Command>" + SecurityElement.Escape(exe) + "</Command>");
            if (arguments.Length > 0)
                sb.AppendLine("      <Arguments>" + SecurityElement.Escape(arguments) + "</Arguments>");
            sb.AppendLine("      <WorkingDirectory>" + SecurityElement.Escape(workingDir) + "</WorkingDirectory>");
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        private static int RunSchtasks(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (stdout.Trim().Length > 0) Logger.Info("schtasks: " + stdout.Trim());
                if (stderr.Trim().Length > 0) Logger.Warn("schtasks: " + stderr.Trim());
                return p.ExitCode;
            }
        }
    }
}
