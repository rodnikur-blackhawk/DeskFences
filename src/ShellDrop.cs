using System;
using System.Runtime.InteropServices;
using System.Windows;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace DeskFences
{
    /// <summary>
    /// The drop target File Explorer itself uses for a folder. Sections hand it whatever is not a plain file list:
    /// apps and shortcuts from Start, links and pictures from a browser, mail attachments, items from This PC… —
    /// they land in the section's folder exactly as if dropped into that folder in Explorer.
    /// </summary>
    internal sealed class ShellDrop
    {
        readonly IDropTarget target;
        public readonly string Folder;

        ShellDrop(IDropTarget t, string folder) { target = t; Folder = folder; }

        public static ShellDrop For(string folder, IntPtr hwnd)
        {
            IntPtr pidl = IntPtr.Zero;
            try
            {
                uint attrs;
                if (string.IsNullOrEmpty(folder) || SHParseDisplayName(folder, IntPtr.Zero, out pidl, 0, out attrs) != 0 || pidl == IntPtr.Zero) return null;
                Guid iidFolder = typeof(IShellFolder).GUID;
                object parentObj;
                IntPtr child;
                if (SHBindToParent(pidl, ref iidFolder, out parentObj, out child) != 0) return null;
                var parent = (IShellFolder)parentObj;
                Guid iidTarget = typeof(IDropTarget).GUID;
                object t;
                if (parent.GetUIObjectOf(hwnd, 1, new[] { child }, ref iidTarget, IntPtr.Zero, out t) != 0 || t == null) return null;
                return new ShellDrop((IDropTarget)t, folder);
            }
            catch (Exception ex) { App.Log(ex); return null; }
            finally { if (pidl != IntPtr.Zero) ILFree(pidl); }
        }

        static POINT Cursor() { Native.POINT p; Native.GetCursorPos(out p); return new POINT { x = p.X, y = p.Y }; }

        public DragDropEffects Enter(ComDataObject data, DragDropKeyStates keys, DragDropEffects allowed)
        {
            int eff = (int)allowed;
            try { if (target.DragEnter(data, (int)keys, Cursor(), ref eff) != 0) eff = 0; }
            catch (Exception ex) { App.Log(ex); eff = 0; }
            return (DragDropEffects)eff & allowed;
        }

        public DragDropEffects Over(DragDropKeyStates keys, DragDropEffects allowed)
        {
            int eff = (int)allowed;
            try { if (target.DragOver((int)keys, Cursor(), ref eff) != 0) eff = 0; }
            catch { eff = 0; }
            return (DragDropEffects)eff & allowed;
        }

        public void Leave() { try { target.DragLeave(); } catch { } }

        public DragDropEffects Drop(ComDataObject data, DragDropKeyStates keys, DragDropEffects allowed)
        {
            int eff = (int)allowed;
            try { if (target.Drop(data, (int)keys, Cursor(), ref eff) != 0) eff = 0; }
            catch (Exception ex) { App.Log(ex); eff = 0; }
            return (DragDropEffects)eff;
        }

        // ------------------------------------------------------------------ interop
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }

        [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDropTarget
        {
            [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] ComDataObject data, int keys, POINT pt, ref int effect);
            [PreserveSig] int DragOver(int keys, POINT pt, ref int effect);
            [PreserveSig] int DragLeave();
            [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] ComDataObject data, int keys, POINT pt, ref int effect);
        }

        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellFolder
        {
            void ParseDisplayName(); void EnumObjects(); void BindToObject(); void BindToStorage(); void CompareIDs();
            void CreateViewObject(); void GetAttributesOf();
            [PreserveSig] int GetUIObjectOf(IntPtr hwnd, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

        [DllImport("shell32.dll")]
        static extern int SHBindToParent(IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv, out IntPtr ppidlLast);

        [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
    }
}
