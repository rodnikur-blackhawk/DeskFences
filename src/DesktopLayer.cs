using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DeskFences
{
    /// <summary>
    /// A transparent, click-through layer under the sections that shows the icons living directly on the desktop.
    /// Empty space lets clicks fall through to Windows (so the normal desktop menu keeps working); while one of
    /// our own drags is in progress the layer becomes hit-testable so icons can be dropped anywhere on it.
    /// </summary>
    public sealed class DesktopLayer : WidgetWindow
    {
        public const double CellW = 90, CellH = 106;
        const double Pad = 8;
        const int IconSize = 48;

        readonly Grid rootGrid;
        readonly Border hitBack;
        readonly Canvas canvas;
        readonly List<FsItem> items = new List<FsItem>();
        static readonly Brush ClickableClear = Ui.Brush(1, 255, 255, 255);
        static readonly Brush DropBack = Ui.Brush(1, 0, 0, 0);
        IconLoader.Token token;
        /// <summary>Exists only to catch one of our own drags on the native desktop: shows no icons.</summary>
        public bool DropOnly;
        FsItem anchor, pendingSelectOnly, dropFolder;
        Point downPos;
        bool dragArmed;

        public DesktopLayer(App host) : base(host)
        {
            Title = L.T("DeskFences — Робочий стіл");
            SetChrome(new Thickness(0));
            ResizeMode = ResizeMode.NoResize;
            UpdateBounds();

            rootGrid = new Grid { AllowDrop = true };
            hitBack = new Border { Background = Brushes.Transparent };
            canvas = new Canvas();
            rootGrid.Children.Add(hitBack);
            rootGrid.Children.Add(canvas);
            Content = rootGrid;

            rootGrid.DragEnter += OnDragOver;
            rootGrid.DragOver += OnDragOver;
            rootGrid.DragLeave += (s, e) => { SetDropFolder(null); DragKit.Leave(this, e); };
            rootGrid.Drop += OnDrop;
            // Like Explorer, keep selected desktop icons selected when a menu, dialog, or another window opens.
            Deactivated += delegate { RefreshVisuals(); };
            PreviewKeyDown += OnKey;
            Loaded += delegate { Reload(); };
        }

        public override void ApplyEffects() { /* no blur, no frame: just a transparent sheet */ }

        /// <summary>Covers all work areas (not the taskbar, so Windows never mistakes it for a full-screen app).</summary>
        public void UpdateBounds()
        {
            Rect r = Rect.Empty;
            foreach (var wa in WorkAreasDip()) r.Union(wa);
            if (r.IsEmpty) r = SystemParameters.WorkArea;
            foreach (var sc in System.Windows.Forms.Screen.AllScreens)
            {
                var b = sc.Bounds;
                double s = DpiScale;
                if (Math.Abs(b.Width / s - r.Width) < 1 && Math.Abs(b.Height / s - r.Height) < 1) r.Height -= 1;
            }
            Left = r.Left;
            Top = r.Top;
            Width = r.Width;
            Height = r.Height;
        }

        public void SetDropMode(bool on)
        {
            hitBack.Background = on ? DropBack : Brushes.Transparent;
            if (!on) SetDropFolder(null);
        }

        // ================================================================== items
        public void Reload()
        {
            if (!IsLoaded || DropOnly) return;
            if (token != null) token.Cancelled = true;
            token = new IconLoader.Token();
            var prevSel = new HashSet<string>(items.Where(i => i.Selected).Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            items.Clear();
            canvas.Children.Clear();
            var pos = new Dictionary<string, LooseItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var li in Host.Config.Loose) pos[li.Path] = li;
            double scale = DpiScale;
            foreach (var it in Host.Desktop.LooseEntries())
            {
                LooseItem li;
                if (!pos.TryGetValue(it.Path, out li)) continue;
                it.Selected = prevSel.Contains(it.Path);
                CreateView(it, scale);
                Canvas.SetLeft(it.View, li.X - Left);
                Canvas.SetTop(it.View, li.Y - Top);
                items.Add(it);
                canvas.Children.Add(it.View);
            }
        }

        void CreateView(FsItem it, double scale)
        {
            var img = new Image { Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 5) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            if (it.Hidden) img.Opacity = 0.5;
            var label = new TextBlock
            {
                Text = ItemTools.ExtensionHidden(it, false) ? Path.GetFileNameWithoutExtension(it.Name) : it.Name,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
                FontSize = 12,
                LineHeight = 15,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                MaxHeight = 30,
                Foreground = Brushes.White,
                Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Direction = 300, Opacity = 0.95, Color = Colors.Black }
            };
            var sp = new StackPanel();
            sp.Children.Add(img);
            sp.Children.Add(label);
            var b = new Border
            {
                Child = sp,
                Width = CellW - 4,
                Padding = new Thickness(3, 5, 3, 5),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Tag = it,
                ToolTip = it.Name
            };
            ToolTipService.SetInitialShowDelay(b, 800);
            it.View = b;
            it.Img = img;
            it.Label = label;
            Hook(it, b);
            IconLoader.Load(img, it.Path, it.IsDir, it.Modified, Math.Min(256, (int)Math.Round(IconSize * scale * 2)), token);
            UpdateVisual(it);
        }

        void UpdateVisual(FsItem it)
        {
            var b = it.View;
            if (it == dropFolder) { b.Background = Host.AccentSelBrush; b.BorderBrush = Host.AccentBrush; return; }
            if (it.Selected && !IsActive) { b.Background = Host.InactiveSelBrush; b.BorderBrush = Brushes.Transparent; }
            else if (it.Selected) { b.Background = Host.AccentSelBrush; b.BorderBrush = Host.AccentSelBorder; }
            else if (b.IsMouseOver) { b.Background = Ui.DeskHover; b.BorderBrush = Brushes.Transparent; }
            else { b.Background = ClickableClear; b.BorderBrush = Brushes.Transparent; } // alpha 1: still clickable
        }

        void RefreshVisuals() { foreach (var i in items) UpdateVisual(i); }

        void ClearSelection() { foreach (var i in items) i.Selected = false; RefreshVisuals(); }
        public void DropSelection() { if (items.Any(i => i.Selected)) ClearSelection(); }
        void SelectOnly(FsItem it) { foreach (var i in items) i.Selected = i == it; }
        List<FsItem> Selected() { return items.Where(i => i.Selected).ToList(); }

        void Hook(FsItem it, Border b)
        {
            b.MouseEnter += delegate { UpdateVisual(it); };
            b.MouseLeave += delegate { UpdateVisual(it); };
            b.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { dragArmed = false; Shell.Open(it.Path); e.Handled = true; return; }
                pendingSelectOnly = null;
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) it.Selected = !it.Selected;
                else if (!it.Selected) SelectOnly(it);
                else pendingSelectOnly = it;
                anchor = it;
                downPos = e.GetPosition(this);
                dragArmed = true;
                RefreshVisuals();
                Activate();
                e.Handled = true;
            };
            b.MouseMove += (s, e) =>
            {
                if (!dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(this);
                if (Math.Abs(p.X - downPos.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(p.Y - downPos.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    dragArmed = false;
                    pendingSelectOnly = null;
                    StartDrag(p);
                }
            };
            b.MouseLeftButtonUp += (s, e) =>
            {
                if (dragArmed && pendingSelectOnly == it) { SelectOnly(it); RefreshVisuals(); }
                dragArmed = false;
                pendingSelectOnly = null;
            };
            b.MouseRightButtonUp += (s, e) =>
            {
                if (!it.Selected) { SelectOnly(it); RefreshVisuals(); }
                anchor = it;
                var m = ItemTools.BuildMenu(it, Selected(), null, OpenSelected, () => ItemTools.BeginRename(it, false, this), true);
                Ui.OpenAtMouse(m, this);
                e.Handled = true;
            };
        }

        void OpenSelected() { foreach (var i in Selected().Take(15)) Shell.Open(i.Path); }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            var sel = Selected();
            var paths = sel.Select(i => i.Path).ToArray();
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            switch (key)
            {
                case Key.Enter:
                    if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) { if (sel.Count == 1) Shell.Properties(sel[0].Path); }
                    else OpenSelected();
                    break;
                case Key.F2: if (sel.Count == 1) ItemTools.BeginRename(sel[0], false, this); break;
                case Key.Delete: if (paths.Length > 0) Shell.FileOp(Shell.FO_DELETE, paths, null); break;
                case Key.Escape: ClearSelection(); break;
                case Key.A: if (!ctrl) return; foreach (var i in items) i.Selected = true; RefreshVisuals(); break;
                case Key.C: if (!ctrl || paths.Length == 0) return; Shell.SetClipboardFiles(paths, false); break;
                case Key.X: if (!ctrl || paths.Length == 0) return; Shell.SetClipboardFiles(paths, true); break;
                default: return;
            }
            e.Handled = true;
        }

        // ================================================================== drag & drop
        void StartDrag(Point localStart)
        {
            var paths = Selected().Select(i => i.Path).ToArray();
            if (paths.Length == 0) return;
            var icons = Selected().Where(i => i.Img != null).Select(i => i.Img.Source).ToList();
            DragKit.LayerStart = new Point(Left + localStart.X, Top + localStart.Y);
            try { Host.RunInternalDrag(() => DragKit.DoDrag(this, paths, icons, DpiScale)); }
            finally { DragKit.LayerStart = null; }
        }

        FsItem ItemFromSource(object src)
        {
            var d = src as DependencyObject;
            while (d != null && d != rootGrid)
            {
                var b = d as Border;
                if (b != null && b.Tag is FsItem) return (FsItem)b.Tag;
                d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        void SetDropFolder(FsItem f)
        {
            var old = dropFolder;
            dropFolder = f;
            if (old != null && old != f) UpdateVisual(old);
            if (f != null) UpdateVisual(f);
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            string hint = null, where = null;
            var src = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (src == null || src.Length == 0) SetDropFolder(null);
            else
            {
                var over = ItemFromSource(e.OriginalSource);
                if (over != null && over.IsDir && !src.Any(s => Shell.PathEq(s, over.Path)))
                {
                    SetDropFolder(over);
                    e.Effects = (e.KeyStates & DragDropKeyStates.ControlKey) != 0 ? DragDropEffects.Copy : DragDropEffects.Move;
                    where = over.Name;
                }
                else
                {
                    SetDropFolder(null);
                    e.Effects = (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
                    where = L.T("Робочий стіл");
                }
                hint = (e.Effects & DragDropEffects.Move) != 0 ? L.T("Перемістити в %1") : L.T("Копіювати в %1");
            }
            DragKit.Over(this, e, hint, where);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            DragKit.Drop(this, e);
            e.Handled = true;
            var folder = dropFolder;
            SetDropFolder(null);
            var src = e.Data.GetData(DataFormats.FileDrop) as string[];
            // Never report "move" to the source: the work is done here, the source must not delete anything.
            e.Effects = DragDropEffects.None;
            if (src == null || src.Length == 0) return;

            if (folder != null)
            {
                bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
                Shell.FileOp(copy ? Shell.FO_COPY : Shell.FO_MOVE, src, folder.Path);
                return;
            }

            var p = e.GetPosition(this);
            var at = new Point(Left + p.X, Top + p.Y);
            if (src.All(s => Host.Desktop.IsDesktopItem(s)))
            {
                Vector? delta = null;
                if (DragKit.LayerStart.HasValue) delta = at - DragKit.LayerStart.Value; // icons moved around on the desktop
                Host.PlaceLoose(src, at, delta);
            }
            else
            {
                // Files from a folder section or elsewhere: put them on the desktop, right where they were dropped.
                string desk = Host.Desktop.UserDir;
                var expected = src.Select(s => Path.Combine(desk, Path.GetFileName(s.TrimEnd('\\')))).ToArray();
                Host.PlaceLoose(expected, at, null);
                bool sameDrive = string.Equals(Path.GetPathRoot(src[0]), Path.GetPathRoot(desk), StringComparison.OrdinalIgnoreCase);
                bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0 || !sameDrive;
                Shell.FileOp(copy ? Shell.FO_COPY : Shell.FO_MOVE, src, desk);
            }
        }

        // ================================================================== grid placement
        /// <summary>Puts items on desktop grid cells (moving them by <paramref name="delta"/>, around <paramref name="at"/>, or into the first free cells).</summary>
        public void Place(IList<string> paths, Point? at, Vector? delta)
        {
            var cfg = Host.Config;
            var moving = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            var old = new Dictionary<string, LooseItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var li in cfg.Loose) if (moving.Contains(li.Path)) old[li.Path] = li;
            cfg.Loose.RemoveAll(l => moving.Contains(l.Path));

            var origin = Origin();
            var occupied = new HashSet<long>();
            foreach (var li in cfg.Loose) occupied.Add(CellKey(CellOf(li.X, li.Y, origin)));
            var areas = WorkAreasDip();
            var fences = Host.Widgets.Where(f => f.IsVisible).Select(f => new Rect(f.Left, f.Top, f.ActualWidth > 0 ? f.ActualWidth : f.Width, f.ActualHeight > 0 ? f.ActualHeight : f.Height)).ToList();

            int i = 0;
            foreach (var p in paths)
            {
                LooseItem o;
                Point target;
                bool auto = false;
                if (delta.HasValue && old.TryGetValue(p, out o)) target = new Point(o.X + delta.Value.X, o.Y + delta.Value.Y);
                else if (at.HasValue) target = new Point(at.Value.X - CellW / 2, at.Value.Y - 30 + i * CellH);
                else { target = new Point(origin.X, origin.Y); auto = true; }
                var cell = auto ? FirstFree(origin, occupied, areas, fences) : NearestFree(CellOf(target.X, target.Y, origin), origin, occupied, areas, fences);
                occupied.Add(CellKey(cell));
                cfg.Loose.Add(new LooseItem { Path = p, X = origin.X + cell.X * CellW, Y = origin.Y + cell.Y * CellH });
                i++;
            }
        }

        Point Origin()
        {
            var wa = SystemParameters.WorkArea;
            return new Point(wa.Left + Pad, wa.Top + Pad);
        }

        static Int32Point CellOf(double x, double y, Point origin)
        {
            return new Int32Point((int)Math.Round((x - origin.X) / CellW), (int)Math.Round((y - origin.Y) / CellH));
        }

        static long CellKey(Int32Point c) { return ((long)c.X << 32) ^ (uint)c.Y; }

        bool Usable(Int32Point c, Point origin, HashSet<long> occupied, List<Rect> areas, List<Rect> fences)
        {
            if (occupied.Contains(CellKey(c))) return false;
            var r = new Rect(origin.X + c.X * CellW, origin.Y + c.Y * CellH, CellW - 4, CellH - 6);
            if (!areas.Any(a => a.Contains(r))) return false;
            return !fences.Any(f => f.IntersectsWith(r));
        }

        Int32Point NearestFree(Int32Point start, Point origin, HashSet<long> occupied, List<Rect> areas, List<Rect> fences)
        {
            for (int radius = 0; radius < 40; radius++)
            {
                Int32Point best = start;
                double bestD = double.MaxValue;
                for (int dx = -radius; dx <= radius; dx++)
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius) continue;
                        var c = new Int32Point(start.X + dx, start.Y + dy);
                        if (!Usable(c, origin, occupied, areas, fences)) continue;
                        double d = dx * dx + dy * dy;
                        if (d < bestD) { bestD = d; best = c; }
                    }
                if (bestD < double.MaxValue) return best;
            }
            return start;
        }

        Int32Point FirstFree(Point origin, HashSet<long> occupied, List<Rect> areas, List<Rect> fences)
        {
            var wa = SystemParameters.WorkArea;
            int cols = Math.Max(1, (int)(wa.Width / CellW)), rows = Math.Max(1, (int)(wa.Height / CellH));
            for (int x = 0; x < cols; x++)          // column by column, like Windows
                for (int y = 0; y < rows; y++)
                {
                    var c = new Int32Point(x, y);
                    if (Usable(c, origin, occupied, areas, fences)) return c;
                }
            return new Int32Point(0, 0);
        }

        struct Int32Point
        {
            public int X, Y;
            public Int32Point(int x, int y) { X = x; Y = y; }
        }
    }
}
