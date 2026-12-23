// Starveil · 星幕.  Build on Windows with Build.cmd (.NET Framework 4.8).
// Based on ScreenOffOnce.cs. All native requests belong to this process/thread.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("星幕 · 一键熄屏")]
[assembly: AssemblyProduct("星幕 Starveil")]
[assembly: AssemblyDescription("熄屏时保持电脑运行，唤醒后自动退出")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Starveil
{
    // WPF's Alt, Control and Shift bits match Win32 MOD_ALT, MOD_CONTROL, MOD_SHIFT.
    internal sealed class Options
    {
        internal bool HotOnly;
        internal ModifierKeys Mods = ModifierKeys.Control | ModifierKeys.Alt;
        internal Key KeyCode = Key.F9;

        internal string KeyLabel
        {
            get {
                string name = KeyCode.ToString();
                if (KeyCode >= Key.D0 && KeyCode <= Key.D9) name = name.Substring(1);
                if (KeyCode == Key.Return) name = "Enter";
                if (KeyCode == Key.Prior) name = "Page Up";
                if (KeyCode == Key.Next) name = "Page Down";
                if (KeyCode == Key.Space) name = "Space";
                string[] names = { ";", "+", ",", "-", ".", "/", "~", "[", "\\", "]", "'", "\\" };
                int[] codes = { 186,187,188,189,190,191,192,219,220,221,222,226 };
                int i = Array.IndexOf(codes, KeyInterop.VirtualKeyFromKey(KeyCode));
                if (i >= 0) name = names[i];
                return ((Mods & ModifierKeys.Control) != 0 ? "Ctrl + " : "") +
                       ((Mods & ModifierKeys.Alt) != 0 ? "Alt + " : "") +
                       ((Mods & ModifierKeys.Shift) != 0 ? "Shift + " : "") + name;
            }
        }

        internal static bool Valid(ModifierKeys mods, Key key)
        {
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (((int)mods & ~7) != 0 || key == Key.F12) return false;
            // Unmodified function keys can also be used as a single wake key.
            if (key >= Key.F1 && key <= Key.F24) return !(key == Key.F4 && mods == ModifierKeys.Alt);
            if (mods == ModifierKeys.None) return false;
            if (key == Key.Delete && (mods & (ModifierKeys.Alt | ModifierKeys.Control)) == (ModifierKeys.Alt | ModifierKeys.Control)) return false;
            return (vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A) ||
                   (vk >= 0x60 && vk <= 0x6F) || (vk >= 0x20 && vk <= 0x28) ||
                   (vk >= 0xBA && vk <= 0xC0) || (vk >= 0xDB && vk <= 0xDE) ||
                   vk == 0xE2 || key == Key.Insert || key == Key.Delete ||
                   key == Key.Back || key == Key.Return || key == Key.Pause;
        }

        internal static Options Load(string path)
        {
            if (!File.Exists(path)) return new Options();
            string[] fields = File.ReadAllText(path).Trim().Split('|');
            int m, v;
            if (fields.Length != 3 || (fields[0] != "any" && fields[0] != "hotkey") ||
                !Int32.TryParse(fields[1], out m) || !Int32.TryParse(fields[2], out v) ||
                m < 0 || m > 7 || v < 1 || v > 254 || !Valid((ModifierKeys)m, KeyInterop.KeyFromVirtualKey(v)))
                throw new InvalidDataException("无法读取原来的唤醒设置，请重新选择。");
            return new Options { HotOnly = fields[0] == "hotkey", Mods = (ModifierKeys)m, KeyCode = KeyInterop.KeyFromVirtualKey(v) };
        }

        internal void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp, (HotOnly ? "hotkey" : "any") + "|" + (int)Mods + "|" + KeyInterop.VirtualKeyFromKey(KeyCode));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal static class Native
    {
        internal const uint Continuous = 0x80000000, SystemRequired = 1;
        internal const int HotkeyId = 0x4761;
        internal static readonly Guid DisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        [StructLayout(LayoutKind.Sequential)] struct LastInputInfo { public uint Size, Time; }
        [StructLayout(LayoutKind.Sequential)] internal struct PowerSetting { internal Guid Id; internal uint Length, State; }

        [DllImport("kernel32.dll")] internal static extern uint SetThreadExecutionState(uint flags);
        [DllImport("user32.dll", SetLastError = true)] static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, ref Guid setting, uint flags);
        [DllImport("user32.dll")] internal static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        internal static uint ReadInput()
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
            if (!GetLastInputInfo(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法检测键鼠活动，已停止熄屏。");
            return info.Time;
        }

        // Run the standard system command on our own top-level window. There is
        // no global broadcast queue that could replay it after the user returns.
        internal static void MonitorPower(IntPtr hwnd, bool on)
        {
            DefWindowProcW(hwnd, 0x0112, new IntPtr(0xF170), new IntPtr(on ? -1 : 2));
        }
    }

    internal sealed class IdleGuard : IDisposable
    {
        // The application acquires and disposes this on its one dispatcher thread.
        private uint previous;
        internal void Acquire()
        {
            if (previous != 0) return;
            previous = Native.SetThreadExecutionState(Native.Continuous | Native.SystemRequired);
            if (previous == 0) throw new InvalidOperationException("无法阻止电脑自动睡眠，已取消熄屏。");
        }
        public void Dispose()
        {
            if (previous == 0) return;
            Native.SetThreadExecutionState(previous | Native.Continuous);
            previous = 0;
        }
    }

    internal sealed class WakeKey : IDisposable
    {
        private IntPtr registered;
        internal bool Register(IntPtr window, Options options)
        {
            Dispose();
            if (!options.HotOnly) return true;
            if (!Options.Valid(options.Mods, options.KeyCode) ||
                !Native.RegisterHotKey(window, Native.HotkeyId, (uint)options.Mods | 0x4000u,
                    (uint)KeyInterop.VirtualKeyFromKey(options.KeyCode))) return false;
            registered = window;
            return true;
        }
        public void Dispose()
        {
            if (registered == IntPtr.Zero) return;
            Native.UnregisterHotKey(registered, Native.HotkeyId);
            registered = IntPtr.Zero;
        }
    }

    // A temporary, non-activating, click-through surface for each active monitor.
    // Windows may switch the backlight on for unrelated input in hotkey mode.
    internal sealed class Curtain : Forms.Form
    {
        [DllImport("user32.dll", SetLastError=true)]
        static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
        [DllImport("user32.dll")]
        static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override Forms.CreateParams CreateParams {
            get {
                Forms.CreateParams cp = base.CreateParams;
                // WS_EX_NOACTIVATE | TOOLWINDOW | LAYERED | TRANSPARENT
                cp.ExStyle |= 0x08000000 | 0x80 | 0x80000 | 0x20;
                return cp;
            }
        }

        internal Curtain(System.Drawing.Rectangle area)
        {
            FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.Manual;
            AutoScaleMode = Forms.AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = System.Drawing.Color.Black;
            Bounds = area;
        }

        internal bool Present(System.Drawing.Rectangle area)
        {
            if (!SetLayeredWindowAttributes(Handle, 0, 255, 2))
                throw new InvalidOperationException("无法创建可穿透的黑幕，已取消熄屏。");
            // Ask compatible capture APIs to pass through our own curtain.
            bool captureCompatible = Environment.OSVersion.Version.Build >= 19041 &&
                                     SetWindowDisplayAffinity(Handle, 0x11);
            Show();
            Bounds = area;
            Update();
            return captureCompatible;
        }
    }

    internal sealed class Curtains : IDisposable
    {
        private readonly System.Collections.Generic.List<Curtain> screens =
            new System.Collections.Generic.List<Curtain>();

        internal void ShowAll()
        {
            Dispose();
            foreach (Forms.Screen screen in Forms.Screen.AllScreens) {
                var curtain = new Curtain(screen.Bounds);
                screens.Add(curtain);
                curtain.Present(screen.Bounds);
            }
            if (screens.Count == 0) throw new InvalidOperationException("找不到可用的显示器。");
        }

        public void Dispose()
        {
            foreach (Curtain screen in screens) screen.Dispose();
            screens.Clear();
        }
    }

    internal sealed class Session : IDisposable
    {
        private const int CountdownMs = 3000;
        private readonly string file;
        private readonly Func<uint> lastInput;
        private readonly Action<IntPtr, bool> power;
        private readonly Action showCurtains;
        private readonly IdleGuard guard = new IdleGuard();
        private readonly WakeKey wakeKey = new WakeKey();
        private readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background);
        private readonly Stopwatch clock = new Stopwatch();
        private Options options;
        private bool recording, editing, active, ending, disposed;
        private bool displayOff, stateKnown, needCurtains, wakePending;
        private IntPtr hwnd, subscription;
        private HwndSource source;
        private long inputAt, powerAt;
        private uint before;
        private int lastCount;

        internal readonly Window View;
        private readonly TextBlock heading, subtitle, wakeLabel, warning, help;
        private readonly Button record, save, go;
        private readonly RadioButton any, hot;
        private readonly ScaleTransform bar;

        private T Find<T>(string name) where T : class { return (T)View.FindName(name); }
        internal Session(string path, bool configure, Func<uint> input, Action<IntPtr, bool> changePower, Action cover)
        {
            file = path;
            lastInput = input;
            power = changePower;
            showCurtains = cover;
            var assembly = Assembly.GetExecutingAssembly();
            using (Stream layout = assembly.GetManifestResourceStream("Starveil.xaml"))
                View = (Window)XamlReader.Load(layout);
            using (Stream resource = assembly.GetManifestResourceStream("Starveil.ico")) {
                var icon = new IconBitmapDecoder(resource, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapFrame best = icon.Frames[0];
                foreach (BitmapFrame frame in icon.Frames)
                    if (frame.PixelWidth > best.PixelWidth) best = frame;
                View.Icon = best;
                Find<Border>("Portrait").Background = new ImageBrush(best) { Stretch = Stretch.UniformToFill };
            }

            heading = Find<TextBlock>("Heading");
            subtitle = Find<TextBlock>("Subheading");
            wakeLabel = Find<TextBlock>("WakeLabel");
            warning = Find<TextBlock>("Warning");
            help = Find<TextBlock>("Help");
            record = Find<Button>("Record");
            save = Find<Button>("Save");
            go = Find<Button>("Go");
            any = Find<RadioButton>("Any");
            hot = Find<RadioButton>("Hot");
            bar = (ScaleTransform)Find<Border>("Progress").RenderTransform;
            any.Checked += delegate { SetMode(false); };
            hot.Checked += delegate { SetMode(true); };
            Find<Button>("Cancel").Click += delegate { Finish(false); };
            Find<Button>("Configure").Click += delegate { Edit(null); };
            record.Click += delegate { Warn(null); CaptureKey(!recording); };
            save.Click += delegate { Commit(false); };
            go.Click += delegate { Commit(true); };
            View.PreviewKeyDown += KeyDown;
            View.SourceInitialized += delegate {
                hwnd = new WindowInteropHelper(View).Handle;
                source = HwndSource.FromHwnd(hwnd);
                source.AddHook(OnNativeMessage);
                Guid id = Native.DisplayState;
                subscription = Native.RegisterPowerSettingNotification(hwnd, ref id, 0);
            };
            View.Closing += delegate { Dispose(); };
            View.SizeChanged += delegate {
                // Keep the bottom buttons on screen when the editor expands.
                if (!editing || hwnd == IntPtr.Zero || !View.IsVisible || source == null || source.IsDisposed) return;
                var bounds = Forms.Screen.FromHandle(hwnd).WorkingArea;
                Matrix toDip = source.CompositionTarget.TransformFromDevice;
                double bottom = toDip.Transform(new Point(0, bounds.Bottom)).Y;
                double top = toDip.Transform(new Point(0, bounds.Top)).Y;
                if (View.Top + View.ActualHeight > bottom)
                    View.Top = Math.Max(top, bottom - View.ActualHeight);
            };
            timer.Tick += Tick;
            string error = null;
            try { options = Options.Load(path); }
            catch (Exception ex) { error = ex.Message; options = new Options(); }
            if (configure || error != null) Edit(error);
            else ShowMode();
            View.ContentRendered += delegate {
                if (editing || ending || disposed || clock.IsRunning) return;
                if (!ReserveKey()) return;
                StartCountdown();
            };
        }

        private void ShowMode()
        {
            bool key = options.HotOnly;
            Find<FrameworkElement>("MouseSymbol").Visibility = key ? Visibility.Collapsed : Visibility.Visible;
            Find<FrameworkElement>("KeySymbol").Visibility = key ? Visibility.Visible : Visibility.Collapsed;
            wakeLabel.Text = key ? "按 " + options.KeyLabel + " 唤醒" : "移动鼠标或按任意键唤醒";
            subtitle.Text = "熄屏后，程序继续运行";
            heading.Text = "3 秒后熄屏";
        }

        private void Edit(string message)
        {
            timer.Stop();
            clock.Reset();
            wakeKey.Dispose();
            editing = true;
            Find<StackPanel>("CountdownPanel").Visibility = Visibility.Collapsed;
            Find<StackPanel>("Editor").Visibility = Visibility.Visible;
            heading.Text = "唤醒设置";
            subtitle.Text = "保存后，下次启动自动沿用";
            if (options.HotOnly) hot.IsChecked = true; else any.IsChecked = true;
            SetMode(options.HotOnly);
            Warn(message);
        }

        private void SetMode(bool key)
        {
            options.HotOnly = key;
            Find<StackPanel>("KeyboardPanel").Visibility = key ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("Explanation").Text = key
                ? "按指定快捷键恢复桌面。脚本操作可能点亮背光，黑幕会遮住桌面，操作停下后再次熄屏。"
                : "移动鼠标、点击、滚动滚轮或按任意键即可唤醒。脚本模拟的键鼠操作也可能唤醒屏幕。";
            CaptureKey(false);
            Warn(null);
        }

        private void Warn(string message)
        {
            warning.Text = message ?? "";
            warning.Visibility = String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void CaptureKey(bool listen)
        {
            recording = listen;
            record.Content = listen ? "请按下新的快捷键…" : options.KeyLabel + "   ·   点击修改";
            help.Text = listen ? "用 Ctrl、Alt 或 Shift 搭配其他键，也可单按功能键。\n按 Esc 取消录入。"
                               : "请避开脚本会用到的快捷键。黑幕允许鼠标点击穿透。";
            save.IsEnabled = go.IsEnabled = !listen;
        }

        private void KeyDown(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (active || ending) return;
            if (key == Key.Escape) {
                e.Handled = true;
                if (recording) { CaptureKey(false); Warn(null); }
                else Finish(false);
                return;
            }
            if (!recording) return;
            e.Handled = true;
            if (e.IsRepeat || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift ||
                key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
            ModifierKeys mods = Keyboard.Modifiers;
            if (!Options.Valid(mods, key)) {
                Warn("请换一个组合，例如 Ctrl + Alt + F9。请避开 Windows 键和 F12。");
                return;
            }
            options.Mods = mods;
            options.KeyCode = key;
            CaptureKey(false);
            Warn(null);
        }

        private bool ReserveKey()
        {
            if (wakeKey.Register(hwnd, options)) return true;
            Edit(options.KeyLabel + " 已被占用或系统不支持，请换一个快捷键。");
            return false;
        }

        private void Commit(bool start)
        {
            if (recording || !ReserveKey()) return;
            try { options.Save(file); }
            catch (Exception ex) {
                wakeKey.Dispose();
                Warn("设置未保存。" + ex.Message);
                return;
            }
            if (!start) { Finish(false); return; }
            editing = false;
            Find<StackPanel>("Editor").Visibility = Visibility.Collapsed;
            Find<StackPanel>("CountdownPanel").Visibility = Visibility.Visible;
            ShowMode();
            StartCountdown();
        }

        private void StartCountdown()
        {
            lastCount = 3;
            clock.Restart();
            timer.Interval = TimeSpan.FromMilliseconds(60);
            timer.Start();
            bar.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(CountdownMs)));
        }

        private void Tick(object sender, EventArgs e)
        {
            if (disposed || editing || ending) return;
            long now = clock.ElapsedMilliseconds;
            if (!active) {
                int left = (int)Math.Ceiling((CountdownMs - now) / 1000.0);
                if (left <= 0) { BeginDark(); return; }
                if (lastCount != left) {
                    lastCount = left;
                    heading.Text = left + " 秒后熄屏";
                }
                return;
            }

            if (wakePending) { Finish(false); return; }
            if (needCurtains) { needCurtains = false; showCurtains(); }
            uint current = lastInput();
            if (current != before) {
                if (!options.HotOnly) { Finish(false); return; }
                before = current;
                inputAt = now;
            }

            if (!options.HotOnly) {
                if (stateKnown && !displayOff && now - powerAt > 5000)
                    throw new InvalidOperationException("Windows 没有确认熄屏。请检查是否有应用正在阻止熄屏。");
                return;
            }

            // Only retry on an actual wake. Do not cycle monitor power for every
            // synthetic keystroke. A steady stream of input keeps the curtain up.
            if (!displayOff && inputAt >= 0 && now - inputAt >= 2200 && now - powerAt >= 6000) {
                inputAt = -1;
                powerAt = now;
                power(hwnd, false);
            }
        }

        private void BeginDark()
        {
            timer.Stop();
            guard.Acquire();
            View.Hide();
            if (options.HotOnly) showCurtains();
            if (disposed || ending) return;
            before = lastInput();
            active = true;
            powerAt = clock.ElapsedMilliseconds;
            inputAt = -1;
            power(hwnd, false);
            timer.Interval = TimeSpan.FromMilliseconds(160);
            timer.Start();
        }

        private IntPtr OnNativeMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (ending || disposed) return IntPtr.Zero;
            if (message == 0x0312 && w.ToInt32() == Native.HotkeyId && options.HotOnly && !editing) {
                handled = true;
                View.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(delegate { Finish(active); }));
            }
            if (message == 0x007E && active && options.HotOnly) needCurtains = true; // WM_DISPLAYCHANGE
            if (message == 0x0218) { // WM_POWERBROADCAST
                int code = w.ToInt32();
                if (code == 4 || code == 18) { // A user/system suspend or resume ends this one-shot request.
                    View.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(delegate { Finish(false); }));
                }
                if (code == 0x8013 && l != IntPtr.Zero && Marshal.ReadInt32(l,16) == 4) {
                    var setting = (Native.PowerSetting)Marshal.PtrToStructure(l, typeof(Native.PowerSetting));
                    if (setting.Id == Native.DisplayState && setting.State <= 2) {
                        stateKnown = true;
                        if (active && displayOff && setting.State != 0) {
                            if (options.HotOnly) inputAt = clock.ElapsedMilliseconds;
                            else wakePending = true;
                        }
                        displayOff = setting.State == 0;
                    }
                }
            }
            return IntPtr.Zero;
        }

        private void Finish(bool turnOn)
        {
            if (ending || disposed) return;
            ending = true;
            timer.Stop();
            try { if (turnOn) power(hwnd, true); }
            finally { View.Close(); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            guard.Dispose();
            wakeKey.Dispose();
            if (subscription != IntPtr.Zero) Native.UnregisterPowerSettingNotification(subscription);
            if (source != null && !source.IsDisposed) source.RemoveHook(OnNativeMessage);
        }
    }

    internal static class Program
    {
        internal const string InstanceName = @"Local\Starveil.OneShot.158B09C4-B2B6-4F1F-B51E-62A1DA882C91";
        [STAThread]
        private static int Main(string[] args)
        {
            try {
                bool first;
                using (var instance = new Mutex(false, InstanceName, out first)) {
                    if (!first) return 0;
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                               "Starveil", "preferences.txt");
                    bool settings = Array.IndexOf(args, "--settings") >= 0 ||
                                    (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                    Exception failure = null;
                    app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) {
                        failure = e.Exception;
                        e.Handled = true;
                        app.Shutdown(1);
                    };
                    using (var curtains = new Curtains())
                    using (var session = new Session(file, settings, Native.ReadInput, Native.MonitorPower, curtains.ShowAll)) {
                        app.Run(session.View);
                    }
                    if (failure != null) throw failure;
                }
                return 0;
            }
            catch (Exception e) {
                MessageBox.Show(e.GetBaseException().Message, "星幕 · 已停止", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }
        }
    }
}
