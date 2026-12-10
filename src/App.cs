using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DeskFences
{
    public sealed class App : Application
    {

        public AppConfig Config;
        internal DesktopIndex Desktop;
        public readonly List<WidgetWindow> Widgets = new List<WidgetWindow>();
        public FontFamily UiFont, IconFont;
        public SolidColorBrush AccentBrush, AccentSelBrush, AccentSelBorder, HoverBrush, InactiveSelBrush, TextSecondary, TextTertiary, TitleBarBrush, DividerBrush;
        public double SystemScale = 1.0;

        System.Windows.Forms.NotifyIcon tray;
        ClockWindow clock;
        internal PowerOffTimer PowerOff;
        internal Window TimerDialogOwner
        {
            get
            {
                if (clock != null && clock.IsVisible) return clock;
                return Widgets.FirstOrDefault(w => w is FenceWindow && w.IsVisible);
            }
        }
        DispatcherTimer saveTimer, recreateTimer, desktopTimer;
        HwndSource msgSource;
        int taskbarCreatedMsg;
        bool allHidden;

        const string MessageWindowTitle = "DeskFencesMessages";
        const string NewSectionMessage = "DeskFences.NewSection";
        const string QuitMessage = "DeskFences.Quit";
        int newSectionMsg, quitMsg;
        bool newSectionOnStart;

        [STAThread]
        public static void Main(string[] args)
        {
            Mark("Main");
            if (args.Contains("--unregister")) { ShellIntegration.Unregister(); Autostart.Set(false); return; }
            StartJitProfile();
            atLogon = args.Contains("--autostart");
            if (atLogon)
            {
                // Started at sign-in: get ahead of the other startup programs, and wait until the desktop exists.
                try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal; } catch { }
                WaitForDesktop();
                Mark("desktop ready");
            }
            if (args.Contains("--quit"))
            {
                // The installer / uninstaller closes the running copy properly (settings saved, icons restored).
                IntPtr q = Native.FindWindow(null, MessageWindowTitle);
                if (q != IntPtr.Zero) Native.PostMessage(q, Native.RegisterWindowMessage(QuitMessage), IntPtr.Zero, IntPtr.Zero);
                return;
            }
            bool newSection = args.Contains("--new-section");
            bool created;
            using (var mutex = new Mutex(true, "Local\\DeskFences.SingleInstance", out created))
            {
                if (!created)
                {
                    // Already running (e.g. started from the desktop menu): ask the running copy to add a section.
                    if (newSection)
                    {
                        IntPtr h = Native.FindWindow(null, MessageWindowTitle);
                        if (h != IntPtr.Zero)
                        {
                            Native.AllowSetForegroundWindow(-1);
                            Native.PostMessage(h, Native.RegisterWindowMessage(NewSectionMessage), IntPtr.Zero, IntPtr.Zero);
                        }
                    }
                    return;
                }
                var app = new App();
                app.newSectionOnStart = newSection;
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.Run();
            }
        }

        public static App Instance { get { return (App)Current; } }

        static bool atLogon;

        /// <summary>
        /// Multicore JIT: the methods compiled during the last start are compiled again in the background, on other
        /// cores, while the app starts, so the cold start right after the PC boots is shorter.
        /// </summary>
        static void StartJitProfile()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskFences");
                Directory.CreateDirectory(dir);
                System.Runtime.ProfileOptimization.SetProfileRoot(dir);
                System.Runtime.ProfileOptimization.StartProfile("startup.jitprofile");
            }
            catch { }
        }

        /// <summary>The widgets belong to the desktop window: at sign-in the task may start before Explorer made it.</summary>
        static void WaitForDesktop()
        {
            var until = DateTime.Now.AddSeconds(90);
            while (DateTime.Now < until)
            {
                if (Native.FindDefView() != IntPtr.Zero) return;
                Thread.Sleep(100);
            }
        }

        // ------------------------------------------------------------------ startup timing (startup.log, rewritten each start)
        static readonly System.Diagnostics.Stopwatch since = System.Diagnostics.Stopwatch.StartNew();
        static readonly System.Text.StringBuilder trace = new System.Text.StringBuilder();
        static double procAge = -1;

        internal static void Mark(string what)
        {
            if (trace == null) return;
            if (procAge < 0) try { procAge = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds - since.Elapsed.TotalMilliseconds; } catch { procAge = 0; }
            trace.AppendFormat("{0,7:0} ms  {1}\r\n", procAge + since.Elapsed.TotalMilliseconds, what);
        }

        static void WriteTrace()
        {
            try { Directory.CreateDirectory(ConfigStore.Dir); File.WriteAllText(Path.Combine(ConfigStore.Dir, "startup.log"), DateTime.Now.ToString("s") + "  (ms since the process started)\r\n" + trace); } catch { }
        }

        public static string FolderTitle(string folder)
        {
            try
            {
                var n = new DirectoryInfo(folder).Name;
                return string.IsNullOrEmpty(n) ? folder : n;
            }
            catch { return folder; }
        }

        public static void Log(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(ConfigStore.Dir);
                File.AppendAllText(Path.Combine(ConfigStore.Dir, "error.log"), DateTime.Now.ToString("s") + "  " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }

        // ================================================================== startup
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Mark("OnStartup");
            DispatcherUnhandledException += (s, a) => { Log(a.Exception); a.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, a) => Log(a.ExceptionObject as Exception);
            SessionEnding += delegate
            {
                SaveNow();
                // Without autostart nobody would show the icons again after the next sign-in.
                if (Config.HideDesktopIcons && !IsAutostart()) Native.SetDesktopIconsVisible(true);
            };

            UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
            IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            try { SystemScale = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width / SystemParameters.PrimaryScreenWidth; } catch { }

            Ui.Light = SystemLight(); // refined below once the settings are read
            LoadTheme();

            Mark("theme");
            Desktop = new DesktopIndex();
            Desktop.Scan();
            Mark("desktop scanned");

            L.Set(null);
            Config = ConfigStore.Load();
            if (Config != null) L.Set(Config.Language);
            if (Config != null && Config.Theme != "") LoadTheme();
            bool firstRun = Config == null;
            if (firstRun) Config = CreateDefaultConfig();

            Mark("config loaded");
            RefreshAccent();
            ApplyTint();

            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveNow(); };
            recreateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            recreateTimer.Tick += delegate { recreateTimer.Stop(); RecreateAll(); };
            desktopTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
            desktopTimer.Tick += delegate { desktopTimer.Stop(); RefreshDesktop(true); SyncExplorerIcons(); }; // a new icon must not stay behind a section

            if (Config.Version < 2)
            {
                // AutoSort is off from now on: keep every icon in the section it is shown in today.
                FreezeAssignments();
                Config.Version = 2;
                SaveNow();
            }
            bool showNativeIcons = false;
            if (Config.Version == 3) { Config.Tucked.Clear(); Config.Version = 4; SaveNow(); } // spots saved while icons were visible: not real
            if (Config.Version < 3)
            {
                // The Windows desktop is no longer covered: its icons come back with all their standard functions,
                // icons outside sections land where they were shown, and sections only tuck their own icons away.
                if (Config.HideDesktopIcons) foreach (var li in Config.Loose) ExplorerIcons.PlaceTopLeft(li.Path, new Point(li.X, li.Y), SystemScale);
                Config.HideDesktopIcons = false;
                showNativeIcons = true;
                Config.Version = 4;
                SaveNow();
            }
            Desktop.Assign(Config);
            if (Config.Version < 5)
            {
                // Sections become real folders: the desktop itself stays 100% Windows.
                ConvertDesktopSections();
                showNativeIcons = true;
                Config.ShowSystemIcons = false; // the real Recycle Bin and This PC are on the desktop again
                Config.Version = 5;
                SaveNow();
                Desktop.Assign(Config);
            }
            Desktop.RawChanged += () => Dispatcher.BeginInvoke(new Action(() => { desktopTimer.Stop(); desktopTimer.Start(); }));
            Mark("assigned");
            Desktop.StartWatching();
            Mark("watching");

            PowerOff = new PowerOffTimer(this);
            Mark("timer");
            CreateMessageWindow();
            BuildWidgets(); // the widgets come first: the rest waits until they are on screen
            Mark("widgets created");
            Dispatcher.BeginInvoke(new Action(() => Mark("first frame done (Loaded)")), DispatcherPriority.Loaded);
            Dispatcher.BeginInvoke(new Action(() => Mark("idle")), DispatcherPriority.ApplicationIdle);
            var traceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            traceTimer.Tick += delegate { traceTimer.Stop(); WriteTrace(); };
            traceTimer.Start();
            Dispatcher.BeginInvoke(new Action(() => AfterShown(showNativeIcons, newSectionOnStart, firstRun)), DispatcherPriority.Background);
        }

        /// <summary>Startup work the widgets do not need in order to appear: done right after their first frame.</summary>
        void AfterShown(bool showNativeIcons, bool newSectionOnStart, bool firstRun)
        {
            CreateTray();
            Mark("tray");
            WatchDesktopClicks();
            Native.RepairIconList(); // an earlier build shrank the hidden icon list
            if (Config.HideDesktopIcons) Native.SetDesktopIconsVisible(false);
            else if (showNativeIcons) Native.SetDesktopIconsVisible(true);
            SyncExplorerIcons();
            var iconGuard = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            iconGuard.Tick += delegate { SyncExplorerIcons(); };
            iconGuard.Start();
            Mark("explorer icons synced");
            if (Config.DesktopMenu) ShellIntegration.Register();
            Mark("shell menu registered");
            if (Desktop.SectionRequests.Count > 0) TakeNewSectionRequests();
            else if (newSectionOnStart) Dispatcher.BeginInvoke(new Action(NewDesktopFenceAtCursor), DispatcherPriority.Loaded);
            // An autostart left in the Run key (installer, older version) becomes a logon task: no Explorer startup delay.
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(3000); Autostart.Upgrade(); });
            if (atLogon)
            {
                var normal = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                normal.Tick += delegate
                {
                    normal.Stop();
                    try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal; } catch { }
                };
                normal.Start();
            }
            if (firstRun)
            {
                SaveNow();
                tray.ShowBalloonTip(6000, L.T("DeskFences запущено"),
                    L.T("Значки робочого столу розкладено по розділах. Перетягуйте їх між розділами, а налаштування — у значку в треї."),
                    System.Windows.Forms.ToolTipIcon.None);
            }
        }

        void LoadTheme()
        {
            Ui.Light = WantLight();
            bool light = Ui.Light;
            TextSecondary = Ui.Fg(light ? (byte)0x9E : (byte)0xC8);
            TextTertiary = Ui.Fg(light ? (byte)0x72 : (byte)0x8A);
            HoverBrush = Ui.Fg(light ? (byte)0x0A : (byte)0x17);
            InactiveSelBrush = Ui.Fg(light ? (byte)0x18 : (byte)0x2A); // selection of a section that is not active (like Windows)
            TitleBarBrush = Ui.Fg(light ? (byte)0x08 : (byte)0x0D);
            DividerBrush = Ui.Fg(light ? (byte)0x12 : (byte)0x14);

            string xaml;
            using (var s = typeof(App).Assembly.GetManifestResourceStream("DeskFences.Theme.xaml"))
            using (var r = new StreamReader(s)) xaml = r.ReadToEnd();
            if (light) xaml = ToLightTheme(xaml);
            var rd = (ResourceDictionary)XamlReader.Parse(xaml);
            Resources.MergedDictionaries.Clear();
            Resources.MergedDictionaries.Add(rd);
            if (Config != null) { RefreshAccent(); ApplyTint(); }
        }

        /// <summary>The theme is written for dark mode; light mode swaps white overlays for black ones and dark panels for light ones.</summary>
        static string ToLightTheme(string x)
        {
            x = x.Replace("#FF2C2C2C", "#FFF9F9F9").Replace("#FF2B2B2B", "#FFF9F9F9").Replace("#CC1E1E1E", "@FOCUS_BG@"); // focused text field: white, like Windows (kept out of the overlay swap below)
            x = System.Text.RegularExpressions.Regex.Replace(x, "#([0-9A-Fa-f]{2})FFFFFF\\b", "#${1}000000");
            x = x.Replace("Value=\"Black\"", "Value=\"@INK_ON_ACCENT@\"").Replace("Value=\"White\"", "Value=\"#E4000000\"")
                 .Replace("@INK_ON_ACCENT@", "White").Replace("@FOCUS_BG@", "#FFFFFFFF");
            return x;
        }

        static bool SystemLight()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && k.GetValue("AppsUseLightTheme") is int && (int)k.GetValue("AppsUseLightTheme") == 1;
            }
            catch { return false; }
        }

        bool WantLight()
        {
            string t = Config == null ? "" : (Config.Theme ?? "");
            return t == "light" || (t != "dark" && SystemLight());
        }

        void SetTheme(string t)
        {
            Config.Theme = t;
            LoadTheme();
            SaveNow();
            RecreateAll();
        }

        MenuItem ThemeMenu()
        {
            string cur = Config.Theme ?? "";
            var m = Ui.MI(L.T("Тема"), "", null);
            m.Items.Add(Ui.Check(L.T("Як у Windows"), cur != "dark" && cur != "light", () => SetTheme("")));
            m.Items.Add(Ui.Check(L.T("Темна"), cur == "dark", () => SetTheme("dark")));
            m.Items.Add(Ui.Check(L.T("Світла"), cur == "light", () => SetTheme("light")));
            return m;
        }

        AppConfig CreateDefaultConfig()
        {
            var c = new AppConfig();
            Rect wa = SystemParameters.WorkArea;
            const double m = 10, gap = 12;
            const double clockH = 98; // the clock takes the top-left corner: the first sections start right under it
            var counts = new Dictionary<string, int>();
            foreach (var e in Desktop.Entries)
            {
                string cat = DesktopIndex.Category(e);
                int n;
                counts.TryGetValue(cat, out n);
                counts[cat] = n + 1;
            }
            var rules = DesktopIndex.Rules.Where(r => r == "other" || r == "apps" || counts.ContainsKey(r)).ToList();
            double x = wa.Left + m, y = wa.Top + m + (c.ShowClock ? clockH + m : 0), rowH = 0;
            foreach (var r in rules)
            {
                int n;
                counts.TryGetValue(r, out n);
                int cols = n > 16 ? 5 : 4;
                double w = cols * 90 + 24;
                int rows = Math.Max(1, (int)Math.Ceiling(n / (double)cols));
                double h = Math.Max(160, Math.Min(520, 38 + 14 + rows * 98));
                if (x + w > wa.Right - m && x > wa.Left + m) { x = wa.Left + m; y += rowH + gap; rowH = 0; }
                var f = new FenceConfig
                {
                    Title = DesktopIndex.RuleTitle(r),
                    Rule = r,
                    Mode = "desktop",
                    Left = x,
                    Top = y,
                    Width = w,
                    Height = h,
                    ExpandedHeight = h
                };
                c.Fences.Add(f);
                x += w + gap;
                rowH = Math.Max(rowH, h);
            }
            return c;
        }

        // ================================================================== theme
        public void RefreshAccent()
        {
            Color c = ReadAccent();
            AccentBrush = Ui.Brush(255, c.R, c.G, c.B);
            AccentSelBrush = Ui.Brush(0x40, c.R, c.G, c.B);
            AccentSelBorder = Ui.Brush(0x80, c.R, c.G, c.B);
            Resources["AccentBrush"] = AccentBrush;
            Resources["AccentSelBrush"] = AccentSelBrush;
            Resources["AccentDropBrush"] = Ui.Brush(0x1C, c.R, c.G, c.B);
        }

        static Color ReadAccent()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    if (k != null)
                    {
                        var pal = k.GetValue("AccentPalette") as byte[];
                        if (pal != null && pal.Length >= 32) return Ui.Light ? Color.FromRgb(pal[16], pal[17], pal[18]) : Color.FromRgb(pal[4], pal[5], pal[6]); // Windows 11: "Dark 1" in light mode, "Light 2" in dark mode
                        object v = k.GetValue("AccentColorMenu");
                        if (v is int)
                        {
                            int x = (int)v;
                            return Color.FromRgb((byte)(x & 0xFF), (byte)((x >> 8) & 0xFF), (byte)((x >> 16) & 0xFF));
                        }
                    }
                }
            }
            catch { }
            return Color.FromRgb(0x4C, 0xC2, 0xFF);
        }

        public void ApplyTint()
        {
            int a = Math.Max(40, Math.Min(255, Config.TintAlpha));
            if (!Config.Blur) a = Math.Max(a, 0xE0);
            Resources["FenceTintBrush"] = Ui.Light ? Ui.Brush((byte)a, 0xF3, 0xF3, 0xF3) : Ui.Brush((byte)a, 0x1C, 0x1C, 0x20);
        }

        // ================================================================== widgets
        void BuildWidgets()
        {
            UpdateLayer();
            foreach (var fc in Config.Fences)
            {
                var f = new FenceWindow(this, fc);
                f.ContentRendered += delegate { Mark("shown: section " + Widgets.IndexOf(f)); };
                Widgets.Add(f);
                if (!allHidden) f.Show();
            }
            if (Config.ShowClock) CreateClock();
            UpdateSystemIcons();
            PlaceUnplaced();
        }

        void CreateClock()
        {
            clock = new ClockWindow(this);
            clock.ContentRendered += delegate { Mark("shown: clock"); };
            clock.LocationChanged += delegate { PositionSystemIcons(); };
            clock.SizeChanged += delegate { PositionSystemIcons(); };
            Widgets.Add(clock);
            if (!allHidden) clock.Show();
        }

        public void SetClock(bool on)
        {
            Config.ShowClock = on;
            if (on && clock == null) CreateClock();
            else if (!on && clock != null)
            {
                clock.ClosingByApp = true;
                clock.Close();
                Widgets.Remove(clock);
                clock = null;
            }
            PositionSystemIcons();
            SaveSoon();
        }

        // ================================================================== Recycle Bin + This PC
        SystemIconsWindow sysIcons;

        void UpdateSystemIcons()
        {
            if (Config.ShowSystemIcons && sysIcons == null)
            {
                sysIcons = new SystemIconsWindow(this);
                Widgets.Add(sysIcons);
                PositionSystemIcons();
                if (!allHidden) sysIcons.Show();
            }
            else if (!Config.ShowSystemIcons && sysIcons != null)
            {
                sysIcons.ClosingByApp = true;
                sysIcons.Close();
                Widgets.Remove(sysIcons);
                sysIcons = null;
            }
            SyncExplorerIcons();
        }

        /// <summary>Right above the clock (right edges aligned); without the clock — the bottom-right corner.</summary>
        internal void PositionSystemIcons()
        {
            if (sysIcons == null) return;
            double w = sysIcons.ActualWidth > 0 ? sysIcons.ActualWidth : 180;
            double h = sysIcons.ActualHeight > 0 ? sysIcons.ActualHeight : 96;
            var wa = SystemParameters.WorkArea;
            double right, bottom;
            if (clock != null && clock.ActualWidth > 0)
            {
                right = clock.Left + clock.ActualWidth;
                bottom = clock.Top - 6;
                if (bottom - h < wa.Top) bottom = clock.Top + clock.ActualHeight + 6 + h; // no room above: go below
            }
            else
            {
                right = wa.Right - 12;
                bottom = wa.Bottom - 12;
            }
            sysIcons.Left = Math.Round(right - w);
            sysIcons.Top = Math.Round(bottom - h);
        }

        internal IEnumerable<FenceWindow> FenceWindows() { return Widgets.OfType<FenceWindow>(); }
        internal List<FenceConfig> DesktopFences() { return Config.Fences.Where(f => f.IsDesktop).ToList(); }

        /// <summary>Re-reads (optionally) the desktop and redistributes icons over the sections.</summary>
        public void RefreshDesktop(bool rescan = false)
        {
            if (rescan) { Desktop.Scan(); PruneLoose(); }
            Desktop.Assign(Config);
            PlaceUnplaced();
            foreach (var f in FenceWindows().ToList()) if (f.Cfg.IsDesktop && f.IsLoaded) f.Reload();
            if (layer != null) layer.Reload();
            if (rescan) TakeNewSectionRequests();
            SyncExplorerIcons();
        }

        /// <summary>Refreshes the desktop and folder-backed sections after a completed shell move or copy.</summary>
        internal void RefreshFileViews()
        {
            RefreshDesktop(true);
            foreach (var f in FenceWindows().Where(x => !x.Cfg.IsDesktop && x.IsLoaded)) f.Reload();
        }

        bool quitting;

        /// <summary>
        /// Explorer's own icons: those a section (or the Recycle Bin / This PC tiles) shows are tucked away off-screen,
        /// all the others stay on the real desktop with every standard function. While the old "hide standard icons"
        /// mode is on, all of them are tucked away, so no hidden icon can catch a click on an empty spot.
        /// </summary>
        internal void SyncExplorerIcons()
        {
            if (quitting) return;
            var owned = new HashSet<string>(Desktop.Owners.Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);
            bool sys = Config.ShowSystemIcons && !allHidden;
            // Explorer accepts off-screen spots only while its icons are hidden; a visible desktop pulls them back in
            // and rearranges everything, so on the native desktop nothing is tucked away.
            bool hidden = Config.HideDesktopIcons && !allHidden && Native.DesktopIconsVisible() == false;
            Func<string, bool> tuck = p => hidden;
            double s = SystemScale;
            var avoid = Widgets.Where(w => w.IsVisible && w.ActualWidth > 0)
                .Select(w => ExplorerIcons.ToView(new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight), s)).ToList();
            ExplorerIcons.Sync(Config, tuck, avoid);
        }

        // ================================================================== desktop layer (icons outside sections)
        DesktopLayer layer;
        bool layerPushPending;

        /// <summary>The layer exists only while the standard Windows icons are hidden (otherwise Windows shows them itself).</summary>
        internal bool LayerActive { get { return layer != null; } }

        void UpdateLayer()
        {
            bool want = Config.HideDesktopIcons && !allHidden;
            if (want && layer == null)
            {
                layer = new DesktopLayer(this);
                layer.Show();
            }
            else if (!want && layer != null)
            {
                layer.ClosingByApp = true;
                layer.Close();
                layer = null;
            }
        }

        internal void KeepLayerBelow()
        {
            if (layer == null || layerPushPending) return;
            layerPushPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                layerPushPending = false;
                var h = layer == null ? IntPtr.Zero : new WindowInteropHelper(layer).Handle;
                if (h != IntPtr.Zero) Native.SetWindowPos(h, Native.HWND_BOTTOM, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);
            }), DispatcherPriority.Background);
        }

        /// <summary>
        /// Runs one of our own drags; meanwhile a desktop layer accepts drops anywhere on the desktop (with the native
        /// desktop it exists only for the drag), so dropping section icons there takes them out of the section.
        /// </summary>
        internal void RunInternalDrag(Action doDrag)
        {
            bool temp = false; // with the native desktop Explorer takes the drop itself (a real move, at the drop point)
            if (temp) { layer = new DesktopLayer(this) { DropOnly = true }; layer.Show(); KeepLayerBelow(); }
            if (layer != null)
            {
                layer.SetDropMode(true);
                Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);
            }
            try { doDrag(); }
            catch (Exception ex) { Log(ex); }
            finally
            {
                if (layer != null) layer.SetDropMode(false);
                if (temp && layer != null) { layer.ClosingByApp = true; try { layer.Close(); } catch { } layer = null; }
            }
        }

        /// <summary>Takes items out of their sections and puts them on the desktop grid.</summary>
        internal void PlaceLoose(IList<string> paths, Point? at, Vector? delta)
        {
            var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            foreach (var f in Config.Fences) f.Items.RemoveAll(p => set.Contains(p));
            if (Config.HideDesktopIcons && layer != null && !layer.DropOnly) layer.Place(paths, at, delta);
            else
            {
                // Native desktop: Explorer shows the icon again, right where it was dropped (or in a free spot).
                // The desktop entry also keeps the rules from pulling it back into a section.
                Config.Loose.RemoveAll(l => set.Contains(l.Path));
                foreach (var p in paths) Config.Loose.Add(new LooseItem { Path = p, X = at.HasValue ? at.Value.X : 0, Y = at.HasValue ? at.Value.Y : 0 });
                ExplorerIcons.PlaceAt(paths, at, SystemScale);
            }
            SaveSoon();
            RefreshDesktop();
        }

        /// <summary>Renames a file in place; the item keeps its section / desktop spot.</summary>
        internal void RenameItem(string oldPath, string newName)
        {
            string dir = Path.GetDirectoryName(oldPath.TrimEnd('\\'));
            if (dir == null) return;
            string newPath = Path.Combine(dir, newName);
            if (File.Exists(newPath) || Directory.Exists(newPath))
            {
                if (!string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase))
                {
                    Dialogs.Confirm(L.T("Таке ім’я вже є"), L.F("У цій папці вже є «{0}». Виберіть інше ім’я.", newName), L.T("Гаразд"));
                    return;
                }
            }
            if (string.Equals(newPath, oldPath, StringComparison.Ordinal)) return;
            // The item keeps its place under the new name. The old entries stay too, so a cancelled
            // or failed rename (e.g. a declined UAC prompt on the public desktop) changes nothing.
            foreach (var f in Config.Fences)
                if (f.Items.Contains(oldPath, StringComparer.OrdinalIgnoreCase) && !f.Items.Contains(newPath, StringComparer.OrdinalIgnoreCase))
                    f.Items.Add(newPath);
            var spot = Config.Loose.FirstOrDefault(li => string.Equals(li.Path, oldPath, StringComparison.OrdinalIgnoreCase));
            if (spot != null)
            {
                Config.Loose.RemoveAll(li => string.Equals(li.Path, newPath, StringComparison.OrdinalIgnoreCase) && li != spot);
                Config.Loose.Add(new LooseItem { Path = newPath, X = spot.X, Y = spot.Y });
            }
            else
            {
                // Unsorted items follow the rules, so pin the renamed one in the section that shows it now.
                var owner = FenceWindows().FirstOrDefault(fw => fw.Cfg.IsDesktop && fw.Shows(oldPath));
                if (owner != null && !owner.Cfg.Items.Contains(newPath, StringComparer.OrdinalIgnoreCase)) owner.Cfg.Items.Add(newPath);
            }
            SaveSoon();
            // The shell does the rename: case-only changes, elevation for the public desktop, Ctrl+Z in Explorer.
            Shell.FileOp(Shell.FO_RENAME, new[] { oldPath }, newPath);
        }

        /// <summary>Pins every item to the section it is shown in now, so turning the rules off moves nothing.</summary>
        void FreezeAssignments()
        {
            Desktop.Assign(Config, true);
            var pinned = Config.Fences.ToDictionary(f => f, f => new HashSet<string>(f.Items, StringComparer.OrdinalIgnoreCase));
            foreach (var kv in Desktop.Owners.ToList())
                if (pinned.ContainsKey(kv.Value) && pinned[kv.Value].Add(kv.Key)) kv.Value.Items.Add(kv.Key);
            Desktop.Assign(Config);
        }

        internal void SetAutoSort(bool on)
        {
            if (!on) FreezeAssignments();
            Config.AutoSort = on;
            SaveSoon();
            RefreshDesktop();
        }

        /// <summary>
        /// With AutoSort off, new desktop items get a desktop spot: where the mouse is if it is over the desktop
        /// (a file dropped or created there), otherwise the first free cell — like Windows does.
        /// </summary>
        void PlaceUnplaced()
        {
            if (layer == null || layer.DropOnly || !Config.HideDesktopIcons) return; // Explorer places new icons itself
            var un = Desktop.Unplaced();
            if (un.Count == 0) return;
            layer.Place(un, CursorOverDesktop(), null);
            Desktop.Assign(Config);
            layer.Reload();
            SaveSoon();
        }

        // ================================================================== one selection, like the Windows desktop
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);
        static WinEventProc foregroundProc; // kept alive: the hook calls it

        /// <summary>A click on the desktop (an icon there or an empty spot) drops the selection in every section.</summary>
        void WatchDesktopClicks()
        {
            foregroundProc = (hook, ev, hwnd, obj, child, thread, time) =>
            {
                try
                {
                    if (hwnd == IntPtr.Zero) return;
                    bool button = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
                    if (!button) return; // Win+D or Alt+Tab to the desktop keep it, as in Windows
                    var sb = new System.Text.StringBuilder(64);
                    Native.GetClassName(hwnd, sb, sb.Capacity);
                    string cls = sb.ToString();
                    if (cls != "Progman" && cls != "WorkerW") return;
                    foreach (var f in Widgets.OfType<FenceWindow>()) f.DropSelection();
                }
                catch (Exception ex) { Log(ex); }
            };
            SetWinEventHook(3 /*EVENT_SYSTEM_FOREGROUND*/, 3, IntPtr.Zero, foregroundProc, 0, 0, 0 /*WINEVENT_OUTOFCONTEXT*/);
        }

        /// <summary>Picking something in a section drops the selection in the other sections and on the desktop.</summary>
        internal void OnSectionActivated(FenceWindow w)
        {
            foreach (var f in Widgets.OfType<FenceWindow>()) if (f != w) f.DropSelection();
            if (layer != null) layer.DropSelection();
            ExplorerIcons.DeselectDesktop();
        }

        Point? CursorOverDesktop()
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return null;
            IntPtr h = Native.GetAncestor(Native.WindowFromPoint(p), 2 /*GA_ROOT*/);
            if (h == IntPtr.Zero) return null;
            var sb = new System.Text.StringBuilder(64);
            Native.GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            bool desk = cls == "Progman" || cls == "WorkerW" || (layer != null && h == new WindowInteropHelper(layer).Handle);
            if (!desk) return null;
            return new Point(p.X / SystemScale, p.Y / SystemScale);
        }

        /// <summary>Drops desktop spots of files that no longer exist (renamed, deleted, moved away).</summary>
        internal void PruneLoose()
        {
            if (Desktop.Entries.Count == 0) return;
            var present = new HashSet<string>(Desktop.Entries.Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
            if (Config.Loose.RemoveAll(li => !present.Contains(li.Path)) > 0) SaveSoon();
        }

        /// <summary>"Створити ▸ Розділ DeskFences" in the Windows 11 menu drops an empty *.deskfence file on the desktop.</summary>
        void TakeNewSectionRequests()
        {
            var requests = Desktop.SectionRequests;
            if (requests.Count == 0) return;
            Desktop.SectionRequests = new List<string>();
            foreach (var p in requests) { try { File.Delete(p); } catch (Exception ex) { Log(ex); } }
            NewDesktopFenceAtCursor();
        }

        /// <summary>New empty section with its top-left corner at the mouse, title ready to be typed.</summary>
        public void NewDesktopFenceAtCursor()
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            double x = p.X / SystemScale, y = p.Y / SystemScale;
            var fc = NewSectionConfig();
            Rect wa = SystemParameters.WorkArea;
            foreach (var s in System.Windows.Forms.Screen.AllScreens)
            {
                var r = s.WorkingArea;
                var dip = new Rect(r.Left / SystemScale, r.Top / SystemScale, r.Width / SystemScale, r.Height / SystemScale);
                if (dip.Contains(x, y)) { wa = dip; break; }
            }
            fc.Left = Math.Max(wa.Left + 8, Math.Min(x, wa.Right - fc.Width - 8));
            fc.Top = Math.Max(wa.Top + 8, Math.Min(y, wa.Bottom - fc.Height - 8));
            var f = AddFence(fc);
            f.Dispatcher.BeginInvoke(new Action(f.BeginRename), DispatcherPriority.Loaded);
        }

        // ================================================================== sections = folders
        /// <summary>Where sections keep their icons: Documents\DeskFences\(section name).</summary>
        internal static string SectionRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DeskFences"); } }

        internal static bool IsSectionFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try { return Shell.PathEq(Path.GetDirectoryName(path.TrimEnd('\\')), SectionRoot); } catch { return false; }
        }

        /// <summary>A free folder path for a section title (<paramref name="own"/> counts as free).</summary>
        internal static string SectionFolderPath(string title, string own)
        {
            var bad = Path.GetInvalidFileNameChars();
            string name = new string((title ?? "").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
            if (name.Length == 0) name = L.T("Новий розділ");
            string dir = Path.Combine(SectionRoot, name);
            for (int i = 2; (Directory.Exists(dir) || File.Exists(dir)) && !Shell.PathEq(dir, own); i++) dir = Path.Combine(SectionRoot, name + " (" + i + ")");
            return dir;
        }

        FenceConfig NewSectionConfig()
        {
            var fc = new FenceConfig { Mode = "desktop", Title = L.T("Новий розділ"), Width = 360, Height = 220, ExpandedHeight = 220 };
            if (Config.HideDesktopIcons) return fc; // the old covering mode keeps desktop sections
            try
            {
                fc.Folder = SectionFolderPath(fc.Title, null);
                Directory.CreateDirectory(fc.Folder);
                fc.Mode = "folder";
            }
            catch (Exception ex) { Log(ex); fc.Folder = null; }
            return fc;
        }

        /// <summary>Every desktop section gets its own folder and its icons are moved there (one undoable shell move).</summary>
        void ConvertDesktopSections()
        {
            foreach (var fc in Config.Fences.Where(f => f.IsDesktop).ToList())
            {
                string folder;
                try { folder = SectionFolderPath(fc.Title, null); Directory.CreateDirectory(folder); }
                catch (Exception ex) { Log(ex); continue; }
                var items = Desktop.ItemsFor(fc).Select(i => i.Path).ToList();
                fc.Order = fc.Order.Select(p => Path.Combine(folder, Path.GetFileName(p.TrimEnd('\\')))).ToList();
                fc.Mode = "folder";
                fc.Folder = folder;
                fc.Items.Clear();
                fc.Rule = "";
                // Per source folder: the public desktop (C:) asks for administrator rights once, the user's does not.
                foreach (var g in items.GroupBy(p => Path.GetDirectoryName(p.TrimEnd('\\')),StringComparer.OrdinalIgnoreCase))
                    Shell.FileOp(Shell.FO_MOVE, g.ToArray(), folder);
            }
            Config.Loose.Clear();
            Config.Tucked.Clear();
            Config.AutoSort = false;
            Config.HideDesktopIcons = false;
        }

        /// <summary>Removes a section that has its own folder: the icons go back to the desktop, the empty folder goes away.</summary>
        internal void RemoveSectionAndReturnFiles(FenceWindow f)
        {
            string folder = f.Cfg.Folder;
            RemoveFence(f);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(folder); }
            catch (Exception ex) { Log(ex); return; }
            Shell.FileOp(Shell.FO_MOVE, entries, Desktop.UserDir, () =>
            {
                try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
                catch (Exception ex) { Log(ex); }
            });
        }

        /// <summary>Pins desktop items to a section by hand. Files are not touched.</summary>
        internal void AssignToFence(IEnumerable<string> paths, FenceConfig target, bool refresh)
        {
            var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            foreach (var f in Config.Fences) f.Items.RemoveAll(p => set.Contains(p));
            Config.Loose.RemoveAll(l => set.Contains(l.Path));
            target.Items.AddRange(set);
            SaveSoon();
            if (refresh) RefreshDesktop();
        }

        public void NewDesktopFence()
        {
            var wa = SystemParameters.WorkArea;
            var fc = NewSectionConfig();
            fc.Left = wa.Left + (wa.Width - fc.Width) / 2;
            fc.Top = wa.Top + (wa.Height - fc.Height) / 2;
            var f = AddFence(fc);
            f.Dispatcher.BeginInvoke(new Action(f.BeginRename), DispatcherPriority.Loaded);
        }

        public void NewFolderFence()
        {
            string folder = Native.PickFolder(IntPtr.Zero, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), L.T("Папка для нового розділу"));
            if (folder == null) return;
            var wa = SystemParameters.WorkArea;
            var fc = new FenceConfig { Mode = "folder", Folder = folder, Title = FolderTitle(folder), Width = 400, Height = 250, ExpandedHeight = 250 };
            fc.Left = wa.Left + (wa.Width - fc.Width) / 2;
            fc.Top = wa.Top + (wa.Height - fc.Height) / 2;
            AddFence(fc);
        }

        FenceWindow AddFence(FenceConfig fc)
        {
            Config.Fences.Add(fc);
            Desktop.Assign(Config);
            var f = new FenceWindow(this, fc);
            Widgets.Add(f);
            f.Show();
            if (allHidden) SetAllHidden(false);
            SaveSoon();
            RefreshDesktop();
            return f;
        }

        public void RemoveFence(FenceWindow f)
        {
            Config.Fences.Remove(f.Cfg);
            f.ClosingByApp = true;
            f.Close();
            Widgets.Remove(f);
            SaveSoon();
            RefreshDesktop();
        }

        void AutoArrange()
        {
            if (!Dialogs.Confirm(L.T("Розкласти автоматично?"),
                L.T("Усі значки, які ви перетягували вручну (і ті, що лежать просто на робочому столі), знову розійдуться по розділах за правилами (Програми, Папки, Документи…). Файли не переміщуються."),
                L.T("Розкласти"))) return;
            foreach (var f in Config.Fences) f.Items.Clear();
            Config.Loose.Clear();
            if (!Config.AutoSort) FreezeAssignments(); // one-off sort by the rules
            SaveSoon();
            RefreshDesktop(true);
        }

        public void OnWidgetLost()
        {
            // A widget was destroyed from outside — usually because Explorer restarted.
            recreateTimer.Stop();
            recreateTimer.Start();
        }

        public void RecreateAll()
        {
            recreateTimer.Stop();
            foreach (var w in Widgets.ToList())
            {
                w.ClosingByApp = true;
                try { w.Close(); } catch { }
            }
            Widgets.Clear();
            clock = null;
            sysIcons = null;
            if (layer != null) { layer.ClosingByApp = true; try { layer.Close(); } catch { } layer = null; }
            Desktop.Scan();
            Desktop.Assign(Config);
            BuildWidgets();
            if (Config.HideDesktopIcons) Native.SetDesktopIconsVisible(false);
        }

        void SetAllHidden(bool hide)
        {
            allHidden = hide;
            foreach (var w in Widgets) { if (hide) w.Hide(); else w.Show(); }
            if (hide) SyncExplorerIcons(); // back to their spots before Explorer shows them
            if (Config.HideDesktopIcons) Native.SetDesktopIconsVisible(hide);
            UpdateLayer();
            PlaceUnplaced();
            if (!hide) SyncExplorerIcons();
        }

        void SetHideDesktopIcons(bool hide)
        {
            if (hide)
            {
                // The covering layer takes over the icons outside sections, at the spots Explorer shows them now.
                var spots = ExplorerIcons.ScreenPositions(SystemScale);
                var owned = new HashSet<string>(Desktop.Owners.Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);
                foreach (var kv in spots)
                {
                    if (owned.Contains(kv.Key) || kv.Key.StartsWith("::")) continue;
                    Config.Loose.RemoveAll(l => Shell.PathEq(l.Path, kv.Key));
                    Config.Loose.Add(new LooseItem { Path = kv.Key, X = kv.Value.X, Y = kv.Value.Y });
                }
            }
            else foreach (var li in Config.Loose) ExplorerIcons.PlaceTopLeft(li.Path, new Point(li.X, li.Y), SystemScale);
            Config.HideDesktopIcons = hide;
            if (!hide) SyncExplorerIcons(); // back to their spots before Explorer shows them
            Native.SetDesktopIconsVisible(!hide || allHidden);
            UpdateLayer();
            PlaceUnplaced();
            Desktop.Assign(Config);
            if (hide) SyncExplorerIcons();
            SaveSoon();
        }

        // ================================================================== persistence
        public void SaveSoon()
        {
            if (saveTimer == null) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        public void SaveNow()
        {
            if (Config != null) ConfigStore.Save(Config);
        }

        // ================================================================== tray
        void CreateTray()
        {
            tray = new System.Windows.Forms.NotifyIcon
            {
                Text = "DeskFences",
                Icon = LogoPainter.CreateIcon(System.Windows.Forms.SystemInformation.SmallIconSize.Width),
                Visible = true
            };
            tray.MouseUp += (s, e) => ShowTrayMenu();
        }

        void ShowTrayMenu()
        {
            var m = new ContextMenu();
            m.Items.Add(Ui.MI(L.T("Новий розділ"), "", NewDesktopFence));
            m.Items.Add(Ui.MI(L.T("Новий розділ-папка…"), "", NewFolderFence));
            bool oldStyle = Config.HideDesktopIcons || DesktopFences().Count > 0; // sections without their own folders
            if (oldStyle) m.Items.Add(Ui.MI(L.T("Розкласти значки автоматично"), "", AutoArrange));
            if (oldStyle) m.Items.Add(Ui.Check(L.T("Розкладати нові значки по розділах"), Config.AutoSort, () => SetAutoSort(!Config.AutoSort)));
            m.Items.Add(new Separator());
            m.Items.Add(Ui.Check(L.T("Сховати всі розділи"), allHidden, () => SetAllHidden(!allHidden)));
            if (oldStyle) m.Items.Add(Ui.Check(L.T("Замінити робочий стіл Windows (без його меню й виділення)"), Config.HideDesktopIcons, () => SetHideDesktopIcons(!Config.HideDesktopIcons)));
            m.Items.Add(Ui.Check(L.T("Годинник"), Config.ShowClock, () => SetClock(!Config.ShowClock)));
            m.Items.Add(Ui.MI(L.T("Таймер вимкнення…"), "", () => PowerOff.ShowDialog()));
            m.Items.Add(Ui.Check(L.T("Пункти в меню робочого столу"), Config.DesktopMenu, () =>
            {
                Config.DesktopMenu = !Config.DesktopMenu;
                if (Config.DesktopMenu) ShellIntegration.Register(); else ShellIntegration.Unregister();
                SaveSoon();
            }));
            var op = Ui.MI(L.T("Непрозорість фону"), "", null);
            foreach (int pct in new[] { 30, 45, 55, 70, 85 })
            {
                int alpha = (int)Math.Round(pct * 2.55);
                op.Items.Add(Ui.Check(pct + "%", Math.Abs(Config.TintAlpha - alpha) < 8, () => { Config.TintAlpha = alpha; ApplyTint(); SaveSoon(); }));
            }
            m.Items.Add(op);
            m.Items.Add(Ui.Check(L.T("Розмиття фону"), Config.Blur, () =>
            {
                Config.Blur = !Config.Blur;
                ApplyTint();
                foreach (var w in Widgets) w.ApplyEffects();
                SaveSoon();
            }));
            m.Items.Add(Ui.Check(L.T("Запускати разом з Windows"), IsAutostart(), () => SetAutostart(!IsAutostart())));
            m.Items.Add(new Separator());
            m.Items.Add(ThemeMenu());
            m.Items.Add(LanguageMenu());
            m.Items.Add(Ui.MI(L.T("Папка налаштувань"), "", () => { Directory.CreateDirectory(ConfigStore.Dir); Shell.OpenInExplorer(ConfigStore.Dir); }));
            m.Items.Add(Ui.MI(L.T("Вихід"), "", Quit));
            Ui.OpenAtMouse(m, null);
        }

        static bool IsAutostart() { return Autostart.IsOn; }

        MenuItem LanguageMenu()
        {
            string cur = Config.Language ?? "";
            var m = Ui.MI(L.T("Мова") + (L.En ? "" : " / Language"), "", null);
            m.Items.Add(Ui.Check(L.T("Як у Windows"), cur != "uk" && cur != "en", () => SetLanguage("")));
            m.Items.Add(Ui.Check("Українська", cur == "uk", () => SetLanguage("uk")));
            m.Items.Add(Ui.Check("English", cur == "en", () => SetLanguage("en")));
            return m;
        }

        void SetLanguage(string lang)
        {
            // Titles that were given automatically follow the language; titles typed by the user stay as they are.
            var auto = Config.Fences.Where(f => f.Title == DesktopIndex.RuleTitle(f.Rule) || f.Title == L.T("Новий розділ")).ToList();
            var ruleTitled = new HashSet<FenceConfig>(auto.Where(f => f.Title == DesktopIndex.RuleTitle(f.Rule)));
            Config.Language = lang;
            L.Set(lang);
            foreach (var f in auto) f.Title = ruleTitled.Contains(f) ? DesktopIndex.RuleTitle(f.Rule) : L.T("Новий розділ");
            if (Config.DesktopMenu) ShellIntegration.Register();
            SaveNow();
            RecreateAll();
        }

        static void SetAutostart(bool on) { Autostart.Set(on); }

        public void Quit()
        {
            try { ExplorerIcons.RestoreAll(Config); } catch (Exception ex) { Log(ex); }
            quitting = true;
            SaveNow();
            if (Config.HideDesktopIcons) Native.SetDesktopIconsVisible(true);
            if (layer != null) { layer.ClosingByApp = true; try { layer.Close(); } catch { } layer = null; }
            foreach (var w in Widgets.ToList())
            {
                w.ClosingByApp = true;
                try { w.Close(); } catch { }
            }
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            Shutdown();
        }

        // ================================================================== shell notifications
        void CreateMessageWindow()
        {
            var p = new HwndSourceParameters("DeskFencesMessages") { Width = 0, Height = 0, WindowStyle = 0 };
            msgSource = new HwndSource(p);
            msgSource.AddHook(MsgHook);
            taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
            newSectionMsg = Native.RegisterWindowMessage(NewSectionMessage);
            quitMsg = Native.RegisterWindowMessage(QuitMessage);
        }

        IntPtr MsgHook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (quitMsg != 0 && msg == quitMsg)
            {
                Dispatcher.BeginInvoke(new Action(Quit));
            }
            else if (newSectionMsg != 0 && msg == newSectionMsg)
            {
                Dispatcher.BeginInvoke(new Action(NewDesktopFenceAtCursor));
            }
            else if (taskbarCreatedMsg != 0 && msg == taskbarCreatedMsg)
            {
                OnWidgetLost(); // Explorer restarted: rebuild on the new desktop window
            }
            else if (msg == 0x0320 /*WM_DWMCOLORIZATIONCOLORCHANGED*/ || msg == 0x001A /*WM_SETTINGCHANGE*/)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    RefreshAccent();
                    if (WantLight() != Ui.Light) { LoadTheme(); RecreateAll(); } // Windows switched light / dark
                }));
            }
            else if (msg == 0x007E /*WM_DISPLAYCHANGE*/)
            {
                Dispatcher.BeginInvoke(new Action(() => { foreach (var x in Widgets) x.EnsureOnScreen(); if (layer != null) { layer.UpdateBounds(); layer.Reload(); } }), DispatcherPriority.Background);
            }
            return IntPtr.Zero;
        }
    }
}
