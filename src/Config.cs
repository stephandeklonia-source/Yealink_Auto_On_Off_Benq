using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace BenQPower
{
    /// <summary>
    /// Runtime configuration, loaded from config.json.
    /// Written for C# 5 (csc v4.0.30319): no auto-property initializers,
    /// no string interpolation, no null-conditional operators.
    /// </summary>
    [DataContract]
    public sealed class Config
    {
        /// <summary>IP address or host name of the BenQ display. Required.</summary>
        [DataMember(Name = "displayHost")]
        public string DisplayHost;

        /// <summary>TCP port for RS232-over-LAN control. UNVERIFIED for RM5501K (4660 on RE/BH series).</summary>
        [DataMember(Name = "displayPort")]
        public int DisplayPort;

        /// <summary>Two-digit display ID ("01".."99"). UNVERIFIED: check the ID set in the OSD.</summary>
        [DataMember(Name = "displayId")]
        public string DisplayId;

        /// <summary>Power value sent for "on". Default "001".</summary>
        [DataMember(Name = "onValue")]
        public string OnValue;

        /// <summary>Power value sent for "off": "000" (monitor off, network stays up) or "002" (standby).</summary>
        [DataMember(Name = "offValue")]
        public string OffValue;

        /// <summary>
        /// Video source selected after every successful "on" (command 0x22):
        /// "001" HDMI1, "002" HDMI2, "021" HDMI3, "022" HDMI4, "101" Android, "102" OPS, "000" VGA.
        /// Empty = leave the input as it is.
        /// </summary>
        [DataMember(Name = "inputValue")]
        public string InputValue;

        /// <summary>Pause between the "on" command and the input command, in milliseconds.</summary>
        [DataMember(Name = "inputDelayMs")]
        public int InputDelayMs;

        /// <summary>Periodic display maintenance over ADB (clock, time zone, 24h, disabled apps).</summary>
        [DataMember(Name = "adbEnabled")]
        public bool AdbEnabled;

        /// <summary>Path to adb.exe; relative paths are resolved against the folder of BenQPower.exe.</summary>
        [DataMember(Name = "adbPath")]
        public string AdbPath;

        /// <summary>ADB TCP port on the display (5555).</summary>
        [DataMember(Name = "adbPort")]
        public int AdbPort;

        /// <summary>Minutes between maintenance runs. The first run is shortly after start.</summary>
        [DataMember(Name = "adbCheckMinutes")]
        public int AdbCheckMinutes;

        /// <summary>Olson time zone for the display, e.g. "Europe/Amsterdam". Empty = do not touch.</summary>
        [DataMember(Name = "timeZone")]
        public string TimeZone;

        /// <summary>Force the 24-hour clock on the display.</summary>
        [DataMember(Name = "use24HourClock")]
        public bool Use24HourClock;

        /// <summary>The display clock is set when it differs more than this from the PC clock.</summary>
        [DataMember(Name = "maxClockDriftSeconds")]
        public int MaxClockDriftSeconds;

        /// <summary>Android packages that must stay disabled (screen sharing apps).</summary>
        [DataMember(Name = "disablePackages")]
        public string[] DisablePackages;

        /// <summary>
        /// Android boot animation (stored zip) to keep on the display, relative to the exe folder.
        /// Empty = leave the display's animation alone.
        /// </summary>
        [DataMember(Name = "bootAnimation")]
        public string BootAnimation;

        /// <summary>
        /// First boot logo, shown by the MStar boot loader before Android
        /// (/tvconfig/boot0.jpg): a 1920x1080 baseline JPEG, relative to the exe folder.
        /// Empty = leave it alone.
        /// </summary>
        [DataMember(Name = "bootLogo")]
        public string BootLogo;

        /// <summary>Start-up jingle (/tvconfig/boot.ini MUSIC_ON): "off", "on" or "" (leave it).</summary>
        [DataMember(Name = "bootSound")]
        public string BootSound;

        /// <summary>
        /// No-signal overlay app (nosignal.apk, relative to the exe folder): shows a
        /// background with a balloon while the HDMI input has no signal. Empty = not installed.
        /// </summary>
        [DataMember(Name = "noSignalApp")]
        public string NoSignalApp;

        /// <summary>Background JPEG for the no-signal overlay. Empty = the bootLogo image.</summary>
        [DataMember(Name = "noSignalImage")]
        public string NoSignalImage;

        /// <summary>No-signal text, white in the top right corner.</summary>
        [DataMember(Name = "noSignalText")]
        public string NoSignalText;

        /// <summary>
        /// Power-on intro: frame zip made from an MP4 with tools\mp4-to-frames.cmd
        /// (relative to the exe folder). Played by the no-signal app just before the
        /// display is switched on; its last frame is the no-signal background. Empty = no intro.
        /// </summary>
        [DataMember(Name = "introFrames")]
        public string IntroFrames;

        /// <summary>How long the intro holds its first frame while the backlight comes on.</summary>
        [DataMember(Name = "introDelayMs")]
        public int IntroDelayMs;

        /// <summary>Delay before "off" is sent; an "on" within this window cancels it (motion sensor flapping).</summary>
        [DataMember(Name = "offDelaySeconds")]
        public int OffDelaySeconds;

        /// <summary>Delay before "on" is sent. Normally 0.</summary>
        [DataMember(Name = "onDelaySeconds")]
        public int OnDelaySeconds;

        /// <summary>Number of attempts per command (connect + send + read reply).</summary>
        [DataMember(Name = "retryCount")]
        public int RetryCount;

        /// <summary>Delay between attempts, in milliseconds.</summary>
        [DataMember(Name = "retryDelayMs")]
        public int RetryDelayMs;

        /// <summary>TCP connect timeout, in milliseconds.</summary>
        [DataMember(Name = "connectTimeoutMs")]
        public int ConnectTimeoutMs;

        /// <summary>Timeout waiting for the "+"/"-" reply, in milliseconds.</summary>
        [DataMember(Name = "replyTimeoutMs")]
        public int ReplyTimeoutMs;

        /// <summary>
        /// If true, a missing reply counts as a failed attempt (and is retried).
        /// If false, a successful TCP send without a reply is accepted.
        /// Set to true once you have verified that the RM5501K actually replies.
        /// </summary>
        [DataMember(Name = "requireAck")]
        public bool RequireAck;

        /// <summary>Send the current display state once at startup.</summary>
        [DataMember(Name = "sendStateOnStartup")]
        public bool SendStateOnStartup;

        /// <summary>On system suspend, send "off" immediately (single fast attempt) instead of waiting for the debounce.</summary>
        [DataMember(Name = "sendOffOnSuspend")]
        public bool SendOffOnSuspend;

        /// <summary>Diagnostics: log every burst of input (touch, mouse, keyboard, injected).</summary>
        [DataMember(Name = "inputDiagnostics")]
        public bool InputDiagnostics;

        /// <summary>Log directory. Environment variables are expanded. Default %ProgramData%\BenQPower.</summary>
        [DataMember(Name = "logDirectory")]
        public string LogDirectory;

        /// <summary>Maximum size of log.txt before rotation, in KB.</summary>
        [DataMember(Name = "logMaxSizeKb")]
        public int LogMaxSizeKb;

        /// <summary>Number of rotated log files to keep (log.1.txt .. log.N.txt).</summary>
        [DataMember(Name = "logKeepFiles")]
        public int LogKeepFiles;

        /// <summary>Enable the daily self-update check (default true; also needs a public key in UpdateKey.cs).</summary>
        [DataMember(Name = "updateEnabled")]
        public bool UpdateEnabled;

        /// <summary>HTTPS URL of the signed update.json; update.json.sig must sit next to it.</summary>
        [DataMember(Name = "updateManifestUrl")]
        public string UpdateManifestUrl;

        /// <summary>
        /// Local time of the daily update check, "HH:mm" (e.g. "22:30", outside
        /// meeting hours). Empty = use updateCheckHours/updateInitialDelayMinutes.
        /// </summary>
        [DataMember(Name = "updateTimeOfDay")]
        public string UpdateTimeOfDay;

        /// <summary>Parsed UpdateTimeOfDay, or null when the interval mode is used.</summary>
        [IgnoreDataMember]
        public TimeSpan? UpdateTime;

        /// <summary>Hours between update checks (1..720), used when updateTimeOfDay is empty.</summary>
        [DataMember(Name = "updateCheckHours")]
        public int UpdateCheckHours;

        /// <summary>Minutes after startup before the first update check (1..1440).</summary>
        [DataMember(Name = "updateInitialDelayMinutes")]
        public int UpdateInitialDelayMinutes;

        /// <summary>
        /// Key for the encrypted display files in an online update (AES-256,
        /// base64, from BenQPower.exe --keygen-asset). Kept only in config.json,
        /// never in the exe or the repository, so the files on GitHub are useless
        /// without it. Empty: encrypted display files are skipped.
        /// </summary>
        [DataMember(Name = "assetKey")]
        public string AssetKey;

        /// <summary>The decoded AssetKey (32 bytes), or null when it is not set.</summary>
        public byte[] AssetKeyBytes
        {
            get { return string.IsNullOrEmpty(AssetKey) ? null : Convert.FromBase64String(AssetKey); }
        }

        /// <summary>Path the configuration was loaded from (not serialized).</summary>
        [IgnoreDataMember]
        public string SourcePath;

        /// <summary>
        /// Default locations searched when no explicit --config path is given:
        /// 1. config.json next to the executable
        /// 2. %ProgramData%\BenQPower\config.json
        /// </summary>
        public static string[] DefaultPaths()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            return new string[]
            {
                Path.Combine(exeDir, "config.json"),
                Path.Combine(Path.Combine(programData, "BenQPower"), "config.json")
            };
        }

        /// <summary>Loads and validates the configuration. Throws on any error.</summary>
        public static Config Load(string explicitPath)
        {
            string path = null;
            if (!string.IsNullOrEmpty(explicitPath))
            {
                path = Path.GetFullPath(explicitPath);
                if (!File.Exists(path))
                    throw new FileNotFoundException("Config file not found: " + path);
            }
            else
            {
                foreach (string candidate in DefaultPaths())
                {
                    if (File.Exists(candidate)) { path = candidate; break; }
                }
                if (path == null)
                    throw new FileNotFoundException("No config.json found. Searched: " + string.Join("; ", DefaultPaths()));
            }

            Config cfg;
            byte[] bytes = File.ReadAllBytes(path);
            // Strip a UTF-8 BOM if present; Notepad likes to add one.
            int offset = (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ? 3 : 0;
            using (MemoryStream ms = new MemoryStream(bytes, offset, bytes.Length - offset))
            {
                DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(Config));
                try
                {
                    cfg = (Config)ser.ReadObject(ms);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException("Invalid JSON in " + path + ": " + ex.Message, ex);
                }
            }
            if (cfg == null)
                throw new InvalidDataException("Empty config: " + path);

            cfg.SourcePath = path;
            cfg.Validate();
            return cfg;
        }

        public Config()
        {
            SetDefaults();
        }

        /// <summary>
        /// DataContractJsonSerializer does not run constructors or field
        /// initializers. This callback runs before the JSON values are applied,
        /// so any field missing from config.json keeps its default.
        /// </summary>
        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            SetDefaults();
        }

        private void SetDefaults()
        {
            DisplayHost = null;
            DisplayPort = 4660;
            DisplayId = "01";
            OnValue = "001";
            OffValue = "000";
            InputValue = "";
            InputDelayMs = 1500;
            AdbEnabled = false;
            AdbPath = @"platform-tools\adb.exe";
            AdbPort = 5555;
            AdbCheckMinutes = 30;
            TimeZone = "Europe/Amsterdam";
            Use24HourClock = true;
            MaxClockDriftSeconds = 60;
            DisablePackages = DefaultDisablePackages();
            BootAnimation = "";
            BootLogo = "";
            BootSound = "";
            NoSignalApp = "";
            NoSignalImage = "";
            NoSignalText = "No signal";
            IntroFrames = "";
            IntroDelayMs = 1000;
            OffDelaySeconds = 10;
            OnDelaySeconds = 0;
            RetryCount = 6;
            RetryDelayMs = 3000;
            ConnectTimeoutMs = 3000;
            ReplyTimeoutMs = 2000;
            RequireAck = false;
            SendStateOnStartup = true;
            SendOffOnSuspend = true;
            LogDirectory = @"%ProgramData%\BenQPower";
            LogMaxSizeKb = 1024;
            LogKeepFiles = 5;
            // On by default: a config.json without "updateEnabled" (e.g. from 0.1.x)
            // picks up signed updates. Without a key in UpdateKey.cs it only logs a warning.
            UpdateEnabled = true;
            UpdateManifestUrl = "https://github.com/stephandeklonia-source/Yealink_Auto_On_Off_Benq/releases/latest/download/update.json";
            UpdateTimeOfDay = "22:30";
            UpdateCheckHours = 24;
            UpdateInitialDelayMinutes = 5;
            AssetKey = "";
        }

        private void Validate()
        {
            if (string.IsNullOrEmpty(DisplayHost))
                throw new InvalidDataException("displayHost is required in " + SourcePath);
            if (DisplayPort < 1 || DisplayPort > 65535)
                throw new InvalidDataException("displayPort out of range: " + DisplayPort);
            if (DisplayId == null || DisplayId.Length != 2 || !char.IsDigit(DisplayId[0]) || !char.IsDigit(DisplayId[1]))
                throw new InvalidDataException("displayId must be exactly two digits, e.g. \"01\": " + DisplayId);
            if (string.IsNullOrEmpty(OnValue) || string.IsNullOrEmpty(OffValue))
                throw new InvalidDataException("onValue/offValue must not be empty");
            if (RetryCount < 1) RetryCount = 1;
            if (RetryDelayMs < 0) RetryDelayMs = 0;
            if (ConnectTimeoutMs < 100) ConnectTimeoutMs = 100;
            if (ReplyTimeoutMs < 100) ReplyTimeoutMs = 100;
            if (LogMaxSizeKb < 16) LogMaxSizeKb = 16;
            if (LogKeepFiles < 1) LogKeepFiles = 1;
            if (string.IsNullOrEmpty(LogDirectory)) LogDirectory = @"%ProgramData%\BenQPower";
            if (OffDelaySeconds < 0) OffDelaySeconds = 0;
            if (OnDelaySeconds < 0) OnDelaySeconds = 0;
            UpdateCheckHours = Math.Max(1, Math.Min(720, UpdateCheckHours));
            UpdateInitialDelayMinutes = Math.Max(1, Math.Min(1440, UpdateInitialDelayMinutes));
            AssetKey = (AssetKey ?? "").Trim();
            if (AssetKey.Length > 0)
            {
                byte[] k;
                try { k = Convert.FromBase64String(AssetKey); }
                catch (FormatException) { k = null; }
                if (k == null || k.Length != 32)
                    throw new InvalidDataException("assetKey must be a base64 AES-256 key (32 bytes), as printed by --keygen-asset.");
            }
            UpdateTime = null;
            if (!string.IsNullOrEmpty(UpdateTimeOfDay))
            {
                TimeSpan t;
                if (!TimeSpan.TryParseExact(UpdateTimeOfDay, @"hh\:mm", CultureInfo.InvariantCulture, out t))
                    throw new InvalidDataException("updateTimeOfDay must be \"HH:mm\" (24-hour), e.g. \"22:30\": " + UpdateTimeOfDay);
                UpdateTime = t;
            }
            CheckValue("onValue", OnValue);
            CheckValue("offValue", OffValue);
            if (InputValue == null) InputValue = "";
            InputValue = InputValue.Trim();
            if (InputValue.Length > 0) CheckValue("inputValue", InputValue);
            if (InputDelayMs < 0) InputDelayMs = 0;
            if (string.IsNullOrEmpty(AdbPath)) AdbPath = @"platform-tools\adb.exe";
            if (AdbPort < 1 || AdbPort > 65535) AdbPort = 5555;
            if (AdbCheckMinutes < 1) AdbCheckMinutes = 1;
            if (MaxClockDriftSeconds < 5) MaxClockDriftSeconds = 5;
            if (TimeZone == null) TimeZone = "";
            TimeZone = TimeZone.Trim();
            foreach (char ch in TimeZone)
            {
                if (!(char.IsLetterOrDigit(ch) || ch == '/' || ch == '_' || ch == '-' || ch == '+'))
                    throw new InvalidDataException("timeZone contains an invalid character: " + TimeZone);
            }
            if (BootAnimation == null) BootAnimation = "";
            BootAnimation = BootAnimation.Trim();
            BootLogo = (BootLogo ?? "").Trim();
            BootSound = (BootSound ?? "").Trim().ToLowerInvariant();
            if (BootSound != "" && BootSound != "on" && BootSound != "off")
                throw new InvalidDataException("bootSound must be \"on\", \"off\" or \"\": " + BootSound);
            NoSignalApp = (NoSignalApp ?? "").Trim();
            NoSignalImage = (NoSignalImage ?? "").Trim();
            NoSignalText = (NoSignalText ?? "").Trim();
            if (NoSignalText.Length == 0) NoSignalText = "No signal";
            IntroFrames = (IntroFrames ?? "").Trim();
            if (IntroDelayMs < 0) IntroDelayMs = 0;
            if (IntroDelayMs > 10000) IntroDelayMs = 10000;
            foreach (char ch in NoSignalText)
            {
                // Passed to "am startservice --es" inside single quotes.
                if (ch == '\'' || ch == '\\' || ch < ' ')
                    throw new InvalidDataException("noSignalText must not contain quotes, backslashes or control characters.");
            }
            if (DisablePackages == null) DisablePackages = new string[0];
            foreach (string p in DisablePackages)
            {
                if (string.IsNullOrEmpty(p)) continue;
                foreach (char ch in p)
                {
                    // "package" or "package/.Component" (one slash, no shell characters).
                    if (!(char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '/'))
                        throw new InvalidDataException("disablePackages contains an invalid package name: " + p);
                }
                int slash = p.IndexOf('/');
                if (slash == 0 || (slash > 0 && (p.IndexOf('/', slash + 1) >= 0 || slash == p.Length - 1)))
                    throw new InvalidDataException("disablePackages contains an invalid component name: " + p);
            }
        }

        private static void CheckValue(string name, string value)
        {
            if (value == null || value.Length != 3)
                throw new InvalidDataException(name + " must be exactly three characters, e.g. \"001\": " + value);
        }

        /// <summary>
        /// The screen-sharing suite on the RM5501K (EShare = InstaQShare, EAirPlay,
        /// EDLNA), and EZWrite's boot receiver, which opens the whiteboard app
        /// instead of HDMI after every power-up.
        /// </summary>
        public static string[] DefaultDisablePackages()
        {
            return new string[] { "com.ecloud.eshare.server", "com.ecloud.eairplay", "com.ecloud.emedia",
                "com.benq.ifp.ezwrite_lite/.service.BootReceiver" };
        }

        /// <summary>adb.exe with relative paths resolved against the folder of the running exe.</summary>
        public string ResolvedAdbPath
        {
            get
            {
                string p = Environment.ExpandEnvironmentVariables(AdbPath ?? "");
                if (!Path.IsPathRooted(p)) p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, p);
                return p;
            }
        }

        /// <summary>Boot animation zip with relative paths resolved against the exe folder, or null.</summary>
        public string ResolvedBootAnimation
        {
            get { return Resolve(BootAnimation); }
        }

        /// <summary>Boot logo JPEG with relative paths resolved against the exe folder, or null.</summary>
        public string ResolvedBootLogo
        {
            get { return Resolve(BootLogo); }
        }

        /// <summary>No-signal overlay APK resolved against the exe folder, or null.</summary>
        public string ResolvedNoSignalApp
        {
            get { return Resolve(NoSignalApp); }
        }

        /// <summary>Intro frame zip resolved against the exe folder, or null.</summary>
        public string ResolvedIntroFrames
        {
            get { return Resolve(IntroFrames); }
        }

        /// <summary>True when the power-on intro should be started before "on".</summary>
        public bool IntroEnabled
        {
            get { return AdbEnabled && NoSignalApp.Length > 0 && IntroFrames.Length > 0; }
        }

        /// <summary>Background for the overlay: noSignalImage, else bootLogo, or null.</summary>
        public string ResolvedNoSignalImage
        {
            get { return Resolve(NoSignalImage.Length > 0 ? NoSignalImage : BootLogo); }
        }

        /// <summary>
        /// For the background app: an empty bootAnimation, bootLogo, noSignalApp or
        /// introFrames uses the file with the standard name next to the exe when it
        /// is there. Such a file is placed by the setup, the USB stick or a signed
        /// online update, so a display file shipped later is picked up without
        /// editing config.json. Has an effect only with adbEnabled.
        /// Returns the names that were filled in.
        /// </summary>
        public string[] UseDisplayFilesNextToExe()
        {
            System.Collections.Generic.List<string> used = new System.Collections.Generic.List<string>();
            BootAnimation = FillFromExeFolder(BootAnimation, "bootanimation.zip", used);
            BootLogo = FillFromExeFolder(BootLogo, "bootlogo.jpg", used);
            NoSignalApp = FillFromExeFolder(NoSignalApp, "nosignal.apk", used);
            IntroFrames = FillFromExeFolder(IntroFrames, "intro.zip", used);
            return used.ToArray();
        }

        private static string FillFromExeFolder(string value, string name, System.Collections.Generic.List<string> used)
        {
            if (!string.IsNullOrEmpty(value)) return value;
            if (!File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name))) return value;
            used.Add(name);
            return name;
        }

        private static string Resolve(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string p = Environment.ExpandEnvironmentVariables(path);
            if (!Path.IsPathRooted(p)) p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, p);
            return p;
        }

        public string ExpandedLogDirectory
        {
            get { return Environment.ExpandEnvironmentVariables(LogDirectory); }
        }

        public override string ToString()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("host=").Append(DisplayHost).Append(':').Append(DisplayPort);
            sb.Append(" id=").Append(DisplayId);
            sb.Append(" on=").Append(OnValue).Append(" off=").Append(OffValue);
            sb.Append(" input=").Append(InputValue.Length > 0 ? InputValue + " (+" + InputDelayMs + "ms)" : "unchanged");
            sb.Append(" offDelay=").Append(OffDelaySeconds).Append("s onDelay=").Append(OnDelaySeconds).Append('s');
            sb.Append(" retries=").Append(RetryCount).Append('x').Append(RetryDelayMs).Append("ms");
            sb.Append(" connectTimeout=").Append(ConnectTimeoutMs).Append("ms replyTimeout=").Append(ReplyTimeoutMs).Append("ms");
            sb.Append(" requireAck=").Append(RequireAck);
            sb.Append(" sendStateOnStartup=").Append(SendStateOnStartup);
            sb.Append(" sendOffOnSuspend=").Append(SendOffOnSuspend);
            if (InputDiagnostics) sb.Append(" inputDiagnostics=on");
            sb.Append(" adb=").Append(AdbEnabled ? "every " + AdbCheckMinutes + "min tz=" + TimeZone + " 24h=" + Use24HourClock
                + " disable=" + string.Join(",", DisablePackages ?? new string[0])
                + " bootAnimation=" + (string.IsNullOrEmpty(BootAnimation) ? "unchanged" : BootAnimation)
                + " bootLogo=" + (string.IsNullOrEmpty(BootLogo) ? "unchanged" : BootLogo)
                + " bootSound=" + (BootSound.Length == 0 ? "unchanged" : BootSound)
                + " noSignalApp=" + (NoSignalApp.Length == 0 ? "off" : NoSignalApp)
                + " intro=" + (IntroFrames.Length == 0 ? "off" : IntroFrames + " (+" + IntroDelayMs + "ms)") : "off");
            sb.Append(" updateEnabled=").Append(UpdateEnabled);
            if (UpdateEnabled)
            {
                if (UpdateTime.HasValue) sb.Append(" updateAt=").Append(UpdateTimeOfDay);
                else sb.Append(" updateEvery=").Append(UpdateCheckHours).Append('h');
                sb.Append(" assetKey=").Append(AssetKey.Length > 0 ? "set" : "none"); // Never log the key itself.
            }
            return sb.ToString();
        }
    }
}
