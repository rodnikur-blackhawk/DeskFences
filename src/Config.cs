using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace DeskFences
{
    [DataContract]
    public sealed class FenceConfig
    {
        [DataMember] public string Id;
        [DataMember] public string Title;
        /// <summary>"desktop" — a section of desktop icons; "folder" — a portal to any folder.</summary>
        [DataMember] public string Mode;
        /// <summary>Folder for portal mode.</summary>
        [DataMember] public string Folder;
        /// <summary>Auto-sort rule for desktop mode: apps, folders, docs, media, archives, other or empty.</summary>
        [DataMember] public string Rule;
        /// <summary>Desktop items placed here by hand (full paths).</summary>
        [DataMember] public List<string> Items;
        [DataMember] public double Left;
        [DataMember] public double Top;
        [DataMember] public double Width;
        [DataMember] public double Height;
        [DataMember] public double ExpandedHeight;
        [DataMember] public bool Collapsed;
        [DataMember] public string View;
        [DataMember] public int IconSize;
        [DataMember] public string SortBy;
        [DataMember] public bool SortDesc;
        [DataMember] public bool ShowHidden;
        [DataMember] public bool ShowExtensions;
        [DataMember] public bool Locked;
        /// <summary>Hand-made icon order (SortBy == "custom"), full paths.</summary>
        [DataMember] public List<string> Order;

        public FenceConfig() { Defaults(); }

        [OnDeserializing]
        void OnDeserializing(StreamingContext c) { Defaults(); }

        [OnDeserialized]
        void OnDeserialized(StreamingContext c)
        {
            if (Items == null) Items = new List<string>();
            if (Order == null) Order = new List<string>();
        }

        void Defaults()
        {
            Id = Guid.NewGuid().ToString("N");
            Title = L.T("Новий розділ");
            Mode = "desktop";
            Rule = "";
            Items = new List<string>();
            Order = new List<string>();
            View = "icons";
            IconSize = 48;
            SortBy = "name";
            Width = 360;
            Height = 240;
            ExpandedHeight = 240;
        }

        public bool IsDesktop { get { return Mode != "folder"; } }
    }

    /// <summary>A desktop item that lives on the desktop itself (outside any section).</summary>
    [DataContract]
    public sealed class LooseItem
    {
        [DataMember] public string Path;
        [DataMember] public double X;
        [DataMember] public double Y;
    }

    [DataContract]
    public sealed class AppConfig
    {
        [DataMember] public List<LooseItem> Loose;
        /// <summary>Where Explorer had the icons that sections now show (listview pixels), to put them back.</summary>
        [DataMember] public List<LooseItem> Tucked;
        [DataMember] public int Version;
        [DataMember] public List<FenceConfig> Fences;
        [DataMember] public bool ShowClock;
        [DataMember] public bool ClockPlaced;
        [DataMember] public double ClockLeft;
        [DataMember] public double ClockTop;
        [DataMember] public bool ClockSeconds;
        /// <summary>Old place of the shutdown timer (UTC ticks); now only read once to move it to the shared timer.</summary>
        [DataMember] public long PowerOffAt;
        /// <summary>Old place of a paused shutdown timer (seconds left); see PowerOffAt.</summary>
        [DataMember] public double PowerOffPaused;
        [DataMember] public int TintAlpha;
        [DataMember] public bool Blur;
        [DataMember] public bool HideDesktopIcons;
        [DataMember] public bool DesktopMenu;
        /// <summary>New / unsorted desktop items go to sections by their rules (otherwise they stay on the desktop).</summary>
        [DataMember] public bool AutoSort;
        /// <summary>Recycle Bin and This PC above the clock.</summary>
        [DataMember] public bool ShowSystemIcons;
        /// <summary>"uk", "en" or empty (follow Windows).</summary>
        [DataMember] public string Language;
        /// <summary>"dark", "light" or empty (follow Windows).</summary>
        [DataMember] public string Theme;

        public AppConfig() { Defaults(); }

        [OnDeserializing]
        void OnDeserializing(StreamingContext c) { Defaults(); }

        [OnDeserialized]
        void OnDeserialized(StreamingContext c)
        {
            if (Fences == null) Fences = new List<FenceConfig>();
            if (Loose == null) Loose = new List<LooseItem>();
            if (Tucked == null) Tucked = new List<LooseItem>();
        }

        void Defaults()
        {
            Version = 0; // files without a version are from before AutoSort existed
            Tucked = new List<LooseItem>();
            Loose = new List<LooseItem>();
            Fences = new List<FenceConfig>();
            ShowClock = true;
            TintAlpha = 140;
            Blur = true;
            HideDesktopIcons = false; // the Windows desktop stays fully native; sections only tuck their own icons away
            DesktopMenu = true;
            ShowSystemIcons = true;
            Language = "";
            Theme = "";
        }
    }

    internal static class ConfigStore
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskFences");
        static string FilePath { get { return Path.Combine(Dir, "config.json"); } }

        public static AppConfig Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                var ser = new DataContractJsonSerializer(typeof(AppConfig));
                using (var fs = File.OpenRead(FilePath)) return (AppConfig)ser.ReadObject(fs);
            }
            catch (Exception ex)
            {
                App.Log(ex);
                try { File.Copy(FilePath, Path.Combine(Dir, "config.bad.json"), true); } catch { }
                return null;
            }
        }

        public static void Save(AppConfig cfg)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var ser = new DataContractJsonSerializer(typeof(AppConfig));
                byte[] bytes;
                using (var ms = new MemoryStream())
                {
                    using (var w = JsonReaderWriterFactory.CreateJsonWriter(ms, new UTF8Encoding(false), false, true, "  "))
                    {
                        ser.WriteObject(w, cfg);
                        w.Flush();
                    }
                    bytes = ms.ToArray();
                }
                string tmp = FilePath + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
            }
            catch (Exception ex) { App.Log(ex); }
        }
    }
}
