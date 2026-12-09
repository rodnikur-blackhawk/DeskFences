using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DeskFences.Setup
{
    /// <summary>
    /// DeskFencesSetup.exe — installs DeskFences for the current user (no administrator rights) and, copied into the
    /// install folder as Uninstall.exe, removes it again. The app itself is embedded as a resource.
    ///   DeskFencesSetup.exe            install / update (window)
    ///   DeskFencesSetup.exe /S         install silently
    ///   Uninstall.exe /uninstall [/S]  remove (window / silently)
    ///   Uninstall.exe /uninstall /S /keepicons   remove silently, leave the section folders as they are
    /// </summary>
    public static class Program
    {
        public const string AppName = "DeskFences";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskFences";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string InstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName); } }
        public static string AppExe { get { return Path.Combine(InstallDir, "DeskFences.exe"); } }
        public static string UninstallExe { get { return Path.Combine(InstallDir, "Uninstall.exe"); } }
        static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); } }
        static string SettingsDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName); } }
        static string SectionsRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AppName); } }
        public static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

        public static readonly bool En = !new[] { "uk", "ru", "be" }.Contains(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        public static string T(string uk, string en) { return En ? en : uk; }

        public static bool IsInstalled { get { return File.Exists(AppExe); } }

        [STAThread]
        public static int Main(string[] args)
        {
            bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
            bool silent = args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase) || a.Equals("/quiet", StringComparison.OrdinalIgnoreCase));
            bool keepIcons = args.Any(a => a.Equals("/keepicons", StringComparison.OrdinalIgnoreCase));
            try
            {
                if (uninstall && RunFromTempCopy(args)) return 0;
                if (silent)
                {
                    if (uninstall) Uninstall(!keepIcons, false, null); else Install(true, false, null);
                    return 0;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                return app.Run(new SetupWindow(uninstall));
            }
            catch (Exception ex)
            {
                if (!silent) MessageBox.Show(ex.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        // ================================================================== install
        public static void Install(bool autostart, bool launch, Action<string> status)
        {
            Say(status, T("Закриваю DeskFences…", "Closing DeskFences…"));
            StopApp();

            Say(status, T("Копіюю файли…", "Copying files…"));
            Directory.CreateDirectory(InstallDir);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DeskFences.Payload.exe"))
            using (var f = File.Create(AppExe))
                s.CopyTo(f);
            string self = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(UninstallExe), StringComparison.OrdinalIgnoreCase))
                File.Copy(self, UninstallExe, true);

            Say(status, T("Додаю в меню «Пуск»…", "Adding to Start…"));
            CreateShortcut(StartMenuLink, AppExe, T("Розділи для робочого столу", "Desktop sections"));

            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "BlackHawk Ltd");
                k.SetValue("DisplayIcon", "\"" + AppExe + "\",0");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + UninstallExe + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + UninstallExe + "\" /uninstall /S");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                long bytes = new DirectoryInfo(InstallDir).GetFiles().Sum(fi => fi.Length);
                k.SetValue("EstimatedSize", (int)(bytes / 1024), RegistryValueKind.DWord);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (autostart) k.SetValue(AppName, "\"" + AppExe + "\"");
                else k.DeleteValue(AppName, false);
            }
            if (!autostart) RemoveLogonTask();

            if (launch)
            {
                Say(status, T("Запускаю DeskFences…", "Starting DeskFences…"));
                Process.Start(new ProcessStartInfo(AppExe) { UseShellExecute = true, WorkingDirectory = InstallDir });
            }
        }

        /// <summary>DeskFences starts at sign-in from a Task Scheduler task it makes itself (see Autostart.cs).</summary>
        static void RemoveLogonTask()
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Delete /TN \"DeskFences\" /F")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(15000); }
            }
            catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\DeskFences", true)) if (k != null) k.DeleteValue("AutostartTask", false); } catch { }
        }

        // ================================================================== uninstall
        public static void Uninstall(bool returnIcons, bool removeSettings, Action<string> status)
        {
            Say(status, T("Закриваю DeskFences…", "Closing DeskFences…"));
            StopApp();
            if (File.Exists(AppExe))
            {
                // Removes the desktop context-menu entries the app registered.
                try { using (var p = Process.Start(new ProcessStartInfo(AppExe, "--unregister") { UseShellExecute = false })) p.WaitForExit(8000); }
                catch { }
            }
            ShowDesktopIcons();

            if (returnIcons)
            {
                Say(status, T("Повертаю значки на робочий стіл…", "Moving icons back to the desktop…"));
                ReturnSectionFiles();
            }

            Say(status, T("Видаляю програму…", "Removing the app…"));
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (k != null) k.DeleteValue(AppName, false); } catch { }
            RemoveLogonTask();
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try { if (File.Exists(StartMenuLink)) File.Delete(StartMenuLink); } catch { }
            if (removeSettings) { try { if (Directory.Exists(SettingsDir)) Directory.Delete(SettingsDir, true); } catch { } }

            RemoveInstallDir();
        }

        // ================================================================== uninstaller copy in %TEMP%
        // Uninstall.exe cannot delete the folder it runs from. As Inno Setup and NSIS do, it starts a copy of itself
        // from %TEMP% and exits; the copy waits for it, then removes the whole folder. Leftover copies from earlier
        // uninstalls are cleaned up by the next one.
        const string TempPrefix = "DeskFences-uninstall-";

        static bool RunFromTempCopy(string[] args)
        {
            int i = Array.FindIndex(args, a => a.Equals("/waitpid", StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                int pid;
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out pid))
                    try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(15000); } catch { }
                CleanOldTempCopies();
                return false;
            }
            string self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            if (!self.StartsWith(Path.GetFullPath(InstallDir) + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                string copy = Path.Combine(Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                File.Copy(self, copy, true);
                string a = string.Join(" ", args.Select(x => "\"" + x + "\"")) + " /waitpid " + Process.GetCurrentProcess().Id;
                Process.Start(new ProcessStartInfo(copy, a) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                return true;
            }
            catch { return false; } // no copy: uninstall from here, the folder stays with Uninstall.exe in it
        }

        static void CleanOldTempCopies()
        {
            string self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            try
            {
                foreach (var f in Directory.GetFiles(Path.GetTempPath(), TempPrefix + "*.exe"))
                    if (!string.Equals(Path.GetFullPath(f), self, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch { }
            }
            catch { }
        }

        static void RemoveInstallDir()
        {
            if (!Directory.Exists(InstallDir)) return;
            try { Directory.Delete(InstallDir, true); return; } catch { }
            // Fallback when run from the folder itself: everything but the running Uninstall.exe goes.
            foreach (var f in Directory.GetFiles(InstallDir)) try { File.Delete(f); } catch { }
        }

        /// <summary>Section folders (Documents\DeskFences\…): their icons go back to the desktop, the empty folders go away.</summary>
        static void ReturnSectionFiles()
        {
            if (!Directory.Exists(SectionsRoot)) return;
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            foreach (var dir in Directory.GetDirectories(SectionsRoot))
            {
                var entries = Directory.GetFileSystemEntries(dir);
                if (entries.Length > 0) FileOp(FO_MOVE, entries, desk);
                try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
            }
            try { if (!Directory.EnumerateFileSystemEntries(SectionsRoot).Any()) Directory.Delete(SectionsRoot); } catch { }
        }

        /// <summary>Asks the running DeskFences to quit (it saves and restores the desktop), then makes sure it is gone.</summary>
        static void StopApp()
        {
            var running = Process.GetProcessesByName(AppName);
            if (running.Length == 0) return;
            IntPtr h = FindWindow(null, "DeskFencesMessages");
            if (h != IntPtr.Zero) PostMessage(h, RegisterWindowMessage("DeskFences.Quit"), IntPtr.Zero, IntPtr.Zero);
            var until = DateTime.Now.AddSeconds(6);
            while (DateTime.Now < until && Process.GetProcessesByName(AppName).Any(p => !p.HasExited)) Thread.Sleep(150);
            foreach (var p in Process.GetProcessesByName(AppName)) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
        }

        /// <summary>If an old version left the Windows desktop icons hidden, show them again.</summary>
        static void ShowDesktopIcons()
        {
            IntPtr dv = FindWindowEx(FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
            IntPtr w = IntPtr.Zero;
            while (dv == IntPtr.Zero && (w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
                dv = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
            IntPtr lv = dv == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
            if (lv != IntPtr.Zero && !IsWindowVisible(lv)) SendMessage(dv, 0x0111, new IntPtr(0x7402), IntPtr.Zero);
        }

        static void Say(Action<string> status, string text) { if (status != null) status(text); }

        // ================================================================== shell helpers
        static void CreateShortcut(string lnk, string target, string description)
        {
            var link = (IShellLinkW)new CShellLink();
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target));
            link.SetDescription(description);
            link.SetIconLocation(target, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(lnk));
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(lnk, true);
        }

        const uint FO_MOVE = 1;

        static void FileOp(uint func, string[] from, string to)
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = func,
                pFrom = string.Join("\0", from) + "\0",
                pTo = to + "\0",
                fFlags = 0x0040 /*FOF_ALLOWUNDO*/ | 0x0200 /*FOF_NOCONFIRMMKDIR*/
            };
            SHFileOperation(ref op);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class CShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, int flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
            void Resolve(IntPtr hwnd, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }
    }

    // ====================================================================== window
    internal sealed class SetupWindow : Window
    {
        readonly bool uninstall;
        readonly bool light;
        readonly Brush fg, fg2, card, accent, accentFg, line;
        readonly StackPanel body, buttons;
        readonly TextBlock status;
        bool busy;

        public SetupWindow(bool uninstall)
        {
            this.uninstall = uninstall;
            light = SystemLight();
            fg = Solid(light ? "#1B1B1B" : "#FFFFFF");
            fg2 = Solid(light ? "#5C5C5C" : "#C5C5C5");
            card = Solid(light ? "#FFFFFF" : "#2B2B2B");
            line = Solid(light ? "#E5E5E5" : "#3A3A3A");
            accent = Solid(light ? "#005FB8" : "#4CC2FF");
            accentFg = Solid(light ? "#FFFFFF" : "#000000");

            Title = uninstall ? Program.T("Видалення DeskFences", "Uninstall DeskFences") : Program.T("Встановлення DeskFences", "DeskFences Setup");
            Width = 540;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Solid(light ? "#F3F3F3" : "#202020");
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            Foreground = fg;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Icon = Logo(64);

            var root = new StackPanel { Margin = new Thickness(28, 26, 28, 22) };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 20) };
            var logo = new Image { Source = Logo(112), Width = 56, Height = 56, Margin = new Thickness(0, 0, 16, 0) };
            DockPanel.SetDock(logo, Dock.Left);
            head.Children.Add(logo);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock { Text = "DeskFences", Foreground = fg, FontSize = 26, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });
            names.Children.Add(new TextBlock { Text = Program.T("Розділи для робочого столу Windows 11", "Desktop sections for Windows 11") + "  ·  " + Program.T("версія ", "version ") + Program.Version, Foreground = fg2, FontSize = 13 });
            head.Children.Add(names);
            root.Children.Add(head);

            body = new StackPanel();
            root.Children.Add(new Border { Background = card, CornerRadius = new CornerRadius(8), BorderBrush = line, BorderThickness = new Thickness(1), Padding = new Thickness(18, 16, 18, 16), Child = body });

            var foot = new DockPanel { Margin = new Thickness(0, 20, 0, 0) };
            buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            status = new TextBlock { Foreground = fg2, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 };
            foot.Children.Add(status);
            root.Children.Add(foot);
            Content = root;

            if (uninstall) ShowUninstall(); else ShowInstall();
            SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(this).Handle;
                int v = light ? 0 : 1;
                DwmSetWindowAttribute(h, 20, ref v, 4); // dark title bar in dark mode
            };
            Closing += (s, e) => { if (busy) e.Cancel = true; };
        }

        // ------------------------------------------------------------------ pages
        void ShowInstall()
        {
            body.Children.Clear();
            bool update = Program.IsInstalled;
            body.Children.Add(Text(update
                ? Program.T("DeskFences уже встановлено. Його буде оновлено до цієї версії — ваші розділи й налаштування збережуться.",
                            "DeskFences is already installed. It will be updated to this version — your sections and settings are kept.")
                : Program.T("Програму буде встановлено лише для вашого облікового запису, права адміністратора не потрібні.",
                            "DeskFences will be installed for your account only; no administrator rights are needed.")));
            body.Children.Add(Text(Program.T("Папка: ", "Folder: ") + Program.InstallDir, fg2, 12.5, new Thickness(0, 8, 0, 14)));
            bool autostartDefault = true;
            Func<bool> autostart = Check(Program.T("Запускати разом з Windows", "Start with Windows"), autostartDefault);
            Func<bool> launch = Check(Program.T("Запустити DeskFences після встановлення", "Start DeskFences when setup finishes"), true);

            buttons.Children.Clear();
            buttons.Children.Add(Button(Program.T("Скасувати", "Cancel"), false, Close));
            buttons.Children.Add(Button(update ? Program.T("Оновити", "Update") : Program.T("Встановити", "Install"), true, () =>
                Run(s => Program.Install(autostart(), launch(), s), () =>
                {
                    body.Children.Clear();
                    body.Children.Add(Text(Program.T("Готово! DeskFences встановлено.", "Done! DeskFences is installed."), fg, 16, new Thickness(0, 0, 0, 6), FontWeights.SemiBold));
                    body.Children.Add(Text(Program.T("Його можна знайти в меню «Пуск», а видалити — у «Параметри ▸ Програми ▸ Інстальовані програми».",
                                                     "You can find it in Start; to remove it use Settings ▸ Apps ▸ Installed apps.")));
                    buttons.Children.Clear();
                    buttons.Children.Add(Button(Program.T("Готово", "Done"), true, Close));
                })));
        }

        void ShowUninstall()
        {
            body.Children.Clear();
            body.Children.Add(Text(Program.T("Видалити DeskFences з цього комп’ютера?", "Remove DeskFences from this PC?"), fg, 16, new Thickness(0, 0, 0, 12), FontWeights.SemiBold));
            Func<bool> back = Check(Program.T("Повернути значки з розділів на робочий стіл", "Move the icons from the sections back to the desktop"), true);
            body.Children.Add(Text(Program.T("Файли з розділів (Документи\\DeskFences) переїдуть назад на робочий стіл. Інакше вони залишаться в цій папці.",
                                             "Files from the sections (Documents\\DeskFences) go back to the desktop. Otherwise they stay in that folder."),
                                   fg2, 12.5, new Thickness(30, -6, 0, 10)));
            Func<bool> settings = Check(Program.T("Також видалити налаштування DeskFences", "Also delete the DeskFences settings"), false);

            buttons.Children.Clear();
            buttons.Children.Add(Button(Program.T("Скасувати", "Cancel"), false, Close));
            buttons.Children.Add(Button(Program.T("Видалити", "Uninstall"), true, () =>
                Run(s => Program.Uninstall(back(), settings(), s), () =>
                {
                    body.Children.Clear();
                    body.Children.Add(Text(Program.T("DeskFences видалено.", "DeskFences has been removed."), fg, 16, new Thickness(0), FontWeights.SemiBold));
                    buttons.Children.Clear();
                    buttons.Children.Add(Button(Program.T("Закрити", "Close"), true, Close));
                })));
        }

        /// <summary>Does the work on a background STA thread (shell file operations need one) while the window stays live.</summary>
        void Run(Action<Action<string>> work, Action done)
        {
            busy = true;
            foreach (UIElement b in buttons.Children) { b.IsEnabled = false; b.Opacity = 0.5; }
            Action<string> report = text => Dispatcher.BeginInvoke(new Action(() => status.Text = text));
            var t = new Thread(() =>
            {
                Exception error = null;
                try { work(report); } catch (Exception ex) { error = ex; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    busy = false;
                    status.Text = "";
                    if (error == null) { done(); return; }
                    foreach (UIElement b in buttons.Children) { b.IsEnabled = true; b.Opacity = 1; }
                    MessageBox.Show(this, error.Message, "DeskFences", MessageBoxButton.OK, MessageBoxImage.Error);
                }));
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        // ------------------------------------------------------------------ controls (Windows 11 look)
        TextBlock Text(string s) { return Text(s, fg, 14, new Thickness(0), FontWeights.Normal); }
        TextBlock Text(string s, Brush brush, double size, Thickness margin) { return Text(s, brush, size, margin, FontWeights.Normal); }
        TextBlock Text(string s, Brush brush, double size, Thickness margin, FontWeight weight)
        {
            return new TextBlock { Text = s, Foreground = brush, FontSize = size, Margin = margin, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        }

        Func<bool> Check(string label, bool initial)
        {
            bool on = initial;
            var box = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            var tick = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = accentFg };
            box.Child = tick;
            Action paint = () =>
            {
                box.Background = on ? accent : Brushes.Transparent;
                box.BorderBrush = on ? accent : fg2;
                tick.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            };
            paint();
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 8), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = label, Foreground = fg, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            row.MouseLeftButtonUp += delegate { if (busy) return; on = !on; paint(); };
            body.Children.Add(row);
            return () => on;
        }

        Border Button(string text, bool primary, Action click)
        {
            var normal = primary ? accent : card;
            var b = new Border
            {
                MinWidth = 120, Height = 34, CornerRadius = new CornerRadius(5), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(16, 0, 16, 0),
                Background = normal, BorderBrush = primary ? accent : line, BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, Foreground = primary ? accentFg : fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal }
            };
            b.MouseEnter += delegate { b.Opacity = b.IsEnabled ? 0.88 : 0.5; };
            b.MouseLeave += delegate { b.Opacity = b.IsEnabled ? 1 : 0.5; };
            b.MouseLeftButtonUp += delegate { if (b.IsEnabled && !busy) click(); };
            return b;
        }

        static SolidColorBrush Solid(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }

        static bool SystemLight()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k == null || !(k.GetValue("AppsUseLightTheme") is int) || (int)k.GetValue("AppsUseLightTheme") != 0;
            }
            catch { return true; }
        }

        static BitmapSource Logo(int size)
        {
            using (var bmp = LogoPainter.Render(size))
            {
                var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, size, size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    var src = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, data.Scan0, data.Stride * size, data.Stride);
                    src.Freeze();
                    return src;
                }
                finally { bmp.UnlockBits(data); }
            }
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    }
}
