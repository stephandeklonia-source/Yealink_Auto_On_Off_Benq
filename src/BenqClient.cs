using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace BenQPower
{
    /// <summary>Result of a single command attempt.</summary>
    public enum SendResult
    {
        /// <summary>Display replied "+" (command accepted).</summary>
        Ack,
        /// <summary>Display replied "-" (command rejected). Retrying will not help.</summary>
        Nak,
        /// <summary>Frame sent, but no (recognised) reply within the timeout.</summary>
        NoReply,
        /// <summary>Could not connect or the connection failed while sending.</summary>
        NetworkError
    }

    /// <summary>
    /// Sends BenQ RS232-over-LAN power commands.
    ///
    /// Frame layout (from sibling-series manuals, UNVERIFIED for RM5501K):
    ///   [length][id(2)][type][cmd][value(3)][CR]
    ///   length = "8" -> number of bytes from id up to and including CR
    ///   type   = 's' (set)
    ///   cmd    = '!' (0x21, power)
    ///   e.g. "801s!001\r" = display 01, power on
    /// Reply: "+\r" = valid, "-\r" = invalid.
    /// </summary>
    public sealed class BenqClient
    {
        private const byte CR = 0x0D;
        private readonly Config _cfg;

        public BenqClient(Config cfg)
        {
            _cfg = cfg;
        }

        /// <summary>Builds the ASCII power frame, including the trailing CR.</summary>
        public static string BuildPowerFrame(string displayId, string value)
        {
            return BuildSetFrame(displayId, '!', value);
        }

        /// <summary>Video source frame (command 0x22 '"'), e.g. "801s\"001\r" = HDMI1.</summary>
        public static string BuildInputFrame(string displayId, string value)
        {
            return BuildSetFrame(displayId, '"', value);
        }

        /// <summary>
        /// Sets the display volume (0-100). Over LAN the RM5501K has no absolute
        /// volume command: "s5" only takes 200 (one step down) and 300 (one step
        /// up), and "gf" (0x66) reads the volume. So: read, step, read again,
        /// until the target is reached. Verified on the display (steps of 1).
        /// Returns Ack when the display reports the target volume.
        /// </summary>
        public SendResult SendVolume(int volume, string label)
        {
            int target = Math.Max(0, Math.Min(100, volume));
            string down = BuildSetFrame(_cfg.DisplayId, '5', "200");
            string up = BuildSetFrame(_cfg.DisplayId, '5', "300");
            int start = GetVolume();
            if (start < 0)
            {
                Logger.Warn("[" + label + "] Could not read the display volume; volume not changed.");
                return SendResult.NoReply;
            }
            int current = start;
            for (int i = 0; i < 110 && current != target; i++)
            {
                string reply = Exchange(current < target ? up : down);
                if (reply == null || reply.Trim().EndsWith("-"))
                {
                    Logger.Warn("[" + label + "] Volume step rejected or unanswered at " + current + " (reply " + (reply == null ? "none" : Printable(reply)) + ").");
                    return reply == null ? SendResult.NoReply : SendResult.Nak;
                }
                // The display acks at once but reports the new volume a moment later.
                int next = -1;
                for (int wait = 0; wait < 8; wait++)
                {
                    Thread.Sleep(150);
                    next = GetVolume();
                    if (next >= 0 && next != current) break;
                }
                if (next < 0 || next == current)
                {
                    Logger.Warn("[" + label + "] Volume does not change (stuck at " + current + ").");
                    return SendResult.Nak;
                }
                current = next;
            }
            if (current == target)
            {
                Logger.Info("[" + label + "] Volume " + start + " -> " + target + ".");
                return SendResult.Ack;
            }
            Logger.Warn("[" + label + "] Volume ended at " + current + " instead of " + target + ".");
            return SendResult.Nak;
        }

        /// <summary>Reads the display volume ("801gf000" -> "801rf###"), or -1.</summary>
        public int GetVolume()
        {
            string reply = Exchange(BuildFrame(_cfg.DisplayId, 'g', 'f', "000"));
            if (reply == null) return -1;
            int p = reply.IndexOf("rf", StringComparison.Ordinal);
            int v;
            if (p < 0 || reply.Length < p + 5
                || !int.TryParse(reply.Substring(p + 2, 3), NumberStyles.None, CultureInfo.InvariantCulture, out v))
                return -1;
            return v;
        }

        /// <summary>One quiet connect/send/receive (no logging); the reply, or null on any failure.</summary>
        private string Exchange(string frame)
        {
            TcpClient client = new TcpClient();
            try
            {
                client.NoDelay = true;
                IAsyncResult ar = client.BeginConnect(_cfg.DisplayHost, _cfg.DisplayPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(_cfg.ConnectTimeoutMs)) return null;
                client.EndConnect(ar);
                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = _cfg.ReplyTimeoutMs;
                stream.WriteTimeout = _cfg.ConnectTimeoutMs;
                byte[] data = Encoding.ASCII.GetBytes(frame);
                stream.Write(data, 0, data.Length);
                stream.Flush();
                return ReadReply(stream);
            }
            catch
            {
                return null;
            }
            finally
            {
                client.Close();
            }
        }

        /// <summary>Human-readable name of a video source value.</summary>
        public static string InputName(string value)
        {
            switch (value)
            {
                case "000": return "VGA";
                case "001": return "HDMI1";
                case "002": return "HDMI2";
                case "021": return "HDMI3";
                case "022": return "HDMI4";
                case "101": return "Android";
                case "102": return "OPS";
                default: return value;
            }
        }

        private static string BuildSetFrame(string displayId, char command, string value)
        {
            return BuildFrame(displayId, 's', command, value);
        }

        /// <summary>[length][id][type][command][value][CR]; type 's' = set, 'g' = get.</summary>
        private static string BuildFrame(string displayId, char type, char command, string value)
        {
            string body = displayId + type + command + value + "\r";
            // Length field counts every byte after itself (id..CR). For the
            // standard 2-char ID + 3-char value this is 8. Kept computed so a
            // mistake in the config shows up as an odd length in the log
            // instead of a silently wrong frame.
            return body.Length.ToString(CultureInfo.InvariantCulture) + body;
        }

        /// <summary>Makes CR/LF and other control characters visible in the log.</summary>
        public static string Printable(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                if (c == '\r') sb.Append("<CR>");
                else if (c == '\n') sb.Append("<LF>");
                else if (c < 0x20 || c > 0x7E) sb.Append("<0x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture)).Append('>');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Sends a power value with retries.
        /// <paramref name="abort"/> is checked between attempts; return it as true
        /// to stop retrying (e.g. because a newer state was requested).
        /// Returns true if the command is considered delivered.
        /// </summary>
        public bool SendPowerWithRetry(string value, string label, int attempts, Func<bool> abort)
        {
            string frame = BuildPowerFrame(_cfg.DisplayId, value);
            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                if (abort != null && abort())
                {
                    Logger.Info("Aborting '" + label + "': a newer state was requested.");
                    return false;
                }

                SendResult r = SendOnce(frame, label, attempt, attempts);
                switch (r)
                {
                    case SendResult.Ack:
                        AfterPower(value, label);
                        return true;
                    case SendResult.Nak:
                        Logger.Error("Display rejected '" + label + "' (reply '-'). Check display ID, command and value against the RM5501K manual. Not retrying.");
                        return false;
                    case SendResult.NoReply:
                        if (!_cfg.RequireAck)
                        {
                            Logger.Warn("No reply for '" + label + "'; accepting because requireAck=false.");
                            AfterPower(value, label);
                            return true;
                        }
                        break;
                }

                if (attempt < attempts)
                {
                    // Sleep in small slices so an abort is picked up quickly.
                    int waited = 0;
                    while (waited < _cfg.RetryDelayMs)
                    {
                        if (abort != null && abort()) break;
                        Thread.Sleep(100);
                        waited += 100;
                    }
                }
            }
            Logger.Error("Giving up on '" + label + "' after " + attempts + " attempt(s).");
            return false;
        }

        private void AfterPower(string value, string label)
        {
            if (value == _cfg.OnValue && !string.IsNullOrEmpty(_cfg.InputValue))
                SendInput(label);
        }

        /// <summary>
        /// Selects the configured video source. Called after a successful "on".
        /// A failure is only logged: the display is on, which matters most.
        /// </summary>
        public SendResult SendInput(string label)
        {
            string name = InputName(_cfg.InputValue);
            if (_cfg.InputDelayMs > 0) Thread.Sleep(_cfg.InputDelayMs);
            string frame = BuildInputFrame(_cfg.DisplayId, _cfg.InputValue);
            SendResult r = SendResult.NetworkError;
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                r = SendOnce(frame, label + " input " + name, attempt, 2);
                if (r == SendResult.Ack || r == SendResult.Nak) break;
                if (r == SendResult.NoReply && !_cfg.RequireAck) break;
                if (attempt < 2) Thread.Sleep(1000);
            }
            if (r == SendResult.Ack) Logger.Info("Input set to " + name + ".");
            else if (r == SendResult.Nak) Logger.Warn("Display rejected input " + name + " (reply '-').");
            else if (r == SendResult.NoReply) Logger.Warn("No reply for input " + name + ".");
            else Logger.Warn("Could not set input " + name + ".");
            return r;
        }

        /// <summary>One connect/send/receive cycle.</summary>
        public SendResult SendOnce(string frame, string label, int attempt, int attempts)
        {
            string prefix = "[" + label + " " + attempt + "/" + attempts + "] ";
            TcpClient client = new TcpClient();
            try
            {
                client.NoDelay = true;
                IAsyncResult ar = client.BeginConnect(_cfg.DisplayHost, _cfg.DisplayPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(_cfg.ConnectTimeoutMs))
                {
                    Logger.Warn(prefix + "Connect to " + _cfg.DisplayHost + ":" + _cfg.DisplayPort + " timed out after " + _cfg.ConnectTimeoutMs + " ms.");
                    return SendResult.NetworkError;
                }
                client.EndConnect(ar);

                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = _cfg.ReplyTimeoutMs;
                stream.WriteTimeout = _cfg.ConnectTimeoutMs;

                byte[] data = Encoding.ASCII.GetBytes(frame);
                stream.Write(data, 0, data.Length);
                stream.Flush();
                Logger.Info(prefix + "Sent " + Printable(frame) + " (" + data.Length + " bytes) to " + _cfg.DisplayHost + ":" + _cfg.DisplayPort);

                string reply = ReadReply(stream);
                if (reply == null)
                {
                    Logger.Warn(prefix + "No reply within " + _cfg.ReplyTimeoutMs + " ms.");
                    return SendResult.NoReply;
                }

                Logger.Info(prefix + "Reply " + Printable(reply));
                // The RM5501K guide shows the reply as [length][id][+|-][CR],
                // e.g. "401+\r"; older series reply just "+\r". So look at the
                // first or the last non-whitespace character. Anything else is
                // logged and treated as "no reply" so it can be investigated.
                string trimmed = reply.Trim();
                if (trimmed.Length > 0)
                {
                    char first = trimmed[0];
                    char last = trimmed[trimmed.Length - 1];
                    if (first == '+' || last == '+') return SendResult.Ack;
                    if (first == '-' || last == '-') return SendResult.Nak;
                }
                Logger.Warn(prefix + "Unrecognised reply; treating as no reply.");
                return SendResult.NoReply;
            }
            catch (SocketException ex)
            {
                Logger.Warn(prefix + "Socket error " + ex.SocketErrorCode + ": " + ex.Message);
                return SendResult.NetworkError;
            }
            catch (IOException ex)
            {
                Logger.Warn(prefix + "I/O error: " + ex.Message);
                return SendResult.NetworkError;
            }
            catch (Exception ex)
            {
                Logger.Error(prefix + "Unexpected error", ex);
                return SendResult.NetworkError;
            }
            finally
            {
                client.Close();
            }
        }

        /// <summary>
        /// Reads until CR or until the reply timeout expires. Returns null if
        /// nothing at all was received.
        /// </summary>
        private string ReadReply(NetworkStream stream)
        {
            StringBuilder sb = new StringBuilder();
            byte[] buf = new byte[64];
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(_cfg.ReplyTimeoutMs);
            while (DateTime.UtcNow < deadline && sb.Length < 256)
            {
                int n;
                try
                {
                    n = stream.Read(buf, 0, buf.Length);
                }
                catch (IOException)
                {
                    // ReadTimeout expired (or the peer reset the connection).
                    break;
                }
                if (n <= 0) break; // Peer closed the connection.

                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                if (Array.IndexOf(buf, CR, 0, n) >= 0) break;
            }
            return sb.Length == 0 ? null : sb.ToString();
        }
    }
}
