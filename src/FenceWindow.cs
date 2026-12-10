using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DeskFences
{
    /// <summary>One section ("fence") on the desktop.</summary>
    public sealed class FenceWindow : WidgetWindow
    {
        public readonly FenceConfig Cfg;
        const double TitleH = 38;
        const int MaxItems = 3000;

        Border root, titleBar, searchRow, dropOverlay;
        Grid contentGrid, detailsHeader;
        DockPanel titleDock;
        TextBlock titleGlyph, titleText, pathText, countText, emptyText, emptyGlyph, nameHeader, dateHeader, searchHint;
        TextBox renameBox, searchBox;
        Button upBtn, searchBtn, menuBtn, pickBtn;
        StackPanel emptyPanel;
        ScrollViewer scroller;
        Panel host;

        string current;
        readonly List<FsItem> items = new List<FsItem>();
        FsItem anchor, pendingSelectOnly, dropFolder;
        IconLoader.Token token;
        FileSystemWatcher watcher;
        readonly DispatcherTimer reloadTimer;
        Point downPos;
        bool dragArmed, resetScroll;
        string selectAfterReload;

        // custom order: where a drop would insert (anchor item + before/after) and the marker that shows it
        Canvas insertCanvas;
        System.Windows.Shapes.Rectangle insertBar;
        string insertAnchor;
        bool insertAfter;
        // auto-grow: what the section showed last time
        HashSet<string> shownPaths;
        string shownFolder;

        bool IsCustomOrder { get { return Cfg.SortBy == "custom"; } }

        public FenceWindow(App host, FenceConfig cfg) : base(host)
        {
            Cfg = cfg;
            Title = "DeskFences — " + cfg.Title;
            MinWidth = 160;
            Left = cfg.Left;
            Top = cfg.Top;
            Width = Math.Max(cfg.Width, MinWidth);
            Height = cfg.Collapsed ? TitleH : Math.Max(cfg.Height, 110);
            current = cfg.IsDesktop ? host.Desktop.UserDir : cfg.Folder;

            reloadTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
            reloadTimer.Tick += delegate { reloadTimer.Stop(); Reload(); };

            BuildUi();
            ApplyCollapsedState();
            EnsureOnScreen();

            // Like on the Windows desktop: one selection for all sections and the desktop, shown pale while another
            // window (for example the app just started from here) is active.
            Activated += delegate { Host.OnSectionActivated(this); RefreshVisuals(); };
            Deactivated += delegate { RefreshVisuals(); };
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewTextInput += OnPreviewTextInput;
            LocationChanged += delegate { SyncBounds(); };
            SizeChanged += delegate { SyncBounds(); };
            Loaded += delegate
            {
                Reload();
                if (Environment.GetEnvironmentVariable("DESKFENCES_DEMOMENU") == "1" && Host.Config.Fences.IndexOf(Cfg) == 1)
                {
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                    t.Tick += delegate { t.Stop(); ShowFenceMenu(); };
                    t.Start();
                }
            };
            Closed += delegate
            {
                StopWatcher();
                if (token != null) token.Cancelled = true;
            };
        }

        bool IsList { get { return Cfg.View == "list"; } }

        // ================================================================== UI
        void BuildUi()
        {
            root = new Border { CornerRadius = new CornerRadius(8), Focusable = true, FocusVisualStyle = null, AllowDrop = true };
            root.SetResourceReference(Border.BackgroundProperty, "FenceTintBrush");
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleH) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Child = grid;

            // ---- title bar
            titleBar = new Border { Background = Host.TitleBarBrush, BorderBrush = Host.DividerBrush };
            var tg = new Grid();
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            titleGlyph = Ui.Glyph("", 14);
            titleGlyph.Margin = new Thickness(13, 0, 9, 0);
            titleGlyph.Foreground = Host.TextSecondary;
            tg.Children.Add(titleGlyph);

            titleDock = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
            titleText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(titleText, Dock.Left);
            countText = new TextBlock { FontSize = 11.5, Foreground = Host.TextTertiary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
            DockPanel.SetDock(countText, Dock.Right);
            pathText = new TextBlock { FontSize = 12, Foreground = Host.TextSecondary, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            titleDock.Children.Add(titleText);
            titleDock.Children.Add(countText);
            titleDock.Children.Add(pathText);
            Grid.SetColumn(titleDock, 1);
            tg.Children.Add(titleDock);

            renameBox = new TextBox { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 3, 6, 3), FontSize = 12.5, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(renameBox, 1);
            tg.Children.Add(renameBox);
            renameBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { EndRename(true); e.Handled = true; }
                else if (e.Key == Key.Escape) { EndRename(false); e.Handled = true; }
            };
            renameBox.LostKeyboardFocus += delegate { EndRename(true); };

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            upBtn = IconButton("", L.T("Вгору (Backspace)"), delegate { GoUp(); });
            searchBtn = IconButton("", L.T("Пошук (Ctrl+F)"), delegate { ToggleSearch(); });
            menuBtn = IconButton("", L.T("Меню розділу"), delegate { ShowFenceMenu(); });
            btns.Children.Add(upBtn);
            btns.Children.Add(searchBtn);
            btns.Children.Add(menuBtn);
            Grid.SetColumn(btns, 2);
            tg.Children.Add(btns);
            titleBar.Child = tg;
            grid.Children.Add(titleBar);

            titleBar.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { SetCollapsed(!Cfg.Collapsed); e.Handled = true; return; }
                if (!Cfg.Locked) BeginMove(titleBar);
                e.Handled = true;
            };

            // ---- search row
            searchRow = new Border { Padding = new Thickness(8, 8, 8, 2), Visibility = Visibility.Collapsed };
            var sg = new Grid();
            searchBox = new TextBox { FontSize = 12.5 };
            searchHint = new TextBlock { Text = L.T("Пошук…"), Foreground = Host.TextTertiary, IsHitTestVisible = false, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
            sg.Children.Add(searchBox);
            sg.Children.Add(searchHint);
            searchRow.Child = sg;
            Grid.SetRow(searchRow, 1);
            grid.Children.Add(searchRow);
            searchBox.TextChanged += delegate
            {
                searchHint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                ApplyFilter();
            };

            // ---- content
            contentGrid = new Grid();
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            detailsHeader = BuildDetailsHeader();
            contentGrid.Children.Add(detailsHeader);

            scroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Padding = new Thickness(6, 6, 2, 6)
            };
            Grid.SetRow(scroller, 1);
            contentGrid.Children.Add(scroller);

            insertCanvas = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
            insertBar = new System.Windows.Shapes.Rectangle { RadiusX = 1.5, RadiusY = 1.5, Visibility = Visibility.Collapsed };
            insertBar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            insertCanvas.Children.Add(insertBar);
            Grid.SetRow(insertCanvas, 1);
            contentGrid.Children.Add(insertCanvas);

            emptyPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(16), IsHitTestVisible = true };
            emptyGlyph = Ui.Glyph("", 26);
            emptyGlyph.Foreground = Host.TextTertiary;
            emptyGlyph.Margin = new Thickness(0, 0, 0, 8);
            emptyText = new TextBlock { Foreground = Host.TextSecondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 12.5, MaxWidth = 260 };
            pickBtn = new Button { Content = L.T("Вибрати папку"), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            pickBtn.SetResourceReference(StyleProperty, "AccentButton");
            pickBtn.Click += delegate { ChangeFolder(); };
            emptyPanel.Children.Add(emptyGlyph);
            emptyPanel.Children.Add(emptyText);
            emptyPanel.Children.Add(pickBtn);
            Grid.SetRow(emptyPanel, 1);
            contentGrid.Children.Add(emptyPanel);

            Grid.SetRow(contentGrid, 2);
            grid.Children.Add(contentGrid);

            dropOverlay = new Border
            {
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            dropOverlay.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            dropOverlay.SetResourceReference(Border.BackgroundProperty, "AccentDropBrush");
            Grid.SetRowSpan(dropOverlay, 3);
            grid.Children.Add(dropOverlay);

            Content = root;

            root.MouseLeftButtonDown += (s, e) => { ClearSelection(); root.Focus(); };
            root.MouseRightButtonUp += (s, e) => { ShowFenceMenu(); e.Handled = true; };
            root.DragEnter += OnDragOver;
            root.DragOver += OnDragOver;
            root.DragLeave += (s, e) =>
            {
                SetDropVisual(false, null);
                HideInsertion();
                if (!DragKit.CursorInside(this)) EndShellDrag(); // WPF also reports leaving one child for another
                DragKit.Leave(this, e);
            };
            root.Drop += OnDrop;
        }

        Button IconButton(string glyph, string tip, RoutedEventHandler click)
        {
            var b = new Button { Content = glyph, ToolTip = tip };
            b.SetResourceReference(StyleProperty, "IconButton");
            b.Click += click;
            return b;
        }

        Grid BuildDetailsHeader()
        {
            var g = new Grid { Margin = new Thickness(15, 8, 20, 0), Height = 18, Visibility = Visibility.Collapsed };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nameHeader = HeaderCell("name");
            dateHeader = HeaderCell("date");
            Grid.SetColumn(dateHeader, 1);
            g.Children.Add(nameHeader);
            g.Children.Add(dateHeader);
            return g;
        }

        TextBlock HeaderCell(string key)
        {
            var t = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Host.TextTertiary, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
            t.MouseLeftButtonDown += (s, e) =>
            {
                if (Cfg.SortBy == key) Cfg.SortDesc = !Cfg.SortDesc;
                else { Cfg.SortBy = key; Cfg.SortDesc = key == "date"; }
                Host.SaveSoon();
                Reload();
                e.Handled = true;
            };
            return t;
        }

        void UpdateHeader()
        {
            string arrow = Cfg.SortDesc ? "  ↓" : "  ↑";
            nameHeader.Text = L.T("ІМ’Я") + (Cfg.SortBy == "name" ? arrow : "");
            dateHeader.Text = L.T("ЗМІНЕНО") + (Cfg.SortBy == "date" ? arrow : "");
        }

        void UpdateTitle()
        {
            titleText.Text = Cfg.Title;
            Title = "DeskFences — " + Cfg.Title;
            titleGlyph.Text = Cfg.IsDesktop ? DesktopIndex.RuleGlyph(Cfg.Rule) : "";
            bool atRoot = IsAtRoot();
            if (!atRoot && current != null && Cfg.Folder != null && current.StartsWith(Cfg.Folder, StringComparison.OrdinalIgnoreCase))
            {
                string rel = current.Substring(Cfg.Folder.TrimEnd('\\').Length).Trim('\\');
                pathText.Text = "  ›  " + rel.Replace("\\", "  ›  ");
            }
            else pathText.Text = "";
            upBtn.Visibility = atRoot ? Visibility.Collapsed : Visibility.Visible;
        }

        bool IsAtRoot()
        {
            if (Cfg.IsDesktop) return true;
            return string.IsNullOrEmpty(current) || Shell.PathEq(current, Cfg.Folder);
        }

        // ================================================================== state
        void SyncBounds()
        {
            if (!IsLoaded) return;
            Cfg.Left = Left;
            Cfg.Top = Top;
            Cfg.Width = ActualWidth;
            if (!Cfg.Collapsed)
            {
                Cfg.Height = ActualHeight;
                Cfg.ExpandedHeight = ActualHeight;
            }
            Host.SaveSoon();
        }

        protected override void OnBoundsCommitted() { SyncBounds(); }

        void SetCollapsed(bool c)
        {
            if (c == Cfg.Collapsed) return;
            if (c) Cfg.ExpandedHeight = ActualHeight;
            Cfg.Collapsed = c;
            ApplyCollapsedState();
            Host.SaveSoon();
        }

        void ApplyCollapsedState()
        {
            bool c = Cfg.Collapsed;
            contentGrid.Visibility = c ? Visibility.Collapsed : Visibility.Visible;
            if (c)
            {
                // A collapsed section cannot show its search field. Clear its filter as well, or expanding it
                // later can leave every icon hidden behind a search row the user cannot see.
                if (searchBox != null && searchBox.Text.Length > 0) searchBox.Clear();
                searchRow.Visibility = Visibility.Collapsed;
            }
            titleBar.BorderThickness = new Thickness(0, 0, 0, c ? 0 : 1);
            titleBar.CornerRadius = c ? new CornerRadius(8) : new CornerRadius(8, 8, 0, 0);
            if (c)
            {
                MinHeight = TitleH;
                MaxHeight = TitleH;
                Height = TitleH;
            }
            else
            {
                MaxHeight = double.PositiveInfinity;
                MinHeight = 110;
                Height = Math.Max(110, Cfg.ExpandedHeight > 0 ? Cfg.ExpandedHeight : Cfg.Height);
            }
            ApplyChrome();
        }

        void ApplyChrome()
        {
            SetChrome(Cfg.Locked ? new Thickness(0) : (Cfg.Collapsed ? new Thickness(6, 0, 6, 0) : new Thickness(6)));
        }

        // ================================================================== loading
        public void Reload()
        {
            // Search is an explicit, visible mode. Never keep filtering while its field is hidden.
            if (searchRow.Visibility != Visibility.Visible && searchBox.Text.Length > 0) searchBox.Clear();
            if (token != null) token.Cancelled = true;
            token = new IconLoader.Token();
            var prevSel = new HashSet<string>(items.Where(i => i.Selected).Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            if (selectAfterReload != null) { prevSel.Clear(); prevSel.Add(selectAfterReload); }
            double off = resetScroll ? 0 : scroller.VerticalOffset;
            resetScroll = false;

            items.Clear();
            anchor = null;
            bool list = IsList;
            if (list && !(host is StackPanel)) host = new StackPanel();
            if (!list && !(host is WrapPanel)) host = new WrapPanel();
            host.Children.Clear();
            scroller.Content = host;
            detailsHeader.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeader();
            UpdateTitle();
            pickBtn.Visibility = Visibility.Collapsed;

            List<FsItem> found;
            HashSet<string> previousPaths = shownPaths;
            string previousFolder = shownFolder;
            if (Cfg.IsDesktop)
            {
                current = Host.Desktop.UserDir;
                found = Host.Desktop.ItemsFor(Cfg);
            }
            else
            {
                if (string.IsNullOrEmpty(current) || !Directory.Exists(current))
                {
                    StopWatcher();
                    ShowEmpty(string.IsNullOrEmpty(Cfg.Folder) ? L.T("Цей розділ ще не прив’язаний до папки") : L.T("Папку не знайдено:\n") + Cfg.Folder, "", true);
                    countText.Text = "";
                    return;
                }
                found = new List<FsItem>();
                try
                {
                    foreach (var fsi in new DirectoryInfo(current).EnumerateFileSystemInfos())
                    {
                        var it = FsItem.From(fsi, Cfg.ShowHidden);
                        if (it == null) continue;
                        found.Add(it);
                        if (found.Count >= MaxItems) break;
                    }
                }
                catch (Exception ex)
                {
                    App.Log(ex);
                    ShowEmpty(L.T("Немає доступу до папки"), "", false);
                    countText.Text = "";
                    return;
                }
                StartWatcher();
            }

            Sort(found);
            double px = DpiScale;
            foreach (var it in found)
            {
                it.Selected = prevSel.Contains(it.Path);
                CreateView(it, px);
                items.Add(it);
                host.Children.Add(it.View);
                if (it.Selected && selectAfterReload != null) { anchor = it; var v = it.View; Dispatcher.BeginInvoke(new Action(() => v.BringIntoView()), DispatcherPriority.Loaded); }
            }
            selectAfterReload = null;

            // A new icon arrived (not just a different folder opened) → grow so it is visible without scrolling.
            var currentPaths = new HashSet<string>(found.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            bool sameFolder = previousPaths != null && string.Equals(previousFolder, current, StringComparison.OrdinalIgnoreCase);
            bool added = sameFolder && currentPaths.Any(p => !previousPaths.Contains(p));
            bool removed = sameFolder && previousPaths.Any(p => !currentPaths.Contains(p));
            shownPaths = currentPaths;
            shownFolder = current;
            if (added) Dispatcher.BeginInvoke(new Action(GrowToFit), DispatcherPriority.Loaded);
            else if (removed) Dispatcher.BeginInvoke(new Action(ShrinkToFit), DispatcherPriority.Loaded);

            countText.Text = items.Count > 0 ? items.Count.ToString() : "";
            ApplyFilter();
            if (off > 0) Dispatcher.BeginInvoke(new Action(() => scroller.ScrollToVerticalOffset(off)), DispatcherPriority.Loaded);
            else scroller.ScrollToTop();
        }

        /// <summary>Makes the section taller until nothing needs scrolling (stops at the bottom of the screen).</summary>
        void GrowToFit()
        {
            if (Cfg.Collapsed || Cfg.Locked || !IsLoaded || !IsVisible) return;
            UpdateLayout();
            double need = scroller.ExtentHeight - scroller.ViewportHeight;
            if (need <= 0.5) return;
            var probe = new Point(Left + 20, Top + 20);
            double bottom = WorkAreasDip().Where(wa => wa.Contains(probe)).Select(wa => wa.Bottom)
                                          .DefaultIfEmpty(SystemParameters.WorkArea.Bottom).First();
            double h = Math.Min(ActualHeight + need, bottom - Top - 8);
            if (h <= ActualHeight + 0.5) return;
            Height = Math.Round(h);
            Cfg.Height = Cfg.ExpandedHeight = Height;
            Host.SaveSoon();
        }

        /// <summary>Shrinks after items leave, once the remaining content fits without scrolling.</summary>
        void ShrinkToFit()
        {
            if (Cfg.Collapsed || Cfg.Locked || !IsLoaded || !IsVisible) return;
            UpdateLayout();
            double spare = scroller.ViewportHeight - scroller.ExtentHeight;
            if (spare <= 0.5) return; // keep the current height if the remaining content still needs scrolling
            double h = Math.Max(MinHeight, ActualHeight - spare);
            if (h >= ActualHeight - 0.5) return;
            Height = Math.Round(h);
            Cfg.Height = Cfg.ExpandedHeight = Height;
            Host.SaveSoon();
        }

        void ShowEmpty(string text, string glyph, bool pick)
        {
            emptyText.Text = text;
            emptyGlyph.Text = glyph;
            emptyPanel.Visibility = Visibility.Visible;
            pickBtn.Visibility = pick ? Visibility.Visible : Visibility.Collapsed;
        }

        void Sort(List<FsItem> list)
        {
            if (IsCustomOrder)
            {
                // Hand-made order; items that are not in it yet (new ones) go to the end, by name.
                var pos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Cfg.Order.Count; i++) if (!pos.ContainsKey(Cfg.Order[i])) pos[Cfg.Order[i]] = i;
                list.Sort((a, b) =>
                {
                    int pa, pb;
                    bool ha = pos.TryGetValue(a.Path, out pa), hb = pos.TryGetValue(b.Path, out pb);
                    if (ha && hb) return pa.CompareTo(pb);
                    if (ha != hb) return ha ? -1 : 1;
                    return Native.StrCmpLogicalW(a.Name, b.Name);
                });
                return;
            }
            SortBy(list, Cfg.SortBy, Cfg.SortDesc);
        }

        void SortBy(List<FsItem> list, string by, bool desc)
        {
            Comparison<FsItem> cmp;
            switch (by)
            {
                case "date": cmp = (a, b) => a.Modified.CompareTo(b.Modified); break;
                case "type": cmp = (a, b) => string.Compare(a.Ext, b.Ext, StringComparison.OrdinalIgnoreCase); break;
                case "size": cmp = (a, b) => a.Size.CompareTo(b.Size); break;
                default: cmp = (a, b) => Native.StrCmpLogicalW(DisplayName(a), DisplayName(b)); break;
            }
            list.Sort((a, b) =>
            {
                if (a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
                int c = cmp(a, b);
                if (c == 0) c = Native.StrCmpLogicalW(a.Name, b.Name);
                return desc ? -c : c;
            });
        }

        string DisplayName(FsItem it)
        {
            if (it.IsDir) return it.Name;
            bool alwaysHide = it.Ext == ".lnk" || it.Ext == ".url" || it.Ext == ".appref-ms" || it.Ext == ".website";
            if (alwaysHide || !Cfg.ShowExtensions)
            {
                string n = Path.GetFileNameWithoutExtension(it.Name);
                if (n.Length > 0) return n;
            }
            return it.Name;
        }

        static string FormatSize(long b)
        {
            string[] u = { L.T("Б"), L.T("КБ"), L.T("МБ"), L.T("ГБ"), L.T("ТБ") };
            double v = b;
            int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return (i == 0 ? v.ToString("0") : v.ToString(v < 10 ? "0.0" : "0")) + " " + u[i];
        }

        static string FormatDate(DateTime d)
        {
            if (d == DateTime.MinValue) return "";
            if (d.Date == DateTime.Today) return d.ToString("HH:mm");
            return d.ToString("dd.MM.yyyy");
        }

        string Tip(FsItem it)
        {
            var sb = new StringBuilder(it.Name);
            // Like Windows: a shortcut shows where it leads (the program's .exe, or the web address).
            string target = it.IsDir ? null : Shell.LinkTarget(it.Path, it.Modified);
            if (target != null) sb.Append(L.T(it.Ext == ".lnk" ? "\nРозташування: " : "\nАдреса: ")).Append(target);
            if (!it.IsDir) sb.Append(L.T("\nРозмір: ")).Append(FormatSize(it.Size));
            if (it.Modified != DateTime.MinValue) sb.Append(L.T("\nЗмінено: ")).Append(it.Modified.ToString("dd.MM.yyyy HH:mm"));
            return sb.ToString();
        }

        void CreateView(FsItem it, double scale)
        {
            bool list = IsList;
            int sz = list ? 20 : Cfg.IconSize;
            var img = new Image { Width = sz, Height = sz, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            if (it.Hidden) img.Opacity = 0.5;
            Border b;
            if (list)
            {
                var g = new Grid { Height = 30 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                img.HorizontalAlignment = HorizontalAlignment.Left;
                img.VerticalAlignment = VerticalAlignment.Center;
                var name = new TextBlock { Text = DisplayName(it), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
                var date = new TextBlock { Text = FormatDate(it.Modified), Foreground = Host.TextTertiary, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                Grid.SetColumn(name, 1);
                Grid.SetColumn(date, 2);
                g.Children.Add(img);
                g.Children.Add(name);
                g.Children.Add(date);
                it.Label = name;
                b = new Border { Child = g, Padding = new Thickness(8, 0, 10, 0), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 4, 1) };
            }
            else
            {
                var sp = new StackPanel();
                img.HorizontalAlignment = HorizontalAlignment.Center;
                img.Margin = new Thickness(0, 2, 0, 6);
                var tb = new TextBlock
                {
                    Text = DisplayName(it),
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center,
                    FontSize = 12,
                    LineHeight = 15,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    MaxHeight = 30
                };
                sp.Children.Add(img);
                sp.Children.Add(tb);
                it.Label = tb;
                b = new Border { Child = sp, Width = Cfg.IconSize + 38, Padding = new Thickness(3, 6, 3, 6), Margin = new Thickness(2), CornerRadius = new CornerRadius(6) };
            }
            b.Background = Brushes.Transparent;
            b.BorderBrush = Brushes.Transparent;
            b.BorderThickness = new Thickness(1);
            b.Tag = it;
            b.ToolTip = Tip(it);
            ToolTipService.SetInitialShowDelay(b, 800);
            it.View = b;
            it.Img = img;
            HookItem(it, b);
            // Ask the shell for a 2× image and let WPF downscale it with high-quality filtering: smoother edges.
            IconLoader.Load(img, it.Path, it.IsDir, it.Modified, Math.Min(256, (int)Math.Round(sz * scale * 2)), token);
            UpdateVisual(it);
        }

        void HookItem(FsItem it, Border b)
        {
            b.MouseEnter += delegate { UpdateVisual(it); };
            b.MouseLeave += delegate { UpdateVisual(it); };
            b.MouseLeftButtonDown += (s, e) =>
            {
                root.Focus();
                if (e.ClickCount == 2)
                {
                    dragArmed = false;
                    OpenItem(it, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
                    e.Handled = true;
                    return;
                }
                var mods = Keyboard.Modifiers;
                pendingSelectOnly = null;
                if ((mods & ModifierKeys.Control) != 0) { it.Selected = !it.Selected; anchor = it; }
                else if ((mods & ModifierKeys.Shift) != 0 && anchor != null) SelectRange(anchor, it);
                else if (!it.Selected) { SelectOnly(it); anchor = it; }
                else pendingSelectOnly = it;
                downPos = e.GetPosition(this);
                dragArmed = true;
                RefreshVisuals();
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
                    StartDragOut();
                }
            };
            b.MouseLeftButtonUp += (s, e) =>
            {
                if (dragArmed && pendingSelectOnly == it) { SelectOnly(it); anchor = it; RefreshVisuals(); }
                dragArmed = false;
                pendingSelectOnly = null;
            };
            b.MouseRightButtonUp += (s, e) =>
            {
                if (!it.Selected) { SelectOnly(it); anchor = it; RefreshVisuals(); }
                ShowItemMenu(it);
                e.Handled = true;
            };
            b.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle) { OpenItem(it, true); e.Handled = true; }
            };
        }

        void UpdateVisual(FsItem it)
        {
            var b = it.View;
            if (b == null) return;
            if (it == dropFolder) { b.Background = Host.AccentSelBrush; b.BorderBrush = Host.AccentBrush; return; }
            if (it.Selected && !IsActive) { b.Background = Host.InactiveSelBrush; b.BorderBrush = Brushes.Transparent; }
            else if (it.Selected) { b.Background = Host.AccentSelBrush; b.BorderBrush = IsList ? Brushes.Transparent : Host.AccentSelBorder; }
            else if (b.IsMouseOver) { b.Background = Host.HoverBrush; b.BorderBrush = Brushes.Transparent; }
            else { b.Background = Brushes.Transparent; b.BorderBrush = Brushes.Transparent; }
        }

        void RefreshVisuals() { foreach (var i in items) UpdateVisual(i); }

        void ApplyFilter()
        {
            string q = searchRow.Visibility == Visibility.Visible ? searchBox.Text.Trim() : "";
            int visible = 0;
            foreach (var it in items)
            {
                bool v = q.Length == 0 || it.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                it.Visible = v;
                if (!v) it.Selected = false;
                it.View.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
                if (v) visible++;
            }
            if (visible > 0) emptyPanel.Visibility = Visibility.Collapsed;
            else if (items.Count > 0) ShowEmpty(L.T("Нічого не знайдено"), "", false);
            else if (Cfg.IsDesktop) ShowEmpty(L.T("Перетягніть сюди значки з інших розділів або файли з Провідника"), DesktopIndex.RuleGlyph(Cfg.Rule), false);
            else ShowEmpty(L.T("Папка порожня"), "", false);
            RefreshVisuals();
        }

        // ================================================================== selection
        List<FsItem> VisibleItems() { return items.Where(i => i.Visible).ToList(); }
        List<FsItem> SelectedItems() { return items.Where(i => i.Selected && i.Visible).ToList(); }
        string[] SelectedPaths() { return SelectedItems().Select(i => i.Path).ToArray(); }

        void SelectOnly(FsItem it) { foreach (var i in items) i.Selected = i == it; }

        /// <summary>Another section or the desktop got the selection.</summary>
        public void DropSelection() { if (items.Any(i => i.Selected)) ClearSelection(); }

        void ClearSelection()
        {
            foreach (var i in items) i.Selected = false;
            RefreshVisuals();
        }

        void SelectRange(FsItem a, FsItem b)
        {
            var vis = VisibleItems();
            int x = vis.IndexOf(a), y = vis.IndexOf(b);
            if (x < 0 || y < 0) { SelectOnly(b); return; }
            if (x > y) { int t = x; x = y; y = t; }
            for (int i = 0; i < vis.Count; i++) vis[i].Selected = i >= x && i <= y;
        }

        void MoveSelection(Key k)
        {
            var vis = VisibleItems();
            if (vis.Count == 0) return;
            int idx = anchor != null ? vis.IndexOf(anchor) : -1;
            int cols = 1;
            if (!IsList && host.ActualWidth > 0) cols = Math.Max(1, (int)(host.ActualWidth / (Cfg.IconSize + 38 + 4)));
            int n;
            if (idx < 0) n = 0;
            else
            {
                switch (k)
                {
                    case Key.Left: n = idx - 1; break;
                    case Key.Right: n = idx + 1; break;
                    case Key.Up: n = idx - cols; break;
                    case Key.Down: n = idx + cols; break;
                    case Key.Home: n = 0; break;
                    case Key.End: n = vis.Count - 1; break;
                    default: n = idx; break;
                }
            }
            n = Math.Max(0, Math.Min(vis.Count - 1, n));
            SelectOnly(vis[n]);
            anchor = vis[n];
            vis[n].View.BringIntoView();
            RefreshVisuals();
        }

        // ================================================================== actions
        void OpenItem(FsItem it, bool forceShell)
        {
            if (it.IsDir && !Cfg.IsDesktop && !forceShell) { Navigate(it.Path, null); return; }
            if (it.IsDir && forceShell) { Shell.OpenInExplorer(it.Path); return; }
            Shell.Open(it.Path);
        }

        void OpenSelected()
        {
            var sel = SelectedItems();
            if (sel.Count == 1) { OpenItem(sel[0], false); return; }
            foreach (var it in sel.Take(15)) Shell.Open(it.Path);
        }

        void Navigate(string path, string selectPath)
        {
            current = path;
            searchBox.Text = "";
            resetScroll = true;
            selectAfterReload = selectPath;
            Reload();
        }

        void GoUp()
        {
            if (IsAtRoot()) return;
            string prev = current.TrimEnd('\\');
            string parent = Path.GetDirectoryName(prev);
            if (parent == null) return;
            Navigate(parent, prev);
        }

        void DeleteSelected()
        {
            var p = SelectedPaths();
            if (p.Length > 0) Shell.FileOp(Shell.FO_DELETE, p, null);
        }

        void CopySelected(bool cut)
        {
            var p = SelectedPaths();
            if (p.Length > 0) Shell.SetClipboardFiles(p, cut);
        }

        void Paste()
        {
            if (string.IsNullOrEmpty(current) || !Directory.Exists(current)) return;
            bool cut;
            var files = Shell.GetClipboardFiles(out cut);
            if (files == null || files.Length == 0) return;
            ImportFiles(files, current, cut);
            if (cut) { try { Clipboard.Clear(); } catch { } }
        }

        /// <summary>Copies / moves files into a folder. On a desktop section the new items are pinned to this section.</summary>
        void ImportFiles(string[] files, string target, bool move)
        {
            if (Cfg.IsDesktop && Shell.PathEq(target, Host.Desktop.UserDir))
            {
                var expected = files.Select(f => Path.Combine(target, Path.GetFileName(f.TrimEnd('\\')))).ToArray();
                Host.AssignToFence(expected, Cfg, false);
            }
            Shell.FileOp(move ? Shell.FO_MOVE : Shell.FO_COPY, files, target, () =>
            {
                try { Dispatcher.BeginInvoke(new Action(Host.RefreshFileViews)); }
                catch (InvalidOperationException) { }
            });
        }

        void ChangeFolder()
        {
            string f = Native.PickFolder(Hwnd, Directory.Exists(Cfg.Folder ?? "") ? Cfg.Folder : null, L.F("Папка для розділу «{0}»", Cfg.Title));
            if (f == null) return;
            bool autoTitle = string.IsNullOrEmpty(Cfg.Folder) || Cfg.Title == App.FolderTitle(Cfg.Folder) || Cfg.Title == L.T("Новий розділ");
            Cfg.Mode = "folder";
            Cfg.Folder = f;
            if (autoTitle) Cfg.Title = App.FolderTitle(f);
            Host.SaveSoon();
            Host.RefreshDesktop();
            Navigate(f, null);
        }

        public void BeginRename() { StartRename(); }

        void StartRename()
        {
            Activate();
            titleDock.Visibility = Visibility.Hidden;
            renameBox.Text = Cfg.Title;
            renameBox.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(new Action(() => { renameBox.Focus(); Keyboard.Focus(renameBox); renameBox.SelectAll(); }), DispatcherPriority.Input);
        }

        void EndRename(bool commit)
        {
            if (renameBox.Visibility != Visibility.Visible) return;
            renameBox.Visibility = Visibility.Collapsed;
            titleDock.Visibility = Visibility.Visible;
            if (commit)
            {
                string t = renameBox.Text.Trim();
                if (t.Length > 0 && t != Cfg.Title)
                {
                    Cfg.Title = t;
                    RenameSectionFolder(t);
                    Host.SaveSoon();
                }
            }
            UpdateTitle();
        }

        void ShowSearch()
        {
            if (Cfg.Collapsed) SetCollapsed(false);
            searchRow.Visibility = Visibility.Visible;
            Activate();
            Dispatcher.BeginInvoke(new Action(() => { searchBox.Focus(); Keyboard.Focus(searchBox); searchBox.CaretIndex = searchBox.Text.Length; }), DispatcherPriority.Input);
        }

        void HideSearch()
        {
            searchBox.Text = "";
            searchRow.Visibility = Visibility.Collapsed;
            root.Focus();
        }

        void ToggleSearch()
        {
            if (searchRow.Visibility == Visibility.Visible) HideSearch();
            else ShowSearch();
        }

        void SetView(string v) { Cfg.View = v; Host.SaveSoon(); Reload(); }
        void SetIconSize(int s) { Cfg.IconSize = s; Cfg.View = "icons"; Host.SaveSoon(); Reload(); }

        void SetSort(string key)
        {
            if (key == "custom") { if (!IsCustomOrder) ArrangeBy(null); return; }
            Cfg.SortBy = key;
            Host.SaveSoon();
            Reload();
        }

        void SetRule(string rule)
        {
            bool autoTitle = Cfg.Title == DesktopIndex.RuleTitle(Cfg.Rule) || Cfg.Title == L.T("Новий розділ");
            Cfg.Rule = rule;
            if (autoTitle && !string.IsNullOrEmpty(rule)) Cfg.Title = DesktopIndex.RuleTitle(rule);
            Host.SaveSoon();
            Host.RefreshDesktop();
        }

        /// <summary>A section's own folder (Documents\DeskFences\…) follows the section's name.</summary>
        void RenameSectionFolder(string title)
        {
            if (Cfg.IsDesktop || !App.IsSectionFolder(Cfg.Folder) || !Directory.Exists(Cfg.Folder)) return;
            string target = App.SectionFolderPath(title, Cfg.Folder);
            if (Shell.PathEq(target, Cfg.Folder)) return;
            try
            {
                if (watcher != null) { watcher.EnableRaisingEvents = false; watcher.Dispose(); watcher = null; }
                string old = Cfg.Folder;
                Directory.Move(old, target);
                Cfg.Folder = target;
                Cfg.Order = Cfg.Order.Select(p => Path.Combine(target, Path.GetFileName(p.TrimEnd('\\')))).ToList();
                Navigate(current != null && current.StartsWith(old, StringComparison.OrdinalIgnoreCase) ? target + current.Substring(old.Length) : target, null);
            }
            catch (Exception ex) { App.Log(ex); Navigate(current ?? Cfg.Folder, null); }
        }

        void DeleteFence()
        {
            if (!Cfg.IsDesktop && App.IsSectionFolder(Cfg.Folder))
            {
                if (Dialogs.Confirm(L.T("Видалити розділ?"),
                    L.F("Розділ «{0}» буде прибрано. Його значки нікуди не зникнуть — вони повернуться на робочий стіл.", Cfg.Title),
                    L.T("Видалити"))) Host.RemoveSectionAndReturnFiles(this);
                return;
            }
            string msg = Cfg.IsDesktop
                ? L.F(Host.Config.AutoSort
                      ? "Розділ «{0}» буде прибрано. Його значки нікуди не зникнуть — вони перейдуть до інших розділів за правилами."
                      : "Розділ «{0}» буде прибрано. Його значки нікуди не зникнуть — вони повернуться на робочий стіл.", Cfg.Title)
                : L.F("Розділ «{0}» буде прибрано з робочого столу. Файли в папці залишаться на місці.", Cfg.Title);
            if (Dialogs.Confirm(L.T("Видалити розділ?"), msg, L.T("Видалити"))) Host.RemoveFence(this);
        }

        // ================================================================== menus
        void ShowFenceMenu()
        {
            var m = new ContextMenu();
            bool has = !string.IsNullOrEmpty(current) && Directory.Exists(current);
            string cur = current;
            m.Items.Add(Ui.MI(Cfg.IsDesktop ? L.T("Відкрити папку робочого столу") : L.T("Відкрити в Провіднику"), "", () => Shell.OpenInExplorer(cur), null, has));
            m.Items.Add(Ui.MI(L.T("Оновити"), "", () => { if (Cfg.IsDesktop) Host.RefreshDesktop(true); else Reload(); }, "F5"));
            m.Items.Add(Ui.MI(L.T("Пошук"), "", ShowSearch, "Ctrl+F"));
            m.Items.Add(Ui.MI(L.T("Вставити"), "", Paste, "Ctrl+V", has && Shell.ClipboardHasFiles()));
            m.Items.Add(new Separator());

            if (Cfg.IsDesktop)
            {
                var rule = Ui.MI(L.T("Автоматично збирати"), "", null);
                rule.Items.Add(Ui.Check(L.T("Розкладати нові значки по розділах"), Host.Config.AutoSort, () => Host.SetAutoSort(!Host.Config.AutoSort)));
                rule.Items.Add(new Separator());
                var manual = Ui.Check(L.T("Нічого (лише вручну)"), string.IsNullOrEmpty(Cfg.Rule), () => SetRule(""));
                manual.IsEnabled = Host.Config.AutoSort;
                rule.Items.Add(manual);
                foreach (var r in DesktopIndex.Rules)
                {
                    string rr = r;
                    string label = DesktopIndex.RuleTitle(r) + (r == "other" ? L.T(" (усе нерозподілене)") : "");
                    var mi = Ui.Check(label, Cfg.Rule == r, () => SetRule(rr));
                    mi.IsEnabled = Host.Config.AutoSort;
                    rule.Items.Add(mi);
                }
                m.Items.Add(rule);
            }

            var view = Ui.MI(L.T("Вигляд"), "", null);
            view.Items.Add(Ui.Check(L.T("Великі значки"), !IsList && Cfg.IconSize == 64, () => SetIconSize(64)));
            view.Items.Add(Ui.Check(L.T("Середні значки"), !IsList && Cfg.IconSize == 48, () => SetIconSize(48)));
            view.Items.Add(Ui.Check(L.T("Малі значки"), !IsList && Cfg.IconSize == 32, () => SetIconSize(32)));
            view.Items.Add(Ui.Check(L.T("Список"), IsList, () => SetView("list")));
            view.Items.Add(new Separator());
            view.Items.Add(Ui.Check(L.T("Розширення файлів"), Cfg.ShowExtensions, () => { Cfg.ShowExtensions = !Cfg.ShowExtensions; Host.SaveSoon(); Reload(); }));
            if (!Cfg.IsDesktop)
                view.Items.Add(Ui.Check(L.T("Приховані файли"), Cfg.ShowHidden, () => { Cfg.ShowHidden = !Cfg.ShowHidden; Host.SaveSoon(); Reload(); }));
            m.Items.Add(view);

            var sort = Ui.MI(L.T("Сортування"), "", null);
            sort.Items.Add(Ui.Check(L.T("Довільно (перетягуванням)"), IsCustomOrder, () => SetSort("custom")));
            sort.Items.Add(new Separator());
            sort.Items.Add(Ui.Check(L.T("Ім’я"), Cfg.SortBy == "name", () => SetSort("name")));
            sort.Items.Add(Ui.Check(L.T("Дата зміни"), Cfg.SortBy == "date", () => SetSort("date")));
            sort.Items.Add(Ui.Check(L.T("Тип"), Cfg.SortBy == "type", () => SetSort("type")));
            sort.Items.Add(Ui.Check(L.T("Розмір"), Cfg.SortBy == "size", () => SetSort("size")));
            sort.Items.Add(new Separator());
            var asc = Ui.Check(L.T("За зростанням"), !Cfg.SortDesc, () => { Cfg.SortDesc = false; Host.SaveSoon(); Reload(); });
            var desc = Ui.Check(L.T("За спаданням"), Cfg.SortDesc, () => { Cfg.SortDesc = true; Host.SaveSoon(); Reload(); });
            asc.IsEnabled = desc.IsEnabled = !IsCustomOrder;
            sort.Items.Add(asc);
            sort.Items.Add(desc);
            m.Items.Add(sort);
            if (IsCustomOrder)
            {
                // One-off arrangement: icons are put in this order once, then can be dragged around again.
                var arrange = Ui.MI(L.T("Упорядкувати один раз"), "", null);
                arrange.Items.Add(Ui.MI(L.T("За ім’ям"), "", () => ArrangeBy("name")));
                arrange.Items.Add(Ui.MI(L.T("За датою зміни"), "", () => ArrangeBy("date")));
                arrange.Items.Add(Ui.MI(L.T("За типом"), "", () => ArrangeBy("type")));
                arrange.Items.Add(Ui.MI(L.T("За розміром"), "", () => ArrangeBy("size")));
                m.Items.Add(arrange);
            }
            m.Items.Add(new Separator());

            m.Items.Add(Ui.MI(L.T("Перейменувати розділ"), "", StartRename));
            if (!Cfg.IsDesktop) m.Items.Add(Ui.MI(L.T("Змінити папку…"), "", ChangeFolder));
            m.Items.Add(Ui.MI(Cfg.Collapsed ? L.T("Розгорнути") : L.T("Згорнути"), Cfg.Collapsed ? "" : "", () => SetCollapsed(!Cfg.Collapsed)));
            m.Items.Add(Ui.Check(L.T("Закріпити положення і розмір"), Cfg.Locked, () => { Cfg.Locked = !Cfg.Locked; ApplyChrome(); Host.SaveSoon(); }));
            m.Items.Add(new Separator());
            m.Items.Add(Ui.MI(L.T("Новий розділ"), "", () => Host.NewDesktopFence()));
            m.Items.Add(Ui.MI(L.T("Видалити розділ"), "", DeleteFence));
            Ui.OpenAtMouse(m, this);
        }

        void ShowItemMenu(FsItem it)
        {
            var m = ItemTools.BuildMenu(it, SelectedItems(), Cfg.IsDesktop ? Cfg : null, OpenSelected,
                () => ItemTools.BeginRename(it, Cfg.ShowExtensions, this), Cfg.IsDesktop);
            Ui.OpenAtMouse(m, this);
        }

        /// <summary>F2: rename the single selected item in place.</summary>
        void RenameSelected()
        {
            var sel = SelectedItems();
            if (sel.Count != 1) return;
            var it = sel[0];
            if (it.View != null) it.View.BringIntoView();
            ItemTools.BeginRename(it, Cfg.ShowExtensions, this);
        }

        /// <summary>True if this section currently lists the given path.</summary>
        public bool Shows(string path)
        {
            return items.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        // ================================================================== keyboard
        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (renameBox.Visibility == Visibility.Visible) return;
            if (Keyboard.FocusedElement is TextBox && Keyboard.FocusedElement != searchBox) return; // item rename box
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            bool ctrl = (mods & ModifierKeys.Control) != 0;
            bool inSearch = Keyboard.FocusedElement == searchBox;

            if (key == Key.F && ctrl) { ShowSearch(); e.Handled = true; return; }
            if (key == Key.Escape)
            {
                if (searchRow.Visibility == Visibility.Visible) HideSearch();
                else ClearSelection();
                e.Handled = true;
                return;
            }
            if (key == Key.F5) { if (Cfg.IsDesktop) Host.RefreshDesktop(true); else Reload(); e.Handled = true; return; }

            if (inSearch)
            {
                if (key == Key.Enter)
                {
                    var first = SelectedItems().FirstOrDefault() ?? VisibleItems().FirstOrDefault();
                    if (first != null) OpenItem(first, false);
                    e.Handled = true;
                }
                else if (key == Key.Down)
                {
                    root.Focus();
                    MoveSelection(Key.Home);
                    e.Handled = true;
                }
                return;
            }

            switch (key)
            {
                case Key.Enter:
                    if ((mods & ModifierKeys.Alt) != 0) { var s = SelectedItems(); if (s.Count == 1) Shell.Properties(s[0].Path); }
                    else OpenSelected();
                    break;
                case Key.Back: GoUp(); break;
                case Key.F2: RenameSelected(); break;
                case Key.Delete: DeleteSelected(); break;
                case Key.Left:
                case Key.Right:
                case Key.Up:
                case Key.Down:
                case Key.Home:
                case Key.End:
                    MoveSelection(key); break;
                case Key.A: if (!ctrl) return; foreach (var i in VisibleItems()) i.Selected = true; RefreshVisuals(); break;
                case Key.C: if (!ctrl) return; CopySelected(false); break;
                case Key.X: if (!ctrl) return; CopySelected(true); break;
                case Key.V: if (!ctrl) return; Paste(); break;
                default: return;
            }
            e.Handled = true;
        }

        void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            ShowSearch();
            searchBox.Text = e.Text;
            searchBox.CaretIndex = searchBox.Text.Length;
            e.Handled = true;
        }

        // ================================================================== drag & drop
        void StartDragOut()
        {
            var paths = SelectedPaths();
            if (paths.Length == 0) return;
            var icons = SelectedItems().Where(i => i.Img != null).Select(i => i.Img.Source).ToList();
            try { Host.RunInternalDrag(() => DragKit.DoDrag(this, paths, icons, DpiScale)); }
            catch (Exception ex) { App.Log(ex); }
        }

        FsItem ItemFromSource(object src)
        {
            var d = src as DependencyObject;
            while (d != null && d != root)
            {
                var b = d as Border;
                if (b != null && b.Tag is FsItem) return (FsItem)b.Tag;
                d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        enum DropKind { None, Reassign, FileOp, Reorder }

        DropKind Analyze(DragEventArgs e, out string[] src, out string target, out bool move, out FsItem folderItem)
        {
            src = null; target = null; move = false; folderItem = null;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return DropKind.None;
            src = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (src == null || src.Length == 0) return DropKind.None;

            var over = ItemFromSource(e.OriginalSource);
            if (over != null && over.IsDir && !src.Any(s => Shell.PathEq(s, over.Path)))
            {
                // In a hand-made order the edges of a folder tile mean "put it next to the folder".
                if (!IsCustomOrder || IsOverCenter(over, e)) folderItem = over;
            }

            // Desktop icon dropped on a desktop section → it just changes section, the file stays where it is.
            if (folderItem == null && Cfg.IsDesktop && src.All(s => Host.Desktop.IsDesktopItem(s)))
            {
                var mine = new HashSet<string>(items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
                if (src.All(s => mine.Contains(s))) return IsCustomOrder ? DropKind.Reorder : DropKind.None;
                return DropKind.Reassign;
            }

            target = folderItem != null ? folderItem.Path : current;
            if (string.IsNullOrEmpty(target) || !Directory.Exists(target)) return DropKind.None;
            string t = target.TrimEnd('\\');
            bool allInTarget = true;
            foreach (var s in src)
            {
                string n = s.TrimEnd('\\');
                if (Shell.PathEq(n, t) || t.StartsWith(n + "\\", StringComparison.OrdinalIgnoreCase)) return DropKind.None;
                if (!Shell.PathEq(Path.GetDirectoryName(n), t)) allInTarget = false;
            }
            if (allInTarget) return IsCustomOrder && folderItem == null ? DropKind.Reorder : DropKind.None;

            var keys = e.KeyStates;
            if ((keys & DragDropKeyStates.ControlKey) != 0) move = false;
            else if ((keys & DragDropKeyStates.ShiftKey) != 0) move = true;
            else move = string.Equals(Path.GetPathRoot(src[0]), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase)
                || (App.IsSectionFolder(Cfg.Folder) && src.All(s => Host.Desktop.IsDesktopItem(s))); // desktop icons move into a section, also from the public desktop on C:
            if (move && (e.AllowedEffects & DragDropEffects.Move) == 0) move = false;
            if (!move && (e.AllowedEffects & DragDropEffects.Copy) == 0) return DropKind.None;
            return DropKind.FileOp;
        }

        // ================================================================== drops that are not plain files
        ShellDrop shellDrop;

        /// <summary>Folder the shell drop goes to: a folder tile under the mouse, else the shown folder. Null: not ours.</summary>
        string ShellDropFolder(DragEventArgs e, out FsItem folderItem)
        {
            folderItem = null;
            if (Cfg.IsDesktop) return null;
            // Files: our own move / copy (custom order, desktop icons…); with Alt Explorer makes shortcuts.
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && (e.KeyStates & DragDropKeyStates.AltKey) == 0) return null;
            var over = ItemFromSource(e.OriginalSource);
            if (over != null && over.IsDir) { folderItem = over; return over.Path; }
            return !string.IsNullOrEmpty(current) && Directory.Exists(current) ? current : null;
        }

        /// <summary>Start-menu apps, browser links and pictures, attachments…: Explorer's own drop target for the folder.</summary>
        bool ShellDragOver(DragEventArgs e)
        {
            FsItem folderItem;
            string dest = ShellDropFolder(e, out folderItem);
            if (dest == null) { EndShellDrag(); return false; }
            var com = e.Data as System.Runtime.InteropServices.ComTypes.IDataObject;
            if (com == null) return false;
            if (shellDrop == null || !Shell.PathEq(shellDrop.Folder, dest))
            {
                EndShellDrag();
                shellDrop = ShellDrop.For(dest, Hwnd);
                e.Effects = shellDrop == null ? DragDropEffects.None : shellDrop.Enter(com, e.KeyStates, e.AllowedEffects);
            }
            else e.Effects = shellDrop.Over(e.KeyStates, e.AllowedEffects);
            SetDropVisual(e.Effects != DragDropEffects.None, folderItem);
            HideInsertion();
            string hint = e.Effects == DragDropEffects.None ? null
                : (e.Effects & DragDropEffects.Move) != 0 ? L.T("Перемістити в %1")
                : (e.Effects & DragDropEffects.Copy) != 0 ? L.T("Копіювати в %1")
                : L.T("Створити ярлик у %1");
            DragKit.Over(this, e, hint, folderItem != null ? folderItem.Name : Cfg.Title);
            e.Handled = true;
            return true;
        }

        void EndShellDrag()
        {
            if (shellDrop == null) return;
            shellDrop.Leave();
            shellDrop = null;
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            if (ShellDragOver(e)) return;
            string[] src; string target; bool move; FsItem folder;
            var kind = Analyze(e, out src, out target, out move, out folder);
            if (kind == DropKind.None) e.Effects = DragDropEffects.None;
            else if (kind == DropKind.Reassign || kind == DropKind.Reorder) e.Effects = DragDropEffects.Move & e.AllowedEffects;
            else e.Effects = move ? DragDropEffects.Move : DragDropEffects.Copy;
            if (e.Effects == DragDropEffects.None && (kind == DropKind.Reassign || kind == DropKind.Reorder)) e.Effects = DragDropEffects.Copy & e.AllowedEffects;
            SetDropVisual(e.Effects != DragDropEffects.None && kind != DropKind.Reorder, folder);
            if (e.Effects != DragDropEffects.None && IsCustomOrder && folder == null) ShowInsertion(e, src);
            else HideInsertion();
            string where = folder != null ? folder.Name : Cfg.Title;
            string hint = e.Effects == DragDropEffects.None ? null
                : kind == DropKind.Reorder ? L.T("Перемістити сюди")
                : (e.Effects & DragDropEffects.Move) != 0 ? L.T("Перемістити в %1") : L.T("Копіювати в %1");
            DragKit.Over(this, e, hint, where);
            e.Handled = true;
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            DragKit.Drop(this, e);
            if (shellDrop != null)
            {
                var sd = shellDrop;
                shellDrop = null;
                SetDropVisual(false, null);
                var com = e.Data as System.Runtime.InteropServices.ComTypes.IDataObject;
                e.Effects = com != null ? sd.Drop(com, e.KeyStates, e.AllowedEffects) : DragDropEffects.None;
                e.Handled = true;
                ScheduleReload();
                return;
            }
            string[] src; string target; bool move; FsItem folder;
            var kind = Analyze(e, out src, out target, out move, out folder);
            SetDropVisual(false, null);
            bool place = IsCustomOrder && folder == null && kind != DropKind.None;
            if (place) ShowInsertion(e, src); // fixes insertAnchor / insertAfter for this exact spot
            HideInsertion();
            // Never report "move" back to the drag source: we do the work ourselves, so the source must not delete anything.
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            if (place)
            {
                // Where the dropped items will be after the operation (copies / moves land in the shown folder).
                var at = kind == DropKind.FileOp
                    ? src.Select(s => Path.Combine(target, Path.GetFileName(s.TrimEnd('\\')))).ToArray()
                    : src;
                SetOrder(at, insertAnchor, insertAfter);
            }
            if (kind == DropKind.Reassign) Host.AssignToFence(src, Cfg, true);
            else if (kind == DropKind.FileOp) ImportFiles(src, target, move);
            else if (kind == DropKind.Reorder) Reload();
        }

        // ================================================================== custom order
        bool IsOverCenter(FsItem it, DragEventArgs e)
        {
            var b = it.View;
            if (b == null) return true;
            var p = e.GetPosition(b);
            if (IsList) return p.Y > b.ActualHeight * 0.25 && p.Y < b.ActualHeight * 0.75;
            return p.X > b.ActualWidth * 0.25 && p.X < b.ActualWidth * 0.75;
        }

        /// <summary>Finds the icon nearest to the mouse and whether the drop goes before or after it; shows the marker.</summary>
        void ShowInsertion(DragEventArgs e, string[] moving)
        {
            var skip = new HashSet<string>(moving ?? new string[0], StringComparer.OrdinalIgnoreCase);
            var p = e.GetPosition(insertCanvas);
            FsItem best = null;
            Rect bestR = Rect.Empty;
            double bestD = double.MaxValue;
            foreach (var it in items)
            {
                if (!it.Visible || it.View == null || skip.Contains(it.Path) || !it.View.IsVisible) continue;
                Rect r;
                try { r = it.View.TransformToAncestor(insertCanvas).TransformBounds(new Rect(it.View.RenderSize)); }
                catch { continue; }
                double dx = Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right));
                double dy = Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom));
                double d = IsList ? dy * 1000 + dx : dy * 1000 + dx; // same row first, then horizontally
                if (d < bestD) { bestD = d; best = it; bestR = r; }
            }
            if (best == null)
            {
                insertAnchor = null; // empty section or only the dragged items: append
                insertAfter = true;
                insertBar.Visibility = Visibility.Collapsed;
                return;
            }
            insertAnchor = best.Path;
            if (IsList)
            {
                insertAfter = p.Y > bestR.Top + bestR.Height / 2;
                insertBar.Width = Math.Max(10, bestR.Width - 8);
                insertBar.Height = 3;
                Canvas.SetLeft(insertBar, bestR.Left + 4);
                Canvas.SetTop(insertBar, (insertAfter ? bestR.Bottom : bestR.Top) - 1.5);
            }
            else
            {
                insertAfter = p.X > bestR.Left + bestR.Width / 2;
                insertBar.Width = 3;
                insertBar.Height = Math.Max(10, bestR.Height - 8);
                Canvas.SetLeft(insertBar, (insertAfter ? bestR.Right : bestR.Left) - 1.5);
                Canvas.SetTop(insertBar, bestR.Top + 4);
            }
            insertBar.Visibility = Visibility.Visible;
        }

        void HideInsertion() { if (insertBar != null) insertBar.Visibility = Visibility.Collapsed; }

        /// <summary>Puts <paramref name="paths"/> next to <paramref name="anchor"/> in the hand-made order.</summary>
        void SetOrder(IList<string> paths, string anchor, bool after)
        {
            var moving = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            var order = items.Select(i => i.Path).Where(p => !moving.Contains(p)).ToList();
            int idx = anchor == null ? -1 : order.FindIndex(p => string.Equals(p, anchor, StringComparison.OrdinalIgnoreCase));
            idx = idx < 0 ? order.Count : idx + (after ? 1 : 0);
            order.InsertRange(idx, paths.Where(p => !string.IsNullOrEmpty(p)));
            Cfg.Order = order;
            Host.SaveSoon();
        }

        /// <summary>Switches to the hand-made order, starting from what is shown now (or from a one-off sort).</summary>
        void ArrangeBy(string by)
        {
            var list = items.ToList();
            if (by != null) SortBy(list, by, by == "date");
            Cfg.Order = list.Select(i => i.Path).ToList();
            Cfg.SortBy = "custom";
            Host.SaveSoon();
            Reload();
        }

        void SetDropVisual(bool on, FsItem folder)
        {
            var old = dropFolder;
            dropFolder = on ? folder : null;
            if (old != null && old != dropFolder) UpdateVisual(old);
            if (dropFolder != null) UpdateVisual(dropFolder);
            dropOverlay.Visibility = on && folder == null ? Visibility.Visible : Visibility.Collapsed;
        }

        // ================================================================== folder watcher (portal mode)
        void StartWatcher()
        {
            if (watcher != null && Shell.PathEq(watcher.Path, current)) return;
            StopWatcher();
            try
            {
                watcher = new FileSystemWatcher(current)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes
                };
                FileSystemEventHandler h = delegate { Dispatcher.BeginInvoke(new Action(ScheduleReload)); };
                watcher.Created += h;
                watcher.Deleted += h;
                watcher.Changed += h;
                watcher.Renamed += delegate { Dispatcher.BeginInvoke(new Action(ScheduleReload)); };
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { App.Log(ex); watcher = null; }
        }

        void StopWatcher()
        {
            if (watcher == null) return;
            try { watcher.EnableRaisingEvents = false; watcher.Dispose(); } catch { }
            watcher = null;
        }

        void ScheduleReload()
        {
            reloadTimer.Stop();
            reloadTimer.Start();
        }
    }
}
