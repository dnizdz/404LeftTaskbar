// App identity, install/uninstall and automatic updates. Windows APIs and .NET Framework only. C# 5.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using Microsoft.Win32;

[assembly: AssemblyTitle("404LeftTaskbar")]
[assembly: AssemblyProduct("404LeftTaskbar")]
[assembly: AssemblyDescription("Left taskbar and classic Start menu for Windows 11")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion("0.1.1.0")]
[assembly: AssemblyFileVersion("0.1.1.0")]

namespace LeftTaskbar
{
    static class AppInfo
    {
        public const string Name = "404LeftTaskbar";
        public const string Repo = "dnizdz/404LeftTaskbar"; // GitHub repo that hosts releases (updates come only from here)

        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);
        public static readonly string InstallDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
        public static readonly string InstalledExe = Path.Combine(InstallDir, Name + ".exe");

        public static Version Version { get { return Norm(Assembly.GetExecutingAssembly().GetName().Version); } }
        public static string VersionText { get { var v = Version; return v.Major + "." + v.Minor + "." + v.Build; } }
        public static string CurrentExe { get { return Assembly.GetExecutingAssembly().Location; } }

        // Version("0.1.0") and Version("0.1.0.0") compare as different; fill missing parts with 0.
        public static Version Norm(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        }
    }

    static class Installer
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsInstalledCopy()
        {
            return string.Equals(Path.GetFullPath(AppInfo.CurrentExe), Path.GetFullPath(AppInfo.InstalledExe), StringComparison.OrdinalIgnoreCase);
        }

        public static bool AskInstall()
        {
            var r = MessageBox.Show(
                AppInfo.Name + " " + AppInfo.VersionText + "\n\n" +
                "Replaces the Windows taskbar with a taskbar on the left and a classic Start menu.\n\n" +
                "Install it for this Windows user and start it at sign-in?\n\n" +
                "To get the normal taskbar back at any time: right-click an empty part of the bar, then Exit or Uninstall.",
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Information);
            return r == MessageBoxResult.Yes;
        }

        // Copies this exe to %LOCALAPPDATA%\Programs\404LeftTaskbar and starts it at sign-in (HKCU Run).
        public static void Install()
        {
            Directory.CreateDirectory(AppInfo.InstallDir);
            if (!IsInstalledCopy()) File.Copy(AppInfo.CurrentExe, AppInfo.InstalledExe, true);
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue(AppInfo.Name, "\"" + AppInfo.InstalledExe + "\"");
        }

        public static bool ConfirmUninstall()
        {
            var r = MessageBox.Show(
                "Uninstall " + AppInfo.Name + "?\n\nThe Windows taskbar comes back. Your taskbar pins stay in Windows.",
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question);
            return r == MessageBoxResult.Yes;
        }

        // Runs after the bar has closed and the Windows taskbar is restored.
        public static void RemoveAfterExit()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (k != null) k.DeleteValue(AppInfo.Name, false);
            // The running exe cannot delete itself: a hidden cmd waits for this process to end, then removes the folders.
            string cmd = "/c timeout /t 3 /nobreak >nul & rmdir /s /q \"" + AppInfo.InstallDir + "\" & rmdir /s /q \"" + AppInfo.DataDir + "\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false });
        }
    }

    // Automatic updates from GitHub Releases of AppInfo.Repo.
    // A release must carry two assets: 404LeftTaskbar.exe and 404LeftTaskbar.exe.sha256.
    // The exe is downloaded in the background, checked against the SHA-256 file, and installed at the next start
    // (or right away with "Restart to update").
    static class Updater
    {
        static readonly string UpdateDir = Path.Combine(AppInfo.DataDir, "update");
        static readonly string PendingExe = Path.Combine(UpdateDir, AppInfo.Name + ".exe");
        static readonly string PendingVersion = Path.Combine(UpdateDir, "version.txt");
        static readonly object gate = new object();

        public static event Action ReadyChanged;

        // Version downloaded and waiting to be installed, or null.
        public static string ReadyVersion
        {
            get
            {
                try
                {
                    if (!File.Exists(PendingExe) || !File.Exists(PendingVersion)) return null;
                    Version v;
                    if (!Version.TryParse(File.ReadAllText(PendingVersion).Trim(), out v)) return null;
                    return AppInfo.Norm(v) > AppInfo.Version ? v.ToString() : null;
                }
                catch (Exception) { return null; }
            }
        }

        // At start-up, before anything else: remove the previous exe and install a waiting update.
        // Returns true when the updated copy was started and this process should exit.
        public static bool ApplyPendingAtStart()
        {
            try
            {
                string old = AppInfo.InstalledExe + ".old";
                if (File.Exists(old)) File.Delete(old);
            }
            catch (Exception) { } // still in use by the process that just updated; removed next time
            try
            {
                if (!Installer.IsInstalledCopy() || ReadyVersion == null) return false;
                SwapAndLaunch();
                return true;
            }
            catch (Exception ex) { Log.Error(ex); return false; }
        }

        // Replaces the installed exe with the downloaded one and starts it. Windows allows renaming a running exe.
        public static void SwapAndLaunch()
        {
            string cur = AppInfo.InstalledExe, old = cur + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(cur, old);
            File.Move(PendingExe, cur);
            File.Delete(PendingVersion);
            Process.Start(cur);
        }

        public static void StartBackgroundChecks()
        {
            var t = new Thread(delegate ()
            {
                Thread.Sleep(TimeSpan.FromMinutes(1));
                while (true)
                {
                    try { Check(); } catch (Exception ex) { Log.Error(ex); }
                    Thread.Sleep(TimeSpan.FromHours(24));
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Returns a one-line status for the user.
        public static string Check()
        {
            lock (gate)
            {
                if (!Installer.IsInstalledCopy()) return "Updates run only for the installed copy.";
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

                string json;
                try { json = Get("https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest"); }
                catch (WebException ex)
                {
                    var resp = ex.Response as HttpWebResponse;
                    if (resp != null && resp.StatusCode == HttpStatusCode.NotFound) return "No release is published yet.";
                    throw;
                }
                var release = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
                string tag = (string)release["tag_name"];
                Version latest = AppInfo.Norm(Version.Parse(tag.TrimStart('v', 'V')));
                if (latest <= AppInfo.Version) return "You have the latest version (" + AppInfo.VersionText + ").";
                if (ReadyVersion == latest.ToString()) return "Version " + tag + " is downloaded. Use \"Restart to update\".";

                string exeUrl = null, shaUrl = null;
                foreach (object o in (object[])release["assets"])
                {
                    var a = (Dictionary<string, object>)o;
                    string name = (string)a["name"], url = (string)a["browser_download_url"];
                    if (name == AppInfo.Name + ".exe") exeUrl = url;
                    if (name == AppInfo.Name + ".exe.sha256") shaUrl = url;
                }
                string allowed = "https://github.com/" + AppInfo.Repo + "/releases/download/";
                if (exeUrl == null || shaUrl == null || !exeUrl.StartsWith(allowed) || !shaUrl.StartsWith(allowed))
                    return "Release " + tag + " has no valid download.";

                Directory.CreateDirectory(UpdateDir);
                string part = PendingExe + ".part";
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = AppInfo.Name + "-updater";
                    wc.DownloadFile(exeUrl, part);
                }
                string expected = Get(shaUrl).Trim().Split(' ', '\t')[0].ToLowerInvariant();
                string actual = Sha256(part);
                if (expected != actual)
                {
                    File.Delete(part);
                    Log.Error("update " + tag + " failed the SHA-256 check");
                    return "The download of " + tag + " failed its check and was discarded.";
                }
                if (File.Exists(PendingExe)) File.Delete(PendingExe);
                File.Move(part, PendingExe);
                File.WriteAllText(PendingVersion, latest.ToString());
                var h = ReadyChanged;
                if (h != null) h();
                return "Version " + tag + " is downloaded. It installs at the next start, or use \"Restart to update\".";
            }
        }

        static string Get(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = AppInfo.Name + "-updater"; // generic client name, no user details
            req.Accept = "application/vnd.github+json";
            req.Timeout = 30000;
            using (var resp = req.GetResponse())
            using (var r = new StreamReader(resp.GetResponseStream())) return r.ReadToEnd();
        }

        static string Sha256(string file)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }
    }
}
