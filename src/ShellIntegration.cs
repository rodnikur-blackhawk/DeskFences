using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeskFences
{
    /// <summary>
    /// Desktop right-click menu entries (per user, no admin rights):
    ///  • classic menu ("Show more options"): "Новий розділ DeskFences" → DeskFences.exe --new-section
    ///  • Windows 11 menu: "Створити ▸ Розділ DeskFences" — a ShellNew entry that drops an empty *.deskfence
    ///    file on the desktop; DeskFences picks it up, deletes it and creates the section where the user clicked.
    /// </summary>
    internal static class ShellIntegration
    {
        public const string Extension = ".deskfence";
        const string VerbKey = @"Software\Classes\DesktopBackground\Shell\DeskFences.NewSection";
        const string ExtKey = @"Software\Classes\.deskfence";
        const string ProgKey = @"Software\Classes\DeskFences.Section";
        const string NewMenuCacheKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew";

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        static string Exe { get { return Assembly.GetExecutingAssembly().Location; } }

        public static bool IsRegistered
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(VerbKey + @"\command"))
                        return k != null && string.Equals(k.GetValue("") as string, Command, StringComparison.OrdinalIgnoreCase);
                }
                catch { return false; }
            }
        }

        static string Command { get { return "\"" + Exe + "\" --new-section"; } }

        public static void Register()
        {
            try
            {
                // Always (re)written: the names follow the UI language, and Explorer is told to re-read its menus.
                string icon = "\"" + Exe + "\",0";
                using (var k = Registry.CurrentUser.CreateSubKey(VerbKey))
                {
                    k.SetValue("MUIVerb", L.T("Новий розділ DeskFences"));
                    k.SetValue("Icon", icon);
                    using (var c = k.CreateSubKey("command")) c.SetValue("", Command);
                }
                using (var k = Registry.CurrentUser.CreateSubKey(ProgKey))
                {
                    k.SetValue("", L.T("Розділ DeskFences"));
                    using (var i = k.CreateSubKey("DefaultIcon")) i.SetValue("", icon);
                }
                using (var k = Registry.CurrentUser.CreateSubKey(ExtKey))
                {
                    k.SetValue("", "DeskFences.Section");
                    using (var n = k.CreateSubKey("ShellNew")) n.SetValue("NullFile", "");
                }
                RefreshShell();
            }
            catch (Exception ex) { App.Log(ex); }
        }

        public static void Unregister()
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(VerbKey, false);
                Registry.CurrentUser.DeleteSubKeyTree(ExtKey, false);
                Registry.CurrentUser.DeleteSubKeyTree(ProgKey, false);
                RefreshShell();
            }
            catch (Exception ex) { App.Log(ex); }
        }

        static void RefreshShell()
        {
            // Explorer caches the list for "New ▸"; dropping the cache makes it rebuild on next use.
            try { using (var k = Registry.CurrentUser.OpenSubKey(NewMenuCacheKey, true)) if (k != null) k.DeleteValue("Classes", false); } catch { }
            SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
