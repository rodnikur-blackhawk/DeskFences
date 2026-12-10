using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using FORMATETC = System.Runtime.InteropServices.ComTypes.FORMATETC;
using STGMEDIUM = System.Runtime.InteropServices.ComTypes.STGMEDIUM;

namespace DeskFences
{
    /// <summary>
    /// Standard Windows drag & drop visuals, as in File Explorer: the translucent picture of the dragged icons
    /// that follows the mouse (with the number of items) and the hint under it ("Move to …").
    /// Sources use the shell's own data object + IDragSourceHelper; our drop targets use IDropTargetHelper,
    /// so the picture also shows when files are dragged in from Explorer.
    /// </summary>
    internal static class DragKit
    {
        /// <summary>Screen point (DIP) where a drag that started on the desktop layer began (in-process drags only).</summary>
        public static Point? LayerStart;

        // ------------------------------------------------------------------ source
        public static void DoDrag(Window source, string[] paths, IList<ImageSource> icons, double scale)
        {
            object com = null;
            try { com = CreateShellDataObject(paths); } catch (Exception ex) { App.Log(ex); }
            DataObject data = com != null ? new DataObject(com) : new DataObject(DataFormats.FileDrop, paths);
            if (com != null)
            {
                try
                {
                    var helper = (IDragSourceHelper2)new DragDropHelper();
                    helper.SetFlags(1 /*DSH_ALLOWDROPDESCRIPTION*/);
                    var img = MakeImage(icons, paths.Length, scale);
                    if (img.hbmpDragImage != IntPtr.Zero && helper.InitializeFromBitmap(ref img, (ComDataObject)com) != 0)
                        DeleteObject(img.hbmpDragImage); // on success the helper owns the bitmap
                }
                catch (Exception ex) { App.Log(ex); }
            }
            try { DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
            finally
            {
                // A drop on Explorer or a cancelled drag can bypass our WPF Drop event. Always release
                // the shell's target helper so its last drag image/description cannot linger on screen.
                if (entered != null)
                {
                    try { if (TargetHelper != null) TargetHelper.DragLeave(); } catch { }
                    entered = null;
                    lastDescription = null;
                }
            }
        }

        /// <summary>The same data object Explorer makes for files: file list, shell item list, names…</summary>
        static object CreateShellDataObject(string[] paths)
        {
            // The shell data object needs the items' parent folder and their child IDs; without a parent it comes
            // out empty (only the drag picture, no file list), so nothing would accept the drop.
            string parent = System.IO.Path.GetDirectoryName(paths[0].TrimEnd('\\'));
            if (parent == null || paths.Any(p => !string.Equals(System.IO.Path.GetDirectoryName(p.TrimEnd('\\')), parent, StringComparison.OrdinalIgnoreCase)))
                return null; // items from several folders: the plain file list below
            var pidls = new List<IntPtr>();
            IntPtr folder = IntPtr.Zero;
            try
            {
                uint attrs;
                if (SHParseDisplayName(parent, IntPtr.Zero, out folder, 0, out attrs) != 0 || folder == IntPtr.Zero) return null;
                foreach (var p in paths)
                {
                    IntPtr pidl;
                    if (SHParseDisplayName(p, IntPtr.Zero, out pidl, 0, out attrs) != 0 || pidl == IntPtr.Zero) return null;
                    pidls.Add(pidl);
                }
                var children = pidls.Select(ILFindLastID).ToArray();
                Guid iid = typeof(ComDataObject).GUID;
                object obj;
                int hr = SHCreateDataObject(folder, (uint)children.Length, children, null, ref iid, out obj);
                if (hr != 0 || obj == null) return null;
                var fe = new FORMATETC { cfFormat = 15 /*CF_HDROP*/, dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL };
                return ((ComDataObject)obj).QueryGetData(ref fe) == 0 ? obj : null;
            }
            finally
            {
                foreach (var p in pidls) ILFree(p);
                if (folder != IntPtr.Zero) ILFree(folder);
            }
        }

        /// <summary>Up to three icons fanned out, plus a count badge for several items, like Explorer draws.</summary>
        static SHDRAGIMAGE MakeImage(IList<ImageSource> icons, int count, double scale)
        {
            const double size = 96, icon = 64;
            var root = new Grid { Width = size, Height = size };
            var shown = icons.Where(i => i != null).Take(3).ToList();
            for (int i = shown.Count - 1; i >= 0; i--)
            {
                root.Children.Add(new Image
                {
                    Source = shown[i], Width = icon, Height = icon, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(16 + i * 6, 16 + i * 6, 0, 0)
                });
            }
            if (count > 1)
            {
                var badge = new Border
                {
                    MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(12), Padding = new Thickness(6, 0, 6, 0),
                    Background = App.Instance.AccentBrush, BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 4, 0),
                    Child = new TextBlock
                    {
                        Text = count > 999 ? "999+" : count.ToString(), Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
                        FontFamily = App.Instance.UiFont, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    },
                    Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.4 }
                };
                root.Children.Add(badge);
            }
            root.Measure(new Size(size, size));
            root.Arrange(new Rect(0, 0, size, size));
            root.UpdateLayout();

            int px = (int)Math.Round(size * scale);
            var rtb = new RenderTargetBitmap(px, px, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(root);
            var pixels = new byte[px * px * 4];
            rtb.CopyPixels(pixels, px * 4, 0);

            var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)), biWidth = px, biHeight = -px, biPlanes = 1, biBitCount = 32 };
            IntPtr bits;
            IntPtr hbm = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (hbm != IntPtr.Zero) Marshal.Copy(pixels, 0, bits, pixels.Length); // premultiplied BGRA, top-down

            return new SHDRAGIMAGE
            {
                sizeDragImage = new SIZE { cx = px, cy = px },
                ptOffset = new POINT { x = (int)Math.Round(48 * scale), y = (int)Math.Round(56 * scale) }, // cursor under the icon's middle
                hbmpDragImage = hbm,
                crColorKey = 0xFFFFFFFF // CLR_NONE: the alpha channel is used
            };
        }

        // ------------------------------------------------------------------ targets
        static IDropTargetHelper targetHelper;
        static Window entered;
        static string lastDescription;

        static IDropTargetHelper TargetHelper
        {
            get
            {
                if (targetHelper == null) { try { targetHelper = (IDropTargetHelper)new DragDropHelper(); } catch { } }
                return targetHelper;
            }
        }

        static POINT CursorPx() { Native.POINT p; Native.GetCursorPos(out p); return new POINT { x = p.X, y = p.Y }; }

        /// <summary>
        /// Call from DragEnter / DragOver after e.Effects is decided. <paramref name="message"/> uses %1 for
        /// <paramref name="insert"/> (shown highlighted), e.g. "Перемістити в %1" + section title.
        /// </summary>
        public static void Over(Window w, DragEventArgs e, string message, string insert)
        {
            var com = e.Data as ComDataObject;
            var h = TargetHelper;
            if (com == null || h == null) return;
            var pt = CursorPx();
            try
            {
                if (entered != w)
                {
                    if (entered != null) h.DragLeave();
                    h.DragEnter(new WindowInteropHelper(w).Handle, com, ref pt, (int)e.Effects);
                    entered = w;
                    lastDescription = null;
                }
                SetDescription(com, e.Effects, message, insert);
                h.DragOver(ref pt, (int)e.Effects);
            }
            catch { }
        }

        /// <summary>Call from DragLeave; WPF also raises it when moving between child elements, so it checks the window.</summary>
        public static void Leave(Window w, DragEventArgs e, bool checkWindow = true)
        {
            if (entered != w) return;
            Native.POINT p;
            Native.GetCursorPos(out p);
            var hwnd = new WindowInteropHelper(w).Handle;
            RECT r;
            if (checkWindow && GetWindowRect(hwnd, out r) && p.X >= r.left && p.X < r.right && p.Y >= r.top && p.Y < r.bottom) return; // still inside
            try
            {
                var com = e.Data as ComDataObject;
                if (com != null) SetDescription(com, DragDropEffects.None, null, null);
                TargetHelper.DragLeave();
                entered = null;
                lastDescription = null;
            }
            catch { /* Keep the target state so the source's DoDragDrop finally can retry cleanup. */ }
        }

        /// <summary>True while the mouse is inside the window's rectangle.</summary>
        public static bool CursorInside(Window w)
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            RECT r;
            return GetWindowRect(new WindowInteropHelper(w).Handle, out r) && p.X >= r.left && p.X < r.right && p.Y >= r.top && p.Y < r.bottom;
        }

        public static void Drop(Window w, DragEventArgs e)
        {
            var com = e.Data as ComDataObject;
            var h = TargetHelper;
            if (com == null || h == null || entered == null) { entered = null; return; }
            var pt = CursorPx();
            try { h.Drop(com, ref pt, (int)e.Effects); }
            catch { try { h.DragLeave(); } catch { } }
            entered = null;
            lastDescription = null;
        }

        static void SetDescription(ComDataObject com, DragDropEffects effect, string message, string insert)
        {
            int type;
            if (message == null || effect == DragDropEffects.None) { type = -1; message = ""; insert = ""; } // DROPIMAGE_INVALID: default look
            else if ((effect & DragDropEffects.Move) != 0) type = 2;  // DROPIMAGE_MOVE
            else if ((effect & DragDropEffects.Copy) != 0) type = 1;  // DROPIMAGE_COPY
            else type = 4;                                              // DROPIMAGE_LINK
            string key = type + "|" + message + "|" + insert;
            if (key == lastDescription) return;
            lastDescription = key;

            const int max = 260;
            int bytes = 4 + max * 2 * 2;
            IntPtr hg = Marshal.AllocHGlobal(bytes);
            var zero = new byte[bytes];
            Marshal.Copy(zero, 0, hg, bytes);
            Marshal.WriteInt32(hg, type);
            WriteString(hg + 4, message, max);
            WriteString(hg + 4 + max * 2, insert ?? "", max);
            var fe = new FORMATETC { cfFormat = (short)RegisterClipboardFormat("DropDescription"), dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL };
            var sm = new STGMEDIUM { tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL, unionmember = hg };
            try { com.SetData(ref fe, ref sm, true); }
            catch { Marshal.FreeHGlobal(hg); }
        }

        static void WriteString(IntPtr at, string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return;
            var chars = s.Length >= max ? s.Substring(0, max - 1).ToCharArray() : s.ToCharArray();
            Marshal.Copy(chars, 0, at, chars.Length);
        }

        // ------------------------------------------------------------------ interop
        [ComImport, Guid("4657278A-411B-11D2-839A-00C04FD918D0")]
        class DragDropHelper { }

        [ComImport, Guid("83E07D0D-0C5F-4163-BF1A-60B274051E40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDragSourceHelper2
        {
            [PreserveSig] int InitializeFromBitmap(ref SHDRAGIMAGE img, ComDataObject data);
            [PreserveSig] int InitializeFromWindow(IntPtr hwnd, ref POINT pt, ComDataObject data);
            [PreserveSig] int SetFlags(int flags);
        }

        [ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDropTargetHelper
        {
            [PreserveSig] int DragEnter(IntPtr hwnd, ComDataObject data, ref POINT pt, int effect);
            [PreserveSig] int DragLeave();
            [PreserveSig] int DragOver(ref POINT pt, int effect);
            [PreserveSig] int Drop(ComDataObject data, ref POINT pt, int effect);
            [PreserveSig] int Show(bool show);
        }

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct SHDRAGIMAGE { public SIZE sizeDragImage; public POINT ptOffset; public IntPtr hbmpDragImage; public uint crColorKey; }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

        [DllImport("shell32.dll")]
        static extern int SHCreateDataObject(IntPtr pidlFolder, uint cidl, IntPtr[] apidl, [MarshalAs(UnmanagedType.Interface)] object inner, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);

        [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll")] static extern IntPtr ILFindLastID(IntPtr pidl);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    }
}
