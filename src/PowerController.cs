using System;
using System.Threading;

namespace BenQPower
{
    public enum PowerState
    {
        Unknown,
        On,
        Off
    }

    /// <summary>
    /// Turns raw display-state events into BenQ commands:
    ///  - debounces "off" (and optionally "on") to survive motion-sensor flapping,
    ///  - skips duplicate states,
    ///  - sends on a single background worker so the window thread never blocks
    ///    (except for the deliberate fast "off" on suspend),
    ///  - aborts an in-flight retry loop as soon as a newer state is requested.
    /// </summary>
    public sealed class PowerController : IDisposable
    {
        private readonly Config _cfg;
        private readonly BenqClient _client;
        private readonly object _sync = new object();
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly Timer _debounceTimer;
        private readonly Thread _worker;

        // All fields below are guarded by _sync.
        private PowerState _pending = PowerState.Unknown;   // waiting in the debounce timer
        private PowerState _committed = PowerState.Unknown; // handed to the worker
        private PowerState _lastSent = PowerState.Unknown;  // last state confirmed delivered
        private int _generation;                            // bumps on every commit
        private bool _firstEvent = true;
        private volatile bool _stopping;

        public PowerController(Config cfg)
        {
            _cfg = cfg;
            _client = new BenqClient(cfg);
            _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Name = "BenQSender";
            _worker.Start();
        }

        /// <summary>
        /// Called for every GUID_CONSOLE_DISPLAY_STATE notification.
        /// 0 = off, 1 = on, 2 = dimmed (ignored).
        /// </summary>
        public void OnDisplayState(int value)
        {
            string name = value == 0 ? "OFF" : value == 1 ? "ON" : value == 2 ? "DIMMED" : "UNKNOWN(" + value + ")";
            Logger.Info("Console display state: " + name);

            if (value != 0 && value != 1)
            {
                Logger.Info("Ignoring display state " + name + ".");
                return;
            }
            PowerState target = value == 1 ? PowerState.On : PowerState.Off;

            lock (_sync)
            {
                // Windows delivers the current state immediately after
                // RegisterPowerSettingNotification. Optionally just record it.
                if (_firstEvent)
                {
                    _firstEvent = false;
                    if (!_cfg.SendStateOnStartup)
                    {
                        Logger.Info("Initial state " + target + " recorded, not sent (sendStateOnStartup=false).");
                        _committed = target;
                        _lastSent = target;
                        return;
                    }
                    // On startup send immediately, no debounce.
                    Logger.Info("Initial state " + target + ": sending now.");
                    CommitLocked(target);
                    return;
                }

                int delaySeconds = target == PowerState.Off ? _cfg.OffDelaySeconds : _cfg.OnDelaySeconds;
                RequestLocked(target, delaySeconds);
            }
        }

        /// <summary>
        /// Called on PBT_APMSUSPEND. Windows only gives a couple of seconds, so a
        /// single short attempt is made synchronously on the calling thread.
        /// </summary>
        public void OnSuspend()
        {
            Logger.Info("System is suspending.");
            if (!_cfg.SendOffOnSuspend) return;

            int generation;
            lock (_sync)
            {
                CancelPendingLocked();
                if (_lastSent == PowerState.Off && _committed == PowerState.Off)
                {
                    Logger.Info("Display already off; nothing to send before suspend.");
                    return;
                }
                // Bump the generation so any running retry loop aborts, and make
                // sure the worker does not pick this up again.
                _committed = PowerState.Off;
                _generation++;
                generation = _generation;
            }

            string frame = BenqClient.BuildPowerFrame(_cfg.DisplayId, _cfg.OffValue);
            SendResult r = _client.SendOnce(frame, "off(suspend)", 1, 1);
            bool ok = r == SendResult.Ack || (r == SendResult.NoReply && !_cfg.RequireAck);
            lock (_sync)
            {
                if (generation == _generation)
                {
                    _lastSent = ok ? PowerState.Off : PowerState.Unknown;
                    if (!ok) _committed = PowerState.Unknown;
                }
            }
        }

        /// <summary>Called on PBT_APMRESUMEAUTOMATIC / PBT_APMRESUMESUSPEND.</summary>
        public void OnResume()
        {
            Logger.Info("System resumed. The next display-on event will be sent unconditionally.");
            lock (_sync)
            {
                // The display may have been switched by its own remote or
                // timer while we were asleep; do not trust the cached state.
                _lastSent = PowerState.Unknown;
                _committed = PowerState.Unknown;
            }
        }

        private void RequestLocked(PowerState target, int delaySeconds)
        {
            if (_pending == target)
            {
                Logger.Info("'" + target + "' already pending; ignoring duplicate.");
                return;
            }

            if (_pending != PowerState.Unknown)
            {
                Logger.Info("Cancelling pending '" + _pending + "' (flapping): new request '" + target + "'.");
                CancelPendingLocked();
            }

            if (_committed == target)
            {
                Logger.Info("State '" + target + "' already requested/sent; skipping duplicate.");
                return;
            }

            if (delaySeconds <= 0)
            {
                CommitLocked(target);
            }
            else
            {
                Logger.Info("Scheduling '" + target + "' in " + delaySeconds + " s.");
                _pending = target;
                _debounceTimer.Change(delaySeconds * 1000, Timeout.Infinite);
            }
        }

        private void CancelPendingLocked()
        {
            _pending = PowerState.Unknown;
            _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void OnDebounceElapsed(object state)
        {
            lock (_sync)
            {
                if (_pending == PowerState.Unknown) return; // Cancelled in the meantime.
                PowerState target = _pending;
                _pending = PowerState.Unknown;
                Logger.Info("Debounce elapsed for '" + target + "'.");
                if (_committed == target)
                {
                    Logger.Info("State '" + target + "' already requested/sent; skipping duplicate.");
                    return;
                }
                CommitLocked(target);
            }
        }

        private void CommitLocked(PowerState target)
        {
            _committed = target;
            _generation++;
            _signal.Set();
        }

        private void WorkerLoop()
        {
            while (!_stopping)
            {
                _signal.WaitOne();
                if (_stopping) break;

                PowerState target;
                int generation;
                lock (_sync)
                {
                    target = _committed;
                    generation = _generation;
                    if (target == PowerState.Unknown) continue;
                    if (target == _lastSent)
                    {
                        Logger.Info("Display already '" + target + "'; nothing to send.");
                        continue;
                    }
                }

                string value = target == PowerState.On ? _cfg.OnValue : _cfg.OffValue;
                string label = target == PowerState.On ? "on" : "off";
                bool ok;
                if (target == PowerState.On && _cfg.IntroEnabled)
                {
                    // Start the intro while the backlight is still off; "on" follows right after.
                    try { new DisplayMaintenance(_cfg).StartIntro(); }
                    catch (Exception ex) { Logger.Warn("Intro failed: " + ex.Message); }
                }
                try
                {
                    ok = _client.SendPowerWithRetry(value, label, _cfg.RetryCount, delegate
                    {
                        lock (_sync) { return _stopping || generation != _generation; }
                    });
                }
                catch (Exception ex)
                {
                    Logger.Error("Sender failed", ex);
                    ok = false;
                }

                lock (_sync)
                {
                    if (generation != _generation) continue; // Superseded; worker was signalled again.
                    if (ok)
                    {
                        _lastSent = target;
                        Logger.Info("Display is now '" + target + "'.");
                    }
                    else
                    {
                        // Forget the request so the next identical event retries.
                        _lastSent = PowerState.Unknown;
                        _committed = PowerState.Unknown;
                    }
                }
            }
        }

        public void Dispose()
        {
            _stopping = true;
            _signal.Set();
            _debounceTimer.Dispose();
            _worker.Join(2000);
        }
    }
}
