using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace DeskFences
{
    internal static class Ui
    {
        public static SolidColorBrush Brush(byte a, byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        /// <summary>Hover on icons lying on the wallpaper (same in light and dark mode, like Windows).</summary>
        public static readonly SolidColorBrush DeskHover = Brush(0x28, 255, 255, 255);

        /// <summary>Light Windows theme in effect (set by App before any window is built).</summary>
        public static bool Light;

        /// <summary>Text / overlay colour of the theme at the given opacity: white on dark, black on light.</summary>
        public static SolidColorBrush Fg(byte a) { return Light ? Brush(a, 0, 0, 0) : Brush(a, 255, 255, 255); }

        /// <summary>Main text colour.</summary>
        public static SolidColorBrush Ink { get { return Light ? Brush(0xE4, 0, 0, 0) : Brush(0xFF, 255, 255, 255); } }

        /// <summary>Solid panel colour (dialogs): dark grey or near-white.</summary>
        public static SolidColorBrush Panel(byte a, byte dark, byte light) { byte v = Light ? light : dark; return Brush(a, v, v, v); }

        public static TextBlock Glyph(string g, double size)
        {
            return new TextBlock
            {
                Text = g,
                FontFamily = App.Instance.IconFont,
                FontSize = size,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        /// <summary>
        /// A small line icon drawn as vector shapes, not as a font glyph: the icon fonts differ between Windows 10
        /// (Segoe MDL2 Assets) and 11 (Segoe Fluent Icons) and at small sizes their glyphs can come out cut.
        /// kind: power, pause, play, cancel. The stroke follows the Foreground of the button it sits in, unless set.
        /// </summary>
        public static System.Windows.Shapes.Path LineIcon(string kind, double s)
        {
            Geometry g;
            double c = s / 2;
            switch (kind)
            {
                case "power":
                {
                    double r = s * 0.40, cy = c + s * 0.04, a = 38 * Math.PI / 180;
                    var start = new Point(c - r * Math.Sin(a), cy - r * Math.Cos(a));
                    var end = new Point(c + r * Math.Sin(a), cy - r * Math.Cos(a));
                    var fig = new PathFigure { StartPoint = start, IsClosed = false };
                    fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, true, SweepDirection.Counterclockwise, true));
                    var pg = new PathGeometry();
                    pg.Figures.Add(fig);
                    var gg = new GeometryGroup();
                    gg.Children.Add(pg);
                    gg.Children.Add(new LineGeometry(new Point(c, s * 0.06), new Point(c, cy - s * 0.02)));
                    g = gg;
                    break;
                }
                case "pause":
                {
                    var gg = new GeometryGroup();
                    // Two bars as single strokes: at 12 px outlined bars would blur into blobs.
                    gg.Children.Add(new LineGeometry(new Point(s * 0.34, s * 0.2), new Point(s * 0.34, s * 0.8)));
                    gg.Children.Add(new LineGeometry(new Point(s * 0.66, s * 0.2), new Point(s * 0.66, s * 0.8)));
                    g = gg;
                    break;
                }
                case "play":
                {
                    var fig = new PathFigure { StartPoint = new Point(s * 0.28, s * 0.16), IsClosed = true };
                    fig.Segments.Add(new LineSegment(new Point(s * 0.28, s * 0.84), true));
                    fig.Segments.Add(new LineSegment(new Point(s * 0.84, s * 0.5), true));
                    var pg = new PathGeometry();
                    pg.Figures.Add(fig);
                    g = pg;
                    break;
                }
                default: // cancel
                {
                    var gg = new GeometryGroup();
                    gg.Children.Add(new LineGeometry(new Point(s * 0.2, s * 0.2), new Point(s * 0.8, s * 0.8)));
                    gg.Children.Add(new LineGeometry(new Point(s * 0.8, s * 0.2), new Point(s * 0.2, s * 0.8)));
                    g = gg;
                    break;
                }
            }
            var p = new System.Windows.Shapes.Path
            {
                Data = g,
                Width = s,
                Height = s,
                StrokeThickness = 1.1,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            p.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1)
            });
            return p;
        }

        public static MenuItem MI(string header, string glyph, Action click, string gesture = null, bool enabled = true)
        {
            var m = new MenuItem { Header = header, IsEnabled = enabled };
            if (glyph != null) m.Icon = Glyph(glyph, 14);
            if (gesture != null) m.InputGestureText = gesture;
            if (click != null) m.Click += delegate { click(); };
            return m;
        }

        public static MenuItem Check(string header, bool isChecked, Action click)
        {
            var m = new MenuItem { Header = header, IsChecked = isChecked };
            m.Click += delegate { click(); };
            return m;
        }

        public static void OpenAtMouse(ContextMenu m, UIElement target)
        {
            Native.POINT cursor;
            double scale = App.Instance == null || App.Instance.SystemScale <= 0 ? 1 : App.Instance.SystemScale;
            bool haveCursor = Native.GetCursorPos(out cursor);
            if (haveCursor)
            {
                // Explicit screen coordinates avoid WPF resolving a popup to (0, 0), both with and without a target.
                m.Placement = PlacementMode.AbsolutePoint;
                m.HorizontalOffset = cursor.X / scale - 8;
                m.VerticalOffset = cursor.Y / scale - 8;
            }
            if (target != null)
            {
                // Menu of a widget: the widget itself must be the active window, otherwise the menu closes at once.
                m.PlacementTarget = target;
                if (!haveCursor) { Point p = Mouse.GetPosition(target); m.Placement = PlacementMode.RelativePoint; m.HorizontalOffset = p.X - 8; m.VerticalOffset = p.Y - 8; }
                var w = Window.GetWindow(target);
                if (w != null && !w.IsActive) w.Activate();
            }
            else
            {
                // Tray menu: there is no window of ours, so make the menu foreground to let a click elsewhere close it.
                if (!haveCursor) m.Placement = PlacementMode.MousePoint;
            }
            m.Opened += delegate
            {
                var src = PresentationSource.FromVisual(m) as HwndSource;
                if (src == null) return;
                if (haveCursor)
                {
                    int x = cursor.X - 8, y = cursor.Y - 8;
                    int width = (int)Math.Ceiling(m.ActualWidth * scale), height = (int)Math.Ceiling(m.ActualHeight * scale);
                    try
                    {
                        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).WorkingArea;
                        if (x + width > area.Right) x = cursor.X - width + 8;
                        if (y + height > area.Bottom) y = cursor.Y - height + 8;
                        x = Math.Max(area.Left, x); y = Math.Max(area.Top, y);
                    }
                    catch { }
                    Native.SetWindowPos(src.Handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010 /* NOSIZE | NOZORDER | NOACTIVATE */);
                }
                if (target == null) Native.SetForegroundWindow(src.Handle);
            };
            m.IsOpen = true;
        }

        public static void MakeGlassWindow(Window w, Thickness resize)
        {
            var c = new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(-1),
                ResizeBorderThickness = resize,
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(w, c);
        }
    }

    internal static class Dialogs
    {
        public static bool Confirm(string title, string message, string okText)
        {
            var host = App.Instance;
            var w = new Window
            {
                Title = title,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Topmost = true,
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

            var outer = new Border { Width = 420, CornerRadius = new CornerRadius(8), Background = Ui.Panel(0xEE, 0x2B, 0xF9) };
            var dock = new DockPanel();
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
            var ok = new Button { Content = okText, IsDefault = true };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
            ok.Click += delegate { w.DialogResult = true; };
            var cancel = new Button { Content = L.T("Скасувати"), IsCancel = true };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "SubtleButton");
            Grid.SetColumn(cancel, 2);
            fg.Children.Add(ok);
            fg.Children.Add(cancel);
            footer.Child = fg;

            var body = new StackPanel { Margin = new Thickness(24, 22, 24, 24) };
            body.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = host.TextSecondary, FontSize = 13, LineHeight = 19 });
            dock.Children.Add(footer);
            dock.Children.Add(body);
            outer.Child = dock;
            w.Content = outer;
            w.MouseLeftButtonDown += delegate { try { w.DragMove(); } catch { } };
            return w.ShowDialog() == true;
        }
    }
}
