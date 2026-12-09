using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BenQPower.Setup
{
    /// <summary>
    /// Four-step wizard:
    ///   1. BenQ display settings (IP, port, ID, off mode)
    ///   2. Test (connection, off, on) - "Next" only after a successful test
    ///      and the user's confirmation that the display reacted
    ///   3. Install options (folder, Teams Rooms user, start now)
    ///   4. Result
    /// Written for C# 5 (csc v4.0.30319).
    /// </summary>
    public sealed class SetupWizard : Form
    {
        private const string DefaultInstallDir = @"C:\BenQPower";
        private const string DefaultHost = "192.168.1.15";

        // Shared
        private readonly Label _title = new Label();
        private readonly Label _subtitle = new Label();
        private readonly Button _back = new Button();
        private readonly Button _next = new Button();
        private readonly Button _cancel = new Button();
        private readonly Panel[] _pages = new Panel[4];
        private int _page;
        private bool _busy;
        private bool _installed;
        private TextBox _activeLog;

        // Page 1
        private readonly TextBox _host = new TextBox();
        private readonly NumericUpDown _port = new NumericUpDown();
        private readonly TextBox _displayId = new TextBox();
        private readonly ComboBox _offMode = new ComboBox();
        private readonly ComboBox _input = new ComboBox();
        private static readonly string[] InputValues = { "", "001", "002", "021" };
        private static readonly string[] InputLabels = { "Niet wijzigen", "HDMI 1", "HDMI 2", "HDMI 3" };
        private readonly Button _uninstall = new Button();

        // Page 2
        private readonly Button _testConn = new Button();
        private readonly Button _testOff = new Button();
        private readonly Button _testOn = new Button();
        private readonly Label _connResult = new Label();
        private readonly Label _offResult = new Label();
        private readonly Label _onResult = new Label();
        private readonly Button _testAdb = new Button();
        private readonly Label _adbResult = new Label();
        private string _adbOutcome; // null = not run, else DisplayMaintenance result
        private readonly CheckBox _confirm = new CheckBox();
        private readonly TextBox _testLog = new TextBox();
        private SendResult? _offOutcome;
        private SendResult? _onOutcome;

        // Page 3
        private readonly TextBox _installDir = new TextBox();
        private readonly Button _browse = new Button();
        private readonly RadioButton _runAsUser = new RadioButton();
        private readonly RadioButton _runAsSystem = new RadioButton();
        private readonly TextBox _taskUser = new TextBox();
        private readonly CheckBox _startNow = new CheckBox();
        private readonly CheckBox _requireAck = new CheckBox();
        private readonly CheckBox _adbEnable = new CheckBox();
        private readonly CheckBox _updateEnable = new CheckBox();
        private readonly Label _summary = new Label();

        // Page 4
        private readonly Label _resultText = new Label();
        private readonly TextBox _installLog = new TextBox();

        /// <summary>Settings loaded from an existing installation (keeps advanced values), or defaults.</summary>
        private Config _baseConfig = new Config();

        public SetupWizard()
        {
            Text = "BenQPower Setup";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(620, 530);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildChrome();
            _pages[0] = BuildSettingsPage();
            _pages[1] = BuildTestPage();
            _pages[2] = BuildInstallPage();
            _pages[3] = BuildResultPage();
            foreach (Panel p in _pages) Controls.Add(p);

            LoadExisting();
            Logger.LineWritten += OnLogLine;
            ShowPage(0);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Logger.LineWritten -= OnLogLine;
            base.OnFormClosed(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------ layout

        private void BuildChrome()
        {
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 64;
            header.BackColor = Color.White;

            _title.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            _title.Location = new Point(16, 10);
            _title.AutoSize = true;
            _subtitle.Location = new Point(18, 38);
            _subtitle.AutoSize = true;
            header.Controls.Add(_title);
            header.Controls.Add(_subtitle);

            Label line = new Label();
            line.BorderStyle = BorderStyle.Fixed3D;
            line.Height = 2;
            line.Dock = DockStyle.Top;

            Label bottomLine = new Label();
            bottomLine.BorderStyle = BorderStyle.Fixed3D;
            bottomLine.SetBounds(0, 480, 620, 2);

            _back.Text = "< Vorige";
            _back.SetBounds(340, 492, 85, 27);
            _back.Click += delegate { if (_page > 0 && _page < 3) ShowPage(_page - 1); };

            _next.Text = "Volgende >";
            _next.SetBounds(430, 492, 85, 27);
            _next.Click += delegate { OnNext(); };

            _cancel.Text = "Annuleren";
            _cancel.SetBounds(525, 492, 85, 27);
            _cancel.Click += delegate { Close(); };

            Controls.Add(line);
            Controls.Add(header);
            Controls.Add(bottomLine);
            Controls.Add(_back);
            Controls.Add(_next);
            Controls.Add(_cancel);
            AcceptButton = _next;
        }

        private static Panel NewPage()
        {
            Panel p = new Panel();
            p.SetBounds(0, 66, 620, 412);
            p.Visible = false;
            return p;
        }

        private static Label AddLabel(Panel p, string text, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(x, y, w, h);
            p.Controls.Add(l);
            return l;
        }

        private Panel BuildSettingsPage()
        {
            Panel p = NewPage();
            AddLabel(p, "Vul de netwerkgegevens van het BenQ-scherm in. Gebruik een vast IP-adres of een "
                + "DHCP-reservering, en zet LAN control / RS232 over LAN aan in het menu van het scherm.",
                20, 14, 580, 36);

            AddLabel(p, "IP-adres BenQ:", 20, 66, 150, 20);
            _host.SetBounds(180, 63, 200, 23);
            p.Controls.Add(_host);

            AddLabel(p, "TCP-poort:", 20, 100, 150, 20);
            _port.Minimum = 1;
            _port.Maximum = 65535;
            _port.Value = 4660;
            _port.SetBounds(180, 97, 90, 23);
            p.Controls.Add(_port);
            AddLabel(p, "(standaard 4660)", 280, 100, 200, 20).ForeColor = SystemColors.GrayText;

            AddLabel(p, "Display ID:", 20, 134, 150, 20);
            _displayId.MaxLength = 2;
            _displayId.SetBounds(180, 131, 50, 23);
            p.Controls.Add(_displayId);
            AddLabel(p, "(twee cijfers, zoals ingesteld in het OSD-menu)", 240, 134, 300, 20).ForeColor = SystemColors.GrayText;

            AddLabel(p, "Uit-stand:", 20, 168, 150, 20);
            _offMode.DropDownStyle = ComboBoxStyle.DropDownList;
            // RM5501K protocol guide: over LAN only 000 (monitor off) and 001 (monitor on)
            // exist, and LAN commands only work while Android is on. 002 (Android off)
            // is RS232-only, so it is not offered here.
            _offMode.Items.Add("000 - Monitor uit (Android en LAN blijven aan)");
            _offMode.SelectedIndex = 0;
            _offMode.Enabled = false;
            _offMode.SetBounds(180, 165, 330, 23);
            p.Controls.Add(_offMode);

            AddLabel(p, "Kanaal bij aanzetten:", 20, 202, 150, 20);
            _input.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (string l in InputLabels) _input.Items.Add(l);
            _input.SelectedIndex = 0;
            _input.SetBounds(180, 199, 150, 23);
            p.Controls.Add(_input);
            AddLabel(p, "(de ingang van de MCore4)", 340, 202, 250, 20).ForeColor = SystemColors.GrayText;

            AddLabel(p, "Controleer in het scherm-menu:\r\n"
                + "  - IP van de bekabelde LAN-poort, niet Wi-Fi of de OPS-pc.\r\n"
                + "  - Power Save op Off of Low (bij High gaat het scherm in standby en werkt LAN niet meer).\r\n"
                + "  - Poort 4660 dicht? OSD: System > Network Setting > Standby Mode, daarna volledig herstarten.",
                20, 236, 580, 68).ForeColor = SystemColors.GrayText;

            _uninstall.Text = "Bestaande installatie verwijderen...";
            _uninstall.SetBounds(20, 314, 230, 27);
            _uninstall.Click += delegate { OnUninstall(); };
            p.Controls.Add(_uninstall);
            return p;
        }

        private Panel BuildTestPage()
        {
            Panel p = NewPage();
            AddLabel(p, "Test of het scherm reageert. Kijk naar het scherm tijdens de test. "
                + "Daarna kun je pas verder naar de installatie.", 20, 10, 580, 34);

            _testConn.Text = "1. Verbinding testen";
            _testConn.SetBounds(20, 50, 170, 28);
            _testConn.Click += delegate { RunConnectionTest(); };
            _connResult.SetBounds(200, 56, 400, 20);

            _testOff.Text = "2. Scherm UIT zetten";
            _testOff.SetBounds(20, 84, 170, 28);
            _testOff.Click += delegate { RunPowerTest(false); };
            _offResult.SetBounds(200, 90, 400, 20);

            _testOn.Text = "3. Scherm AAN zetten";
            _testOn.SetBounds(20, 118, 170, 28);
            _testOn.Click += delegate { RunPowerTest(true); };
            _onResult.SetBounds(200, 124, 400, 20);

            _testAdb.Text = "4. Scherm inrichten (ADB)";
            _testAdb.SetBounds(20, 152, 170, 28);
            _testAdb.Click += delegate { RunAdbSetup(); };
            _adbResult.SetBounds(200, 152, 400, 30);
            _adbResult.Text = "Optioneel: klok, tijdzone, 24-uursklok en schermdeel-apps uit.";
            _adbResult.ForeColor = SystemColors.GrayText;

            _confirm.Text = "Ik heb gezien dat het scherm uit en weer aan ging";
            _confirm.SetBounds(20, 188, 500, 22);
            _confirm.Enabled = false;
            _confirm.CheckedChanged += delegate { UpdateButtons(); };

            SetupLogBox(_testLog, 20, 214, 580, 128);
            p.Controls.Add(_testAdb); p.Controls.Add(_adbResult);

            p.Controls.Add(_testConn); p.Controls.Add(_connResult);
            p.Controls.Add(_testOff); p.Controls.Add(_offResult);
            p.Controls.Add(_testOn); p.Controls.Add(_onResult);
            p.Controls.Add(_confirm); p.Controls.Add(_testLog);
            return p;
        }

        private Panel BuildInstallPage()
        {
            Panel p = NewPage();
            AddLabel(p, "BenQPower wordt geinstalleerd als geplande taak en draait onzichtbaar op de achtergrond.",
                20, 10, 580, 34);

            AddLabel(p, "Installatiemap:", 20, 60, 150, 20);
            _installDir.SetBounds(180, 57, 330, 23);
            _browse.Text = "Bladeren...";
            _browse.SetBounds(515, 56, 85, 25);
            _browse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.SelectedPath = _installDir.Text;
                    if (d.ShowDialog(this) == DialogResult.OK) _installDir.Text = d.SelectedPath;
                }
            };

            _runAsUser.Text = "Bij aanmelden van gebruiker:";
            _runAsUser.Checked = true;
            _runAsUser.SetBounds(20, 90, 200, 22);
            _taskUser.SetBounds(225, 90, 170, 23);
            _taskUser.Text = DefaultTaskUser();
            AddLabel(p, "(Teams Rooms: meestal \"Skype\")", 402, 93, 200, 20).ForeColor = SystemColors.GrayText;

            _runAsSystem.Text = "Als SYSTEM bij opstarten van Windows (ook zonder aanmelding; controleer het log)";
            _runAsSystem.SetBounds(20, 116, 580, 22);
            EventHandler runAsChanged = delegate
            {
                _taskUser.Enabled = _runAsUser.Checked;
                _startNow.Text = _runAsSystem.Checked
                    ? "Direct starten na installatie"
                    : "Direct starten na installatie (als deze gebruiker nu aangemeld is)";
                UpdateSummary();
            };
            _runAsUser.CheckedChanged += runAsChanged;
            _runAsSystem.CheckedChanged += runAsChanged;

            _startNow.Text = "Direct starten na installatie (als deze gebruiker nu aangemeld is)";
            _startNow.Checked = true;
            _startNow.SetBounds(20, 146, 560, 22);

            _requireAck.Text = "Bevestiging (+) van het scherm verplicht stellen (requireAck)";
            _requireAck.SetBounds(20, 172, 560, 22);

            _adbEnable.Text = "Scherm-onderhoud via ADB (klok, tijdzone, 24 uur, schermdeel-apps uit), elke 30 min";
            _adbEnable.SetBounds(20, 198, 580, 22);
            _adbEnable.CheckedChanged += delegate { UpdateSummary(); };
            p.Controls.Add(_adbEnable);

            _updateEnable.Text = "Automatisch updaten via GitHub (dagelijks, alleen door jou gesigneerde versies)";
            _updateEnable.Checked = true;
            _updateEnable.SetBounds(20, 224, 580, 22);
            _updateEnable.CheckedChanged += delegate { UpdateSummary(); };
            p.Controls.Add(_updateEnable);

            _summary.SetBounds(20, 250, 580, 158);

            p.Controls.Add(_installDir); p.Controls.Add(_browse);
            p.Controls.Add(_runAsUser); p.Controls.Add(_runAsSystem);
            p.Controls.Add(_taskUser); p.Controls.Add(_startNow);
            p.Controls.Add(_requireAck); p.Controls.Add(_summary);
            return p;
        }

        private Panel BuildResultPage()
        {
            Panel p = NewPage();
            _resultText.SetBounds(20, 12, 580, 60);
            p.Controls.Add(_resultText);
            SetupLogBox(_installLog, 20, 78, 580, 264);
            p.Controls.Add(_installLog);
            return p;
        }

        private static void SetupLogBox(TextBox t, int x, int y, int w, int h)
        {
            t.Multiline = true;
            t.ReadOnly = true;
            t.ScrollBars = ScrollBars.Vertical;
            t.WordWrap = true;
            t.BackColor = SystemColors.Window;
            t.Font = new Font("Consolas", 8.5f);
            t.SetBounds(x, y, w, h);
        }

        // ------------------------------------------------------------------ navigation

        private void ShowPage(int index)
        {
            _page = index;
            for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == index;
            switch (index)
            {
                case 0:
                    _title.Text = "Stap 1 van 3 - BenQ-scherm";
                    _subtitle.Text = "Netwerkinstellingen van het scherm";
                    _activeLog = null;
                    ActiveControl = _host;
                    break;
                case 1:
                    _title.Text = "Stap 2 van 3 - Test";
                    _subtitle.Text = "Controleer of het scherm uit en aan gaat via het netwerk";
                    _activeLog = _testLog;
                    break;
                case 2:
                    _title.Text = "Stap 3 van 3 - Installeren";
                    _subtitle.Text = "Kies waar en voor welke gebruiker BenQPower wordt geinstalleerd";
                    _activeLog = null;
                    // Suggest requireAck when both test commands were confirmed with "+".
                    _requireAck.Checked = _offOutcome == SendResult.Ack && _onOutcome == SendResult.Ack;
                    _adbEnable.Enabled = FindAdb() != null;
                    _adbEnable.Checked = _adbEnable.Enabled && (_adbOutcome == "ok" || _adbOutcome == "partial"
                        || (_adbOutcome == null && _baseConfig.AdbEnabled));
                    UpdateSummary();
                    break;
                case 3:
                    _title.Text = _installed ? "Installatie voltooid" : "Installatie mislukt";
                    _subtitle.Text = "BenQPower";
                    _activeLog = _installLog;
                    break;
            }
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            _back.Enabled = !_busy && _page > 0 && _page < 3;
            _cancel.Enabled = !_busy;
            _cancel.Text = _page == 3 ? "Sluiten" : "Annuleren";
            _next.Visible = _page < 3;
            _next.Text = _page == 2 ? "Installeren" : "Volgende >";

            bool testOk = IsOk(_offOutcome) && IsOk(_onOutcome);
            _confirm.Enabled = !_busy && testOk;
            if (!testOk) _confirm.Checked = false;

            if (_page == 1) _next.Enabled = !_busy && testOk && _confirm.Checked;
            else _next.Enabled = !_busy;

            _testConn.Enabled = _testOff.Enabled = _testOn.Enabled = _testAdb.Enabled = !_busy;
            _uninstall.Enabled = !_busy;
        }

        private static bool IsOk(SendResult? r)
        {
            // The test config has requireAck=false: a frame that was sent without
            // a reply also counts, the user confirms visually.
            return r.HasValue && (r.Value == SendResult.Ack || r.Value == SendResult.NoReply);
        }

        private void OnNext()
        {
            if (_busy) return;
            if (_page == 0)
            {
                string error = ValidateSettings();
                if (error != null)
                {
                    MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                ShowPage(1);
            }
            else if (_page == 1)
            {
                ShowPage(2);
            }
            else if (_page == 2)
            {
                RunInstall();
            }
        }

        private string ValidateSettings()
        {
            string host = _host.Text.Trim();
            if (host.Length == 0) return "Vul het IP-adres van het BenQ-scherm in.";
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip) && Uri.CheckHostName(host) != UriHostNameType.Dns)
                return "'" + host + "' is geen geldig IP-adres of hostnaam.";
            string id = _displayId.Text.Trim();
            if (id.Length == 1 && char.IsDigit(id[0])) { id = "0" + id; _displayId.Text = id; }
            if (id.Length != 2 || !char.IsDigit(id[0]) || !char.IsDigit(id[1]))
                return "Display ID moet uit twee cijfers bestaan, bijvoorbeeld 01.";
            return null;
        }

        // ------------------------------------------------------------------ config

        private Config CurrentConfig()
        {
            Config c = new Config();
            c.DisplayPort = _baseConfig.DisplayPort;
            c.OnValue = _baseConfig.OnValue;
            c.OffDelaySeconds = _baseConfig.OffDelaySeconds;
            c.OnDelaySeconds = _baseConfig.OnDelaySeconds;
            c.RetryCount = _baseConfig.RetryCount;
            c.RetryDelayMs = _baseConfig.RetryDelayMs;
            c.ConnectTimeoutMs = _baseConfig.ConnectTimeoutMs;
            c.ReplyTimeoutMs = _baseConfig.ReplyTimeoutMs;
            c.RequireAck = _baseConfig.RequireAck;
            c.SendStateOnStartup = _baseConfig.SendStateOnStartup;
            c.SendOffOnSuspend = _baseConfig.SendOffOnSuspend;
            c.InputDiagnostics = _baseConfig.InputDiagnostics;
            c.LogDirectory = _baseConfig.LogDirectory;
            c.LogMaxSizeKb = _baseConfig.LogMaxSizeKb;
            c.LogKeepFiles = _baseConfig.LogKeepFiles;
            c.UpdateEnabled = _updateEnable.Checked;
            c.UpdateManifestUrl = _baseConfig.UpdateManifestUrl;
            c.UpdateTimeOfDay = _baseConfig.UpdateTimeOfDay;
            c.UpdateCheckHours = _baseConfig.UpdateCheckHours;
            c.UpdateInitialDelayMinutes = _baseConfig.UpdateInitialDelayMinutes;
            c.AssetKey = _baseConfig.AssetKey;

            c.DisplayHost = _host.Text.Trim();
            c.DisplayPort = (int)_port.Value;
            c.DisplayId = _displayId.Text.Trim();
            c.OffValue = "000";
            c.InputDelayMs = _baseConfig.InputDelayMs;
            c.AdbEnabled = _baseConfig.AdbEnabled;
            c.AdbPath = _baseConfig.AdbPath;
            c.AdbPort = _baseConfig.AdbPort;
            c.AdbCheckMinutes = _baseConfig.AdbCheckMinutes;
            c.TimeZone = _baseConfig.TimeZone;
            c.Use24HourClock = _baseConfig.Use24HourClock;
            c.MaxClockDriftSeconds = _baseConfig.MaxClockDriftSeconds;
            c.DisablePackages = _baseConfig.DisablePackages;
            c.BootAnimation = _baseConfig.BootAnimation;
            c.BootLogo = _baseConfig.BootLogo;
            c.NoSignalApp = _baseConfig.NoSignalApp;
            c.NoSignalImage = _baseConfig.NoSignalImage;
            c.NoSignalText = _baseConfig.NoSignalText;
            c.IntroFrames = _baseConfig.IntroFrames;
            c.IntroDelayMs = _baseConfig.IntroDelayMs;
            // Meeting rooms: no start-up jingle unless a config explicitly wants it.
            c.BootSound = string.IsNullOrEmpty(_baseConfig.BootSound) ? "off" : _baseConfig.BootSound;
            c.InputValue = InputValues[Math.Max(0, _input.SelectedIndex)];
            return c;
        }

        private void LoadExisting()
        {
            _installDir.Text = DefaultInstallDir;
            _displayId.Text = "01";
            _host.Text = DefaultHost;

            // A config.json next to BenQPowerSetup.exe (e.g. on the USB stick) is
            // the template for every room and wins over an existing installation.
            string existing = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            if (!File.Exists(existing)) existing = Path.Combine(DefaultInstallDir, "config.json");
            if (File.Exists(existing))
            {
                try
                {
                    _baseConfig = Config.Load(existing);
                    if (!string.IsNullOrEmpty(_baseConfig.DisplayHost)) _host.Text = _baseConfig.DisplayHost;
                    _port.Value = Math.Max(1, Math.Min(65535, _baseConfig.DisplayPort));
                    _displayId.Text = _baseConfig.DisplayId;
                    int idx = Array.IndexOf(InputValues, _baseConfig.InputValue ?? "");
                    _input.SelectedIndex = idx >= 0 ? idx : 0;
                    _updateEnable.Checked = _baseConfig.UpdateEnabled;
                    // A stick template without a key keeps the key of the installed config.
                    string installedCfg = Path.Combine(DefaultInstallDir, "config.json");
                    if (string.IsNullOrEmpty(_baseConfig.AssetKey) && existing != installedCfg && File.Exists(installedCfg))
                    {
                        try { _baseConfig.AssetKey = Config.Load(installedCfg).AssetKey; }
                        catch (Exception ex) { Logger.Warn("Could not read assetKey from " + installedCfg + ": " + ex.Message); }
                    }
                    if (_baseConfig.OffValue != "000")
                        Logger.Warn("Existing offValue " + _baseConfig.OffValue + " is not supported over LAN; the wizard uses 000.");
                    Logger.Info("Loaded existing configuration " + existing);
                }
                catch (Exception ex)
                {
                    Logger.Warn("Existing configuration not usable: " + ex.Message);
                    _baseConfig = new Config();
                }
            }

            bool installed = false;
            try { installed = TaskInstaller.IsInstalled(); } catch { }
            _uninstall.Visible = installed;
        }

        /// <summary>Readable config.json in the same layout as config.sample.json.</summary>
        private static string ToJson(Config c)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\r\n");
            sb.Append("  \"displayHost\": ").Append(JsonString(c.DisplayHost)).Append(",\r\n");
            sb.Append("  \"displayPort\": ").Append(Num(c.DisplayPort)).Append(",\r\n");
            sb.Append("  \"displayId\": ").Append(JsonString(c.DisplayId)).Append(",\r\n\r\n");
            sb.Append("  \"onValue\": ").Append(JsonString(c.OnValue)).Append(",\r\n");
            sb.Append("  \"offValue\": ").Append(JsonString(c.OffValue)).Append(",\r\n");
            sb.Append("  \"inputValue\": ").Append(JsonString(c.InputValue ?? "")).Append(",\r\n");
            sb.Append("  \"inputDelayMs\": ").Append(Num(c.InputDelayMs)).Append(",\r\n\r\n");
            sb.Append("  \"offDelaySeconds\": ").Append(Num(c.OffDelaySeconds)).Append(",\r\n");
            sb.Append("  \"onDelaySeconds\": ").Append(Num(c.OnDelaySeconds)).Append(",\r\n\r\n");
            sb.Append("  \"retryCount\": ").Append(Num(c.RetryCount)).Append(",\r\n");
            sb.Append("  \"retryDelayMs\": ").Append(Num(c.RetryDelayMs)).Append(",\r\n");
            sb.Append("  \"connectTimeoutMs\": ").Append(Num(c.ConnectTimeoutMs)).Append(",\r\n");
            sb.Append("  \"replyTimeoutMs\": ").Append(Num(c.ReplyTimeoutMs)).Append(",\r\n");
            sb.Append("  \"requireAck\": ").Append(c.RequireAck ? "true" : "false").Append(",\r\n\r\n");
            sb.Append("  \"sendStateOnStartup\": ").Append(c.SendStateOnStartup ? "true" : "false").Append(",\r\n");
            sb.Append("  \"sendOffOnSuspend\": ").Append(c.SendOffOnSuspend ? "true" : "false").Append(",\r\n");
            sb.Append("  \"inputDiagnostics\": ").Append(c.InputDiagnostics ? "true" : "false").Append(",\r\n\r\n");
            sb.Append("  \"adbEnabled\": ").Append(c.AdbEnabled ? "true" : "false").Append(",\r\n");
            sb.Append("  \"adbPath\": ").Append(JsonString(c.AdbPath)).Append(",\r\n");
            sb.Append("  \"adbPort\": ").Append(Num(c.AdbPort)).Append(",\r\n");
            sb.Append("  \"adbCheckMinutes\": ").Append(Num(c.AdbCheckMinutes)).Append(",\r\n");
            sb.Append("  \"timeZone\": ").Append(JsonString(c.TimeZone)).Append(",\r\n");
            sb.Append("  \"use24HourClock\": ").Append(c.Use24HourClock ? "true" : "false").Append(",\r\n");
            sb.Append("  \"maxClockDriftSeconds\": ").Append(Num(c.MaxClockDriftSeconds)).Append(",\r\n");
            sb.Append("  \"disablePackages\": [");
            string[] pk = c.DisablePackages ?? new string[0];
            for (int i = 0; i < pk.Length; i++) sb.Append(i == 0 ? "" : ", ").Append(JsonString(pk[i]));
            sb.Append("],\r\n");
            sb.Append("  \"bootAnimation\": ").Append(JsonString(c.BootAnimation ?? "")).Append(",\r\n");
            sb.Append("  \"bootLogo\": ").Append(JsonString(c.BootLogo ?? "")).Append(",\r\n");
            sb.Append("  \"bootSound\": ").Append(JsonString(c.BootSound ?? "")).Append(",\r\n");
            sb.Append("  \"noSignalApp\": ").Append(JsonString(c.NoSignalApp ?? "")).Append(",\r\n");
            sb.Append("  \"noSignalImage\": ").Append(JsonString(c.NoSignalImage ?? "")).Append(",\r\n");
            sb.Append("  \"noSignalText\": ").Append(JsonString(c.NoSignalText ?? "No signal")).Append(",\r\n");
            sb.Append("  \"introFrames\": ").Append(JsonString(c.IntroFrames ?? "")).Append(",\r\n");
            sb.Append("  \"introDelayMs\": ").Append(Num(c.IntroDelayMs)).Append(",\r\n\r\n");
            sb.Append("  \"logDirectory\": ").Append(JsonString(c.LogDirectory)).Append(",\r\n");
            sb.Append("  \"logMaxSizeKb\": ").Append(Num(c.LogMaxSizeKb)).Append(",\r\n");
            sb.Append("  \"logKeepFiles\": ").Append(Num(c.LogKeepFiles)).Append(",\r\n\r\n");
            sb.Append("  \"updateEnabled\": ").Append(c.UpdateEnabled ? "true" : "false").Append(",\r\n");
            sb.Append("  \"updateManifestUrl\": ").Append(JsonString(c.UpdateManifestUrl ?? "")).Append(",\r\n");
            sb.Append("  \"updateTimeOfDay\": ").Append(JsonString(c.UpdateTimeOfDay ?? "")).Append(",\r\n");
            sb.Append("  \"updateCheckHours\": ").Append(Num(c.UpdateCheckHours)).Append(",\r\n");
            sb.Append("  \"updateInitialDelayMinutes\": ").Append(Num(c.UpdateInitialDelayMinutes)).Append(",\r\n");
            sb.Append("  \"assetKey\": ").Append(JsonString(c.AssetKey ?? "")).Append("\r\n");
            sb.Append("}\r\n");
            return sb.ToString();
        }

        private static string Num(int v)
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        private static string JsonString(string s)
        {
            if (s == null) return "null";
            StringBuilder sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                if (ch == '"') sb.Append("\\\"");
                else if (ch == '\\') sb.Append("\\\\");
                else if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        // ------------------------------------------------------------------ ADB

        /// <summary>
        /// Google's platform-tools are not embedded (they come with Google's own
        /// licence terms, and stay replaceable). The wizard looks for a
        /// "platform-tools" folder next to BenQPowerSetup.exe (e.g. on the USB
        /// stick) or in an existing installation.
        /// </summary>
        private string FindAdb()
        {
            string[] candidates = new string[]
            {
                Path.Combine(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "platform-tools"), "adb.exe"),
                Path.Combine(Path.Combine(_installDir.Text.Trim(), "platform-tools"), "adb.exe")
            };
            foreach (string c in candidates)
            {
                try { if (File.Exists(c)) return Path.GetFullPath(c); } catch { }
            }
            return null;
        }

        /// <summary>bootanimation.zip next to BenQPowerSetup.exe, or null.</summary>
        private static string FindBootAnimation()
        {
            return FindNextToSetup("bootanimation.zip");
        }

        /// <summary>bootlogo.jpg next to BenQPowerSetup.exe, or null.</summary>
        private static string FindBootLogo()
        {
            return FindNextToSetup("bootlogo.jpg");
        }

        /// <summary>nosignal.apk (no-signal overlay app) next to BenQPowerSetup.exe, or null.</summary>
        private static string FindNoSignalApp()
        {
            return FindNextToSetup("nosignal.apk");
        }

        /// <summary>intro.zip (power-on intro frames) next to BenQPowerSetup.exe, or null.</summary>
        private static string FindIntro()
        {
            return FindNextToSetup("intro.zip");
        }

        private static string FindNextToSetup(string name)
        {
            string p = Path.Combine(SourceDir, name);
            return File.Exists(p) ? p : null;
        }

        private static void CopyNextToExe(string source, string dir, string name)
        {
            if (source == null) return;
            string dst = Path.Combine(dir, name);
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                File.Copy(source, dst, true);
            Logger.Info("Copied " + name + " to " + dst);
        }

        private static string DescribeAdb(string r)
        {
            switch (r)
            {
                case null: return "niet getest";
                case "ok": return "OK";
                case "partial": return "deels gelukt, zie log";
                case "unauthorized": return "wacht op toestemming op het scherm";
                case "unreachable": return "scherm niet bereikbaar via ADB";
                case "noadb": return "adb.exe niet gevonden";
                default: return r;
            }
        }

        private void RunAdbSetup()
        {
            string error = ValidateSettings();
            if (error != null) { MessageBox.Show(this, error, Text); return; }
            string adb = FindAdb();
            if (adb == null)
            {
                MessageBox.Show(this, "De map 'platform-tools' (met adb.exe) staat niet naast BenQPowerSetup.exe.\r\n\r\n"
                    + "Download de Android SDK Platform-Tools voor Windows van Google en pak de map "
                    + "'platform-tools' uit naast de setup.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Config c = CurrentConfig();
            c.AdbEnabled = true;
            c.AdbPath = adb;
            string boot = FindBootAnimation();
            if (boot != null) c.BootAnimation = boot;
            string logo = FindBootLogo();
            if (logo != null) c.BootLogo = logo;
            string noSignal = FindNoSignalApp();
            if (noSignal != null) c.NoSignalApp = noSignal;
            string introZip = FindIntro();
            if (introZip != null) c.IntroFrames = introZip;
            SetResult(_adbResult, null, "Bezig... (eerste keer: bevestig de melding op het scherm)");
            RunBusy(delegate
            {
                string r = new DisplayMaintenance(c).RunOnce();
                Invoke((MethodInvoker)delegate
                {
                    _adbOutcome = r;
                    if (r == "unauthorized")
                    {
                        SetResult(_adbResult, false, "Kies op het scherm 'Always allow' + 'Allow' en klik nogmaals.");
                    }
                    else
                    {
                        SetResult(_adbResult, r == "ok", DescribeAdb(r));
                    }
                });
            });
        }

        /// <summary>Copies the platform-tools folder into the install folder.</summary>
        private static void CopyPlatformTools(string sourceAdb, string installDir)
        {
            string src = Path.GetDirectoryName(sourceAdb);
            string dst = Path.Combine(installDir, "platform-tools");
            if (string.Equals(Path.GetFullPath(src).TrimEnd('\\'), Path.GetFullPath(dst).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return;
            // A running adb server from the install folder would lock adb.exe.
            foreach (Process p in Process.GetProcessesByName("adb"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
                finally { p.Dispose(); }
            }
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src))
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            Logger.Info("Copied platform-tools to " + dst);
        }

        private static string DefaultTaskUser()
        {
            try
            {
                new NTAccount("Skype").Translate(typeof(SecurityIdentifier));
                return "Skype";
            }
            catch
            {
                return WindowsIdentity.GetCurrent().Name;
            }
        }

        private void UpdateSummary()
        {
            Config c = CurrentConfig();
            _summary.Text =
                "Samenvatting:\r\n" +
                "  Scherm:       " + c.DisplayHost + ":" + c.DisplayPort + "   (ID " + c.DisplayId + ")\r\n" +
                "  Uit-stand:    " + c.OffValue + (c.OffValue == "000" ? "  (monitor uit)" : "  (standby)") + "\r\n" +
                "  Kanaal aan:   " + (string.IsNullOrEmpty(c.InputValue) ? "niet wijzigen" : BenqClient.InputName(c.InputValue)) + "\r\n" +
                "  ADB-onderhoud: " + (_adbEnable.Checked ? "aan (" + DescribeAdb(_adbOutcome) + ")"
                    + (FindBootLogo() != null || FindBootAnimation() != null ? " + logo" : "")
                    + (FindNoSignalApp() != null ? " + no-signal" : "") + (FindIntro() != null ? " + intro" : "") + ", geluid uit" : "uit") + "\r\n" +
                "  Updates:      " + (c.UpdateEnabled ? "automatisch, " + (string.IsNullOrEmpty(c.UpdateTimeOfDay) ? "elke " + c.UpdateCheckHours + " uur" : "dagelijks om " + c.UpdateTimeOfDay) : "uit") + "\r\n" +
                "  Start:        " + (_runAsSystem.Checked ? "als SYSTEM bij opstarten" : "bij aanmelden van " + _taskUser.Text.Trim()) + "\r\n" +
                "  Test UIT:     " + Describe(_offOutcome) + "\r\n" +
                "  Test AAN:     " + Describe(_onOutcome) + "\r\n" +
                "  Logbestand:   " + c.ExpandedLogDirectory + "\\log.txt";
            _summary.Font = new Font("Consolas", 9f);
        }

        private static string Describe(SendResult? r)
        {
            if (!r.HasValue) return "niet uitgevoerd";
            switch (r.Value)
            {
                case SendResult.Ack: return "OK - bevestigd door het scherm (+)";
                case SendResult.NoReply: return "verzonden, geen antwoord van het scherm";
                case SendResult.Nak: return "GEWEIGERD door het scherm (-)";
                default: return "MISLUKT - geen verbinding";
            }
        }

        // ------------------------------------------------------------------ tests

        private void RunConnectionTest()
        {
            string error = ValidateSettings();
            if (error != null) { MessageBox.Show(this, error, Text); return; }
            Config c = CurrentConfig();
            SetResult(_connResult, null, "Bezig...");
            RunBusy(delegate
            {
                Logger.Info("Connection test to " + c.DisplayHost + ":" + c.DisplayPort);
                string msg;
                bool ok;
                using (TcpClient client = new TcpClient())
                {
                    try
                    {
                        IAsyncResult ar = client.BeginConnect(c.DisplayHost, c.DisplayPort, null, null);
                        ok = ar.AsyncWaitHandle.WaitOne(c.ConnectTimeoutMs);
                        if (ok)
                        {
                            client.EndConnect(ar);
                            msg = "Verbinding OK (poort " + c.DisplayPort + " open)";
                        }
                        else
                        {
                            msg = "Geen antwoord binnen " + c.ConnectTimeoutMs + " ms - controleer IP, netwerk en LAN control";
                        }
                    }
                    catch (SocketException ex)
                    {
                        ok = false;
                        msg = ex.SocketErrorCode == SocketError.ConnectionRefused
                            ? "Geweigerd: IP bereikbaar, poort " + c.DisplayPort + " dicht. Bekabeld LAN-IP? Scherm aan?"
                            : "Fout: " + ex.Message;
                    }
                }
                Logger.Info("Connection test: " + msg);
                Invoke((MethodInvoker)delegate { SetResult(_connResult, ok, msg); });
            });
        }

        private void RunPowerTest(bool on)
        {
            string error = ValidateSettings();
            if (error != null) { MessageBox.Show(this, error, Text); return; }
            Config c = CurrentConfig();
            c.RequireAck = false;
            Label target = on ? _onResult : _offResult;
            if (on) _onOutcome = null; else _offOutcome = null;
            SetResult(target, null, "Bezig...");
            RunBusy(delegate
            {
                string value = on ? c.OnValue : c.OffValue;
                string frame = BenqClient.BuildPowerFrame(c.DisplayId, value);
                BenqClient client = new BenqClient(c);
                SendResult r = client.SendOnce(frame, on ? "test on" : "test off", 1, 1);
                string text = Describe(r);
                bool inputOk = true;
                if (on && IsOk(r) && !string.IsNullOrEmpty(c.InputValue))
                {
                    SendResult ri = client.SendInput("test on");
                    inputOk = IsOk(ri);
                    text += inputOk
                        ? "; kanaal " + BenqClient.InputName(c.InputValue) + " OK"
                        : "; kanaal " + BenqClient.InputName(c.InputValue) + " MISLUKT";
                }
                Invoke((MethodInvoker)delegate
                {
                    if (on) _onOutcome = inputOk ? r : SendResult.Nak; else _offOutcome = r;
                    SetResult(target, IsOk(r) && inputOk, text);
                });
            });
        }

        private static void SetResult(Label l, bool? ok, string text)
        {
            if (!ok.HasValue)
            {
                l.ForeColor = SystemColors.ControlText;
                l.Text = text;
            }
            else
            {
                l.ForeColor = ok.Value ? Color.DarkGreen : Color.Firebrick;
                l.Text = (ok.Value ? "\u2714 " : "\u2716 ") + text;
            }
        }

        /// <summary>Runs work on a background thread with the buttons disabled.</summary>
        private void RunBusy(ThreadStart work)
        {
            _busy = true;
            UseWaitCursor = true;
            UpdateButtons();
            Thread t = new Thread(delegate()
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Logger.Error("Setup step failed", ex);
                }
                finally
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            _busy = false;
                            UseWaitCursor = false;
                            UpdateButtons();
                        });
                    }
                    catch { }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnLogLine(string line)
        {
            try
            {
                if (!IsHandleCreated || IsDisposed) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if (_activeLog != null) _activeLog.AppendText(line + "\r\n");
                });
            }
            catch { }
        }

        // ------------------------------------------------------------------ install

        private void RunInstall()
        {
            string dir = _installDir.Text.Trim();
            bool asSystem = _runAsSystem.Checked;
            string user = asSystem ? "SYSTEM" : _taskUser.Text.Trim();
            if (dir.Length == 0 || !Path.IsPathRooted(dir))
            {
                MessageBox.Show(this, "Kies een volledige installatiemap, bijvoorbeeld " + DefaultInstallDir + ".", Text);
                return;
            }
            if (user.Length == 0)
            {
                MessageBox.Show(this, "Vul de Windows-gebruiker in waarvoor de taak moet starten.", Text);
                return;
            }
            if (!asSystem)
            {
                try
                {
                    new NTAccount(user).Translate(typeof(SecurityIdentifier));
                }
                catch
                {
                    if (MessageBox.Show(this, "Gebruiker '" + user + "' is op deze pc niet gevonden. Toch doorgaan?",
                            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        return;
                }
            }

            Config c = CurrentConfig();
            c.RequireAck = _requireAck.Checked;
            bool startNow = _startNow.Checked;
            string adbSource = null;
            if (_adbEnable.Checked)
            {
                adbSource = FindAdb();
                c.AdbEnabled = adbSource != null;
                c.AdbPath = @"platform-tools\adb.exe";
                if (FindBootAnimation() != null) c.BootAnimation = "bootanimation.zip";
                if (FindBootLogo() != null) c.BootLogo = "bootlogo.jpg";
                if (FindNoSignalApp() != null) c.NoSignalApp = "nosignal.apk";
                if (FindIntro() != null) c.IntroFrames = "intro.zip";
            }
            else
            {
                c.AdbEnabled = false;
            }

            _installLog.Clear();
            _installed = false;
            ShowPage(3);
            _title.Text = "Bezig met installeren...";
            _resultText.Text = "Even geduld.";

            RunBusy(delegate
            {
                bool ok = Install(dir, user, c, startNow, adbSource);
                Invoke((MethodInvoker)delegate
                {
                    _installed = ok;
                    ShowPage(3);
                    _resultText.ForeColor = ok ? Color.DarkGreen : Color.Firebrick;
                    _resultText.Text = ok
                        ? "BenQPower is geinstalleerd in " + dir + ".\r\nDe taak start automatisch "
                          + (asSystem ? "bij het opstarten van Windows (als SYSTEM)" : "bij het aanmelden van '" + user + "'")
                          + ". Logbestand: " + c.ExpandedLogDirectory + "\\log.txt"
                        : "De installatie is niet gelukt. Zie de meldingen hieronder.";
                });
            });
        }

        // ------------------------------------------------------------------ USB update

        /// <summary>Folder with the update files: the USB stick in update mode, else the setup folder.</summary>
        private static string _sourceDir;

        private static string SourceDir
        {
            get { return _sourceDir ?? AppDomain.CurrentDomain.BaseDirectory; }
        }

        /// <summary>
        /// Silent update from a BenQUpdate stick (BenQPowerSetup.exe --update E:\).
        /// Keeps the task user and the room settings (displayHost, displayPort,
        /// displayId) of the existing installation; everything else comes from
        /// config.json on the stick when there is one. Files on the stick
        /// (nosignal.apk, intro.zip, bootanimation.zip, bootlogo.jpg) replace the
        /// installed ones. platform-tools is only taken from the stick when it is
        /// not installed yet. The result is written to the stick.
        /// </summary>
        public static int RunUnattendedUpdate(string sourceDir)
        {
            _sourceDir = sourceDir;
            Logger.Info("USB update from " + sourceDir);

            // The update task runs this setup from <install>\update.
            string dir = Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'));
            if (!File.Exists(Path.Combine(dir, "BenQPower.exe"))) dir = DefaultInstallDir;

            bool ok = false;
            string message;
            try
            {
                string user = TaskInstaller.GetTaskUser();
                string installedPath = Path.Combine(dir, "config.json");
                string stickPath = Path.Combine(sourceDir, "config.json");
                Config installed = File.Exists(installedPath) ? Config.Load(installedPath) : null;

                if (user == null || installed == null)
                {
                    message = "BenQPower is op deze pc nog niet (volledig) geinstalleerd in " + dir
                        + ". Installeer eenmalig met BenQPowerSetup.exe als administrator.";
                }
                else
                {
                    Config c = installed;
                    if (File.Exists(stickPath))
                    {
                        c = Config.Load(stickPath);
                        c.DisplayHost = installed.DisplayHost;
                        c.DisplayPort = installed.DisplayPort;
                        c.DisplayId = installed.DisplayId;
                        if (string.IsNullOrEmpty(c.AssetKey)) c.AssetKey = installed.AssetKey;
                        Logger.Info("Using config.json from the stick (room settings kept).");
                    }
                    c.AdbPath = @"platform-tools\adb.exe";
                    if (string.IsNullOrEmpty(c.BootSound)) c.BootSound = "off";

                    string adbSource = null;
                    if (c.AdbEnabled)
                    {
                        string inst = Path.Combine(Path.Combine(dir, "platform-tools"), "adb.exe");
                        string stick = Path.Combine(Path.Combine(sourceDir, "platform-tools"), "adb.exe");
                        adbSource = File.Exists(inst) ? inst : (File.Exists(stick) ? stick : null);
                        c.AdbEnabled = adbSource != null;
                        if (OnStickOrInstalled("bootanimation.zip", dir)) c.BootAnimation = "bootanimation.zip";
                        if (OnStickOrInstalled("bootlogo.jpg", dir)) c.BootLogo = "bootlogo.jpg";
                        if (OnStickOrInstalled("nosignal.apk", dir)) c.NoSignalApp = "nosignal.apk";
                        if (OnStickOrInstalled("intro.zip", dir)) c.IntroFrames = "intro.zip";
                    }

                    ok = Install(dir, user, c, true, adbSource);
                    message = ok
                        ? "BenQPower " + Assembly.GetExecutingAssembly().GetName().Version + " geinstalleerd in " + dir
                          + " (taak voor " + user + ").\r\nBijgewerkt van de stick: " + StickFiles(sourceDir)
                          + "\r\nHet scherm wordt binnen ongeveer een minuut via ADB bijgewerkt."
                        : "De installatie is niet gelukt; zie het log.";
                }
            }
            catch (Exception ex)
            {
                Logger.Error("USB update failed", ex);
                message = "Fout: " + ex.Message;
            }

            if (ok) UsbUpdate.WriteApplied(dir, UsbUpdate.Fingerprint(sourceDir));
            else TaskInstaller.Run(); // Make sure the (old) app runs again.
            UsbUpdate.WriteResult(sourceDir, ok, message);
            Logger.Info("USB update " + (ok ? "finished" : "FAILED") + ": " + message);
            return ok ? 0 : 1;
        }

        private static bool OnStickOrInstalled(string name, string dir)
        {
            return FindNextToSetup(name) != null || File.Exists(Path.Combine(dir, name));
        }

        private static string StickFiles(string root)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string name in UsbUpdate.UpdateFiles)
                if (File.Exists(Path.Combine(root, name))) sb.Append(sb.Length > 0 ? ", " : "").Append(name);
            return sb.ToString();
        }

        private static bool Install(string dir, string user, Config c, bool startNow, string adbSource)
        {
            Logger.Info("Installing to " + dir + " for user " + user);
            try
            {
                if (TaskInstaller.IsInstalled())
                {
                    Logger.Info("Stopping the existing BenQPower task.");
                    TaskInstaller.Stop();
                }
                string exePath = Path.Combine(dir, "BenQPower.exe");
                KillRunning(exePath);

                Directory.CreateDirectory(dir);
                ExtractPayload(exePath);
                Logger.Info("Copied BenQPower.exe to " + exePath);
                if (c.AdbEnabled && adbSource != null) CopyPlatformTools(adbSource, dir);
                if (c.AdbEnabled && c.BootAnimation == "bootanimation.zip")
                    CopyNextToExe(FindBootAnimation(), dir, "bootanimation.zip");
                if (c.AdbEnabled && c.BootLogo == "bootlogo.jpg")
                    CopyNextToExe(FindBootLogo(), dir, "bootlogo.jpg");
                if (c.AdbEnabled && c.NoSignalApp == "nosignal.apk")
                    CopyNextToExe(FindNoSignalApp(), dir, "nosignal.apk");
                if (c.AdbEnabled && c.IntroFrames == "intro.zip")
                    CopyNextToExe(FindIntro(), dir, "intro.zip");

                string cfgPath = Path.Combine(dir, "config.json");
                File.WriteAllText(cfgPath, ToJson(c), new UTF8Encoding(false));
                Config.Load(cfgPath); // Validate what was written.
                Logger.Info("Wrote " + cfgPath);

                int rc = TaskInstaller.Install(exePath, user, null);
                if (rc != 0) return false;

                // Meeting rooms use the Yealink speakers: mute the display itself.
                Logger.Info("Setting display volume to 0.");
                try { new BenqClient(c).SendVolume(0, "install"); }
                catch (Exception ex) { Logger.Warn("Could not set display volume: " + ex.Message); }

                if (startNow)
                {
                    if (TaskInstaller.Run() == 0) Logger.Info("Task started.");
                    else Logger.Warn("Task could not be started now; it starts at the next log on of " + user + ".");
                }
                Logger.Info("Installation finished.");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("Installation failed", ex);
                return false;
            }
        }

        /// <summary>
        /// BenQPower.exe is embedded in BenQPowerSetup.exe as a resource. If the
        /// setup was built without it, a BenQPower.exe next to the setup is used.
        /// </summary>
        private static void ExtractPayload(string target)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BenQPower.exe"))
            {
                if (s != null)
                {
                    // The old exe may stay locked for a moment after it was stopped.
                    for (int attempt = 1; ; attempt++)
                    {
                        try
                        {
                            using (FileStream f = new FileStream(target, FileMode.Create, FileAccess.Write))
                                s.CopyTo(f);
                            return;
                        }
                        catch (IOException)
                        {
                            if (attempt >= 10) throw;
                            Thread.Sleep(1000);
                            s.Position = 0;
                        }
                    }
                }
            }
            string side = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BenQPower.exe");
            if (!File.Exists(side))
                throw new FileNotFoundException("BenQPower.exe is not embedded in the setup and not found next to it: " + side);
            if (!string.Equals(Path.GetFullPath(side), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(side, target, true);
        }

        private static void KillRunning(string exePath)
        {
            foreach (Process p in Process.GetProcessesByName("BenQPower"))
            {
                try
                {
                    string path = p.MainModule.FileName;
                    if (string.Equals(path, exePath, StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Info("Stopping running BenQPower.exe (pid " + p.Id + ").");
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("Could not inspect/stop process " + p.Id + ": " + ex.Message);
                }
                finally
                {
                    p.Dispose();
                }
            }
        }

        private void OnUninstall()
        {
            string dir = _installDir.Text.Trim();
            if (MessageBox.Show(this,
                    "De geplande taak 'BenQPower' wordt verwijderd en BenQPower.exe en config.json worden verwijderd uit:\r\n\r\n"
                    + dir + "\r\n\r\nDe logbestanden blijven bewaard. Doorgaan?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            _installLog.Clear();
            ShowPage(3);
            _title.Text = "Bezig met verwijderen...";
            RunBusy(delegate
            {
                bool ok = TaskInstaller.Uninstall() == 0;
                string exePath = Path.Combine(dir, "BenQPower.exe");
                KillRunning(exePath);
                foreach (string f in new string[] { exePath, Path.Combine(dir, "config.json") })
                {
                    try
                    {
                        if (File.Exists(f)) { File.Delete(f); Logger.Info("Deleted " + f); }
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        Logger.Warn("Could not delete " + f + ": " + ex.Message);
                    }
                }
                try
                {
                    if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
                }
                catch { }
                Invoke((MethodInvoker)delegate
                {
                    _title.Text = ok ? "BenQPower verwijderd" : "Verwijderen deels mislukt";
                    _resultText.ForeColor = ok ? Color.DarkGreen : Color.Firebrick;
                    _resultText.Text = ok ? "BenQPower is verwijderd." : "Niet alles kon worden verwijderd. Zie de meldingen hieronder.";
                });
            });
        }
    }
}
