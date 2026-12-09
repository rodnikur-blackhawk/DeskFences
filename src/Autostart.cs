using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace DeskFences
{
    /// <summary>
    /// Start with Windows. Programs in the registry Run key are started by Explorer only after its own startup delay,
    /// so the widgets would show up seconds after the desktop. A Task Scheduler task with a logon trigger starts
    /// DeskFences right at sign-in, at normal priority; the Run key stays only as a fallback if the task cannot be made.
    /// </summary>
    internal static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "DeskFences";
        const string TaskName = "DeskFences";
        const string MarkKey = @"Software\DeskFences";
        const string MarkValue = "AutostartTask";

        static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        public static bool IsOn
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                        if (k != null && k.GetValue(RunValue) != null) return true;
                    using (var k = Registry.CurrentUser.OpenSubKey(MarkKey))
                        return k != null && k.GetValue(MarkValue) is int && (int)k.GetValue(MarkValue) == 1;
                }
                catch { return false; }
            }
        }

        public static void Set(bool on)
        {
            if (on)
            {
                if (CreateTask()) { SetRun(false); SetMark(true); }
                else { SetRun(true); SetMark(false); }
            }
            else
            {
                DeleteTask();
                SetRun(false);
                SetMark(false);
            }
        }

        /// <summary>
        /// At every start (in the background): an autostart that is still a Run entry (set by the installer or by an
        /// older version) becomes a logon task; a task left pointing at another copy of the exe is pointed here.
        /// </summary>
        public static void Upgrade()
        {
            try
            {
                string run = null;
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    if (k != null) run = k.GetValue(RunValue) as string;
                if (run != null)
                {
                    // Only the copy the Run entry starts takes it over (not a test build started by hand).
                    if (run.Trim('"', ' ').Equals(Exe, StringComparison.OrdinalIgnoreCase)) Set(true);
                    return;
                }
            }
            catch (Exception ex) { App.Log(ex); }
        }

        static bool CreateTask()
        {
            string xml = null;
            try
            {
                string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                string esc = SecurityElement.Escape(user), exe = SecurityElement.Escape(Exe), dir = SecurityElement.Escape(Path.GetDirectoryName(Exe));
                var x = new StringBuilder();
                x.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n");
                x.Append("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n");
                x.Append("  <RegistrationInfo><Description>DeskFences: desktop sections, started right at sign-in</Description></RegistrationInfo>\r\n");
                x.Append("  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + esc + "</UserId></LogonTrigger></Triggers>\r\n");
                x.Append("  <Principals><Principal id=\"Author\"><UserId>" + esc + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n");
                x.Append("  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
                x.Append("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>false</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>");
                x.Append("<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>");
                x.Append("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>\r\n"); // normal priority (tasks default to below normal)
                x.Append("  <Actions Context=\"Author\"><Exec><Command>\"" + exe + "\"</Command><Arguments>--autostart</Arguments><WorkingDirectory>" + dir + "</WorkingDirectory></Exec></Actions>\r\n");
                x.Append("</Task>\r\n");
                xml = Path.Combine(Path.GetTempPath(), "DeskFences-task-" + Guid.NewGuid().ToString("N") + ".xml");
                File.WriteAllText(xml, x.ToString(), Encoding.Unicode);
                return Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + xml + "\" /F") == 0;
            }
            catch (Exception ex) { App.Log(ex); return false; }
            finally { try { if (xml != null) File.Delete(xml); } catch { } }
        }

        public static void DeleteTask()
        {
            Schtasks("/Delete /TN \"" + TaskName + "\" /F");
        }

        static int Schtasks(string args)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000)) return -1;
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { App.Log(ex); return -1; }
        }

        static void SetRun(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(RunValue, "\"" + Exe + "\"");
                    else k.DeleteValue(RunValue, false);
                }
            }
            catch (Exception ex) { App.Log(ex); }
        }

        static void SetMark(bool on)
        {
            try
            {
                if (on) using (var k = Registry.CurrentUser.CreateSubKey(MarkKey)) k.SetValue(MarkValue, 1, RegistryValueKind.DWord);
                else using (var k = Registry.CurrentUser.OpenSubKey(MarkKey, true)) if (k != null) k.DeleteValue(MarkValue, false);
            }
            catch (Exception ex) { App.Log(ex); }
        }
    }
}
