// Notification area (tray icons of other apps), see DESIGN.md "Tray". Windows APIs only. C# 5.
//
// How it works: Shell_NotifyIcon in every app finds the top-most window of class "Shell_TrayWnd" and sends it
// WM_COPYDATA (dwData 1) with the icon data. We create our own topmost "Shell_TrayWnd" window, so we receive
// those messages, then broadcast "TaskbarCreated" so running apps re-add their icons to us. All other
// WM_COPYDATA (app bar messages, dwData 0) is forwarded to Explorer's own taskbar window unchanged.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LeftTaskbar
{
    sealed class TrayIcon
    {
        public IntPtr Owner;
        public uint Id;
        public Guid Guid;
        public uint CallbackMessage;
        public uint Version;
        public string Tip = "";
        public ImageSource Image;
        public bool Hidden;
    }

    sealed class TrayHost : IDisposable
    {
        const uint WM_COPYDATA = 0x004A;
        const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETFOCUS = 3, NIM_SETVERSION = 4;
        const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_STATE = 0x8, NIF_GUID = 0x20;
        const uint NIS_HIDDEN = 0x1;
        const uint TraySignature = 0x34753423;
        const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203;
        const uint WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_CONTEXTMENU = 0x7B, NIN_SELECT = 0x400;

        // Offsets inside NOTIFYICONDATA32 (32-bit handle layout used by Shell_NotifyIcon on all platforms).
        const int OffHwnd = 4, OffId = 8, OffFlags = 12, OffCallback = 16, OffIcon = 20, OffTip = 24;
        const int OffState = 280, OffStateMask = 284, OffVersion = 800, OffGuid = 936;

        delegate IntPtr WndProcFn(IntPtr h, uint msg, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public uint cbSize, style;
            public WndProcFn lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClass(string cls, IntPtr hInst);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SendNotifyMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        readonly WndProcFn proc; // kept as a field so the GC does not collect the callback
        readonly IntPtr hwnd;
        readonly IntPtr hInstance;
        readonly WrapPanel panel;
        readonly Style buttonStyle;
        readonly List<TrayIcon> icons = new List<TrayIcon>();
        readonly uint taskbarCreated;
        DateTime broadcastAt = DateTime.MinValue;

        public TrayHost(WrapPanel panel, Style buttonStyle)
        {
            this.panel = panel;
            this.buttonStyle = buttonStyle;
            taskbarCreated = Api.RegisterWindowMessage("TaskbarCreated");
            hInstance = GetModuleHandle(null);
            proc = WndProc;
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                lpfnWndProc = proc,
                hInstance = hInstance,
                lpszClassName = "Shell_TrayWnd"
            };
            RegisterClassEx(ref wc);
            hwnd = CreateWindowEx(0x80 /* WS_EX_TOOLWINDOW */ | 0x8 /* WS_EX_TOPMOST */, "Shell_TrayWnd", "", 0x80000000 /* WS_POPUP */,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new InvalidOperationException("Tray window was not created, error " + Marshal.GetLastWin32Error());
            KeepOnTop();
            Broadcast();
        }

        public IntPtr Handle { get { return hwnd; } }

        // True for a few seconds after we broadcast TaskbarCreated ourselves, so the bar ignores its own broadcast.
        public bool RecentlyBroadcast { get { return (DateTime.Now - broadcastAt).TotalSeconds < 3; } }

        // Our window must stay above Explorer's in the z-order, or FindWindow finds Explorer's first.
        public void KeepOnTop()
        {
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0013 /* NOSIZE|NOMOVE|NOACTIVATE */);
        }

        public void Broadcast()
        {
            broadcastAt = DateTime.Now;
            SendNotifyMessage(new IntPtr(0xFFFF) /* HWND_BROADCAST */, taskbarCreated, IntPtr.Zero, IntPtr.Zero);
        }

        // Called every 500 ms by the bar.
        public void Tick()
        {
            KeepOnTop();
            if (icons.RemoveAll(i => !Api.IsWindow(i.Owner)) > 0) Render();
        }

        public void Dispose()
        {
            DestroyWindow(hwnd);
            UnregisterClass("Shell_TrayWnd", hInstance);
            Broadcast(); // apps re-add their icons to the Windows taskbar
        }

        IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
        {
            try
            {
                if (msg == WM_COPYDATA && l != IntPtr.Zero)
                {
                    var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(l, typeof(COPYDATASTRUCT));
                    long kind = cds.dwData.ToInt64();
                    if (kind == 1) return new IntPtr(OnNotify(cds.lpData, cds.cbData) ? 1 : 0);
                    if (kind == 3) return IntPtr.Zero; // icon position query: callers fall back to the cursor position
                    IntPtr explorer = NativeTaskbar.ExplorerTray();
                    if (explorer == IntPtr.Zero) return IntPtr.Zero;
                    IntPtr result;
                    SendMessageTimeout(explorer, WM_COPYDATA, w, l, 0x0002 /* SMTO_ABORTIFHUNG */, 5000, out result);
                    return result;
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            return DefWindowProc(h, msg, w, l);
        }

        bool OnNotify(IntPtr data, int size)
        {
            if (size < 8 + OffTip || (uint)Marshal.ReadInt32(data, 0) != TraySignature) return false;
            int message = Marshal.ReadInt32(data, 4);
            IntPtr n = IntPtr.Add(data, 8);
            int cb = Math.Min(Marshal.ReadInt32(n, 0), size - 8);

            var owner = new IntPtr(Marshal.ReadInt32(n, OffHwnd));
            uint id = (uint)Marshal.ReadInt32(n, OffId);
            uint flags = (uint)Marshal.ReadInt32(n, OffFlags);
            Guid guid = Guid.Empty;
            if ((flags & NIF_GUID) != 0 && cb >= OffGuid + 16)
            {
                var b = new byte[16];
                Marshal.Copy(IntPtr.Add(n, OffGuid), b, 0, 16);
                guid = new Guid(b);
            }

            TrayIcon icon = guid != Guid.Empty
                ? icons.FirstOrDefault(i => i.Guid == guid)
                : icons.FirstOrDefault(i => i.Owner == owner && i.Id == id);

            switch (message)
            {
                case NIM_ADD:
                    if (icon == null)
                    {
                        icon = new TrayIcon { Owner = owner, Id = id, Guid = guid };
                        icons.Add(icon);
                    }
                    Apply(icon, n, cb, flags);
                    return true;
                case NIM_MODIFY:
                    if (icon == null) return false;
                    icon.Owner = owner;
                    Apply(icon, n, cb, flags);
                    return true;
                case NIM_DELETE:
                    if (icon == null) return false;
                    icons.Remove(icon);
                    Render();
                    return true;
                case NIM_SETVERSION:
                    if (icon == null) return false;
                    if (cb >= OffVersion + 4) icon.Version = (uint)Marshal.ReadInt32(n, OffVersion);
                    return true;
                case NIM_SETFOCUS:
                    return true;
            }
            return false;
        }

        void Apply(TrayIcon icon, IntPtr n, int cb, uint flags)
        {
            if ((flags & NIF_MESSAGE) != 0) icon.CallbackMessage = (uint)Marshal.ReadInt32(n, OffCallback);
            if ((flags & NIF_ICON) != 0) icon.Image = ToImage(new IntPtr(Marshal.ReadInt32(n, OffIcon)));
            if ((flags & NIF_TIP) != 0)
            {
                string tip = Marshal.PtrToStringUni(IntPtr.Add(n, OffTip), 128);
                int z = tip.IndexOf('\0');
                icon.Tip = z >= 0 ? tip.Substring(0, z) : tip;
            }
            if ((flags & NIF_STATE) != 0 && cb >= OffStateMask + 4)
            {
                uint state = (uint)Marshal.ReadInt32(n, OffState);
                uint mask = (uint)Marshal.ReadInt32(n, OffStateMask);
                if ((mask & NIS_HIDDEN) != 0) icon.Hidden = (state & NIS_HIDDEN) != 0;
            }
            Render();
        }

        static ImageSource ToImage(IntPtr hIcon)
        {
            if (hIcon == IntPtr.Zero) return null;
            try
            {
                // Copy now: the app may destroy its icon handle after the call.
                var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch (Exception) { return null; }
        }

        void Render()
        {
            panel.Children.Clear();
            foreach (var icon in icons.Where(i => !i.Hidden && i.Image != null))
            {
                var img = new Image { Width = 16, Height = 16, Source = icon.Image };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var b = new Button { Style = buttonStyle, Content = img, ToolTip = icon.Tip.Length > 0 ? icon.Tip : null };
                var target = icon;
                b.PreviewMouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e)
                {
                    if (e.ClickCount == 2) Send(target, WM_LBUTTONDBLCLK);
                };
                b.PreviewMouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
                {
                    Send(target, WM_LBUTTONDOWN);
                    Send(target, WM_LBUTTONUP);
                    if (target.Version >= 4) Send(target, NIN_SELECT);
                    e.Handled = true;
                };
                b.PreviewMouseRightButtonUp += delegate (object s, MouseButtonEventArgs e)
                {
                    Send(target, WM_RBUTTONDOWN);
                    Send(target, WM_RBUTTONUP);
                    if (target.Version >= 4) Send(target, WM_CONTEXTMENU);
                    e.Handled = true; // do not open the bar's own menu
                };
                b.MouseEnter += delegate { Send(target, WM_MOUSEMOVE); };
                panel.Children.Add(b);
            }
        }

        static void Send(TrayIcon icon, uint mouseMsg)
        {
            if (icon.CallbackMessage == 0 || !Api.IsWindow(icon.Owner)) return;
            uint pid;
            Api.GetWindowThreadProcessId(icon.Owner, out pid);
            AllowSetForegroundWindow(pid); // lets the app's own menu or window come to the front
            POINT pt;
            GetCursorPos(out pt);
            if (icon.Version >= 4)
                PostMessage(icon.Owner, icon.CallbackMessage, MakeLong(pt.X, pt.Y), MakeLong((int)mouseMsg, (int)icon.Id));
            else
                PostMessage(icon.Owner, icon.CallbackMessage, new IntPtr(icon.Id), new IntPtr(mouseMsg));
        }

        static IntPtr MakeLong(int lo, int hi)
        {
            return new IntPtr((int)(((uint)hi << 16) | ((uint)lo & 0xFFFF)));
        }
    }
}
