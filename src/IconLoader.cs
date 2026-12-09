using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskFences
{
    /// <summary>
    /// Loads shell icons / thumbnails on a background STA thread with a shared cache. Icons are also kept on disk
    /// (%LOCALAPPDATA%\DeskFences\IconCache), so right after the PC starts the sections show their icons at once
    /// instead of waiting for the shell; each one is then checked against the shell in the background.
    /// </summary>
    internal static class IconLoader
    {
        public sealed class Token { public volatile bool Cancelled; }

        sealed class Req { public string Key; public string Path; public int Px; public Token Tok; public Image Target; public bool Refresh; }

        static readonly object sync = new object();
        static readonly Dictionary<string, BitmapSource> cache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> refreshed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly BlockingCollection<Req> queue = new BlockingCollection<Req>();
        static Thread worker;

        static readonly string diskDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskFences", "IconCache");

        // Files whose icon depends on the file itself, not just on its extension.
        static readonly HashSet<string> perFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".lnk", ".ico", ".url", ".appref-ms", ".msc", ".cur", ".ani", ".scr", ".cpl", ".dll", ".msi",
            ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".svg", ".psd",
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".pdf"
        };

        static string KeyFor(string path, bool isDir, DateTime modified, int px)
        {
            if (isDir) return "d|" + path + "|" + px;
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext) || perFile.Contains(ext)) return "f|" + path + "|" + modified.Ticks + "|" + px;
            return "e|" + ext + "|" + px;
        }

        public static void Load(Image target, string path, bool isDir, DateTime modified, int px, Token tok)
        {
            string key = KeyFor(path, isDir, modified, px);
            BitmapSource b;
            lock (sync) cache.TryGetValue(key, out b);
            if (b != null) { target.Source = b; return; }
            EnsureWorker();
            b = FromDisk(key);
            if (b != null)
            {
                // Shown at once from the disk cache; the shell confirms it (or brings a newer icon) in the background.
                lock (sync) cache[key] = b;
                target.Source = b;
                bool first;
                lock (sync) first = refreshed.Add(key);
                if (first) queue.Add(new Req { Key = key, Path = path, Px = px, Tok = tok, Target = target, Refresh = true });
                return;
            }
            queue.Add(new Req { Key = key, Path = path, Px = px, Tok = tok, Target = target });
        }

        static void EnsureWorker()
        {
            if (worker != null) return;
            worker = new Thread(Run) { IsBackground = true, Name = "IconLoader" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        static void Run()
        {
            Prune();
            foreach (var r in queue.GetConsumingEnumerable())
            {
                try { Process(r); }
                catch (Exception ex) { App.Log(ex); }
            }
        }

        static void Process(Req r)
        {
            if (r.Refresh)
            {
                var b0 = Native.GetShellImage(r.Path, r.Px);
                if (b0 == null) return;
                if (!ToDisk(r.Key, b0)) return; // unchanged
                lock (sync) cache[r.Key] = b0;
                Deliver(r, b0);
                return;
            }
            if (r.Tok.Cancelled) return;
            BitmapSource b;
            lock (sync) cache.TryGetValue(r.Key, out b);
            if (b == null)
            {
                b = Native.GetShellImage(r.Path, r.Px);
                if (b == null) return;
                lock (sync)
                {
                    if (cache.Count > 4000) cache.Clear();
                    cache[r.Key] = b;
                    refreshed.Add(r.Key);
                }
                ToDisk(r.Key, b);
            }
            Deliver(r, b);
        }

        static void Deliver(Req req, BitmapSource bmp)
        {
            req.Target.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!req.Tok.Cancelled) req.Target.Source = bmp;
            }));
        }

        // ------------------------------------------------------------------ disk cache
        static string DiskPath(string key)
        {
            using (var sha = SHA1.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                return Path.Combine(diskDir, BitConverter.ToString(h).Replace("-", "") + ".png");
            }
        }

        static BitmapSource FromDisk(string key)
        {
            try
            {
                string p = DiskPath(key);
                if (!File.Exists(p)) return null;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.StreamSource = new MemoryStream(File.ReadAllBytes(p));
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        /// <summary>Writes the icon to the disk cache. True if the file is new or different.</summary>
        static bool ToDisk(string key, BitmapSource b)
        {
            try
            {
                byte[] png;
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(b));
                using (var ms = new MemoryStream()) { enc.Save(ms); png = ms.ToArray(); }
                string p = DiskPath(key);
                if (File.Exists(p))
                {
                    var old = File.ReadAllBytes(p);
                    if (old.Length == png.Length && old.SequenceEqual(png)) { File.SetLastWriteTime(p, DateTime.Now); return false; } // still in use
                }
                Directory.CreateDirectory(diskDir);
                string tmp = p + ".tmp";
                File.WriteAllBytes(tmp, png);
                if (File.Exists(p)) File.Delete(p);
                File.Move(tmp, p);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Icons of files long gone: entries not used for a month are dropped once the cache grows big.</summary>
        static void Prune()
        {
            try
            {
                if (!Directory.Exists(diskDir)) return;
                var files = new DirectoryInfo(diskDir).GetFiles("*.png");
                if (files.Length < 1500) return;
                var old = DateTime.Now.AddDays(-30);
                foreach (var f in files.Where(f => f.LastWriteTime < old)) { try { f.Delete(); } catch { } }
            }
            catch { }
        }
    }
}
