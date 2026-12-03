// 404LeftTaskbar - classic two-column Start menu (see DESIGN.md).
// Built with the .NET Framework 4.8 csc.exe (C# 5): no string interpolation, no ?. operator.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace LeftTaskbar
{
    static class Program
    {
        // Set from the bar's menu; acted on after the bar has closed and the Windows taskbar is restored.
        public static bool RestartForUpdate, UninstallOnExit;

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Contains("--restore-native"))
            {
                // Safety command: bring the Windows taskbar back (exit the running copy first).
                NativeTaskbar.Restore();
                return 0;
            }

            bool testMode = args.Any(a => a.StartsWith("--snapshot"));
            if (!testMode && Updater.ApplyPendingAtStart()) return 0; // the updated copy is starting instead

            bool created;
            var mutex = new Mutex(true, "Local\\404LeftTaskbar.Single", out created);
            var toggleEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\404LeftTaskbar.Toggle");
            if (!created && !testMode)
            {
                // Already running: a second launch toggles the menu of the running instance.
                toggleEvent.Set();
                return 0;
            }

            if (!testMode && !Installer.IsInstalledCopy())
            {
                // Started from a download: offer to install, then hand over to the installed copy.
                bool install = Installer.AskInstall();
                mutex.ReleaseMutex();
                mutex.Dispose();
                if (!install) return 0;
                try { Installer.Install(); Process.Start(AppInfo.InstalledExe); }
                catch (Exception ex)
                {
                    Log.Error(ex);
                    MessageBox.Show("Install failed: " + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
                return 0;
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Theme.Apply(app);
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Log.Error(e.ExceptionObject); };
            app.DispatcherUnhandledException += delegate (object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                Log.Error(e.Exception);
                e.Handled = true; // keep running; one bad action should not kill the menu
            };

            MenuController menu;
            try { menu = new MenuController(); }
            catch (Exception ex) { Log.Error(ex); return 1; }

            int snap = Array.IndexOf(args, "--snapshot");
            if (snap >= 0 && snap + 1 < args.Length)
            {
                // Test mode: render the menu to a PNG and exit. Captures only this window, never the screen.
                try { menu.Snapshot(args[snap + 1]); } catch (Exception ex) { Log.Error(ex); return 1; }
                return 0;
            }

            bool useTaskbar = !args.Contains("--no-taskbar");
            TaskbarController taskbar = null;
            if (useTaskbar)
            {
                try { taskbar = new TaskbarController(menu, menu.AccentColor); }
                catch (Exception ex) { Log.Error(ex); return 1; }
                MenuController.AnchorTopLeft = true;
            }

            int snapBar = Array.IndexOf(args, "--snapshot-bar");
            if (snapBar >= 0 && snapBar + 1 < args.Length && taskbar != null)
            {
                try { taskbar.Snapshot(args[snapBar + 1]); } catch (Exception ex) { Log.Error(ex); return 1; }
                return 0;
            }

            Action toggle = new Action(menu.Toggle);

            Action<int> winNumber = null;
            if (taskbar != null)
            {
                var tb = taskbar;
                winNumber = delegate (int n) { app.Dispatcher.BeginInvoke(new Action(delegate { tb.ActivateSlot(n); })); };
            }
            var hook = new WinKeyHook(delegate { app.Dispatcher.BeginInvoke(toggle); }, winNumber);

            var waiter = new Thread(delegate ()
            {
                while (toggleEvent.WaitOne()) app.Dispatcher.BeginInvoke(toggle);
            });
            waiter.IsBackground = true;
            waiter.Start();

            var tray = new WF.NotifyIcon();
            tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(AppInfo.CurrentExe) ?? System.Drawing.SystemIcons.Application;
            tray.Text = AppInfo.Name;
            var trayMenu = new WF.ContextMenuStrip();
            trayMenu.Items.Add("Open menu", null, delegate { menu.Show(); });
            trayMenu.Items.Add("Exit", null, delegate { app.Shutdown(); });
            tray.ContextMenuStrip = trayMenu;
            tray.MouseClick += delegate (object s, WF.MouseEventArgs e) { if (e.Button == WF.MouseButtons.Left) menu.Toggle(); };
            tray.Visible = taskbar == null; // with our own bar, Exit lives in the bar's right-click menu

            if (taskbar != null)
            {
                try { taskbar.Start(); }
                catch (Exception ex) { Log.Error(ex); taskbar.Dispose(); taskbar = null; }
                // Sign-out or shutdown: give the Windows taskbar back so the next sign-in is never left without one.
                app.SessionEnding += delegate { if (taskbar != null) taskbar.Dispose(); };
            }

            if (args.Contains("--show")) app.Dispatcher.BeginInvoke(toggle);
            Updater.StartBackgroundChecks();

            app.Run();

            if (taskbar != null) taskbar.Dispose(); // restores the Windows taskbar
            tray.Visible = false;
            tray.Dispose();
            hook.Dispose();
            mutex.ReleaseMutex(); // free the single-instance lock before an updated copy starts
            mutex.Dispose();
            try
            {
                if (UninstallOnExit) Installer.RemoveAfterExit();
                else if (RestartForUpdate) Updater.SwapAndLaunch();
            }
            catch (Exception ex) { Log.Error(ex); }
            return 0;
        }
    }

    // Low-level keyboard hook. A lone Win key press toggles the menu.
    // Win + another key is replayed to Windows so shortcuts (Win+E, Win+D, ...) keep working.
    sealed class WinKeyHook : IDisposable
    {
        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C;
        const uint LLKHF_EXTENDED = 0x01;
        const uint KEYEVENTF_EXTENDEDKEY = 0x01, KEYEVENTF_KEYUP = 0x02;
        static readonly IntPtr Marker = new IntPtr(0x53544D4E); // tags our own injected input

        delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint ms, IntPtr fn);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        const uint WM_TIMER = 0x0113, WM_QUIT = 0x0012;

        readonly LowLevelProc proc; // kept as a field so the GC does not collect the callback
        IntPtr handle;
        uint hookThreadId;
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        readonly Action onWinTap;
        readonly Action<int> onWinNumber;
        uint heldWin;      // Win key currently held, 0 if none
        bool used;         // another key was pressed while Win was held
        bool injected;     // we replayed Win-down to Windows for this press
        uint swallowUp;    // key-up to drop for a Win+number we handled

        public WinKeyHook(Action onWinTap, Action<int> onWinNumber)
        {
            this.onWinTap = onWinTap;
            this.onWinNumber = onWinNumber;
            proc = Callback;
            // The hook lives on its own thread with its own message loop. Windows silently removes a
            // low-level hook whose thread is slow to answer (about 1 s), so it must never share the UI thread.
            var ready = new ManualResetEvent(false);
            var t = new Thread(delegate ()
            {
                hookThreadId = GetCurrentThreadId();
                Install();
                SetTimer(IntPtr.Zero, UIntPtr.Zero, 30000, IntPtr.Zero); // safety net: re-register every 30 s
                ready.Set();
                MSG m;
                while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
                {
                    if (m.message == WM_TIMER) Install();
                }
                if (handle != IntPtr.Zero) UnhookWindowsHookEx(handle);
            });
            t.IsBackground = true;
            t.Name = "WinKeyHook";
            t.Start();
            ready.WaitOne(2000);
        }

        // (Re)registers the hook. Windows gives no notice when it removes one, so this runs every 30 s.
        void Install()
        {
            IntPtr fresh = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
            if (fresh == IntPtr.Zero)
            {
                Log.Error("keyboard hook registration failed, error " + Marshal.GetLastWin32Error());
                return;
            }
            IntPtr old = handle;
            handle = fresh;
            if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
        }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                int msg = wParam.ToInt32();
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                bool isWin = k.vkCode == VK_LWIN || k.vkCode == VK_RWIN;

                if (k.dwExtraInfo != Marker)
                {
                    if (isWin)
                    {
                        if (down)
                        {
                            if (heldWin == 0) { heldWin = k.vkCode; used = false; injected = false; }
                            if (!injected) return new IntPtr(1);
                        }
                        else if (up && k.vkCode == heldWin)
                        {
                            heldWin = 0;
                            if (!used) { onWinTap(); return new IntPtr(1); }
                            if (!injected) return new IntPtr(1); // Windows never saw this Win press
                        }
                    }
                    else if (heldWin != 0 && down)
                    {
                        used = true;
                        bool digit = k.vkCode >= 0x31 && k.vkCode <= 0x39;
                        if (digit && !injected && onWinNumber != null && !ModifierHeld())
                        {
                            // Win+1..9 goes to our taskbar, not the hidden Windows one.
                            onWinNumber((int)k.vkCode - 0x30);
                            swallowUp = k.vkCode;
                            return new IntPtr(1);
                        }
                        if (!injected)
                        {
                            injected = true;
                            uint ext = (k.flags & LLKHF_EXTENDED) != 0 ? KEYEVENTF_EXTENDEDKEY : 0;
                            Inject(new[] { Key(heldWin, KEYEVENTF_EXTENDEDKEY), Key(k.vkCode, ext) });
                            return new IntPtr(1);
                        }
                    }
                    else if (up && swallowUp != 0 && k.vkCode == swallowUp)
                    {
                        swallowUp = 0;
                        return new IntPtr(1);
                    }
                }
            }
            return CallNextHookEx(handle, nCode, wParam, lParam);
        }

        static bool ModifierHeld()
        {
            return (GetAsyncKeyState(0x10) & 0x8000) != 0 || (GetAsyncKeyState(0x11) & 0x8000) != 0 || (GetAsyncKeyState(0x12) & 0x8000) != 0;
        }

        static INPUT Key(uint vk, uint flags)
        {
            var i = new INPUT();
            i.type = 1; // INPUT_KEYBOARD
            i.u.ki.wVk = (ushort)vk;
            i.u.ki.dwFlags = flags;
            i.u.ki.dwExtraInfo = Marker;
            return i;
        }

        // Presses Win + key (used by taskbar buttons: Win+A, Win+D, Win+N). Tagged so the hook ignores it.
        public static void SendWinCombo(uint vk)
        {
            Inject(new[]
            {
                Key(VK_LWIN, KEYEVENTF_EXTENDEDKEY), Key(vk, 0),
                Key(vk, KEYEVENTF_KEYUP), Key(VK_LWIN, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP)
            });
        }

        static void Inject(INPUT[] inputs)
        {
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public void Dispose()
        {
            if (hookThreadId != 0) PostThreadMessage(hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
    }

    sealed class Node
    {
        public string Name;
        public string Path;
        public bool IsFolder;
        public bool Expanded;
        public List<Node> Children = new List<Node>();
    }

    sealed class MenuController
    {
        const string Xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        WindowStyle='None' AllowsTransparency='True' Background='Transparent' ResizeMode='NoResize'
        Topmost='True' ShowInTaskbar='False' Width='440' Height='580'
        FontFamily='Segoe UI' FontSize='13' Foreground='#FFFFFF' UseLayoutRounding='True' Title='404LeftTaskbar'>
  <Window.Resources>
    <SolidColorBrush x:Key='Accent' Color='#0078D4'/>
    <Style TargetType='ListBoxItem'>
      <Setter Property='Foreground' Value='#FFFFFF'/>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ListBoxItem'>
            <Border x:Name='Bd' Background='Transparent' CornerRadius='4' BorderThickness='1' BorderBrush='Transparent' Padding='8,0' MinHeight='32'>
              <ContentPresenter VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#14FFFFFF'/></Trigger>
              <Trigger Property='IsSelected' Value='True'>
                <Setter TargetName='Bd' Property='Background' Value='#14FFFFFF'/>
                <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Accent}'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key='Link' TargetType='Button'>
      <Setter Property='Foreground' Value='#FFFFFF'/>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Bd' Background='{TemplateBinding Background}' CornerRadius='4' Padding='8,0' Height='32'>
              <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#14FFFFFF'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='#0AFFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='HorizontalContentAlignment' Value='Left'/>
    </Style>
    <Style TargetType='ScrollBar'>
      <Setter Property='Width' Value='6'/>
      <Setter Property='MinWidth' Value='6'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ScrollBar'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.Thumb>
                <Thumb>
                  <Thumb.Template>
                    <ControlTemplate TargetType='Thumb'><Border Background='#55FFFFFF' CornerRadius='3'/></ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <Border Background='#F5202020' BorderBrush='#3A3A3A' BorderThickness='1' CornerRadius='8'>
    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='280'/>
        <ColumnDefinition Width='*'/>
      </Grid.ColumnDefinitions>
      <DockPanel Grid.Column='0' Margin='8'>
        <TextBox x:Name='Search' DockPanel.Dock='Top' Height='32' Foreground='#FFFFFF' CaretBrush='#FFFFFF' FontSize='13'>
          <TextBox.Template>
            <ControlTemplate TargetType='TextBox'>
              <Border x:Name='Bd' Background='#2D2D2D' BorderBrush='#3A3A3A' BorderThickness='1' CornerRadius='4' Padding='8,0'>
                <Grid VerticalAlignment='Center'>
                  <TextBlock x:Name='Ph' Text='Search programs and files' Foreground='#A0A0A0' Visibility='Collapsed' Margin='2,0,0,0'/>
                  <ScrollViewer x:Name='PART_ContentHost'/>
                </Grid>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property='Text' Value=''><Setter TargetName='Ph' Property='Visibility' Value='Visible'/></Trigger>
                <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </TextBox.Template>
        </TextBox>
        <ListBox x:Name='List' Margin='0,8,0,0' Background='Transparent' BorderThickness='0'
                 ScrollViewer.HorizontalScrollBarVisibility='Disabled' ScrollViewer.VerticalScrollBarVisibility='Auto'/>
      </DockPanel>
      <Border Grid.Column='1' Background='#2B2B2B' CornerRadius='0,8,8,0'>
        <DockPanel Margin='8'>
          <TextBlock x:Name='UserName' DockPanel.Dock='Top' FontSize='14' FontFamily='Segoe UI Semibold' Margin='8,7,8,10' TextTrimming='CharacterEllipsis'/>
          <Grid DockPanel.Dock='Bottom' Margin='0,8,0,0'>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='32'/>
            </Grid.ColumnDefinitions>
            <Button x:Name='PowerMain' Grid.Column='0' Style='{StaticResource Link}' Background='#3A3A3A' Content='Shut down' Margin='0,0,2,0'/>
            <Button x:Name='PowerMore' Grid.Column='1' Style='{StaticResource Link}' Background='#3A3A3A' Content='v' HorizontalContentAlignment='Center'/>
          </Grid>
          <StackPanel x:Name='Links'/>
        </DockPanel>
      </Border>
    </Grid>
  </Border>
</Window>";

        readonly Window win;
        readonly TextBox search;
        readonly ListBox list;
        readonly StackPanel links;
        readonly Dictionary<string, ImageSource> iconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        readonly string pinnedFile;
        Node root = new Node();

        public MenuController()
        {
            win = (Window)XamlReader.Parse(Xaml);
            search = (TextBox)win.FindName("Search");
            list = (ListBox)win.FindName("List");
            links = (StackPanel)win.FindName("Links");
            ((TextBlock)win.FindName("UserName")).Text = Environment.UserName;

            string dataDir = System.IO.Path.Combine(AppInfo.DataDir);
            Directory.CreateDirectory(dataDir);
            pinnedFile = System.IO.Path.Combine(dataDir, "pinned.txt");

            ApplyAccent();
            BuildLinks();
            BuildPower();

            win.Deactivated += delegate { Hide(); };
            win.PreviewKeyDown += OnWindowKey;
            search.TextChanged += delegate { Rebuild(); };
            search.PreviewKeyDown += OnSearchKey;
            list.PreviewKeyDown += OnListKey;
        }

        // ---------- show / hide ----------

        public void Toggle()
        {
            if (win.IsVisible) Hide(); else Show();
        }

        public void Show()
        {
            root = LoadPrograms();
            search.Text = "";
            Rebuild();
            Position();
            win.Show();
            Native.ForceForeground(new WindowInteropHelper(win).Handle);
            win.Activate();
            search.Focus();
            Keyboard.Focus(search);
        }

        public void Snapshot(string pngPath)
        {
            Show();
            win.UpdateLayout();
            var content = (FrameworkElement)win.Content;
            var bmp = new RenderTargetBitmap((int)win.Width, (int)win.Height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(content);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(pngPath)) enc.Save(fs);
            Hide();
        }

        public void Hide()
        {
            if (win.IsVisible) win.Hide();
        }

        void Position()
        {
            Rect wa = SystemParameters.WorkArea;
            int edge = Native.TaskbarEdge();
            double w = win.Width, h = win.Height;
            double left = wa.Left, top = wa.Bottom - h; // bottom taskbar: bottom-left
            if (edge == Native.ABE_LEFT || edge == Native.ABE_TOP) top = wa.Top;
            if (edge == Native.ABE_RIGHT) { left = wa.Right - w; top = wa.Top; }
            if (AnchorTopLeft) { left = wa.Left; top = wa.Top; } // our own left taskbar: Start button is at the top
            win.Left = left;
            win.Top = top;
        }

        void ApplyAccent()
        {
            Color c = Color.FromRgb(0x00, 0x78, 0xD4);
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null);
            if (v is int)
            {
                int abgr = (int)v;
                c = Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
            }
            AccentColor = c;
            win.Resources["Accent"] = new SolidColorBrush(c);
        }

        public Color AccentColor { get; private set; }

        // Set when our own taskbar runs: open the menu at the top-left of the work area.
        public static bool AnchorTopLeft;

        // ---------- data ----------

        static readonly string[] LaunchExts = { ".lnk", ".url", ".appref-ms", ".exe" };

        static Node LoadPrograms()
        {
            var r = new Node { IsFolder = true, Name = "" };
            Scan(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"), r);
            Scan(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"), r);
            Sort(r);
            Prune(r);
            return r;
        }

        static void Scan(string dir, Node parent)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = System.IO.Path.GetFileName(sub);
                    Node f = parent.Children.FirstOrDefault(n => n.IsFolder && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (f == null) { f = new Node { IsFolder = true, Name = name, Path = sub }; parent.Children.Add(f); }
                    Scan(sub, f);
                }
                foreach (string file in Directory.GetFiles(dir))
                {
                    string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
                    if (!LaunchExts.Contains(ext)) continue;
                    string name = System.IO.Path.GetFileNameWithoutExtension(file);
                    if (parent.Children.Any(n => !n.IsFolder && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                    parent.Children.Add(new Node { Name = name, Path = file });
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        static void Sort(Node n)
        {
            n.Children = n.Children.Where(c => !c.IsFolder).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Concat(n.Children.Where(c => c.IsFolder).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
            foreach (var c in n.Children) if (c.IsFolder) Sort(c);
        }

        static bool Prune(Node n)
        {
            if (!n.IsFolder) return true;
            n.Children = n.Children.Where(Prune).ToList();
            return n.Children.Count > 0;
        }

        static IEnumerable<Node> Leaves(Node n)
        {
            foreach (var c in n.Children)
            {
                if (c.IsFolder) { foreach (var l in Leaves(c)) yield return l; }
                else yield return c;
            }
        }

        List<Node> LoadPinned()
        {
            var result = new List<Node>();
            if (!File.Exists(pinnedFile)) return result;
            foreach (string line in File.ReadAllLines(pinnedFile))
            {
                string p = line.Trim();
                if (p.Length == 0 || !File.Exists(p)) continue;
                result.Add(new Node { Name = System.IO.Path.GetFileNameWithoutExtension(p), Path = p });
            }
            return result;
        }

        void SetPinned(string path, bool pin)
        {
            var paths = LoadPinned().Select(n => n.Path).ToList();
            paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (pin) paths.Add(path);
            File.WriteAllLines(pinnedFile, paths);
            Rebuild();
        }

        // ---------- list ----------

        void Rebuild()
        {
            list.Items.Clear();
            string q = search.Text.Trim();
            var pinned = LoadPinned();

            if (q.Length > 0)
            {
                var all = pinned.Concat(Leaves(root))
                    .GroupBy(n => n.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                    .Where(n => n.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0)
                    .OrderBy(n => n.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
                    .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Take(50).ToList();
                if (all.Count == 0) AddHeader("No results");
                foreach (var n in all) AddRow(n, 0, pinned);
                if (list.Items.Count > 0 && all.Count > 0) list.SelectedIndex = 0;
                return;
            }

            if (pinned.Count > 0)
            {
                AddHeader("Pinned");
                foreach (var n in pinned) AddRow(n, 0, pinned);
            }
            AddHeader("All Programs");
            AddTree(root, 0, pinned);
        }

        void AddTree(Node parent, int depth, List<Node> pinned)
        {
            foreach (var n in parent.Children)
            {
                AddRow(n, depth, pinned);
                if (n.IsFolder && n.Expanded) AddTree(n, depth + 1, pinned);
            }
        }

        static readonly ControlTemplate HeaderTemplate = MakeHeaderTemplate();

        static ControlTemplate MakeHeaderTemplate()
        {
            var t = new ControlTemplate(typeof(ListBoxItem));
            t.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            t.Seal();
            return t;
        }

        void AddHeader(string text)
        {
            var t = new TextBlock { Text = text, FontSize = 11, FontFamily = new FontFamily("Segoe UI Semibold"), Foreground = Brush("#A0A0A0"), Margin = new Thickness(8, 8, 0, 4) };
            // plain label row: no hover or selection chrome
            var holder = new ListBoxItem { IsEnabled = false, Focusable = false };
            holder.Template = HeaderTemplate;
            holder.Content = t;
            list.Items.Add(holder);
        }

        void AddRow(Node n, int depth, List<Node> pinned)
        {
            var dock = new DockPanel { Margin = new Thickness(depth * 16, 0, 0, 0), LastChildFill = true };
            if (n.IsFolder)
            {
                var chev = new TextBlock { Text = n.Expanded ? "v" : ">", Foreground = Brush("#A0A0A0"), Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(chev, Dock.Right);
                dock.Children.Add(chev);
            }
            var img = new Image { Width = 20, Height = 20, Source = Icon(n.Path), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(img, Dock.Left);
            dock.Children.Add(img);
            dock.Children.Add(new TextBlock { Text = n.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

            var item = new ListBoxItem { Content = dock, Tag = n };
            item.MouseLeftButtonUp += delegate { Activate(n); };
            if (!n.IsFolder) item.ContextMenu = BuildContext(n, pinned);
            list.Items.Add(item);
        }

        ContextMenu BuildContext(Node n, List<Node> pinned)
        {
            bool isPinned = pinned.Any(p => string.Equals(p.Path, n.Path, StringComparison.OrdinalIgnoreCase));
            var cm = new ContextMenu();
            cm.Items.Add(MakeItem("Open", delegate { Launch(n.Path, false); }));
            cm.Items.Add(MakeItem("Run as administrator", delegate { Launch(n.Path, true); }));
            cm.Items.Add(MakeItem("Open file location", delegate
            {
                Hide();
                Process.Start("explorer.exe", "/select,\"" + n.Path + "\"");
            }));
            cm.Items.Add(new Separator());
            cm.Items.Add(MakeItem("Pin to taskbar", delegate { Pins.PinShortcut(n.Path); }));
            cm.Items.Add(MakeItem(isPinned ? "Unpin from Start menu" : "Pin to Start menu", delegate { SetPinned(n.Path, !isPinned); }));
            return cm;
        }

        static MenuItem MakeItem(string header, RoutedEventHandler click)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += click;
            return mi;
        }

        void Activate(Node n)
        {
            if (n.IsFolder)
            {
                n.Expanded = !n.Expanded;
                Rebuild();
                foreach (ListBoxItem it in list.Items)
                {
                    if (it.Tag == n) { list.SelectedItem = it; it.Focus(); it.BringIntoView(); break; }
                }
                return;
            }
            Launch(n.Path, false);
        }

        void Launch(string target, bool admin)
        {
            Hide();
            try
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (admin) psi.Verb = "runas";
                Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception) { } // UAC cancelled or target missing
        }

        // ---------- keyboard ----------

        void OnWindowKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
        }

        void OnSearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                FocusRow(list.SelectedIndex >= 0 ? list.SelectedIndex : FirstRow());
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                var it = list.SelectedItem as ListBoxItem ?? RowAt(FirstRow());
                if (it != null && it.Tag is Node) Activate((Node)it.Tag);
                e.Handled = true;
            }
        }

        void OnListKey(object sender, KeyEventArgs e)
        {
            var it = list.SelectedItem as ListBoxItem;
            Node n = it != null ? it.Tag as Node : null;
            if (e.Key == Key.Enter && n != null) { Activate(n); e.Handled = true; }
            else if (e.Key == Key.Right && n != null && n.IsFolder && !n.Expanded) { Activate(n); e.Handled = true; }
            else if (e.Key == Key.Left && n != null && n.IsFolder && n.Expanded) { Activate(n); e.Handled = true; }
            else if (e.Key == Key.Up && list.SelectedIndex <= FirstRow()) { search.Focus(); e.Handled = true; }
            else if (e.Key != Key.Up && e.Key != Key.Down && e.Key != Key.PageUp && e.Key != Key.PageDown
                     && e.Key != Key.Home && e.Key != Key.End && e.Key != Key.Tab && e.Key != Key.Apps
                     && Keyboard.Modifiers == ModifierKeys.None)
            {
                search.Focus(); // typing anywhere goes to search
            }
        }

        int FirstRow()
        {
            for (int i = 0; i < list.Items.Count; i++) if (((ListBoxItem)list.Items[i]).Tag is Node) return i;
            return -1;
        }

        ListBoxItem RowAt(int i)
        {
            return i >= 0 && i < list.Items.Count ? (ListBoxItem)list.Items[i] : null;
        }

        void FocusRow(int i)
        {
            var it = RowAt(i);
            if (it == null) return;
            list.SelectedItem = it;
            it.Focus();
            it.BringIntoView();
        }

        // ---------- right column ----------

        void BuildLinks()
        {
            AddLink("Documents", "shell:Personal");
            AddLink("Downloads", "shell:Downloads");
            AddLink("Pictures", "shell:My Pictures");
            AddLink("Music", "shell:My Music");
            AddLink("This PC", "shell:MyComputerFolder");
            AddSeparator();
            AddLink("Control Panel", "control.exe");
            AddLink("Settings", "ms-settings:");
            AddLink("Run...", "shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}");
        }

        void AddLink(string text, string target)
        {
            var b = new Button { Content = text, Style = (Style)win.FindResource("Link") };
            b.Click += delegate
            {
                Hide();
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) Process.Start("explorer.exe", target);
                else Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            };
            links.Children.Add(b);
        }

        void AddSeparator()
        {
            links.Children.Add(new Border { Height = 1, Background = Brush("#3A3A3A"), Margin = new Thickness(8, 6, 8, 6) });
        }

        void BuildPower()
        {
            var main = (Button)win.FindName("PowerMain");
            var more = (Button)win.FindName("PowerMore");
            main.Click += delegate { Power("shutdown"); };
            var cm = new ContextMenu();
            cm.Items.Add(MakeItem("Sleep", delegate { Power("sleep"); }));
            cm.Items.Add(MakeItem("Restart", delegate { Power("restart"); }));
            cm.Items.Add(MakeItem("Shut down", delegate { Power("shutdown"); }));
            cm.Items.Add(new Separator());
            cm.Items.Add(MakeItem("Sign out", delegate { Power("signout"); }));
            cm.Items.Add(MakeItem("Lock", delegate { Power("lock"); }));
            more.ContextMenu = cm;
            more.Click += delegate
            {
                cm.PlacementTarget = more;
                cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
                cm.IsOpen = true;
            };
        }

        void Power(string action)
        {
            Hide();
            switch (action)
            {
                case "sleep": WF.Application.SetSuspendState(WF.PowerState.Suspend, false, false); break;
                case "lock": Native.LockWorkStation(); break;
                case "shutdown": RunHidden("shutdown.exe", "/s /t 0"); break;
                case "restart": RunHidden("shutdown.exe", "/r /t 0"); break;
                case "signout": RunHidden("shutdown.exe", "/l"); break;
            }
        }

        static void RunHidden(string exe, string args)
        {
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
        }

        // ---------- helpers ----------

        static SolidColorBrush Brush(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        ImageSource Icon(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            ImageSource src;
            if (iconCache.TryGetValue(path, out src)) return src;
            src = Native.FileIcon(path);
            iconCache[path] = src;
            return src;
        }
    }

    static class Log
    {
        public static void Info(string msg) { Error("INFO " + msg); }

        public static void Error(object ex)
        {
            try
            {
                string dir = Path.Combine(AppInfo.DataDir);
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "error.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + ex + Environment.NewLine);
            }
            catch { }
        }
    }

    static class Native
    {
        public const int ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA { public uint cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon; public int iIcon; public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr pid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] public static extern bool LockWorkStation();

        public static int TaskbarEdge()
        {
            var d = new APPBARDATA();
            d.cbSize = (uint)Marshal.SizeOf(typeof(APPBARDATA));
            if (SHAppBarMessage(5 /* ABM_GETTASKBARPOS */, ref d) == IntPtr.Zero) return ABE_BOTTOM;
            return (int)d.uEdge;
        }

        public static ImageSource FileIcon(string path)
        {
            var info = new SHFILEINFO();
            IntPtr r = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), 0x100 /* SHGFI_ICON, large */);
            if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DestroyIcon(info.hIcon); }
        }

        // Windows blocks background apps from taking focus; attaching to the foreground thread lifts that.
        public static void ForceForeground(IntPtr h)
        {
            IntPtr fg = GetForegroundWindow();
            uint fgThread = GetWindowThreadProcessId(fg, IntPtr.Zero);
            uint me = GetCurrentThreadId();
            if (fg != IntPtr.Zero && fgThread != me)
            {
                AttachThreadInput(me, fgThread, true);
                SetForegroundWindow(h);
                BringWindowToTop(h);
                AttachThreadInput(me, fgThread, false);
            }
            else SetForegroundWindow(h);
        }
    }
}
