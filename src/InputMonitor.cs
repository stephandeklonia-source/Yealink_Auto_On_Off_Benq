using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BenQPower
{
    /// <summary>
    /// Diagnostics ("inputDiagnostics": true): logs every burst of user input in
    /// this session with its source, to find out what wakes the room and whether a
    /// touch on the MTouch can be told apart from other input.
    ///
    ///   touch           HID digitizer (touch screen / pen) report
    ///   mouse           real mouse device
    ///   mouse-from-touch mouse event Windows made from a touch or pen
    ///   mouse-injected  / keyboard-injected: SendInput, no device (software)
    ///   no-raw-input    GetLastInputInfo moved without any raw input event
    ///                   (e.g. injected touch, or input the sink does not see)
    ///
    /// Raw input is registered with RIDEV_INPUTSINK on the hidden PowerWindow, so it
    /// also arrives while Teams Rooms has the focus. Only works in the user's
    /// session (not as SYSTEM in session 0).
    /// </summary>
    public sealed class InputMonitor : IDisposable
    {
        private const int WM_INPUT = 0x00FF;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIM_TYPEMOUSE = 0, RIM_TYPEKEYBOARD = 1, RIM_TYPEHID = 2;
        private const uint MI_WP_SIGNATURE = 0xFF515700; // touch/pen-promoted mouse
        private const int BurstGapMs = 3000;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint command, StringBuilder data, ref uint size);

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        private readonly object _lock = new object();
        private readonly Dictionary<string, Burst> _bursts = new Dictionary<string, Burst>();
        private readonly Dictionary<IntPtr, string> _names = new Dictionary<IntPtr, string>();
        private readonly Timer _timer;
        private uint _lastInputTick;
        private int _lastRawTick;

        private sealed class Burst
        {
            public int LastTick;
            public int Count;
        }

        public InputMonitor(IntPtr hwnd)
        {
            Register(hwnd, 0x01, 0x02, "mouse");
            Register(hwnd, 0x01, 0x06, "keyboard");
            Register(hwnd, 0x0D, 0x04, "touch screen");
            Register(hwnd, 0x0D, 0x02, "pen");
            Register(hwnd, 0x0D, 0x05, "touch pad");

            LASTINPUTINFO li = NewLastInput();
            GetLastInputInfo(ref li);
            _lastInputTick = li.dwTime;
            _timer = new Timer(delegate { PollLastInput(); }, null, 1000, 1000);
            Logger.Info("Input diagnostics on: logging each burst of input (touch, mouse, keyboard, injected).");
        }

        private static void Register(IntPtr hwnd, ushort page, ushort usage, string what)
        {
            RAWINPUTDEVICE[] d = new RAWINPUTDEVICE[1];
            d[0].usUsagePage = page;
            d[0].usUsage = usage;
            d[0].dwFlags = RIDEV_INPUTSINK;
            d[0].hwndTarget = hwnd;
            if (!RegisterRawInputDevices(d, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
                Logger.Warn("Input diagnostics: cannot register raw input for " + what + " (error " + Marshal.GetLastWin32Error() + ").");
        }

        /// <summary>Called from PowerWindow.WndProc; returns true for WM_INPUT.</summary>
        public bool HandleMessage(int msg, IntPtr lParam)
        {
            if (msg != WM_INPUT) return false;
            try
            {
                Handle(lParam);
            }
            catch (Exception ex)
            {
                Logger.Warn("Input diagnostics: " + ex.Message);
            }
            return true; // DefWindowProc still runs (cleanup of the raw input buffer).
        }

        private void Handle(IntPtr lParam)
        {
            uint headerSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            uint size = 0;
            GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0) return;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) == unchecked((uint)-1)) return;
                RAWINPUTHEADER h = (RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(RAWINPUTHEADER));
                string kind;
                if (h.dwType == RIM_TYPEMOUSE)
                {
                    // RAWMOUSE.ulExtraInformation is at offset 20 inside RAWMOUSE.
                    uint extra = (uint)Marshal.ReadInt32(buf, (int)headerSize + 20);
                    if ((extra & 0xFFFFFF00) == MI_WP_SIGNATURE) kind = "mouse-from-touch";
                    else if (h.hDevice == IntPtr.Zero) kind = "mouse-injected";
                    else kind = "mouse";
                }
                else if (h.dwType == RIM_TYPEKEYBOARD)
                {
                    kind = h.hDevice == IntPtr.Zero ? "keyboard-injected" : "keyboard";
                }
                else if (h.dwType == RIM_TYPEHID)
                {
                    kind = "touch";
                }
                else return;
                Note(kind, h.hDevice);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private void Note(string kind, IntPtr device)
        {
            int now = Environment.TickCount;
            string key = kind + "|" + device.ToInt64();
            lock (_lock)
            {
                _lastRawTick = now;
                Burst b;
                if (_bursts.TryGetValue(key, out b) && now - b.LastTick < BurstGapMs)
                {
                    b.Count++;
                    b.LastTick = now;
                    return;
                }
                if (b != null && b.Count > 1)
                    Logger.Info("Input " + kind + ": previous burst had " + b.Count + " events.");
                _bursts[key] = new Burst { LastTick = now, Count = 1 };
            }
            Logger.Info("Input " + kind + " from " + DeviceName(device));
        }

        private string DeviceName(IntPtr device)
        {
            if (device == IntPtr.Zero) return "(no device: software/injected)";
            string name;
            lock (_lock) { if (_names.TryGetValue(device, out name)) return name; }
            uint size = 0;
            GetRawInputDeviceInfo(device, RIDI_DEVICENAME, null, ref size);
            StringBuilder sb = new StringBuilder((int)size + 1);
            name = GetRawInputDeviceInfo(device, RIDI_DEVICENAME, sb, ref size) > 0 ? sb.ToString() : "device 0x" + device.ToString("X");
            lock (_lock) { _names[device] = name; }
            return name;
        }

        private void PollLastInput()
        {
            try
            {
                LASTINPUTINFO li = NewLastInput();
                if (!GetLastInputInfo(ref li) || li.dwTime == _lastInputTick) return;
                _lastInputTick = li.dwTime;
                int sinceRaw;
                lock (_lock) { sinceRaw = Environment.TickCount - _lastRawTick; }
                // Raw input arrived around the same time: already logged.
                if (sinceRaw < 1500) return;
                Note("no-raw-input", IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Logger.Warn("Input diagnostics: " + ex.Message);
            }
        }

        private static LASTINPUTINFO NewLastInput()
        {
            LASTINPUTINFO li = new LASTINPUTINFO();
            li.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            return li;
        }

        public void Dispose()
        {
            _timer.Dispose();
        }
    }
}
