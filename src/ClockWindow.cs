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
            sp.Children.Add(time);
            sp.Children.Add(date);
            root.Child = sp;
            Content = root;

            root.MouseLeftButtonDown += (s, e) =>
            {
                BeginMove(root);
                e.Handled = true;
            };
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

        void UpdateText()
        {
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
