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
            string body = displayId + "s" + "!" + value + "\r";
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
                        return true;
                    case SendResult.Nak:
                        Logger.Error("Display rejected '" + label + "' (reply '-'). Check display ID, command and value against the RM5501K manual. Not retrying.");
                        return false;
                    case SendResult.NoReply:
                        if (!_cfg.RequireAck)
                        {
                            Logger.Warn("No reply for '" + label + "'; accepting because requireAck=false.");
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
                // Look at the first non-whitespace character. Some firmwares
                // may echo or prefix the reply; anything unrecognised is logged
                // and treated as "no reply" so it can be investigated.
                string trimmed = reply.Trim();
                if (trimmed.StartsWith("+")) return SendResult.Ack;
                if (trimmed.StartsWith("-")) return SendResult.Nak;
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
