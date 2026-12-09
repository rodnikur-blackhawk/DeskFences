using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DeskFences
{
    /// <summary>
    /// A borderless, blurred, rounded window that lives on the desktop layer:
    /// owned by the shell's desktop window (survives Win+D), kept at the bottom of the z-order,
    /// hidden from Alt+Tab and the taskbar, and snapping to screen edges and other widgets.
    /// </summary>
    public abstract class WidgetWindow : Window
    {
        protected readonly App Host;
        public bool ClosingByApp;
        protected IntPtr Hwnd;

        bool moving;
        Point moveStartCursor;
        double moveStartLeft, moveStartTop;
        UIElement moveElement;

        protected WidgetWindow(App host)
        {
            Host = host;
            WindowStyle = WindowStyle.None;
            // A layered (per-pixel alpha) window is what lets the blur show through while the widget is inactive.
            AllowsTransparency = Environment.GetEnvironmentVariable("DESKFENCES_LAYERED") != "0";
            ShowInTaskbar = false;
            ShowActivated = false;
            Background = Brushes.Transparent;
            FontFamily = host.UiFont;
            FontSize = 12;
            Foreground = Ui.Ink;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            SetChrome(new Thickness(6));

            IntPtr progman = Native.FindWindow("Progman", null);
            if (DebugTopmost) Topmost = true;
            else if (progman != IntPtr.Zero) new WindowInteropHelper(this).Owner = progman;

            Closed += delegate { if (!ClosingByApp) Host.OnWidgetLost(); };
        }

        protected void SetChrome(Thickness resize) { Ui.MakeGlassWindow(this, resize); }

        /// <summary>Developer aid: DESKFENCES_TOPMOST=1 shows widgets above other windows (for screenshots).</summary>
        static readonly bool DebugTopmost = Environment.GetEnvironmentVariable("DESKFENCES_TOPMOST") == "1";

        protected double DpiScale
        {
            get
            {
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null) return src.CompositionTarget.TransformToDevice.M11;
                return Host.SystemScale;
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Hwnd = new WindowInteropHelper(this).Handle;
            var src = HwndSource.FromHwnd(Hwnd);
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            src.AddHook(WndHook);
            Native.MakeToolWindow(Hwnd);
            ApplyEffects();
        }

        public virtual void ApplyEffects()
        {
            if (Hwnd != IntPtr.Zero) Native.ApplyWindowEffects(Hwnd, Host.Config.Blur);
        }

        IntPtr WndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_WINDOWPOSCHANGING && !DebugTopmost)
            {
                var wp = (Native.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Native.WINDOWPOS));
                if ((wp.flags & Native.SWP_NOZORDER) == 0)
                {
                    wp.hwndInsertAfter = Native.HWND_BOTTOM;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
            else if (msg == 0x0047 /*WM_WINDOWPOSCHANGED*/ && !(this is DesktopLayer))
            {
                Host.KeepLayerBelow(); // sections must always stay above the desktop-icon layer
            }
            else if (msg == Native.WM_EXITSIZEMOVE)
            {
                OnBoundsCommitted();
            }
            else if (msg == 0x0214 /*WM_SIZING*/ && (GetKeyState(0x12 /*VK_MENU*/) & 0x8000) == 0)
            {
                var r = (SizingRect)Marshal.PtrToStructure(lParam, typeof(SizingRect));
                if (SnapSizing(wParam.ToInt32(), ref r))
                {
                    Marshal.StructureToPtr(r, lParam, false);
                    handled = true;
                    return new IntPtr(1);
                }
            }
            return IntPtr.Zero;
        }

        // ------------------------------------------------------------------ resizing + snapping
        [StructLayout(LayoutKind.Sequential)]
        struct SizingRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        static extern short GetKeyState(int key);

        /// <summary>
        /// While an edge is dragged it sticks to the screen edges and to the neighbouring sections — next to them
        /// (with the same gap as when moving) or in line with their edges. Alt resizes freely.
        /// </summary>
        bool SnapSizing(int edge, ref SizingRect r)
        {
            bool left = edge == 1 || edge == 4 || edge == 7, right = edge == 2 || edge == 5 || edge == 8;
            bool top = edge == 3 || edge == 4 || edge == 5, bottom = edge == 6 || edge == 7 || edge == 8;
            if (!left && !right && !top && !bottom) return false;
            double s = DpiScale;
            double l = r.Left / s, t = r.Top / s, rt = r.Right / s, b = r.Bottom / s;
            const double gap = 10, near = 48;
            var xs = new List<double>();
            var ys = new List<double>();
            foreach (var wa in WorkAreasDip())
            {
                xs.Add(wa.Left + gap); xs.Add(wa.Right - gap);
                ys.Add(wa.Top + gap); ys.Add(wa.Bottom - gap);
            }
            foreach (var o in Host.Widgets)
            {
                if (o == this || !o.IsVisible || o is SystemIconsWindow || o is DesktopLayer) continue;
                double oL = o.Left, oT = o.Top, oR = oL + o.ActualWidth, oB = oT + o.ActualHeight;
                if (t < oB + near && b > oT - near) { xs.Add(oL - gap); xs.Add(oR + gap); xs.Add(oL); xs.Add(oR); }
                if (l < oR + near && rt > oL - near) { ys.Add(oT - gap); ys.Add(oB + gap); ys.Add(oT); ys.Add(oB); }
            }
            double minW = Math.Max(MinWidth, 40), minH = Math.Max(MinHeight, 30);
            bool changed = false;
            if (left) { double v = Nearest(l, xs); if (v != l && rt - v >= minW) { l = v; changed = true; } }
            if (right) { double v = Nearest(rt, xs); if (v != rt && v - l >= minW) { rt = v; changed = true; } }
            if (top) { double v = Nearest(t, ys); if (v != t && b - v >= minH) { t = v; changed = true; } }
            if (bottom) { double v = Nearest(b, ys); if (v != b && v - t >= minH) { b = v; changed = true; } }
            if (!changed) return false;
            r.Left = (int)Math.Round(l * s); r.Top = (int)Math.Round(t * s);
            r.Right = (int)Math.Round(rt * s); r.Bottom = (int)Math.Round(b * s);
            return true;
        }

        static double Nearest(double val, List<double> candidates)
        {
            double best = val, bestDist = double.MaxValue;
            foreach (var c in candidates) TrySnap(c, val, ref best, ref bestDist);
            return best;
        }

        protected virtual void OnBoundsCommitted() { }

        // ------------------------------------------------------------------ moving + snapping
        protected void BeginMove(UIElement el)
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            double s = DpiScale;
            moveStartCursor = new Point(p.X / s, p.Y / s);
            moveStartLeft = Left;
            moveStartTop = Top;
            moving = true;
            moveElement = el;
            el.MouseMove += OnMoveMouseMove;
            el.MouseLeftButtonUp += OnMoveUp;
            el.LostMouseCapture += OnMoveLost;
            el.CaptureMouse();
        }

        void OnMoveMouseMove(object sender, MouseEventArgs e)
        {
            if (!moving) return;
            Native.POINT p;
            Native.GetCursorPos(out p);
            double s = DpiScale;
            double l = moveStartLeft + p.X / s - moveStartCursor.X;
            double t = moveStartTop + p.Y / s - moveStartCursor.Y;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0) Snap(ref l, ref t);
            Left = Math.Round(l);
            Top = Math.Round(t);
        }

        void OnMoveUp(object sender, MouseButtonEventArgs e) { EndMove(); }
        void OnMoveLost(object sender, MouseEventArgs e) { EndMove(); }

        void EndMove()
        {
            if (!moving) return;
            moving = false;
            var el = moveElement;
            moveElement = null;
            el.MouseMove -= OnMoveMouseMove;
            el.MouseLeftButtonUp -= OnMoveUp;
            el.LostMouseCapture -= OnMoveLost;
            if (el.IsMouseCaptured) el.ReleaseMouseCapture();
            OnBoundsCommitted();
        }

        protected List<Rect> WorkAreasDip()
        {
            double s = DpiScale;
            var list = new List<Rect>();
            foreach (var sc in System.Windows.Forms.Screen.AllScreens)
            {
                var wa = sc.WorkingArea;
                list.Add(new Rect(wa.Left / s, wa.Top / s, wa.Width / s, wa.Height / s));
            }
            return list;
        }

        void Snap(ref double l, ref double t)
        {
            double w = ActualWidth, h = ActualHeight;
            const double gap = 10, near = 48;
            double bx = l, by = t, dx = double.MaxValue, dy = double.MaxValue;
            foreach (var wa in WorkAreasDip())
            {
                TrySnap(wa.Left + gap, l, ref bx, ref dx);
                TrySnap(wa.Right - w - gap, l, ref bx, ref dx);
                TrySnap(wa.Top + gap, t, ref by, ref dy);
                TrySnap(wa.Bottom - h - gap, t, ref by, ref dy);
            }
            foreach (var o in Host.Widgets)
            {
                if (o == this || !o.IsVisible || o is SystemIconsWindow) continue;
                double oL = o.Left, oT = o.Top, oR = oL + o.ActualWidth, oB = oT + o.ActualHeight;
                if (t < oB + near && t + h > oT - near)
                {
                    TrySnap(oR + gap, l, ref bx, ref dx);
                    TrySnap(oL - w - gap, l, ref bx, ref dx);
                    TrySnap(oL, l, ref bx, ref dx);
                    TrySnap(oR - w, l, ref bx, ref dx);
                }
                if (l < oR + near && l + w > oL - near)
                {
                    TrySnap(oB + gap, t, ref by, ref dy);
                    TrySnap(oT - h - gap, t, ref by, ref dy);
                    TrySnap(oT, t, ref by, ref dy);
                    TrySnap(oB - h, t, ref by, ref dy);
                }
            }
            l = bx;
            t = by;
        }

        static void TrySnap(double cand, double val, ref double best, ref double bestDist)
        {
            double d = Math.Abs(cand - val);
            if (d <= 12 && d < bestDist) { bestDist = d; best = cand; }
        }

        public void EnsureOnScreen()
        {
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : Height;
            if (double.IsNaN(w)) w = 200;
            if (double.IsNaN(h)) h = 100;
            if (double.IsNaN(Left) || double.IsNaN(Top)) { Left = 100; Top = 100; }
            var r = new Rect(Left, Top, w, h);
            foreach (var wa in WorkAreasDip())
            {
                var i = Rect.Intersect(r, wa);
                if (!i.IsEmpty && i.Width >= 60 && i.Height >= 30) return;
            }
            var spot = OffScreenSpot(w, h);
            Left = spot.X;
            Top = spot.Y;
        }

        /// <summary>Where a widget that ended up off every screen goes: the middle of the main screen.</summary>
        protected virtual Point OffScreenSpot(double w, double h)
        {
            var p = SystemParameters.WorkArea;
            return new Point(p.Left + (p.Width - w) / 2, p.Top + (p.Height - h) / 2);
        }
    }
}
