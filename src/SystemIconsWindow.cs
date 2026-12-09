using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DeskFences
{
    /// <summary>
    /// The standard "Recycle Bin" and "This PC" desktop icons (Windows hides them together with the other icons),
    /// shown as a small transparent row that sits right above the clock and follows it.
    /// </summary>
    public sealed class SystemIconsWindow : WidgetWindow
    {
        public const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
        public const string ThisPC = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const int IconSize = 48;
        const double TileW = 86;

        readonly StackPanel row;
        readonly Image binImage;
        readonly DispatcherTimer binTimer;
        IconLoader.Token token = new IconLoader.Token();
        int binState = -1; // 0 empty, 1 full

        public SystemIconsWindow(App host) : base(host)
        {
            Title = "DeskFences — " + L.T("Системні значки");
            SetChrome(new Thickness(0));
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            row = new StackPanel { Orientation = Orientation.Horizontal };
            Content = row;
            Image pcImage;
            row.Children.Add(Tile(ThisPC, L.T("Цей комп’ютер"), out pcImage));
            row.Children.Add(Tile(RecycleBin, L.T("Кошик"), out binImage));
            IconLoader.Load(pcImage, ThisPC, true, DateTime.MinValue, Px, token);

            // The bin icon changes between empty and full.
            binTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            binTimer.Tick += delegate { RefreshBin(); };
            binTimer.Start();
            RefreshBin();

            SizeChanged += delegate { Host.PositionSystemIcons(); };
            Closed += delegate { binTimer.Stop(); token.Cancelled = true; };
        }

        public override void ApplyEffects() { /* transparent, like real desktop icons */ }

        int Px { get { return Math.Min(256, (int)Math.Round(IconSize * Host.SystemScale * 2)); } }

        Border Tile(string target, string name, out Image img)
        {
            img = new Image { Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 5) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var label = new TextBlock
            {
                Text = name,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                FontSize = 12,
                Foreground = Brushes.White,
                Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Direction = 300, Opacity = 0.95, Color = Colors.Black }
            };
            var sp = new StackPanel();
            sp.Children.Add(img);
            sp.Children.Add(label);
            var clear = Ui.Brush(1, 255, 255, 255); // alpha 1: clickable, yet invisible
            var b = new Border { Child = sp, Width = TileW, Padding = new Thickness(3, 5, 3, 5), Margin = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(6), Background = clear, ToolTip = name };
            b.MouseEnter += delegate { b.Background = Ui.DeskHover; };
            b.MouseLeave += delegate { b.Background = clear; };
            b.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) { Open(target); e.Handled = true; } };
            b.MouseRightButtonUp += (s, e) => { ShowMenu(target); e.Handled = true; };
            if (target == RecycleBin)
            {
                b.AllowDrop = true;
                b.DragOver += (s, e) =>
                {
                    e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None;
                    b.Background = e.Effects != DragDropEffects.None ? Host.AccentSelBrush : clear;
                    DragKit.Over(this, e, e.Effects != DragDropEffects.None ? L.T("Перемістити в %1") : null, name);
                    e.Handled = true;
                };
                b.DragLeave += (s, e) => { b.Background = clear; DragKit.Leave(this, e, false); };
                b.Drop += (s, e) =>
                {
                    DragKit.Drop(this, e);
                    b.Background = clear;
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    e.Effects = DragDropEffects.None; // the recycle happens here; the source must not delete anything
                    e.Handled = true;
                    if (files != null && files.Length > 0) Shell.FileOp(Shell.FO_DELETE, files, null);
                };
            }
            return b;
        }

        static void Open(string target)
        {
            try { Process.Start("explorer.exe", "shell:" + target); }
            catch (Exception ex) { App.Log(ex); }
        }

        void ShowMenu(string target)
        {
            var m = new ContextMenu();
            var open = Ui.MI(L.T("Відкрити"), "", () => Open(target));
            open.FontWeight = FontWeights.SemiBold;
            m.Items.Add(open);
            if (target == RecycleBin)
            {
                m.Items.Add(Ui.MI(L.T("Очистити кошик"), "", EmptyBin, null, BinCount() > 0));
            }
            else
            {
                m.Items.Add(Ui.MI(L.T("Керування комп’ютером"), "", () => { try { Process.Start("compmgmt.msc"); } catch (Exception ex) { App.Log(ex); } }));
            }
            m.Items.Add(new Separator());
            m.Items.Add(Ui.MI(L.T("Властивості"), "", () => Shell.Properties(target)));
            Ui.OpenAtMouse(m, this);
        }

        void EmptyBin()
        {
            // Windows asks for confirmation itself.
            try { SHEmptyRecycleBin(Hwnd, null, 0); } catch (Exception ex) { App.Log(ex); }
            RefreshBin();
        }

        void RefreshBin()
        {
            int state = BinCount() > 0 ? 1 : 0;
            if (state == binState) return;
            binState = state;
            // The shell's own picture of the bin comes from its icon cache and can lag behind (a full bin shown
            // after emptying), so the exact icon Windows uses for this state is loaded from the registry.
            var img = BinIcon(state == 1, Px);
            if (img != null) binImage.Source = img;
            else IconLoader.Load(binImage, RecycleBin, true, new DateTime(2000 + state, 1, 1), Px, token);
        }

        /// <summary>The "empty" / "full" icon from the bin's DefaultIcon setting (user override first).</summary>
        static System.Windows.Media.Imaging.BitmapSource BinIcon(bool full, int px)
        {
            string spec = null;
            foreach (var keyPath in new[] {
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\DefaultIcon",
                @"Software\Classes\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\DefaultIcon" })
            {
                foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
                {
                    try { using (var k = hive.OpenSubKey(keyPath)) if (k != null) spec = k.GetValue(full ? "Full" : "Empty") as string; }
                    catch { }
                    if (!string.IsNullOrEmpty(spec)) break;
                }
                if (!string.IsNullOrEmpty(spec)) break;
            }
            if (string.IsNullOrEmpty(spec)) return null;

            string file = spec;
            int index = 0, comma = spec.LastIndexOf(',');
            if (comma > 0 && int.TryParse(spec.Substring(comma + 1).Trim(), out index)) file = spec.Substring(0, comma);
            file = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));

            var icons = new IntPtr[1];
            var ids = new int[1];
            try
            {
                if (PrivateExtractIcons(file, index, px, px, icons, ids, 1, 0) == 0 || icons[0] == IntPtr.Zero) return null;
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch (Exception ex) { App.Log(ex); return null; }
            finally { if (icons[0] != IntPtr.Zero) DestroyIcon(icons[0]); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint n, uint flags);

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        static long BinCount()
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
            try { return SHQueryRecycleBin(null, ref info) == 0 ? info.i64NumItems : 0; }
            catch { return 0; }
        }

        [StructLayout(LayoutKind.Sequential)] // 64-bit layout: 8-byte aligned, 24 bytes
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string rootPath, ref SHQUERYRBINFO info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string rootPath, uint flags);
    }
}
