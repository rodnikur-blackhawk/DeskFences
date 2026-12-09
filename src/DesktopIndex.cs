using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;

namespace DeskFences
{
    internal sealed class FsItem
    {
        public string Path, Name, Ext;
        public bool IsDir, Hidden, Selected, Visible = true;
        public DateTime Modified;
        public long Size;
        public Border View;
        public Image Img;
        public TextBlock Label;

        public static FsItem From(FileSystemInfo fsi, bool includeHidden)
        {
            FileAttributes a;
            try { a = fsi.Attributes; } catch { return null; }
            string n = fsi.Name;
            if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || n.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase)) return null;
            bool hidden = (a & (FileAttributes.Hidden | FileAttributes.System)) != 0;
            if (hidden && !includeHidden) return null;
            var it = new FsItem { Path = fsi.FullName, Name = n, Hidden = hidden, IsDir = (a & FileAttributes.Directory) != 0 };
            it.Ext = it.IsDir ? "" : (fsi.Extension ?? "").ToLowerInvariant();
            try { it.Modified = fsi.LastWriteTime; } catch { }
            if (!it.IsDir) { try { it.Size = ((FileInfo)fsi).Length; } catch { } }
            return it;
        }

        public FsItem CopyData()
        {
            return new FsItem { Path = Path, Name = Name, Ext = Ext, IsDir = IsDir, Hidden = Hidden, Modified = Modified, Size = Size };
        }
    }

    /// <summary>
    /// Everything that is on the desktop (user + public desktop) and which section each item belongs to.
    /// </summary>
    internal sealed class DesktopIndex
    {
        public readonly string UserDir;
        public readonly string PublicDir;
        public List<FsItem> Entries = new List<FsItem>();
        /// <summary>*.deskfence files created via "New ▸ DeskFences section" in the desktop menu.</summary>
        public List<string> SectionRequests = new List<string>();
        Dictionary<string, FenceConfig> owners = new Dictionary<string, FenceConfig>(StringComparer.OrdinalIgnoreCase);
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        public event Action RawChanged;

        public static readonly string[] Rules = { "apps", "folders", "docs", "media", "archives", "other" };

        public static string RuleTitle(string rule)
        {
            switch (rule)
            {
                case "apps": return L.T("Програми");
                case "folders": return L.T("Папки");
                case "docs": return L.T("Документи");
                case "media": return L.T("Медіа");
                case "archives": return L.T("Архіви");
                case "other": return L.T("Інше");
                default: return L.T("Новий розділ");
            }
        }

        public static string RuleGlyph(string rule)
        {
            switch (rule)
            {
                case "apps": return "";
                case "folders": return "";
                case "docs": return "";
                case "media": return "";
                case "archives": return "";
                default: return "";
            }
        }

        static readonly HashSet<string> apps = Set(".lnk", ".exe", ".url", ".appref-ms", ".msi", ".bat", ".cmd", ".ps1", ".website");
        static readonly HashSet<string> docs = Set(".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".rtf", ".odt", ".ods", ".odp", ".csv", ".epub", ".djvu", ".xps", ".one", ".json", ".xml", ".log", ".ini");
        static readonly HashSet<string> media = Set(".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".webp", ".heic", ".svg", ".ico", ".tif", ".tiff", ".psd", ".raw",
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac", ".wma");
        static readonly HashSet<string> archives = Set(".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".iso", ".cab", ".img");

        static HashSet<string> Set(params string[] s) { return new HashSet<string>(s, StringComparer.OrdinalIgnoreCase); }

        public static string Category(FsItem e)
        {
            if (e.IsDir) return "folders";
            if (apps.Contains(e.Ext)) return "apps";
            if (docs.Contains(e.Ext)) return "docs";
            if (media.Contains(e.Ext)) return "media";
            if (archives.Contains(e.Ext)) return "archives";
            return "other";
        }

        public DesktopIndex()
        {
            UserDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            PublicDir = Native.PublicDesktop;
        }

        public IEnumerable<string> Dirs
        {
            get
            {
                if (!string.IsNullOrEmpty(UserDir)) yield return UserDir;
                if (!string.IsNullOrEmpty(PublicDir) && !Shell.PathEq(PublicDir, UserDir)) yield return PublicDir;
            }
        }

        public bool IsDesktopItem(string path)
        {
            string parent;
            try { parent = System.IO.Path.GetDirectoryName(path.TrimEnd('\\')); } catch { return false; }
            return Dirs.Any(d => Shell.PathEq(d, parent));
        }

        public void Scan()
        {
            var list = new List<FsItem>();
            SectionRequests = new List<string>();
            foreach (var dir in Dirs)
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var fsi in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        var it = FsItem.From(fsi, false);
                        if (it == null) continue;
                        if (!it.IsDir && it.Ext == ShellIntegration.Extension) { SectionRequests.Add(it.Path); continue; }
                        list.Add(it);
                    }
                }
                catch (Exception ex) { App.Log(ex); }
            }
            Entries = list;
        }

        /// <summary>
        /// Decides where every item is shown: its manual section, the desktop itself (loose), or — only when
        /// <paramref name="useRules"/> (default: the AutoSort setting) — the section whose rule matches it.
        /// Without rules an item with no section and no desktop spot is "unplaced" until it gets a spot.
        /// </summary>
        public void Assign(AppConfig cfg, bool? useRules = null)
        {
            bool rules = useRules ?? cfg.AutoSort;
            var desk = cfg.Fences.Where(f => f.IsDesktop).ToList();
            var map = new Dictionary<string, FenceConfig>(StringComparer.OrdinalIgnoreCase);
            loose = new HashSet<string>(cfg.Loose.Select(l => l.Path), StringComparer.OrdinalIgnoreCase);
            if (desk.Count > 0)
            {
                var manual = new Dictionary<string, FenceConfig>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in desk) foreach (var p in f.Items) manual[p] = f;
                FenceConfig fallback = desk.FirstOrDefault(f => f.Rule == "other")
                    ?? desk.FirstOrDefault(f => string.IsNullOrEmpty(f.Rule))
                    ?? desk[0];
                foreach (var e in Entries)
                {
                    if (loose.Contains(e.Path)) continue; // lives on the desktop itself
                    FenceConfig owner;
                    if (!manual.TryGetValue(e.Path, out owner))
                    {
                        if (!rules) continue; // stays on the desktop
                        string cat = Category(e);
                        owner = desk.FirstOrDefault(f => f.Rule == cat) ?? fallback;
                    }
                    map[e.Path] = owner;
                }
            }
            owners = map;
        }

        public List<FsItem> ItemsFor(FenceConfig f)
        {
            var res = new List<FsItem>();
            foreach (var e in Entries)
            {
                FenceConfig o;
                if (owners.TryGetValue(e.Path, out o) && o == f) res.Add(e.CopyData());
            }
            return res;
        }

        HashSet<string> loose = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Items placed directly on the desktop (outside sections).</summary>
        public List<FsItem> LooseEntries()
        {
            return Entries.Where(e => loose.Contains(e.Path)).Select(e => e.CopyData()).ToList();
        }

        /// <summary>Items that belong neither to a section nor to a desktop spot yet (new files when AutoSort is off).</summary>
        public List<string> Unplaced()
        {
            return Entries.Where(e => !owners.ContainsKey(e.Path) && !loose.Contains(e.Path)).Select(e => e.Path).ToList();
        }

        /// <summary>The current item → section map.</summary>
        public IEnumerable<KeyValuePair<string, FenceConfig>> Owners { get { return owners; } }

        public int CountFor(FenceConfig f)
        {
            return owners.Values.Count(o => o == f);
        }

        public void StartWatching()
        {
            foreach (var dir in Dirs)
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    var w = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes
                    };
                    FileSystemEventHandler h = delegate { var ev = RawChanged; if (ev != null) ev(); };
                    w.Created += h;
                    w.Deleted += h;
                    w.Changed += h;
                    w.Renamed += delegate { var ev = RawChanged; if (ev != null) ev(); };
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch (Exception ex) { App.Log(ex); }
            }
        }
    }
}
