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

        /// <summary>Log directory. Environment variables are expanded. Default %ProgramData%\BenQPower.</summary>
        [DataMember(Name = "logDirectory")]
        public string LogDirectory;

        /// <summary>Maximum size of log.txt before rotation, in KB.</summary>
        [DataMember(Name = "logMaxSizeKb")]
        public int LogMaxSizeKb;

        /// <summary>Number of rotated log files to keep (log.1.txt .. log.N.txt).</summary>
        [DataMember(Name = "logKeepFiles")]
        public int LogKeepFiles;

        /// <summary>Enable the periodic self-update check (also needs a public key in UpdateKey.cs).</summary>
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
            UpdateEnabled = false;
            UpdateManifestUrl = "https://github.com/stephandeklonia-source/Yealink_Auto_On_Off_Benq/releases/latest/download/update.json";
            UpdateTimeOfDay = "22:30";
            UpdateCheckHours = 24;
            UpdateInitialDelayMinutes = 5;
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
        }

        private static void CheckValue(string name, string value)
        {
            if (value == null || value.Length != 3)
                throw new InvalidDataException(name + " must be exactly three characters, e.g. \"001\": " + value);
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
            sb.Append(" offDelay=").Append(OffDelaySeconds).Append("s onDelay=").Append(OnDelaySeconds).Append('s');
            sb.Append(" retries=").Append(RetryCount).Append('x').Append(RetryDelayMs).Append("ms");
            sb.Append(" connectTimeout=").Append(ConnectTimeoutMs).Append("ms replyTimeout=").Append(ReplyTimeoutMs).Append("ms");
            sb.Append(" requireAck=").Append(RequireAck);
            sb.Append(" sendStateOnStartup=").Append(SendStateOnStartup);
            sb.Append(" sendOffOnSuspend=").Append(SendOffOnSuspend);
            sb.Append(" updateEnabled=").Append(UpdateEnabled);
            if (UpdateEnabled)
            {
                if (UpdateTime.HasValue) sb.Append(" updateAt=").Append(UpdateTimeOfDay);
                else sb.Append(" updateEvery=").Append(UpdateCheckHours).Append('h');
            }
            return sb.ToString();
        }
    }
}
