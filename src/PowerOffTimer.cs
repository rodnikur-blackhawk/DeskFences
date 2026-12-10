using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Threading;
using System.Collections.Generic;
using TimerShared;

namespace DeskFences
{
    internal sealed class PowerOffState
    {
        public static readonly PowerOffState Idle = new PowerOffState(false, false, false, TimeSpan.Zero);
        public readonly bool Active, Running, Paused;
        public readonly TimeSpan Left;

        public PowerOffState(bool active, bool running, bool paused, TimeSpan left)
        {
            Active = active;
            Running = running;
            Paused = paused;
            Left = left;
        }
    }

    /// <summary>
    /// Owns the shutdown timer on a dedicated worker. UI code only queues commands and reads immutable snapshots;
    /// disk access and shutdown.exe never run on the WPF dispatcher.
    /// </summary>
    internal sealed class PowerOffTimer
    {
        readonly App host;
        readonly TimerCore core;
        readonly object queueGate = new object();
        readonly object stateGate = new object();
        readonly Queue<Action> commands = new Queue<Action>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Thread worker;
        PowerOffState snapshot;

        public PowerOffTimer(App host)
        {
            this.host = host;
            core = new TimerCore { Comment = L.T("DeskFences: таймер вимкнення") };
            snapshot = ReadSnapshot();
            worker = new Thread(WorkerLoop) { IsBackground = true, Name = "DeskFences shutdown timer" };
            worker.Start();
            QueueCore(MigrateOldTimer);
        }

        /// <summary>A timer set by an earlier DeskFences (kept in its own settings) moves to the shared timer.</summary>
        void MigrateOldTimer()
        {
            var c = host.Config;
            if (c.PowerOffAt == 0 && c.PowerOffPaused <= 0) return;
            if (!core.Active)
            {
                if (c.PowerOffPaused > 0) { core.Start(TimeSpan.FromSeconds(c.PowerOffPaused)); core.Pause(); }
                else
                {
                    var left = new DateTime(c.PowerOffAt, DateTimeKind.Utc) - DateTime.UtcNow;
                    if (left > TimeSpan.Zero) core.Start(left);
                }
            }
            c.PowerOffAt = 0;
            c.PowerOffPaused = 0;
            host.Dispatcher.BeginInvoke(new Action(host.SaveSoon));
        }

        PowerOffState ReadSnapshot()
        {
            return new PowerOffState(core.Active, core.Running, core.Paused, core.Left);
        }

        void WorkerLoop()
        {
            while (true)
            {
                wake.WaitOne(1000);
                Action[] batch;
                lock (queueGate)
                {
                    batch = commands.ToArray();
                    commands.Clear();
                }
                foreach (var command in batch)
                {
                    try { command(); }
                    catch (Exception ex) { App.Log(ex); }
                }
                try { core.Tick(); }
                catch (Exception ex) { App.Log(ex); }
                lock (stateGate) snapshot = ReadSnapshot();
            }
        }

        internal PowerOffState Snapshot { get { lock (stateGate) return snapshot; } }

        void QueueCore(Action work)
        {
            lock (queueGate) commands.Enqueue(work);
            wake.Set();
        }

        public void Start(TimeSpan span) { QueueCore(() => core.Start(span)); }
        public void Pause() { QueueCore(core.Pause); }
        public void Resume() { QueueCore(core.Resume); }
        public void Cancel() { QueueCore(core.Cancel); }

        /// <summary>"1:05:09" or "4:09".</summary>
        public static string Format(TimeSpan t) { return TimerCore.Format(t); }

        // ================================================================== window
        static Window open;

        /// <summary>The window that sets the timer (hours and minutes from now).</summary>
        public void ShowDialog()
        {
            if (open != null) { open.Activate(); return; }
            var w = new Window
            {
                Title = L.T("Таймер вимкнення"),
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                // This is a non-modal tool window. Keeping it topmost blocks the widgets and their popup menus
                // after the timer is opened, even though the rest of DeskFences is meant to stay usable.
                Topmost = false,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                FontFamily = host.UiFont,
                Foreground = Ui.Ink
            };
            TextOptions.SetTextRenderingMode(w, TextRenderingMode.Grayscale);
            Ui.MakeGlassWindow(w, new Thickness(0));
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                HwndSource.FromHwnd(h).CompositionTarget.BackgroundColor = Colors.Transparent;
                Native.ApplyWindowEffects(h, true);
            };

            PowerOffState state = Snapshot;
            int total = 0; // minutes
            if (state.Active) total = (int)Math.Ceiling(state.Left.TotalMinutes);
            if (total <= 0) total = 60;

            var outer = new Border { Width = 400, CornerRadius = new CornerRadius(8), Background = Ui.Panel(0xEE, 0x2B, 0xF9) };
            var dock = new DockPanel();

            var close = new Button { Content = "×", Width = 28, Height = 28, FontSize = 18, Padding = new Thickness(0) };
            close.SetResourceReference(FrameworkElement.StyleProperty, "SubtleButton");
            close.Click += delegate { w.Close(); };
            var headerGrid = new Grid { Margin = new Thickness(20, 0, 12, 0) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headerTitle = new TextBlock { Text = L.T("Таймер вимкнення"), FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(close, 1);
            headerGrid.Children.Add(headerTitle);
            headerGrid.Children.Add(close);
            var header = new Border { Height = 48, Background = host.TitleBarBrush, Child = headerGrid };
            DockPanel.SetDock(header, Dock.Top);
            header.MouseLeftButtonDown += (s, e) => { if (e.ChangedButton == MouseButton.Left) { try { w.DragMove(); } catch { } e.Handled = true; } };

            // ---- footer
            var footer = new Border
            {
                Background = Ui.Panel(0xFF, 0x20, 0xF3),
                Padding = new Thickness(24, 20, 24, 20),
                CornerRadius = new CornerRadius(0, 0, 8, 8),
                BorderBrush = Ui.Fg(0x14),
                BorderThickness = new Thickness(0, 1, 0, 0)
            };
            DockPanel.SetDock(footer, Dock.Bottom);
            var fg = new Grid();
            fg.ColumnDefinitions.Add(new ColumnDefinition());
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            fg.ColumnDefinitions.Add(new ColumnDefinition());
            var ok = new Button { Content = L.T(state.Active ? "Перезапустити" : "Запустити"), IsDefault = true };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
            var cancel = new Button { Content = L.T("Скасувати"), IsCancel = true };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "SubtleButton");
            // The window is not modal (the desktop stays usable), so IsCancel alone would not close it.
            cancel.Click += delegate { w.Close(); };
            Grid.SetColumn(cancel, 2);
            fg.Children.Add(ok);
            fg.Children.Add(cancel);
            footer.Child = fg;

            // ---- body
            var body = new StackPanel { Margin = new Thickness(24, 22, 24, 22) };
            body.Children.Add(new TextBlock { Text = L.T("Таймер вимкнення"), FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            body.Children.Add(new TextBlock { Text = L.T("Комп’ютер вимкнеться через:"), Foreground = host.TextSecondary, FontSize = 13, Margin = new Thickness(0, 0, 0, 14) });

            TextBox hours, minutes;
            var spin = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            Action refresh = null;
            Action<int> set = v => { total = Math.Max(0, Math.Min(99 * 60 + 59, v)); refresh(); };
            spin.Children.Add(Spinner(out hours, L.T("год"), d => set(total + d * 60)));
            spin.Children.Add(new FrameworkElement { Width = 18 });
            spin.Children.Add(Spinner(out minutes, L.T("хв"), d => set(total + d * 5)));
            body.Children.Add(spin);

            var presets = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
            foreach (var p in new[] { 15, 30, 45, 60, 90, 120, 180 })
            {
                int v = p;
                var b = new Button
                {
                    Content = v < 60 ? L.F("{0} хв", v) : (v % 60 == 0 ? L.F("{0} год", v / 60) : L.F("{0} год {1} хв", v / 60, v % 60)),
                    Padding = new Thickness(10, 0, 10, 0),
                    Height = 28,
                    FontSize = 12,
                    Margin = new Thickness(3)
                };
                b.SetResourceReference(FrameworkElement.StyleProperty, "SubtleButton");
                b.Click += delegate { set(v); };
                presets.Children.Add(b);
            }
            body.Children.Add(presets);

            var when = new TextBlock { Foreground = host.TextSecondary, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
            body.Children.Add(when);

            bool updating = false;
            refresh = () =>
            {
                updating = true;
                string h = (total / 60).ToString(), m = (total % 60).ToString("00");
                if (hours.Text != h) hours.Text = h;
                if (minutes.Text != m) minutes.Text = m;
                updating = false;
                ok.IsEnabled = total > 0;
                when.Text = total > 0
                    ? L.F("Вимкнеться о {0}", DateTime.Now.AddMinutes(total).ToString(total >= 24 * 60 ? "dd.MM HH:mm" : "HH:mm"))
                    : L.T("Задайте, через скільки вимкнути комп’ютер");
            };
            TextChangedEventHandler typed = delegate
            {
                if (updating) return;
                int h, m;
                int.TryParse(hours.Text, out h);
                int.TryParse(minutes.Text, out m);
                total = Math.Max(0, Math.Min(99, h)) * 60 + Math.Max(0, Math.Min(59, m));
                ok.IsEnabled = total > 0;
                when.Text = total > 0 ? L.F("Вимкнеться о {0}", DateTime.Now.AddMinutes(total).ToString("HH:mm")) : L.T("Задайте, через скільки вимкнути комп’ютер");
            };
            hours.TextChanged += typed;
            minutes.TextChanged += typed;
            refresh();

            ok.Click += delegate
            {
                if (total <= 0) return;
                Start(TimeSpan.FromMinutes(total));
                w.Close();
            };

            dock.Children.Add(footer);
            dock.Children.Add(header);
            dock.Children.Add(body);
            outer.Child = dock;
            w.Content = outer;
            w.Loaded += delegate { hours.Focus(); hours.SelectAll(); };
            w.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { w.Close(); e.Handled = true; }
                else if (e.Key == Key.Enter && ok.IsEnabled) { ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); e.Handled = true; }
            };
            w.Closed += delegate { open = null; };
            open = w;
            w.Show();
            w.Activate();
        }

        /// <summary>A number field with − / + buttons; the wheel and the arrow keys change it too.</summary>
        FrameworkElement Spinner(out TextBox box, string unit, Action<int> step)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var minus = SpinButton("", () => step(-1));
            var plus = SpinButton("", () => step(1));
            var b = new TextBox
            {
                Width = 64,
                FontSize = 24,
                TextAlignment = TextAlignment.Center,
                Padding = new Thickness(4, 2, 4, 2),
                Margin = new Thickness(6, 0, 6, 0),
                MaxLength = 2
            };
            b.PreviewTextInput += (s, e) => { foreach (char ch in e.Text) if (!char.IsDigit(ch)) e.Handled = true; };
            DataObject.AddPastingHandler(b, (s, e) => e.CancelCommand());
            b.PreviewMouseWheel += (s, e) => { step(e.Delta > 0 ? 1 : -1); e.Handled = true; };
            b.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Up) { step(1); e.Handled = true; }
                else if (e.Key == Key.Down) { step(-1); e.Handled = true; }
            };
            b.GotKeyboardFocus += delegate { b.SelectAll(); };
            sp.Children.Add(minus);
            sp.Children.Add(b);
            sp.Children.Add(plus);
            sp.Children.Add(new TextBlock { Text = unit, FontSize = 13, Foreground = host.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            box = b;
            return sp;
        }

        static Button SpinButton(string glyph, Action click)
        {
            var b = new Button { Content = glyph, Width = 32, Height = 32 };
            b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
            b.Click += delegate { click(); };
            return b;
        }
    }
}
