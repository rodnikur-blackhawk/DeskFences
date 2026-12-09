using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace DeskFences
{
    /// <summary>
    /// The real Windows desktop icons stay visible and fully native (selection, menus, New ▸ Folder, drag…).
    /// Icons that a section shows are only tucked away off-screen through Explorer's own IFolderView, and put
    /// back when they leave the section, when the sections are hidden, or when DeskFences exits.
    /// </summary>
    internal static class ExplorerIcons
    {
        const int Away = -3000;          // listview coordinates left/above every monitor
        static IFolderView view;

        /// <summary>Spots chosen for items that are about to appear (dropped on the desktop, taken out of a section).</summary>
        static readonly Dictionary<string, PendingSpot> pending = new Dictionary<string, PendingSpot>(StringComparer.OrdinalIgnoreCase);

        struct PendingSpot { public POINT Pt; public DateTime Until; }

        /// <summary>Icons seen at the last sync (null before the first one): anything else is new.</summary>
        static HashSet<string> known;

        /// <summary>Brings the view in line: <paramref name="tuck"/> decides which items belong off-screen.</summary>
        public static void Sync(AppConfig cfg, Func<string, bool> tuck, IList<Rect> avoid)
        {
            var items = Read();
            if (items == null) return;
            var saved = cfg.Tucked;
            bool changed = false;
            var moves = new List<KeyValuePair<IntPtr, POINT>>();
            try
            {
                var occupied = new List<POINT>(items.Where(i => i.Pt.X > Away / 2 && !tuck(i.Path)).Select(i => i.Pt));
                POINT spacing = Spacing();
                foreach (var it in items)
                {
                    bool away = it.Pt.X <= Away / 2;
                    if (tuck(it.Path))
                    {
                        if (away) continue;
                        saved.RemoveAll(t => Shell.PathEq(t.Path, it.Path));
                        saved.Add(new LooseItem { Path = it.Path, X = it.Pt.X, Y = it.Pt.Y });
                        moves.Add(new KeyValuePair<IntPtr, POINT>(it.Pidl, new POINT { X = Away, Y = Away }));
                        changed = true;
                        continue;
                    }
                    PendingSpot ps;
                    bool hasPending = pending.TryGetValue(it.Path, out ps) && ps.Until > DateTime.Now;
                    // A new icon (a file saved or copied to the desktop, icons given back by a deleted section…)
                    // that Explorer put behind a section or the clock moves to the first spot nothing covers.
                    bool hiddenNew = !away && !hasPending && known != null && !known.Contains(it.Path) && Covered(it.Pt, spacing, avoid);
                    if (!away && !hasPending && !hiddenNew) continue;
                    POINT target;
                    var old = saved.FirstOrDefault(t => Shell.PathEq(t.Path, it.Path));
                    if (hiddenNew) { occupied.RemoveAll(o => o.X == it.Pt.X && o.Y == it.Pt.Y); target = NearestFree(it.Pt, occupied, spacing, avoid); }
                    else if (hasPending) target = ps.Pt;
                    else if (old != null && Free(new POINT { X = (int)old.X, Y = (int)old.Y }, occupied, spacing, avoid)) target = new POINT { X = (int)old.X, Y = (int)old.Y };
                    else target = FirstFree(occupied, spacing, avoid);
                    pending.Remove(it.Path);
                    if (old != null) { saved.Remove(old); changed = true; }
                    occupied.Add(target);
                    moves.Add(new KeyValuePair<IntPtr, POINT>(it.Pidl, target));
                }
                foreach (var k in pending.Where(p => p.Value.Until <= DateTime.Now).Select(p => p.Key).ToList()) pending.Remove(k);
                if (moves.Count > 0 && !AutoArrange()) Position(moves);
                known = new HashSet<string>(items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) { view = null; App.Log(ex); }
            finally { foreach (var it in items) CoTaskMemFree(it.Pidl); }
            if (changed) App.Current.Dispatcher.BeginInvoke(new Action(() => ((App)App.Current).SaveSoon()));
        }

        /// <summary>Puts items at a screen point (DIP), one under another, as soon as Explorer shows them.</summary>
        public static void PlaceAt(IList<string> paths, Point? screenDip, double scale)
        {
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            POINT spacing = Spacing();
            if (spacing.X <= 0) spacing = new POINT { X = (int)(76 * scale), Y = (int)(100 * scale) };
            int i = 0;
            foreach (var p in paths)
            {
                var ps = new PendingSpot { Until = DateTime.Now.AddSeconds(15) };
                if (screenDip.HasValue)
                {
                    ps.Pt.X = (int)(screenDip.Value.X * scale) - vs.Left - spacing.X / 2;
                    ps.Pt.Y = (int)(screenDip.Value.Y * scale) - vs.Top - spacing.Y / 3 + i * spacing.Y;
                    pending[p] = ps;
                }
                else pending.Remove(p); // first free cell
                i++;
            }
        }

        /// <summary>Puts an item with its top-left corner at a screen point (DIP).</summary>
        public static void PlaceTopLeft(string path, Point dip, double scale)
        {
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            var ps = new PendingSpot { Until = DateTime.Now.AddSeconds(15) };
            ps.Pt.X = (int)(dip.X * scale) - vs.Left;
            ps.Pt.Y = (int)(dip.Y * scale) - vs.Top;
            pending[path] = ps;
        }

        /// <summary>Top-left corners (screen DIP) of the icons Explorer shows on screen now.</summary>
        public static Dictionary<string, Point> ScreenPositions(double scale)
        {
            var res = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            var items = Read();
            if (items == null) return res;
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            foreach (var it in items)
            {
                if (it.Pt.X > Away / 2) res[it.Path] = new Point((it.Pt.X + vs.Left) / scale, (it.Pt.Y + vs.Top) / scale);
                CoTaskMemFree(it.Pidl);
            }
            return res;
        }

        /// <summary>Everything back where it was before DeskFences tucked it away.</summary>
        public static void RestoreAll(AppConfig cfg)
        {
            Sync(cfg, p => false, new List<Rect>());
        }

        // ------------------------------------------------------------------ grid
        static bool Free(POINT p, List<POINT> occupied, POINT sp, IList<Rect> avoid)
        {
            int w = Math.Max(sp.X, 40), h = Math.Max(sp.Y, 40);
            if (occupied.Any(o => Math.Abs(o.X - p.X) < w * 0.6 && Math.Abs(o.Y - p.Y) < h * 0.6)) return false;
            var r = new Rect(p.X, p.Y, w, h);
            if (avoid.Any(a => a.IntersectsWith(r))) return false;
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            var abs = new System.Drawing.Rectangle(p.X + vs.Left, p.Y + vs.Top, w, h);
            return System.Windows.Forms.Screen.AllScreens.Any(s => s.WorkingArea.Contains(abs));
        }

        /// <summary>Is the icon cell (mostly) under one of the widgets?</summary>
        static bool Covered(POINT p, POINT sp, IList<Rect> avoid)
        {
            int w = Math.Max(sp.X, 40), h = Math.Max(sp.Y, 40);
            var r = new Rect(p.X + w * 0.2, p.Y + h * 0.1, w * 0.6, h * 0.6); // the icon itself, not the whole cell
            return avoid.Any(a => a.IntersectsWith(r));
        }

        /// <summary>With "Auto arrange icons" on, Windows places everything itself.</summary>
        static bool AutoArrange()
        {
            try { var fv = View(); return fv != null && fv.GetAutoArrange() == 0; }
            catch { return false; }
        }

        /// <summary>The free grid spot closest to where Explorer put the icon (on any screen).</summary>
        static POINT NearestFree(POINT from, List<POINT> occupied, POINT sp, IList<Rect> avoid)
        {
            int w = Math.Max(sp.X, 40), h = Math.Max(sp.Y, 40);
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            POINT best = new POINT();
            double bestD = double.MaxValue;
            foreach (var sc in System.Windows.Forms.Screen.AllScreens)
            {
                var wa = sc.WorkingArea;
                // Explorer put the icon on its own grid: the candidates follow the same grid, so "Align icons to
                // grid" leaves them exactly where they are put.
                int x0 = GridStart(from.X, wa.Left - vs.Left, w), y0 = GridStart(from.Y, wa.Top - vs.Top, h);
                for (int x = x0; x + w <= wa.Right - vs.Left; x += w)
                    for (int y = y0; y + h <= wa.Bottom - vs.Top; y += h)
                    {
                        double dx = x - from.X, dy = y - from.Y, d = dx * dx + dy * dy;
                        if (d >= bestD) continue;
                        var p = new POINT { X = x, Y = y };
                        if (Free(p, occupied, sp, avoid)) { best = p; bestD = d; }
                    }
            }
            return bestD < double.MaxValue ? best : FirstFree(occupied, sp, avoid);
        }

        /// <summary>The first grid line (through <paramref name="on"/>, step <paramref name="step"/>) at or after <paramref name="min"/>.</summary>
        static int GridStart(int on, int min, int step)
        {
            int k = (int)Math.Floor((on - min) / (double)step);
            int v = on - k * step;
            return v < min ? v + step : v;
        }

        /// <summary>Column by column from the top-left of the main screen, like Windows.</summary>
        static POINT FirstFree(List<POINT> occupied, POINT sp, IList<Rect> avoid)
        {
            int w = Math.Max(sp.X, 40), h = Math.Max(sp.Y, 40);
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            int x0 = wa.Left - vs.Left + 2, y0 = wa.Top - vs.Top + 2;
            for (int x = x0; x + w <= wa.Right - vs.Left; x += w)
                for (int y = y0; y + h <= wa.Bottom - vs.Top; y += h)
                {
                    var p = new POINT { X = x, Y = y };
                    if (Free(p, occupied, sp, avoid)) return p;
                }
            return new POINT { X = x0, Y = y0 };
        }

        /// <summary>Screen rectangles (physical pixels) of windows, in listview coordinates.</summary>
        public static Rect ToView(Rect dip, double scale)
        {
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            return new Rect(dip.X * scale - vs.Left, dip.Y * scale - vs.Top, dip.Width * scale, dip.Height * scale);
        }

        // ------------------------------------------------------------------ Explorer's desktop view
        struct Item { public IntPtr Pidl; public string Path; public POINT Pt; }

        static List<Item> Read()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var result = new List<Item>();
                try
                {
                    var fv = View();
                    if (fv == null) return null;
                    int n;
                    if (fv.ItemCount(2 /*SVGIO_ALLVIEW*/, out n) != 0) throw new COMException("ItemCount");
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr pidl;
                        if (fv.Item(i, out pidl) != 0 || pidl == IntPtr.Zero) continue;
                        var it = new Item { Pidl = pidl, Path = Name(pidl) };
                        fv.GetItemPosition(pidl, out it.Pt);
                        if (it.Path == null) { CoTaskMemFree(pidl); continue; }
                        result.Add(it);
                    }
                    return result;
                }
                catch (Exception)
                {
                    foreach (var it in result) CoTaskMemFree(it.Pidl);
                    view = null; // Explorer restarted: ask again
                }
            }
            return null;
        }

        static POINT Spacing()
        {
            try { var fv = View(); POINT p = new POINT(); if (fv != null) fv.GetSpacing(ref p); return p; }
            catch { view = null; return new POINT(); }
        }

        static void Position(List<KeyValuePair<IntPtr, POINT>> moves)
        {
            var fv = View();
            if (fv == null) return;
            int n = moves.Count;
            IntPtr a = Marshal.AllocHGlobal(IntPtr.Size * n), b = Marshal.AllocHGlobal(8 * n);
            try
            {
                for (int i = 0; i < n; i++)
                {
                    Marshal.WriteIntPtr(a, i * IntPtr.Size, moves[i].Key);
                    Marshal.WriteInt32(b, i * 8, moves[i].Value.X);
                    Marshal.WriteInt32(b, i * 8 + 4, moves[i].Value.Y);
                }
                fv.SelectAndPositionItems((uint)n, a, b, 0x80 /*SVSI_POSITIONITEM*/);
            }
            finally { Marshal.FreeHGlobal(a); Marshal.FreeHGlobal(b); }
        }

        /// <summary>The sections and the desktop are one place to select in, like in Windows: picking icons in a section
        /// drops the selection of the icons lying on the desktop.</summary>
        public static void DeselectDesktop()
        {
            try
            {
                var fv = View();
                if (fv == null) return;
                int n;
                if (fv.ItemCount(0x0001 /*SVGIO_SELECTION*/, out n) != 0 || n == 0) return;
                fv.SelectItem(0, 0x4 /*SVSI_DESELECTOTHERS, item 0 itself: SVSI_DESELECT*/);
            }
            catch { view = null; }
        }

        static IFolderView View()
        {
            if (view != null) return view;
            var t = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")); // ShellWindows
            var sw = (IShellWindows)Activator.CreateInstance(t);
            object loc = 0x0000 /*CSIDL_DESKTOP*/, root = null;
            int hwnd;
            object disp = sw.FindWindowSW(ref loc, ref root, 8 /*SWC_DESKTOP*/, out hwnd, 1 /*SWFO_NEEDDISPATCH*/);
            var sp = disp as IServiceProvider;
            if (sp == null) return null;
            Guid sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = typeof(IShellBrowser).GUID;
            IntPtr p;
            if (sp.QueryService(ref sid, ref iid, out p) != 0 || p == IntPtr.Zero) return null;
            var sb = (IShellBrowser)Marshal.GetObjectForIUnknown(p);
            Marshal.Release(p);
            object v;
            if (sb.QueryActiveShellView(out v) != 0) return null;
            view = v as IFolderView;
            return view;
        }

        static string Name(IntPtr pidl)
        {
            IntPtr s;
            if (SHGetNameFromIDList(pidl, 0x80028000 /*SIGDN_DESKTOPABSOLUTEPARSING*/, out s) != 0) return null;
            try { return Marshal.PtrToStringUni(s); }
            finally { CoTaskMemFree(s); }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        interface IShellWindows
        {
            int Count { get; }
            [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
            [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
            void Register(); void RegisterPending(); void Revoke(); void OnNavigate(); void OnActivated();
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int phwnd, int swfwOptions);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IServiceProvider { [PreserveSig] int QueryService(ref Guid sid, ref Guid iid, out IntPtr ppv); }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellBrowser
        {
            void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB();
            void SetStatusTextSB(); void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject();
            void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
            [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object ppshv);
        }

        [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFolderView
        {
            void GetCurrentViewMode(); void SetCurrentViewMode(); void GetFolder();
            [PreserveSig] int Item(int i, out IntPtr pidl);
            [PreserveSig] int ItemCount(uint flags, out int n);
            void Items(); void GetSelectionMarkedItem(); void GetFocusedItem();
            [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT pt);
            [PreserveSig] int GetSpacing(ref POINT pt);
            void GetDefaultSpacing();
            [PreserveSig] int GetAutoArrange();
            [PreserveSig] int SelectItem(int i, uint flags);
            [PreserveSig] int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint flags);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);

        [DllImport("ole32.dll")]
        static extern void CoTaskMemFree(IntPtr p);
    }
}
