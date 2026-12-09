using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskFences
{
    internal static class Native
    {
        // ------------------------------------------------------------------ windows
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW = 0x00040000;
        public const int WM_WINDOWPOSCHANGING = 0x0046;
        public const int WM_EXITSIZEMOVE = 0x0232;
        public const uint SWP_NOZORDER = 0x0004;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowLong(IntPtr h, int idx, int val);
        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT p);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr h, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string s);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int pid);

        public static void MakeToolWindow(IntPtr h)
        {
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            SetWindowLong(h, GWL_EXSTYLE, ex);
        }

        // ------------------------------------------------------------------ desktop icons
        public static IntPtr FindDefView()
        {
            IntPtr progman = FindWindow("Progman", null);
            IntPtr dv = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero) return dv;
            IntPtr w = IntPtr.Zero;
            while ((w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
            {
                dv = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero) return dv;
            }
            return IntPtr.Zero;
        }

        public static bool? DesktopIconsVisible()
        {
            IntPtr dv = FindDefView();
            if (dv == IntPtr.Zero) return null;
            IntPtr lv = FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
            if (lv == IntPtr.Zero) return null;
            return IsWindowVisible(lv);
        }

        /// <summary>Same as Desktop → View → Show desktop icons. Explorer remembers it.</summary>
        public static void SetDesktopIconsVisible(bool visible)
        {
            bool? cur = DesktopIconsVisible();
            if (cur.HasValue && cur.Value != visible)
                SendMessage(FindDefView(), 0x0111 /*WM_COMMAND*/, new IntPtr(0x7402), IntPtr.Zero);
            RepairIconList();
        }

        /// <summary>
        /// Gives Explorer's icon list its full size back if it was left shrunk to nothing (an earlier build did that
        /// while the icons were hidden, which also switched off the desktop's own menu and selection).
        /// </summary>
        public static void RepairIconList()
        {
            try
            {
                IntPtr dv = FindDefView();
                if (dv == IntPtr.Zero) return;
                IntPtr lv = FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
                if (lv == IntPtr.Zero) return;
                RECT r, c;
                if (!GetWindowRect(lv, out r) || !GetClientRect(dv, out c)) return;
                bool empty = r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0;
                const uint flags = 0x0002 | 0x0004 | 0x0010; // SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE
                if (empty) SetWindowPos(lv, IntPtr.Zero, 0, 0, c.Right - c.Left, c.Bottom - c.Top, flags);
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr h, out RECT r);

        // ------------------------------------------------------------------ DWM / composition
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int l; public int r; public int t; public int b; }

        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }

        [StructLayout(LayoutKind.Sequential)]
        struct WinCompAttrData { public int Attribute; public IntPtr Data; public int SizeOfData; }

        [DllImport("user32.dll")]
        static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WinCompAttrData data);

        public static void ApplyWindowEffects(IntPtr h, bool blur)
        {
            try
            {
                int v = Ui.Light ? 0 : 1;
                DwmSetWindowAttribute(h, 20, ref v, 4);   // DWMWA_USE_IMMERSIVE_DARK_MODE
                v = 2;
                DwmSetWindowAttribute(h, 33, ref v, 4);   // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
                var m = new MARGINS { l = -1, r = -1, t = -1, b = -1 };
                DwmExtendFrameIntoClientArea(h, ref m);
                string bd = Environment.GetEnvironmentVariable("DESKFENCES_BACKDROP");
                int bdv;
                if (!string.IsNullOrEmpty(bd) && int.TryParse(bd, out bdv)) DwmSetWindowAttribute(h, 38, ref bdv, 4);

                // Blur stays on when the window is inactive (system backdrops do not).
                int state = 3;
                string env = Environment.GetEnvironmentVariable("DESKFENCES_ACCENT");
                if (!string.IsNullOrEmpty(env)) int.TryParse(env, out state);
                var a = new AccentPolicy { AccentState = blur ? state : 0, GradientColor = 0x01000000 };
                int size = Marshal.SizeOf(a);
                IntPtr p = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(a, p, false);
                    var d = new WinCompAttrData { Attribute = 19, Data = p, SizeOfData = size };
                    SetWindowCompositionAttribute(h, ref d);
                }
                finally { Marshal.FreeHGlobal(p); }
            }
            catch (Exception ex) { App.Log(ex); }
        }

        // ------------------------------------------------------------------ shell helpers
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string a, string b);

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        public static string GetKnownFolder(string guid, string fallback)
        {
            try
            {
                IntPtr p;
                if (SHGetKnownFolderPath(new Guid(guid), 0, IntPtr.Zero, out p) == 0)
                {
                    string s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            catch { }
            return fallback;
        }

        public static string PublicDesktop
        {
            get { return GetKnownFolder("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25", Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);

        // ------------------------------------------------------------------ icons / thumbnails
        [StructLayout(LayoutKind.Sequential)]
        struct SIZEI { public int cx; public int cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZEI size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP
        {
            public int bmType;
            public int bmWidth;
            public int bmHeight;
            public int bmWidthBytes;
            public ushort bmPlanes;
            public ushort bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFO
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
            public uint c0, c1, c2, c3;
        }

        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, ref BITMAP bmp);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFO bmi, uint usage);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        /// <summary>
        /// Icon or thumbnail for a file. <paramref name="px"/> is twice the display size (downscaled later for smooth edges).
        /// </summary>
        public static BitmapSource GetShellImage(string path, int px)
        {
            bool opaque;
            var img = FactoryImage(path, px, 0, out opaque);
            if (img != null && !opaque)
            {
                // Apps that ship only small icons come back as a small icon inside a frame instead of being scaled up.
                if (ContentRatio(img) >= 0.62) return img;
                bool o1;
                var small = FactoryImage(path, Math.Max(16, px / 2), 0, out o1);
                if (small != null && !o1 && ContentRatio(small) >= 0.62) return small;
                return ImageListIcon(path) ?? small ?? img;
            }
            if (img != null)
            {
                // No alpha channel: either a real thumbnail (photo, video…) or an old-style icon whose
                // transparency lives in a mask. Thumbnails are fine as they are…
                bool o2;
                var thumb = FactoryImage(path, px, 8 /*THUMBNAILONLY*/, out o2);
                if (thumb != null) return thumb;
            }
            // …legacy icons are taken from the system image list, which applies the mask correctly.
            return ImageListIcon(path) ?? img;
        }

        /// <summary>Share of the canvas taken by the clearly visible part of the image (alpha ≥ 50%).</summary>
        static double ContentRatio(BitmapSource img)
        {
            int w = img.PixelWidth, h = img.PixelHeight;
            var px = new byte[w * h * 4];
            img.CopyPixels(px, w * 4, 0);
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (px[(y * w + x) * 4 + 3] >= 128)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
            if (maxX < 0) return 0;
            return Math.Max(maxX - minX + 1, maxY - minY + 1) / (double)Math.Max(w, h);
        }

        static BitmapSource FactoryImage(string path, int px, int flags, out bool opaque)
        {
            opaque = false;
            object o = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o) != 0 || o == null) return null;
                var f = (IShellItemImageFactory)o;
                var s = new SIZEI { cx = px, cy = px };
                if (f.GetImage(s, flags, out hbm) != 0 || hbm == IntPtr.Zero)
                {
                    if (flags != 0) return null;
                    if (f.GetImage(s, 4 /*ICONONLY*/, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                }
                return HBitmapToSource(hbm, out opaque);
            }
            catch { return null; }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (o != null) Marshal.ReleaseComObject(o);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("shell32.dll")]
        static extern int SHGetImageList(int list, ref Guid riid, out IntPtr ppv);
        [DllImport("comctl32.dll")]
        static extern IntPtr ImageList_GetIcon(IntPtr himl, int i, uint flags);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        static BitmapSource ImageListIcon(string path)
        {
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                var info = new SHFILEINFO();
                if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), 0x4000 /*SYSICONINDEX*/) == IntPtr.Zero) return null;
                Guid iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"); // IImageList
                IntPtr himl;
                if (SHGetImageList(2 /*SHIL_EXTRALARGE, 48 px*/, ref iid, out himl) != 0 || himl == IntPtr.Zero) return null;
                hIcon = ImageList_GetIcon(himl, info.iIcon, 1 /*ILD_TRANSPARENT*/);
                if (hIcon == IntPtr.Zero) return null;
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(hIcon, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
            finally { if (hIcon != IntPtr.Zero) DestroyIcon(hIcon); }
        }

        static BitmapSource HBitmapToSource(IntPtr hbm, out bool opaque)
        {
            opaque = false;
            var bm = new BITMAP();
            if (GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), ref bm) == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0) return null;
            var bi = new BITMAPINFO { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var px = new byte[w * h * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0) == 0) return null; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            bool anyAlpha = false, straight = false;
            for (int i = 3; i < px.Length; i += 4)
            {
                byte a = px[i];
                if (a != 0) anyAlpha = true;
                // A colour channel brighter than alpha is impossible in premultiplied data → the bitmap uses straight alpha.
                if (px[i - 1] > a || px[i - 2] > a || px[i - 3] > a) straight = true;
            }
            if (!anyAlpha) { for (int i = 3; i < px.Length; i += 4) px[i] = 255; straight = false; opaque = true; }
            var src = BitmapSource.Create(w, h, 96, 96, straight ? PixelFormats.Bgra32 : PixelFormats.Pbgra32, null, px, w * 4);
            src.Freeze();
            return src;
        }

        // ------------------------------------------------------------------ folder picker
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogCoClass { }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, out IntPtr ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
        }

        public static string PickFolder(IntPtr owner, string initial, string title)
        {
            IFileDialog dlg = null;
            try
            {
                dlg = (IFileDialog)new FileOpenDialogCoClass();
                uint opts;
                dlg.GetOptions(out opts);
                dlg.SetOptions(opts | 0x20 /*PICKFOLDERS*/ | 0x40 /*FORCEFILESYSTEM*/);
                if (!string.IsNullOrEmpty(title)) dlg.SetTitle(title);
                if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
                {
                    object o;
                    Guid iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out o) == 0 && o != null)
                        dlg.SetFolder((IShellItem)o);
                }
                if (dlg.Show(owner) != 0) return null;
                IShellItem item;
                dlg.GetResult(out item);
                IntPtr p;
                item.GetDisplayName(0x80058000 /*SIGDN_FILESYSPATH*/, out p);
                string s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return s;
            }
            catch (Exception ex) { App.Log(ex); return null; }
            finally { if (dlg != null) Marshal.ReleaseComObject(dlg); }
        }
    }
}
