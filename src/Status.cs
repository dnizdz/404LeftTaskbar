// Taskbar status row: Wi-Fi, volume, battery (see DESIGN.md). Windows APIs only, no libraries. C# 5.
using System;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace LeftTaskbar
{
    sealed class StatusArea : IDisposable
    {
        static readonly Brush On = Freeze(Colors.White);
        static readonly Brush Off = Freeze(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        static readonly Brush Charging = Freeze(Color.FromRgb(0x6C, 0xCB, 0x5F));
        static readonly Brush Low = Freeze(Color.FromRgb(0xE8, 0x11, 0x23));

        public readonly Button Root;
        readonly Rectangle[] wifiBars = new Rectangle[4];
        readonly FrameworkElement wifiBox, volumeBox, batteryBox;
        readonly Path wave1, wave2, muteX;
        readonly Rectangle batteryFill;
        readonly Path bolt;
        readonly TextBlock batteryText;
        readonly DispatcherTimer timer;
        readonly Wifi wifi = new Wifi();

        public StatusArea(Style barStyle)
        {
            // Wi-Fi: 4 bars, bottom aligned
            var bars = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = 14 };
            for (int i = 0; i < 4; i++)
            {
                wifiBars[i] = new Rectangle { Width = 3, Height = 4 + i * 3, Margin = new Thickness(0, 0, 1, 0), VerticalAlignment = VerticalAlignment.Bottom, Fill = Off, RadiusX = 0.5, RadiusY = 0.5 };
                bars.Children.Add(wifiBars[i]);
            }
            wifiBox = Holder(bars);

            // Speaker with waves or mute cross
            var speaker = new Canvas { Width = 18, Height = 14, VerticalAlignment = VerticalAlignment.Center };
            speaker.Children.Add(new Path { Fill = On, Data = Geometry.Parse("M0,4.5 L3,4.5 L7,1 L7,13 L3,9.5 L0,9.5 Z") });
            wave1 = new Path { Stroke = On, StrokeThickness = 1.2, Data = Geometry.Parse("M9.5,4.5 A3.5,3.5 0 0 1 9.5,9.5") };
            wave2 = new Path { Stroke = On, StrokeThickness = 1.2, Data = Geometry.Parse("M11.5,2 A6.5,6.5 0 0 1 11.5,12") };
            muteX = new Path { Stroke = On, StrokeThickness = 1.4, Data = Geometry.Parse("M10,4.5 L15,9.5 M15,4.5 L10,9.5") };
            speaker.Children.Add(wave1);
            speaker.Children.Add(wave2);
            speaker.Children.Add(muteX);
            volumeBox = Holder(speaker);
            volumeBox.MouseWheel += OnVolumeWheel;

            // Battery: outline, fill by level, charging bolt, percent text
            var cell = new Grid { Width = 21, Height = 11, VerticalAlignment = VerticalAlignment.Center };
            cell.Children.Add(new Border { Width = 19, Height = 11, HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = On, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2) });
            cell.Children.Add(new Rectangle { Width = 2, Height = 5, HorizontalAlignment = HorizontalAlignment.Right, Fill = On });
            batteryFill = new Rectangle { Height = 7, Width = 0, Margin = new Thickness(2, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Fill = On };
            cell.Children.Add(batteryFill);
            bolt = new Path { Fill = Brushes.Black, Data = Geometry.Parse("M10,1 L6,6 L9,6 L8,10 L12,5 L9,5 Z"), Visibility = Visibility.Collapsed };
            cell.Children.Add(bolt);
            batteryText = new TextBlock { FontSize = 11, Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var battery = new StackPanel { Orientation = Orientation.Horizontal };
            battery.Children.Add(cell);
            battery.Children.Add(batteryText);
            batteryBox = Holder(battery);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(wifiBox);
            row.Children.Add(volumeBox);
            row.Children.Add(batteryBox);

            Root = new Button { Style = barStyle, Height = 32, HorizontalContentAlignment = HorizontalAlignment.Center, Content = row };
            Root.Click += delegate { WinKeyHook.SendWinCombo(0x41); }; // Win+A, Quick settings

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += delegate { Refresh(); };
            Refresh();
            timer.Start();
        }

        static FrameworkElement Holder(UIElement child)
        {
            // Transparent background so tooltips and the mouse wheel hit the whole cell.
            return new Border { Child = child, Background = Brushes.Transparent, Padding = new Thickness(5, 4, 5, 4) };
        }

        static Brush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        void Refresh()
        {
            try { RefreshWifi(); } catch (Exception ex) { Log.Error(ex); }
            try { RefreshVolume(); } catch (Exception ex) { Log.Error(ex); }
            try { RefreshBattery(); } catch (Exception ex) { Log.Error(ex); }
        }

        void RefreshWifi()
        {
            string ssid;
            int quality = wifi.Current(out ssid);
            int level;
            string tip;
            if (quality >= 0)
            {
                level = quality >= 75 ? 4 : quality >= 50 ? 3 : quality >= 25 ? 2 : 1;
                tip = ssid + " - signal " + quality + "%";
            }
            else if (NetworkInterface.GetIsNetworkAvailable())
            {
                level = 4;
                tip = "Wired";
            }
            else
            {
                level = 0;
                tip = "Not connected";
            }
            for (int i = 0; i < 4; i++) wifiBars[i].Fill = i < level ? On : Off;
            wifiBox.ToolTip = tip;
        }

        void RefreshVolume()
        {
            float level;
            bool muted;
            if (!Audio.Get(out level, out muted))
            {
                volumeBox.ToolTip = "No audio device";
                wave1.Visibility = wave2.Visibility = Visibility.Collapsed;
                muteX.Visibility = Visibility.Visible;
                return;
            }
            int pct = (int)Math.Round(level * 100);
            bool silent = muted || pct == 0;
            muteX.Visibility = silent ? Visibility.Visible : Visibility.Collapsed;
            wave1.Visibility = !silent ? Visibility.Visible : Visibility.Collapsed;
            wave2.Visibility = !silent && pct >= 50 ? Visibility.Visible : Visibility.Collapsed;
            volumeBox.ToolTip = "Volume " + pct + "%" + (muted ? " (muted)" : "") + " - scroll to change";
        }

        void OnVolumeWheel(object sender, MouseWheelEventArgs e)
        {
            Audio.Step(e.Delta > 0 ? 0.02f : -0.02f);
            RefreshVolume();
            e.Handled = true;
        }

        void RefreshBattery()
        {
            var ps = WF.SystemInformation.PowerStatus;
            if ((ps.BatteryChargeStatus & WF.BatteryChargeStatus.NoSystemBattery) != 0 || ps.BatteryChargeStatus == WF.BatteryChargeStatus.Unknown)
            {
                batteryBox.Visibility = Visibility.Collapsed;
                return;
            }
            batteryBox.Visibility = Visibility.Visible;
            int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            bool plugged = ps.PowerLineStatus == WF.PowerLineStatus.Online;
            batteryFill.Width = Math.Max(1, 15 * pct / 100.0);
            batteryFill.Fill = plugged ? Charging : pct < 20 ? Low : On;
            bolt.Visibility = plugged ? Visibility.Visible : Visibility.Collapsed;
            batteryText.Text = pct.ToString();
            batteryBox.ToolTip = "Battery " + pct + "%" + (plugged ? " - plugged in" : "");
        }

        public void Dispose()
        {
            timer.Stop();
            wifi.Dispose();
        }
    }

    // Native Wifi API (wlanapi.dll): SSID and signal quality of the connected wireless interface.
    sealed class Wifi : IDisposable
    {
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr valueType);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

        const int InterfaceInfoSize = 532;   // GUID + WCHAR[256] + state
        const int OpcodeCurrentConnection = 7;
        const int SsidLengthOffset = 520, SsidOffset = 524, SignalQualityOffset = 576; // WLAN_CONNECTION_ATTRIBUTES

        IntPtr handle;

        public Wifi()
        {
            uint negotiated;
            if (WlanOpenHandle(2, IntPtr.Zero, out negotiated, out handle) != 0) handle = IntPtr.Zero;
        }

        // Returns signal quality 0-100 of the first connected interface, or -1 when none is connected.
        public int Current(out string ssid)
        {
            ssid = null;
            if (handle == IntPtr.Zero) return -1;
            IntPtr list;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0) return -1;
            try
            {
                int count = Marshal.ReadInt32(list, 0);
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = IntPtr.Add(list, 8 + i * InterfaceInfoSize);
                    var guidBytes = new byte[16];
                    Marshal.Copy(item, guidBytes, 0, 16);
                    var guid = new Guid(guidBytes);
                    int size;
                    IntPtr data;
                    if (WlanQueryInterface(handle, ref guid, OpcodeCurrentConnection, IntPtr.Zero, out size, out data, IntPtr.Zero) != 0) continue;
                    try
                    {
                        if (Marshal.ReadInt32(data, 0) != 1) continue; // wlan_interface_state_connected
                        int len = Math.Min(32, Marshal.ReadInt32(data, SsidLengthOffset));
                        var bytes = new byte[len];
                        Marshal.Copy(IntPtr.Add(data, SsidOffset), bytes, 0, len);
                        ssid = Encoding.UTF8.GetString(bytes);
                        return Marshal.ReadInt32(data, SignalQualityOffset);
                    }
                    finally { WlanFreeMemory(data); }
                }
                return -1;
            }
            finally { WlanFreeMemory(list); }
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { WlanCloseHandle(handle, IntPtr.Zero); handle = IntPtr.Zero; }
        }
    }

    // Core Audio (MMDevice API) master volume of the default output device, declared by hand.
    static class Audio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr notify);
            int UnregisterControlChangeNotify(IntPtr notify);
            int GetChannelCount(out uint count);
            int SetMasterVolumeLevel(float db, ref Guid ctx);
            int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            int GetMasterVolumeLevel(out float db);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint channel, float db, ref Guid ctx);
            int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid ctx);
            int GetChannelVolumeLevel(uint channel, out float db);
            int GetChannelVolumeLevelScalar(uint channel, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        static IAudioEndpointVolume Endpoint()
        {
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out dev) != 0 || dev == null) return null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                object o;
                if (dev.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out o) != 0) return null;
                return (IAudioEndpointVolume)o;
            }
            catch (COMException) { return null; }
        }

        public static bool Get(out float level, out bool muted)
        {
            level = 0;
            muted = false;
            var ep = Endpoint();
            if (ep == null) return false;
            try { return ep.GetMasterVolumeLevelScalar(out level) == 0 && ep.GetMute(out muted) == 0; }
            finally { Marshal.ReleaseComObject(ep); }
        }

        public static void Step(float delta)
        {
            var ep = Endpoint();
            if (ep == null) return;
            try
            {
                float level;
                if (ep.GetMasterVolumeLevelScalar(out level) != 0) return;
                var ctx = Guid.Empty;
                ep.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, level + delta)), ref ctx);
                if (delta > 0) ep.SetMute(false, ref ctx);
            }
            finally { Marshal.ReleaseComObject(ep); }
        }
    }
}
