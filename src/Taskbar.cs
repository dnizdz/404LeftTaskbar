// Left-edge taskbar (see DESIGN.md "Taskbar"). Same exe as the Start menu. C# 5 / .NET Framework 4.8.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace LeftTaskbar
{
    sealed class TaskbarController : IDisposable
    {
        public const double WidthDip = 124;

        const string Xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        WindowStyle='None' ResizeMode='NoResize' Topmost='True' ShowInTaskbar='False'
        Background='#1C1C1C' Width='124' Height='600' Left='-3000' Top='0'
        FontFamily='Segoe UI' FontSize='12' Foreground='#FFFFFF' UseLayoutRounding='True' Title='404LeftTaskbar Taskbar'>
  <Window.Resources>
    <Style x:Key='Bar' TargetType='Button'>
      <Setter Property='Foreground' Value='#FFFFFF'/>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' CornerRadius='4' Padding='{TemplateBinding Padding}' Margin='4,1'>
              <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#14FFFFFF'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='#0AFFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key='TrayBtn' TargetType='Button'>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='Transparent' CornerRadius='4' Width='24' Height='24'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#14FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType='ScrollBar'>
      <Setter Property='Width' Value='4'/>
      <Setter Property='MinWidth' Value='4'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ScrollBar'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='#55FFFFFF' CornerRadius='2'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
            </Track>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <Border Background='#1C1C1C' BorderBrush='#3A3A3A' BorderThickness='0,0,1,0'>
    <DockPanel>
      <Button x:Name='Start' DockPanel.Dock='Top' Style='{StaticResource Bar}' Height='44' HorizontalContentAlignment='Center' ToolTip='Start'>
        <Grid Width='18' Height='18'>
          <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition/></Grid.ColumnDefinitions>
          <Grid.RowDefinitions><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
          <Rectangle x:Name='Q1' Grid.Row='0' Grid.Column='0' Margin='0,0,1,1' Fill='#0078D4'/>
          <Rectangle x:Name='Q2' Grid.Row='0' Grid.Column='1' Margin='1,0,0,1' Fill='#0078D4'/>
          <Rectangle x:Name='Q3' Grid.Row='1' Grid.Column='0' Margin='0,1,1,0' Fill='#0078D4'/>
          <Rectangle x:Name='Q4' Grid.Row='1' Grid.Column='1' Margin='1,1,0,0' Fill='#0078D4'/>
        </Grid>
      </Button>
      <StackPanel DockPanel.Dock='Bottom' Margin='0,4,0,6'>
        <WrapPanel x:Name='Tray' Margin='8,2,8,2'/>
        <ContentControl x:Name='Status' Focusable='False'/>
        <Button x:Name='Desktop' Style='{StaticResource Bar}' Height='28' Padding='8,0' Content='Show desktop' ToolTip='Win+D'/>
        <Button x:Name='Clock' Style='{StaticResource Bar}' Padding='0,4' HorizontalContentAlignment='Center' ToolTip='Notifications (Win+N)'>
          <StackPanel>
            <TextBlock x:Name='Time' FontSize='14' HorizontalAlignment='Center'/>
            <TextBlock x:Name='Day' FontSize='11' Foreground='#A0A0A0' HorizontalAlignment='Center'/>
            <TextBlock x:Name='Date' FontSize='11' Foreground='#A0A0A0' HorizontalAlignment='Center'/>
          </StackPanel>
        </Button>
      </StackPanel>
      <Border DockPanel.Dock='Bottom' Height='1' Background='#3A3A3A' Margin='8,0'/>
      <Border DockPanel.Dock='Top' Height='1' Background='#3A3A3A' Margin='8,0,8,4'/>
      <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
        <StackPanel x:Name='Windows'/>
      </ScrollViewer>
    </DockPanel>
  </Border>
</Window>";

        sealed class Entry { public Button Button; public TextBlock Label; public Image Icon; }

        readonly Window win;
        readonly StackPanel list;
        readonly TextBlock time, day, date;
        readonly Style barStyle;
        readonly StatusArea status;
        readonly Dictionary<IntPtr, Entry> entries = new Dictionary<IntPtr, Entry>();
        readonly DispatcherTimer timer;
        readonly uint appBarMsg, taskbarCreatedMsg;
        readonly uint ownPid = (uint)Process.GetCurrentProcess().Id;
        IntPtr hwnd;
        bool registered;
        TrayHost tray;

        public TaskbarController(MenuController menu, Color accent)
        {
            win = (Window)XamlReader.Parse(Xaml);
            list = (StackPanel)win.FindName("Windows");
            time = (TextBlock)win.FindName("Time");
            day = (TextBlock)win.FindName("Day");
            date = (TextBlock)win.FindName("Date");
            barStyle = (Style)win.FindResource("Bar");
            status = new StatusArea(barStyle);
            ((ContentControl)win.FindName("Status")).Content = status.Root;
            foreach (string q in new[] { "Q1", "Q2", "Q3", "Q4" }) ((System.Windows.Shapes.Rectangle)win.FindName(q)).Fill = new SolidColorBrush(accent);

            ((Button)win.FindName("Start")).Click += delegate { menu.Toggle(); };
            ((Button)win.FindName("Desktop")).Click += delegate { WinKeyHook.SendWinCombo(0x44); }; // Win+D
            ((Button)win.FindName("Clock")).Click += delegate { WinKeyHook.SendWinCombo(0x4E); };   // Win+N
            win.ContextMenu = new ContextMenu();
            win.ContextMenuOpening += delegate { FillBarMenu(win.ContextMenu); };
            win.SourceInitialized += OnSourceInitialized;
            Pins.Changed += delegate { win.Dispatcher.BeginInvoke(new Action(ReloadPins)); };

            appBarMsg = Api.RegisterWindowMessage("404LeftTaskbar.AppBar");
            taskbarCreatedMsg = Api.RegisterWindowMessage("TaskbarCreated");
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += delegate { NativeTaskbar.EnsureHidden(); if (tray != null) tray.Tick(); Refresh(); };
        }

        public void Start()
        {
            NativeTaskbar.Hide();
            win.Show();
            RegisterBar();
            try { tray = new TrayHost((WrapPanel)win.FindName("Tray"), (Style)win.FindResource("TrayBtn")); }
            catch (Exception ex) { Log.Error(ex); tray = null; }
            Refresh();
            timer.Start();
        }

        // Test mode: render the bar to a PNG without touching the Windows taskbar.
        public void Snapshot(string png)
        {
            win.Height = 700;
            win.Show();
            Refresh();
            win.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)win.Width, (int)win.Height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render((FrameworkElement)win.Content);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(png)) enc.Save(fs);
            win.Hide();
        }

        public void Dispose()
        {
            timer.Stop();
            status.Dispose();
            if (registered)
            {
                var d = Data();
                Api.SHAppBarMessage(Api.ABM_REMOVE, ref d);
                registered = false;
            }
            if (tray != null) { tray.Dispose(); tray = null; }
            NativeTaskbar.Restore();
        }

        // ---------- app bar ----------

        void OnSourceInitialized(object sender, EventArgs e)
        {
            hwnd = new WindowInteropHelper(win).Handle;
            int ex = Api.GetWindowLong(hwnd, Api.GWL_EXSTYLE);
            Api.SetWindowLong(hwnd, Api.GWL_EXSTYLE, ex | Api.WS_EX_TOOLWINDOW | Api.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
        }

        Api.APPBARDATA Data()
        {
            var d = new Api.APPBARDATA();
            d.cbSize = (uint)Marshal.SizeOf(typeof(Api.APPBARDATA));
            d.hWnd = hwnd;
            return d;
        }

        void RegisterBar()
        {
            var d = Data();
            d.uCallbackMessage = appBarMsg;
            Api.SHAppBarMessage(Api.ABM_NEW, ref d);
            registered = true;
            SetPos();
        }

        void SetPos()
        {
            var src = PresentationSource.FromVisual(win);
            double scale = src != null ? src.CompositionTarget.TransformToDevice.M11 : 1.0;
            int w = (int)Math.Round(WidthDip * scale);
            var b = WF.Screen.PrimaryScreen.Bounds;
            var d = Data();
            d.uEdge = Api.ABE_LEFT;
            d.rc.Left = b.Left; d.rc.Top = b.Top; d.rc.Right = b.Left + w; d.rc.Bottom = b.Bottom;
            Api.SHAppBarMessage(Api.ABM_QUERYPOS, ref d);
            d.rc.Right = d.rc.Left + w;
            Api.SHAppBarMessage(Api.ABM_SETPOS, ref d);
            Api.MoveWindow(hwnd, d.rc.Left, d.rc.Top, w, d.rc.Bottom - d.rc.Top, true);
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if ((uint)msg == appBarMsg)
            {
                int code = wParam.ToInt32();
                if (code == Api.ABN_POSCHANGED) SetPos();
                else if (code == Api.ABN_FULLSCREENAPP)
                {
                    bool fullscreen = lParam != IntPtr.Zero;
                    win.Topmost = !fullscreen;
                    if (fullscreen) Api.SetWindowPos(hwnd, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0013 /* NOSIZE|NOMOVE|NOACTIVATE */);
                }
                handled = true;
            }
            else if ((uint)msg == taskbarCreatedMsg)
            {
                if (tray != null && tray.RecentlyBroadcast) return IntPtr.Zero; // our own broadcast
                // Explorer restarted: it forgot our app bar and shows its own taskbar again.
                win.Dispatcher.BeginInvoke(new Action(delegate
                {
                    NativeTaskbar.Hide();
                    RegisterBar();
                    if (tray != null)
                    {
                        // Explorer's new tray window is on top now: get back above it, then ask apps to re-add icons to us.
                        tray.KeepOnTop();
                        var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                        later.Tick += delegate { later.Stop(); if (tray != null) { tray.KeepOnTop(); tray.Broadcast(); } };
                        later.Start();
                    }
                }));
            }
            return IntPtr.Zero;
        }

        // ---------- pins and window buttons ----------
        // The bar is one ordered list of keys: "p:<lnk>" for pins and "w:<hwnd>" for windows.
        // A pin is drawn only while its app has no open windows; it stays just before the app's first window,
        // so it reappears in the same place when the app closes. Drag any button to reorder.

        sealed class BarItem { public string Key; public Pin Pin; public IntPtr Window; }

        static readonly Brush Muted = Frozen(Color.FromRgb(0xA0, 0xA0, 0xA0));
        readonly Dictionary<string, Button> pinButtons = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<IntPtr, string> exeCache = new Dictionary<IntPtr, string>();
        readonly List<string> order = new List<string>();
        List<BarItem> items = new List<BarItem>();
        List<Pin> pins = new List<Pin>();
        DateTime pinsLoaded = DateTime.MinValue;
        DateTime lastDragEnd = DateTime.MinValue;
        Point dragStart;
        string dragKey;

        static string PinKey(Pin p) { return "p:" + p.Lnk.ToLowerInvariant(); }
        static string WinKey(IntPtr h) { return "w:" + h.ToInt64(); }
        static IntPtr KeyWindow(string k) { return new IntPtr(long.Parse(k.Substring(2))); }

        void ReloadPins()
        {
            pinsLoaded = DateTime.MinValue;
            Refresh();
        }

        Pin PinFor(IntPtr h)
        {
            string exe = Exe(h);
            if (exe.Length == 0) return null;
            return pins.FirstOrDefault(p => p.Target.Length > 0 && string.Equals(p.Target, exe, StringComparison.OrdinalIgnoreCase));
        }

        void Refresh()
        {
            DateTime now = DateTime.Now;
            time.Text = now.ToShortTimeString();
            day.Text = now.ToString("dddd");
            date.Text = now.ToShortDateString();

            if ((now - pinsLoaded).TotalSeconds > 5)
            {
                pins = Pins.Load();
                pinsLoaded = now;
                var keep = new HashSet<string>(pins.Select(p => p.Lnk), StringComparer.OrdinalIgnoreCase);
                foreach (var k in pinButtons.Keys.Where(k => !keep.Contains(k)).ToList()) pinButtons.Remove(k);
            }
            var pinByKey = new Dictionary<string, Pin>();
            foreach (var p in pins) pinByKey[PinKey(p)] = p;

            var current = TaskWindows.List(ownPid);
            var titles = new Dictionary<IntPtr, string>();
            foreach (var c in current) titles[c.Key] = c.Value;
            foreach (var gone in entries.Keys.Where(k => !Api.IsWindow(k)).ToList()) { entries.Remove(gone); exeCache.Remove(gone); }

            // drop closed windows and removed pins, add new pins at the end
            order.RemoveAll(k => k.StartsWith("p:") ? !pinByKey.ContainsKey(k) : !Api.IsWindow(KeyWindow(k))); // a window hidden for a moment keeps its place
            foreach (var p in pins) if (!order.Contains(PinKey(p))) order.Add(PinKey(p));

            // new windows: next to their pinned app (after its other windows), otherwise at the end
            for (int c = current.Count - 1; c >= 0; c--) // reverse z-order: oldest-looking first
            {
                IntPtr h = current[c].Key;
                string k = WinKey(h);
                if (order.Contains(k)) continue;
                Pin pin = PinFor(h);
                if (pin == null) { order.Add(k); continue; }
                int at = order.IndexOf(PinKey(pin)) + 1;
                while (at < order.Count && order[at].StartsWith("w:") && PinFor(KeyWindow(order[at])) == pin) at++;
                order.Insert(at, k);
            }

            // a running pin sits right before its app's first window
            var running = new HashSet<Pin>();
            foreach (var p in pins)
            {
                string pk = PinKey(p);
                int first = order.FindIndex(k => k.StartsWith("w:") && titles.ContainsKey(KeyWindow(k)) && PinFor(KeyWindow(k)) == p);
                if (first < 0) continue;
                running.Add(p);
                int pi = order.IndexOf(pk);
                if (pi == first - 1) continue;
                order.RemoveAt(pi);
                if (pi < first) first--;
                order.Insert(first, pk);
            }

            IntPtr fg = Api.GetAncestor(Api.GetForegroundWindow(), 3 /* GA_ROOTOWNER */);
            var newItems = new List<BarItem>();
            var desired = new List<UIElement>();
            foreach (string k in order)
            {
                if (k.StartsWith("p:"))
                {
                    Pin p = pinByKey[k];
                    if (running.Contains(p)) continue;
                    newItems.Add(new BarItem { Key = k, Pin = p });
                    desired.Add(PinButton(p));
                    continue;
                }
                IntPtr h = KeyWindow(k);
                if (!titles.ContainsKey(h)) continue; // hidden for now
                Entry e;
                if (!entries.TryGetValue(h, out e)) { e = MakeEntry(h); entries[h] = e; }
                string title = titles[h];
                if (e.Label.Text != title) { e.Label.Text = title; e.Button.ToolTip = title; }
                e.Button.Background = h == fg && !Api.IsIconic(h) ? Active : Brushes.Transparent;
                newItems.Add(new BarItem { Key = k, Window = h });
                desired.Add(e.Button);
            }
            items = newItems;

            bool same = desired.Count == list.Children.Count;
            for (int i = 0; same && i < desired.Count; i++) same = ReferenceEquals(desired[i], list.Children[i]);
            if (!same)
            {
                list.Children.Clear();
                foreach (var d in desired) list.Children.Add(d);
            }
        }

        string Exe(IntPtr h)
        {
            string exe;
            if (!exeCache.TryGetValue(h, out exe)) { exe = TaskWindows.ProcessPath(h) ?? ""; exeCache[h] = exe; }
            return exe;
        }

        static readonly Brush Active = Frozen(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

        static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // ---------- drag to reorder ----------

        void EnableDrag(Button b, string key)
        {
            b.AllowDrop = true;
            b.PreviewMouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { dragStart = e.GetPosition(win); dragKey = key; };
            b.PreviewMouseMove += delegate (object s, MouseEventArgs e)
            {
                if (e.LeftButton != MouseButtonState.Pressed || dragKey != key) return;
                Point p = e.GetPosition(win);
                if (Math.Abs(p.Y - dragStart.Y) < 6 && Math.Abs(p.X - dragStart.X) < 6) return;
                b.Opacity = 0.5;
                try { DragDrop.DoDragDrop(b, new DataObject("404LeftTaskbarKey", key), DragDropEffects.Move); }
                finally
                {
                    b.Opacity = 1;
                    dragKey = null;
                    lastDragEnd = DateTime.Now;
                    Pins.SetOrder(order.Where(k => k.StartsWith("p:")).Select(k => k.Substring(2)));
                }
            };
            b.DragEnter += delegate (object s, DragEventArgs e)
            {
                var moving = e.Data.GetData("404LeftTaskbarKey") as string;
                if (moving == null || moving == key) return;
                int from = order.IndexOf(moving), to = order.IndexOf(key);
                if (from < 0 || to < 0) return;
                order.RemoveAt(from);
                order.Insert(to, moving); // moving down lands after the target, moving up lands before it
                Refresh();
                e.Handled = true;
            };
            b.DragOver += delegate (object s, DragEventArgs e) { e.Effects = DragDropEffects.Move; e.Handled = true; };
        }

        bool JustDragged()
        {
            return (DateTime.Now - lastDragEnd).TotalMilliseconds < 300;
        }

        // ---------- buttons ----------

        Entry MakeEntry(IntPtr h)
        {
            var e = new Entry();
            e.Icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), Source = TaskWindows.Icon(h) };
            RenderOptions.SetBitmapScalingMode(e.Icon, BitmapScalingMode.HighQuality);
            e.Label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var dock = new DockPanel();
            DockPanel.SetDock(e.Icon, Dock.Left);
            dock.Children.Add(e.Icon);
            dock.Children.Add(e.Label);
            e.Button = new Button { Style = barStyle, Height = 30, Padding = new Thickness(8, 0, 6, 0), Content = dock };
            e.Button.Click += delegate { if (!JustDragged()) ActivateWindow(h); };
            e.Button.ContextMenu = new ContextMenu();
            e.Button.ContextMenuOpening += delegate { FillWindowMenu(e.Button.ContextMenu, h); };
            EnableDrag(e.Button, WinKey(h));
            return e;
        }

        Button PinButton(Pin p)
        {
            Button b;
            if (pinButtons.TryGetValue(p.Lnk, out b)) return b;
            var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), Source = Native.FileIcon(p.Lnk) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var label = new TextBlock { Text = p.Name, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var dock = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            dock.Children.Add(icon);
            dock.Children.Add(label);
            b = new Button { Style = barStyle, Height = 30, Padding = new Thickness(8, 0, 6, 0), Content = dock, ToolTip = p.Name };
            b.Click += delegate { if (!JustDragged()) Launch(p); };
            var cm = new ContextMenu();
            cm.Items.Add(Item("Open", delegate { Launch(p); }));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("Unpin from taskbar", delegate { Pins.Unpin(p); }));
            b.ContextMenu = cm;
            EnableDrag(b, PinKey(p));
            pinButtons[p.Lnk] = b;
            return b;
        }

        void FillWindowMenu(ContextMenu cm, IntPtr h)
        {
            cm.Items.Clear();
            string exe = Exe(h);
            Pin pin = PinFor(h);
            cm.Items.Add(Item("Minimize", delegate { Api.ShowWindow(h, Api.SW_MINIMIZE); }));
            cm.Items.Add(Item("Maximize", delegate { Api.ShowWindow(h, Api.SW_MAXIMIZE); Native.ForceForeground(h); }));
            cm.Items.Add(new Separator());
            if (pin != null) cm.Items.Add(Item("Unpin from taskbar", delegate { Pins.Unpin(pin); }));
            else if (exe.Length > 0) cm.Items.Add(Item("Pin to taskbar", delegate { Pins.PinExe(exe); }));
            cm.Items.Add(Item("Close window", delegate { Api.PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero); }));
        }

        static void Launch(Pin p)
        {
            try { Process.Start(new ProcessStartInfo(p.Lnk) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception ex) { Log.Error(ex); }
        }

        // Win+1..9: open the n-th button as shown on the bar, directly (user rule: no group cycling, no minimize).
        public void ActivateSlot(int n)
        {
            Refresh();
            if (n < 1 || n > items.Count) return;
            var it = items[n - 1];
            if (it.Pin != null) { Launch(it.Pin); return; }
            if (Api.IsIconic(it.Window)) Api.ShowWindow(it.Window, Api.SW_RESTORE);
            Native.ForceForeground(it.Window);
        }


        static void ActivateWindow(IntPtr h)
        {
            if (h == Api.GetForegroundWindow() && !Api.IsIconic(h))
            {
                Api.ShowWindow(h, Api.SW_MINIMIZE);
                return;
            }
            if (Api.IsIconic(h)) Api.ShowWindow(h, Api.SW_RESTORE);
            Native.ForceForeground(h);
        }

        // Rebuilt each time it opens, so the update item reflects the current state.
        static void FillBarMenu(ContextMenu cm)
        {
            cm.Items.Clear();
            cm.Items.Add(new MenuItem { Header = AppInfo.Name + " " + AppInfo.VersionText, IsEnabled = false });
            string ready = Updater.ReadyVersion;
            if (ready != null)
                cm.Items.Add(Item("Restart to update (" + ready + ")", delegate { Program.RestartForUpdate = true; Application.Current.Shutdown(); }));
            else
                cm.Items.Add(Item("Check for updates", delegate { CheckForUpdates(); }));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("Task Manager", delegate { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("Exit (restore Windows taskbar)", delegate { Application.Current.Shutdown(); }));
            cm.Items.Add(Item("Uninstall " + AppInfo.Name, delegate
            {
                if (!Installer.ConfirmUninstall()) return;
                Program.UninstallOnExit = true;
                Application.Current.Shutdown();
            }));
        }

        static void CheckForUpdates()
        {
            var dispatcher = Application.Current.Dispatcher;
            var t = new System.Threading.Thread(delegate ()
            {
                string msg;
                try { msg = Updater.Check(); }
                catch (Exception ex) { Log.Error(ex); msg = "Could not check for updates: " + ex.Message; }
                dispatcher.BeginInvoke(new Action(delegate { MessageBox.Show(msg, AppInfo.Name); }));
            });
            t.IsBackground = true;
            t.Start();
        }

        static MenuItem Item(string header, RoutedEventHandler click)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += click;
            return mi;
        }
    }

    // Which top-level windows get a taskbar button (same rules as Alt+Tab).
    static class TaskWindows
    {
        public static List<KeyValuePair<IntPtr, string>> List(uint ownPid)
        {
            var result = new List<KeyValuePair<IntPtr, string>>();
            Api.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (IsTaskWindow(h, ownPid)) result.Add(new KeyValuePair<IntPtr, string>(h, Title(h)));
                return true;
            }, IntPtr.Zero);
            return result;
        }

        static bool IsTaskWindow(IntPtr h, uint ownPid)
        {
            if (!Api.IsWindowVisible(h)) return false;
            int ex = Api.GetWindowLong(h, Api.GWL_EXSTYLE);
            bool appWindow = (ex & Api.WS_EX_APPWINDOW) != 0;
            if (!appWindow)
            {
                if ((ex & Api.WS_EX_TOOLWINDOW) != 0) return false;
                if ((ex & Api.WS_EX_NOACTIVATE) != 0) return false;
                if (Api.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return false;
            }
            int cloaked;
            if (Api.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, 4) == 0 && cloaked != 0) return false;
            if (Api.GetWindowTextLength(h) == 0) return false;
            uint pid;
            Api.GetWindowThreadProcessId(h, out pid);
            if (pid == ownPid) return false;
            string cls = ClassName(h);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
            return true;
        }

        public static string ClassName(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Api.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        static string Title(IntPtr h)
        {
            var sb = new StringBuilder(Api.GetWindowTextLength(h) + 1);
            Api.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static ImageSource Icon(IntPtr h)
        {
            IntPtr icon = WindowIcon(h, 2 /* ICON_SMALL2 */);
            if (icon == IntPtr.Zero) icon = WindowIcon(h, 0 /* ICON_SMALL */);
            if (icon == IntPtr.Zero) icon = WindowIcon(h, 1 /* ICON_BIG */);
            if (icon == IntPtr.Zero) icon = Api.GetClassLongPtr(h, -34 /* GCLP_HICONSM */);
            if (icon == IntPtr.Zero) icon = Api.GetClassLongPtr(h, -14 /* GCLP_HICON */);
            if (icon != IntPtr.Zero)
            {
                try
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src; // not our icon handle: do not destroy it
                }
                catch (Exception) { }
            }
            string exe = ProcessPath(h);
            return exe != null ? Native.FileIcon(exe) : null;
        }

        static IntPtr WindowIcon(IntPtr h, int type)
        {
            IntPtr result;
            if (Api.SendMessageTimeout(h, 0x007F /* WM_GETICON */, new IntPtr(type), IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, 50, out result) == IntPtr.Zero) return IntPtr.Zero;
            return result;
        }

        public static string ProcessPath(IntPtr h)
        {
            uint pid;
            Api.GetWindowThreadProcessId(h, out pid);
            IntPtr p = Api.OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (p == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Api.QueryFullProcessImageName(p, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { Api.CloseHandle(p); }
        }
    }

    // Hides the Windows taskbar while ours runs; restores it on exit or with --restore-native.
    static class NativeTaskbar
    {
        static readonly string StateFile = Path.Combine(
            AppInfo.DataDir, "native-taskbar-state.txt");

        public static void Hide()
        {
            IntPtr tray = ExplorerTray();
            if (tray == IntPtr.Zero) return;
            if (!File.Exists(StateFile))
            {
                // Remember the user's own setting once, so a crash and restart never records our auto-hide as "original".
                Directory.CreateDirectory(Path.GetDirectoryName(StateFile));
                File.WriteAllText(StateFile, GetState(tray).ToString());
            }
            SetState(tray, Api.ABS_AUTOHIDE); // auto-hide frees the screen space it reserved
            EnsureHidden();
        }

        public static void EnsureHidden()
        {
            foreach (IntPtr h in Trays()) if (Api.IsWindowVisible(h)) Api.ShowWindow(h, Api.SW_HIDE);
        }

        public static void Restore()
        {
            IntPtr tray = ExplorerTray();
            if (tray != IntPtr.Zero && File.Exists(StateFile))
            {
                int state;
                if (int.TryParse(File.ReadAllText(StateFile).Trim(), out state)) SetState(tray, state);
            }
            foreach (IntPtr h in Trays()) Api.ShowWindow(h, Api.SW_SHOW);
            if (File.Exists(StateFile)) File.Delete(StateFile);
        }

        // Explorer's taskbar window. FindWindow would return our own tray window (TrayHost), so skip our process.
        public static IntPtr ExplorerTray()
        {
            foreach (IntPtr h in Trays()) if (TaskWindows.ClassName(h) == "Shell_TrayWnd") return h;
            return IntPtr.Zero;
        }

        static List<IntPtr> Trays()
        {
            uint own = (uint)Process.GetCurrentProcess().Id;
            var r = new List<IntPtr>();
            Api.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                string c = TaskWindows.ClassName(h);
                uint pid;
                Api.GetWindowThreadProcessId(h, out pid);
                if (pid != own && (c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd")) r.Add(h);
                return true;
            }, IntPtr.Zero);
            return r;
        }

        static int GetState(IntPtr tray)
        {
            var d = new Api.APPBARDATA();
            d.cbSize = (uint)Marshal.SizeOf(typeof(Api.APPBARDATA));
            d.hWnd = tray;
            return Api.SHAppBarMessage(Api.ABM_GETSTATE, ref d).ToInt32();
        }

        static void SetState(IntPtr tray, int state)
        {
            var d = new Api.APPBARDATA();
            d.cbSize = (uint)Marshal.SizeOf(typeof(Api.APPBARDATA));
            d.hWnd = tray;
            d.lParam = new IntPtr(state);
            Api.SHAppBarMessage(Api.ABM_SETSTATE, ref d);
        }
    }

    static class Api
    {
        public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETSTATE = 4, ABM_SETSTATE = 10;
        public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;
        public const uint ABE_LEFT = 0;
        public const int ABS_AUTOHIDE = 1;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
        public const int SW_HIDE = 0, SW_SHOW = 5, SW_MINIMIZE = 6, SW_MAXIMIZE = 3, SW_RESTORE = 9;

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA { public uint cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }

        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc fn, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] public static extern IntPtr GetClassLongPtr(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool repaint);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder sb, ref int size);
    }
}
