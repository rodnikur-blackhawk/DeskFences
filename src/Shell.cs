using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace DeskFences
{
    internal static class Shell
    {
        public const uint FO_MOVE = 1, FO_COPY = 2, FO_DELETE = 3, FO_RENAME = 4;
        const ushort FOF_RENAMEONCOLLISION = 0x0008, FOF_ALLOWUNDO = 0x0040, FOF_NOCONFIRMMKDIR = 0x0200;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string lpVerb;
            public string lpFile;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

        static string Quote(string s) { return "\"" + s + "\""; }

        public static bool PathEq(string a, string b)
        {
            if (a == null || b == null) return false;
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        public static void Open(string path)
        {
            try
            {
                var psi = new ProcessStartInfo(path) { UseShellExecute = true };
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
                Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) App.Log(ex); }
            catch (Exception ex) { App.Log(ex); }
        }

        public static void OpenInExplorer(string dir)
        {
            try { Process.Start("explorer.exe", Quote(dir)); } catch (Exception ex) { App.Log(ex); }
        }

        public static void ShowInExplorer(string path)
        {
            try { Process.Start("explorer.exe", "/select," + Quote(path)); } catch (Exception ex) { App.Log(ex); }
        }

        // ------------------------------------------------------------------ shortcut targets
        static readonly System.Collections.Generic.Dictionary<string, Tuple<DateTime, string>> targets =
            new System.Collections.Generic.Dictionary<string, Tuple<DateTime, string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// What a shortcut points to, as Windows shows it: the program / file for a .lnk (null for Store apps and
        /// other targets without a path), the address for an internet shortcut; null for anything else.
        /// </summary>
        public static string LinkTarget(string path, DateTime modified)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (ext != ".lnk" && ext != ".url" && ext != ".website") return null;
            Tuple<DateTime, string> c;
            if (targets.TryGetValue(path, out c) && c.Item1 == modified) return c.Item2;
            string t = null;
            try
            {
                if (ext == ".lnk")
                {
                    var link = (IShellLinkW)new CShellLink();
                    try
                    {
                        ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(path, 0);
                        var sb = new System.Text.StringBuilder(1024);
                        link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                        if (sb.Length > 0) t = Environment.ExpandEnvironmentVariables(sb.ToString());
                    }
                    finally { Marshal.ReleaseComObject(link); }
                }
                else
                {
                    foreach (var line in File.ReadLines(path))
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) { t = line.Substring(4).Trim(); break; }
                }
            }
            catch { t = null; }
            targets[path] = Tuple.Create(modified, t);
            return t;
        }

        /// <summary>The file or folder a shortcut points to, if it is on disk ("Open file location").</summary>
        public static string LinkFileTarget(string path, DateTime modified)
        {
            if (!(Path.GetExtension(path) ?? "").Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
            string t = LinkTarget(path, modified);
            return t != null && (File.Exists(t) || Directory.Exists(t)) ? t : null;
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class CShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int cch, IntPtr fd, int flags);
        }

        public static void OpenWith(string path)
        {
            try { Process.Start("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + path); } catch (Exception ex) { App.Log(ex); }
        }

        public static void Properties(string path)
        {
            var i = new SHELLEXECUTEINFO();
            i.cbSize = Marshal.SizeOf(i);
            i.fMask = 0x0000000C; // SEE_MASK_INVOKEIDLIST
            i.lpVerb = "properties";
            i.lpFile = path;
            i.nShow = 1;
            ShellExecuteEx(ref i);
        }

        /// <summary>Runs a shell copy / move / recycle with the standard Windows progress and conflict dialogs.</summary>
        public static void FileOp(uint func, string[] from, string to) { FileOp(func, from, to, null); }

        /// <summary>Same, then runs <paramref name="after"/> on the same background thread.</summary>
        public static void FileOp(uint func, string[] from, string to, Action after)
        {
            if (from == null || from.Length == 0) { if (after != null) after(); return; }
            var t = new Thread(() =>
            {
                try
                {
                    var op = new SHFILEOPSTRUCT();
                    op.wFunc = func;
                    op.pFrom = string.Join("\0", from) + "\0";
                    op.pTo = to == null ? null : to + "\0";
                    ushort flags = FOF_ALLOWUNDO;
                    if (func != FO_DELETE) flags |= FOF_NOCONFIRMMKDIR;
                    if (func == FO_COPY && from.Any(f => PathEq(Path.GetDirectoryName(f), to))) flags |= FOF_RENAMEONCOLLISION;
                    op.fFlags = flags;
                    SHFileOperation(ref op);
                    if (after != null) after();
                }
                catch (Exception ex) { App.Log(ex); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public static void SetClipboardFiles(string[] paths, bool cut)
        {
            try
            {
                var data = new DataObject();
                var sc = new StringCollection();
                sc.AddRange(paths);
                data.SetFileDropList(sc);
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
                Clipboard.SetDataObject(data, true);
            }
            catch (Exception ex) { App.Log(ex); }
        }

        public static bool ClipboardHasFiles()
        {
            try { return Clipboard.ContainsFileDropList(); } catch { return false; }
        }

        public static string[] GetClipboardFiles(out bool cut)
        {
            cut = false;
            try
            {
                var d = Clipboard.GetDataObject();
                if (d == null || !d.GetDataPresent(DataFormats.FileDrop)) return null;
                var files = d.GetData(DataFormats.FileDrop) as string[];
                var ms = d.GetData("Preferred DropEffect") as MemoryStream;
                if (ms != null)
                {
                    var b = new byte[4];
                    if (ms.Read(b, 0, 4) == 4) cut = (BitConverter.ToInt32(b, 0) & 2) != 0;
                }
                return files;
            }
            catch { return null; }
        }
    }
}
