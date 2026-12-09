using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BenQPower
{
    /// <summary>
    /// Invisible top-level window that receives WM_POWERBROADCAST.
    /// A normal (hidden) top-level window is used instead of a message-only
    /// window (HWND_MESSAGE) because message-only windows do not receive
    /// broadcast messages such as PBT_APMSUSPEND.
    /// </summary>
    public sealed class PowerWindow : NativeWindow, IDisposable
    {
        // {6fe69556-704a-47a0-8f24-c28d936fda47}
        private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");

        private const int WM_POWERBROADCAST = 0x0218;
        private const int WM_QUERYENDSESSION = 0x0011;
        private const int WM_ENDSESSION = 0x0016;
        private const int PBT_APMSUSPEND = 0x0004;
        private const int PBT_APMRESUMESUSPEND = 0x0007;
        private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;
        private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private readonly PowerController _controller;
        private IntPtr _notifyHandle = IntPtr.Zero;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        public PowerWindow(PowerController controller)
        {
            _controller = controller;

            CreateParams cp = new CreateParams();
            cp.Caption = "BenQPowerHiddenWindow";
            cp.ClassName = null;     // Default NativeWindow class.
            cp.Style = 0;            // WS_OVERLAPPED, deliberately without WS_VISIBLE.
            cp.ExStyle = WS_EX_TOOLWINDOW; // Never shows in the taskbar or Alt+Tab.
            cp.X = 0; cp.Y = 0; cp.Width = 0; cp.Height = 0;
            CreateHandle(cp);

            Guid g = GUID_CONSOLE_DISPLAY_STATE;
            _notifyHandle = RegisterPowerSettingNotification(Handle, ref g, DEVICE_NOTIFY_WINDOW_HANDLE);
            if (_notifyHandle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException("RegisterPowerSettingNotification failed, Win32 error " + err);
            }
            Logger.Info("Registered for GUID_CONSOLE_DISPLAY_STATE on hwnd 0x" + Handle.ToString("X"));
        }

        /// <summary>Optional input diagnostics; receives WM_INPUT.</summary>
        public InputMonitor Input;

        protected override void WndProc(ref Message m)
        {
            try
            {
                InputMonitor input = Input;
                if (input != null && input.HandleMessage(m.Msg, m.LParam))
                {
                    base.WndProc(ref m); // DefWindowProc frees the raw input buffer.
                    return;
                }
                if (m.Msg == WM_POWERBROADCAST)
                {
                    int evt = m.WParam.ToInt32();
                    switch (evt)
                    {
                        case PBT_POWERSETTINGCHANGE:
                            HandlePowerSetting(m.LParam);
                            break;
                        case PBT_APMSUSPEND:
                            _controller.OnSuspend();
                            break;
                        case PBT_APMRESUMEAUTOMATIC:
                        case PBT_APMRESUMESUSPEND:
                            // Both may arrive for one resume; OnResume is idempotent.
                            _controller.OnResume();
                            break;
                    }
                    m.Result = new IntPtr(1); // TRUE
                    return;
                }
                if (m.Msg == WM_QUERYENDSESSION)
                {
                    Logger.Info("Windows session is ending (WM_QUERYENDSESSION).");
                    m.Result = new IntPtr(1); // Allow logoff/shutdown.
                    return;
                }
                if (m.Msg == WM_ENDSESSION && m.WParam != IntPtr.Zero)
                {
                    Logger.Info("Session ended; exiting.");
                    Application.ExitThread();
                }
            }
            catch (Exception ex)
            {
                // Never let an exception escape into the message loop.
                Logger.Error("WndProc error", ex);
            }
            base.WndProc(ref m);
        }

        /// <summary>
        /// lParam points to POWERBROADCAST_SETTING:
        ///   GUID  PowerSetting;  (offset 0, 16 bytes)
        ///   DWORD DataLength;    (offset 16)
        ///   UCHAR Data[1];       (offset 20) - a DWORD for console display state
        /// </summary>
        private void HandlePowerSetting(IntPtr lParam)
        {
            if (lParam == IntPtr.Zero) return;
            Guid setting = (Guid)Marshal.PtrToStructure(lParam, typeof(Guid));
            if (setting != GUID_CONSOLE_DISPLAY_STATE) return;

            int dataLength = Marshal.ReadInt32(lParam, 16);
            if (dataLength < 4)
            {
                Logger.Warn("Unexpected POWERBROADCAST_SETTING data length " + dataLength);
                return;
            }
            int value = Marshal.ReadInt32(lParam, 20);
            _controller.OnDisplayState(value);
        }

        public void Dispose()
        {
            if (_notifyHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_notifyHandle);
                _notifyHandle = IntPtr.Zero;
            }
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}
