using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace TimerShared
{
    /// <summary>
    /// The shutdown timer shared by Shutdown Timer and the DeskFences clock widget (the same file is compiled into
    /// both apps: ShutdownTimer\src\TimerCore.cs = DeskFences\src\TimerCore.cs). There is one timer, kept in
    /// %APPDATA%\ShutdownTimer\timer.txt; every running app re-reads it each second, so a timer started, paused or
    /// cancelled in one app shows in the other at once, and whichever app is running shuts the PC down.
    /// The apps count down themselves (so the timer can pause) and hand over to Windows for the last minute:
    /// shutdown.exe then shows its own warning and closes the apps; Pause / Cancel still stop it (shutdown /a).
    /// </summary>
    internal sealed class TimerCore
    {
        public const int HandOver = 60; // seconds before the end when Windows takes over
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShutdownTimer");
        public static readonly string FilePath = Path.Combine(Dir, "timer.txt");

        long end;        // UTC ticks when the PC shuts down, 0 = no timer running
        double paused;   // seconds left while paused, 0 = not paused
        DateTime stamp = DateTime.MinValue;
        bool armed;      // this app has seen Windows' own countdown scheduled

        /// <summary>Text Windows shows in its shutdown warning.</summary>
        public string Comment = "Shutdown Timer";

        public TimerCore()
        {
            Load(true);
            // Ended while no app was running (the PC was off): nothing to do any more.
            if (Running && new DateTime(end, DateTimeKind.Utc) <= DateTime.UtcNow) { end = 0; Save(); }
        }

        public bool Paused { get { return paused > 0; } }
        public bool Running { get { return end > 0 && !Paused; } }
        public bool Active { get { return Running || Paused; } }

        public TimeSpan Left
        {
            get
            {
                if (Paused) return TimeSpan.FromSeconds(paused);
                if (!Running) return TimeSpan.Zero;
                var l = new DateTime(end, DateTimeKind.Utc) - DateTime.UtcNow;
                return l < TimeSpan.Zero ? TimeSpan.Zero : l;
            }
        }

        /// <summary>Local time of the shutdown (meaningful while running).</summary>
        public DateTime EndLocal { get { return new DateTime(end, DateTimeKind.Utc).ToLocalTime(); } }

        /// <summary>The last minute: Windows' warning is up (or about to be).</summary>
        public bool Final { get { return Running && Left.TotalSeconds <= HandOver; } }

        public void Start(TimeSpan span)
        {
            Load(false);
            Disarm();
            paused = 0;
            end = DateTime.UtcNow.Add(span).Ticks;
            Save();
            Tick();
        }

        public void Pause()
        {
            Load(false);
            if (!Running) return;
            double left = Math.Max(1, Math.Ceiling(Left.TotalSeconds));
            Disarm();
            paused = left;
            end = 0;
            Save();
        }

        public void Resume()
        {
            Load(false);
            if (!Paused) return;
            end = DateTime.UtcNow.AddSeconds(paused).Ticks;
            paused = 0;
            Save();
            Tick();
        }

        public void Cancel()
        {
            Load(false);
            Disarm();
            end = 0;
            paused = 0;
            Save();
        }

        /// <summary>Call every second. Returns true when the timer changed (started / paused / cancelled elsewhere, …).</summary>
        public bool Tick()
        {
            bool changed = Load(false);
            if (!Running) { armed = false; return changed; }
            double left = (new DateTime(end, DateTimeKind.Utc) - DateTime.UtcNow).TotalSeconds;
            if (!armed && left <= HandOver)
            {
                // After sleep the end may be past already: still give the usual warning before switching off.
                int t = (int)Math.Min(HandOver, Math.Max(30, Math.Ceiling(left)));
                int code = Run("/s /t " + t + " /c \"" + Comment.Replace("\"", "'") + "\"");
                if (code == 0) { armed = true; end = DateTime.UtcNow.AddSeconds(t).Ticks; Save(); changed = true; }
                else if (code == 1190) armed = true; // already scheduled: by the other app, or before a restart of this one
            }
            else if (armed && left < -30)
            {
                // Windows did not shut down (someone ran shutdown /a): the timer is over.
                armed = false;
                end = 0;
                Save();
                changed = true;
            }
            return changed;
        }

        /// <summary>Stops Windows' countdown if it may be running (scheduled by this app or by the other one).</summary>
        void Disarm()
        {
            if (armed || (Running && Left.TotalSeconds <= HandOver + 2)) Run("/a");
            armed = false;
        }

        // ------------------------------------------------------------------ file
        /// <summary>Re-reads the file when it changed. Returns true when the timer is different now.</summary>
        bool Load(bool force)
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    bool had = end != 0 || paused != 0;
                    end = 0; paused = 0; stamp = DateTime.MinValue;
                    return had;
                }
                var t = File.GetLastWriteTimeUtc(FilePath);
                if (!force && t == stamp) return false;
                long e = 0;
                double p = 0;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i < 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    if (k == "end") long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out e);
                    else if (k == "paused") double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out p);
                }
                stamp = t;
                bool changed = e != end || p != paused;
                end = Math.Max(0, e);
                paused = Math.Max(0, p);
                return changed;
            }
            catch (IOException) { return false; }               // the other app is writing it: next second
            catch (UnauthorizedAccessException) { return false; }
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string tmp = FilePath + "." + Process.GetCurrentProcess().Id + ".tmp";
                File.WriteAllText(tmp, "end=" + end.ToString(CultureInfo.InvariantCulture) + "\r\npaused=" + paused.ToString("R", CultureInfo.InvariantCulture) + "\r\n");
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
                stamp = File.GetLastWriteTimeUtc(FilePath);
            }
            catch (Exception) { }
        }

        static int Run(string args)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(5000)) return -1;
                    return p.ExitCode;
                }
            }
            catch (Exception) { return -1; }
        }

        /// <summary>"1:05:09" or "4:09".</summary>
        public static string Format(TimeSpan t)
        {
            int s = (int)Math.Ceiling(t.TotalSeconds);
            int h = s / 3600, m = s / 60 % 60, sec = s % 60;
            return h > 0 ? string.Format("{0}:{1:00}:{2:00}", h, m, sec) : string.Format("{0}:{1:00}", m, sec);
        }
    }
}
