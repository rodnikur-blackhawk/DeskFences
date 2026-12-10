using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace DeskFences
{
    public sealed class ClockWindow : WidgetWindow
    {
        readonly TextBlock time, date;
        readonly DispatcherTimer timer;

        public ClockWindow(App host) : base(host)
        {
            Title = L.T("DeskFences — Годинник");
            SetChrome(new Thickness(0));
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Left = host.Config.ClockLeft;
            Top = host.Config.ClockTop;

            var root = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 6), MinWidth = 210 };
            root.SetResourceReference(Border.BackgroundProperty, "FenceTintBrush");
            var sp = new StackPanel();
            time = new TextBlock
            {
                FontSize = 46,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontWeight = FontWeights.Light,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(18, 0, 18, 0)
            };
            Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
            date = new TextBlock { FontSize = 13, Margin = new Thickness(18, 0, 18, 0), Foreground = host.TextSecondary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            // The date line and the shutdown timer share one fixed slot, so the widget never changes size.
            var slot = new Grid { Height = 24, Margin = new Thickness(0, -2, 0, 0) };
            slot.Children.Add(date);
            slot.Children.Add(new NoWidth { Child = BuildTimerRow() }); // the date sets the width, a long timer text never widens the widget
            sp.Children.Add(time);
            sp.Children.Add(slot);
            root.Child = sp;
            Content = root;

            // A click opens the shutdown timer; dragging still moves the widget.
            Native.POINT down = new Native.POINT();
            root.MouseLeftButtonUp += (s, e) =>
            {
                Native.POINT up;
                Native.GetCursorPos(out up);
                if (Math.Abs(up.X - down.X) <= 4 && Math.Abs(up.Y - down.Y) <= 4)
                    Dispatcher.BeginInvoke(new Action(() => Host.PowerOff.ShowDialog()), DispatcherPriority.Background);
            };
            root.MouseLeftButtonDown += (s, e) =>
            {
                Native.GetCursorPos(out down);
                BeginMove(root);
                e.Handled = true;
            };
            root.Cursor = System.Windows.Input.Cursors.Hand;
            root.ToolTip = L.T("Таймер вимкнення");
            ToolTipService.SetInitialShowDelay(root, 800);
            root.MouseRightButtonUp += (s, e) => { ShowMenu(); e.Handled = true; };

            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += delegate { UpdateText(); };
            timer.Start();
            UpdateText();
            Closed += delegate { timer.Stop(); };

            Loaded += delegate
            {
                if (!Host.Config.ClockPlaced)
                {
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + 10; // top-left corner: there from the first start (it can be dragged anywhere later)
                    Top = wa.Top + 10;
                    Host.Config.ClockPlaced = true;
                    OnBoundsCommitted();
                }
                EnsureOnScreen();
            };
        }

        /// <summary>The clock comes back to its usual top-left corner.</summary>
        protected override Point OffScreenSpot(double w, double h)
        {
            var wa = SystemParameters.WorkArea;
            return new Point(wa.Left + 10, wa.Top + 10);
        }

        // ------------------------------------------------------------------ shutdown timer on the widget
        Border timerRow;
        System.Windows.Shapes.Path timerGlyph;
        TextBlock timerText;
        bool pauseShowsPlay;
        Button pauseButton;

        /// <summary>While a shutdown timer runs: time left, pause / resume and cancel, right under the date.</summary>
        FrameworkElement BuildTimerRow()
        {
            timerRow = new Border
            {
                Padding = new Thickness(8, 0, 1, 0),
                CornerRadius = new CornerRadius(6),
                Background = Ui.Fg(0x12),
                Visibility = Visibility.Collapsed
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            timerGlyph = Ui.LineIcon("power", 14);
            timerGlyph.Margin = new Thickness(0, 0, 8, 0);
            timerText = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            Typography.SetNumeralAlignment(timerText, FontNumeralAlignment.Tabular);
            pauseButton = RowButton("pause", () =>
            {
                if (Host.PowerOff.Snapshot.Paused) Host.PowerOff.Resume(); else Host.PowerOff.Pause();
                UpdateTimerRow();
            });
            var cancel = RowButton("cancel", () => { Host.PowerOff.Cancel(); UpdateTimerRow(); });
            cancel.ToolTip = L.T("Скасувати таймер");
            Grid.SetColumn(timerText, 1);
            Grid.SetColumn(pauseButton, 2);
            Grid.SetColumn(cancel, 3);
            g.Children.Add(timerGlyph);
            g.Children.Add(timerText);
            g.Children.Add(pauseButton);
            g.Children.Add(cancel);
            timerRow.Child = g;
            return timerRow;
        }

        static Button RowButton(string icon, Action click)
        {
            var b = new Button { Content = Ui.LineIcon(icon, 12), Width = 22, Height = 22 };
            b.SetResourceReference(StyleProperty, "IconButton");
            b.Click += delegate { click(); };
            return b;
        }

        void UpdateTimerRow()
        {
            if (timerRow == null) return;
            var pt = Host.PowerOff;
            PowerOffState state = pt == null ? PowerOffState.Idle : pt.Snapshot;
            bool on = state.Active;
            // The timer takes the date's place in the same slot: the widget keeps its size.
            var v = on ? Visibility.Visible : Visibility.Collapsed;
            if (timerRow.Visibility != v) timerRow.Visibility = v;
            var dv = on ? Visibility.Hidden : Visibility.Visible;
            if (date.Visibility != dv) date.Visibility = dv;
            if (!on) return;
            string left = PowerOffTimer.Format(state.Left);
            string text = state.Paused ? L.F("Пауза · {0}", left) : left;
            if (timerText.Text != text) timerText.Text = text;
            timerRow.ToolTip = state.Paused ? L.T("Таймер вимкнення на паузі") : L.F("Вимкнення через {0}", left);
            bool warn = state.Running && state.Left.TotalSeconds <= 60;
            Brush fg = warn ? (Ui.Light ? Ui.Brush(0xFF, 0xC4, 0x2B, 0x1C) : Ui.Brush(0xFF, 0xFF, 0x99, 0xA4)) : (state.Paused ? Host.TextSecondary : Ui.Ink);
            timerText.Foreground = fg;
            timerGlyph.Stroke = fg;
            if (pauseShowsPlay != state.Paused) { pauseShowsPlay = state.Paused; pauseButton.Content = Ui.LineIcon(state.Paused ? "play" : "pause", 12); }
            pauseButton.ToolTip = L.T(state.Paused ? "Продовжити" : "Пауза");
        }


        void UpdateText()
        {
            UpdateTimerRow();
            var c = L.Culture;
            var now = DateTime.Now;
            string t = now.ToString(Host.Config.ClockSeconds ? c.DateTimeFormat.LongTimePattern : c.DateTimeFormat.ShortTimePattern, c);
            if (time.Text != t) time.Text = t;
            string d = now.ToString("dddd, d MMMM", c);
            if (d.Length > 0) d = char.ToUpper(d[0], c) + d.Substring(1);
            if (date.Text != d) date.Text = d;
        }

        protected override void OnBoundsCommitted()
        {
            Host.Config.ClockLeft = Left;
            Host.Config.ClockTop = Top;
            Host.SaveSoon();
        }

        void ShowMenu()
        {
            var m = new ContextMenu();
            m.Items.Add(Ui.MI(L.T("Таймер вимкнення…"), "", () => Host.PowerOff.ShowDialog()));
            m.Items.Add(new Separator());
            m.Items.Add(Ui.Check(L.T("Показувати секунди"), Host.Config.ClockSeconds, () =>
            {
                Host.Config.ClockSeconds = !Host.Config.ClockSeconds;
                UpdateText();
                Host.SaveSoon();
            }));
            m.Items.Add(new Separator());
            m.Items.Add(Ui.MI(L.T("Сховати годинник"), "", () => Host.SetClock(false)));
            Ui.OpenAtMouse(m, this);
        }
    }
}

namespace DeskFences
{
    /// <summary>Takes the width it is given but asks for none: its content never makes the widget wider.</summary>
    sealed class NoWidth : System.Windows.Controls.Decorator
    {
        protected override System.Windows.Size MeasureOverride(System.Windows.Size c)
        {
            if (Child == null) return new System.Windows.Size();
            Child.Measure(new System.Windows.Size(0, c.Height));
            return new System.Windows.Size(0, Child.DesiredSize.Height);
        }

        protected override System.Windows.Size ArrangeOverride(System.Windows.Size s)
        {
            if (Child != null)
            {
                Child.Measure(s); // now with the real width, so the text is laid out (and trimmed) for it
                Child.Arrange(new System.Windows.Rect(s));
            }
            return s;
        }
    }
}
