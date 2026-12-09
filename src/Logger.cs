using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace BenQPower
{
    /// <summary>
    /// Thread-safe file logger with size-based rotation.
    /// log.txt -> log.1.txt -> log.2.txt ... log.N.txt (oldest is deleted).
    /// Optionally mirrors lines to the console (used by --test).
    /// </summary>
    public static class Logger
    {
        private static readonly object Sync = new object();
        private static string _directory;
        private static string _path;
        private static long _maxBytes = 1024 * 1024;
        private static int _keepFiles = 5;
        private static bool _echoToConsole;

        /// <summary>
        /// Raised for every formatted log line (used by the setup wizard to show
        /// progress). Called on the logging thread; handlers must not throw.
        /// </summary>
        public static event Action<string> LineWritten;

        public static string LogPath
        {
            get { return _path; }
        }

        /// <summary>Initializes the logger. Safe to call more than once (e.g. after loading the config).</summary>
        public static void Init(string directory, int maxSizeKb, int keepFiles, bool echoToConsole)
        {
            lock (Sync)
            {
                _directory = directory;
                _path = Path.Combine(directory, "log.txt");
                _maxBytes = Math.Max(16, maxSizeKb) * 1024L;
                _keepFiles = Math.Max(1, keepFiles);
                _echoToConsole = echoToConsole;
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch
                {
                    // Logging must never crash the app; Write() will fail silently too.
                }
            }
        }

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }
        public static void Error(string message) { Write("ERROR", message); }

        public static void Error(string message, Exception ex)
        {
            Write("ERROR", message + ": " + ex.GetType().Name + ": " + ex.Message);
        }

        private static void Write(string level, string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                + " [" + level + "] [T" + Thread.CurrentThread.ManagedThreadId.ToString(CultureInfo.InvariantCulture) + "] "
                + message;

            lock (Sync)
            {
                if (_echoToConsole)
                {
                    try { Console.WriteLine(line); } catch { }
                }
                if (_path != null)
                {
                    try
                    {
                        RotateIfNeeded();
                        File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
                    }
                    catch
                    {
                        // Ignore: disk full, permissions, file locked by an editor, etc.
                    }
                }
            }

            Action<string> handler = LineWritten;
            if (handler != null)
            {
                try { handler(level.Trim() + "  " + message); } catch { }
            }
        }

        private static void RotateIfNeeded()
        {
            FileInfo fi = new FileInfo(_path);
            if (!fi.Exists || fi.Length < _maxBytes) return;

            string oldest = RotatedName(_keepFiles);
            if (File.Exists(oldest)) File.Delete(oldest);
            for (int i = _keepFiles - 1; i >= 1; i--)
            {
                string src = RotatedName(i);
                if (File.Exists(src)) File.Move(src, RotatedName(i + 1));
            }
            File.Move(_path, RotatedName(1));
        }

        private static string RotatedName(int index)
        {
            return Path.Combine(_directory, "log." + index.ToString(CultureInfo.InvariantCulture) + ".txt");
        }
    }
}
