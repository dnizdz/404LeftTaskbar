// Taskbar pins. Stored as .lnk files in the Windows taskbar pin folder, so pins carry over to and from
// the Windows taskbar. Our own order is kept in %APPDATA%\404LeftTaskbar\taskbar-pins.txt. C# 5.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace LeftTaskbar
{
    sealed class Pin
    {
        public string Lnk;     // full path of the .lnk file
        public string Name;    // display name (file name without .lnk)
        public string Target;  // resolved exe path, or "" when the shortcut has no file target (Store apps)
    }

    static class Pins
    {
        public static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        static readonly string OrderFile = Path.Combine(
            AppInfo.DataDir, "taskbar-pins.txt");

        public static event Action Changed;

        static void Raise()
        {
            var h = Changed;
            if (h != null) h();
        }

        static readonly Dictionary<string, string> targetCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static List<Pin> Load()
        {
            if (!Directory.Exists(Folder)) return new List<Pin>();
            var files = new DirectoryInfo(Folder).GetFiles("*.lnk").OrderBy(f => f.CreationTimeUtc).Select(f => f.Name).ToList();
            var order = ReadOrder();
            var sorted = order.Where(n => files.Contains(n, StringComparer.OrdinalIgnoreCase))
                .Concat(files.Where(n => !order.Contains(n, StringComparer.OrdinalIgnoreCase))).ToList();
            return sorted.Select(n =>
            {
                string lnk = Path.Combine(Folder, n);
                return new Pin { Lnk = lnk, Name = Path.GetFileNameWithoutExtension(n), Target = Target(lnk) };
            }).ToList();
        }

        public static bool IsPinned(string exe)
        {
            return !string.IsNullOrEmpty(exe) && Load().Any(p => string.Equals(p.Target, exe, StringComparison.OrdinalIgnoreCase));
        }

        // Pin a running program by its exe path.
        public static void PinExe(string exe)
        {
            if (string.IsNullOrEmpty(exe) || IsPinned(exe)) return;
            string name = null;
            try { name = FileVersionInfo.GetVersionInfo(exe).FileDescription; } catch (Exception) { }
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(exe);
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
            string lnk = Path.Combine(Folder, name.Trim() + ".lnk");
            Directory.CreateDirectory(Folder);
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object sc = Call(shell, "CreateShortcut", lnk);
            Set(sc, "TargetPath", exe);
            Set(sc, "WorkingDirectory", Path.GetDirectoryName(exe));
            Call(sc, "Save");
            Append(Path.GetFileName(lnk));
            Raise();
        }

        // Pin an existing shortcut (from the Start menu) by copying it into the pin folder.
        public static void PinShortcut(string path)
        {
            if (!File.Exists(path)) return;
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) { PinExe(path); return; }
            string t = Target(path);
            if (t.Length > 0 && IsPinned(t)) return;
            Directory.CreateDirectory(Folder);
            string dest = Path.Combine(Folder, Path.GetFileName(path));
            File.Copy(path, dest, true);
            Append(Path.GetFileName(dest));
            Raise();
        }

        public static void Unpin(Pin p)
        {
            if (File.Exists(p.Lnk)) File.Delete(p.Lnk);
            WriteOrder(ReadOrder().Where(n => !string.Equals(n, Path.GetFileName(p.Lnk), StringComparison.OrdinalIgnoreCase)).ToList());
            Raise();
        }

        public static void Move(Pin p, int delta)
        {
            var names = Load().Select(x => Path.GetFileName(x.Lnk)).ToList();
            int i = names.FindIndex(n => string.Equals(n, Path.GetFileName(p.Lnk), StringComparison.OrdinalIgnoreCase));
            int j = i + delta;
            if (i < 0 || j < 0 || j >= names.Count) return;
            string tmp = names[i]; names[i] = names[j]; names[j] = tmp;
            WriteOrder(names);
            Raise();
        }

        // Saves pin order after a drag on the bar (full .lnk paths in bar order). No Changed event: the bar already shows it.
        public static void SetOrder(IEnumerable<string> lnkPaths)
        {
            WriteOrder(lnkPaths.Select(Path.GetFileName).ToList());
        }

        public static string Target(string lnk)
        {
            string t;
            if (targetCache.TryGetValue(lnk, out t)) return t;
            t = "";
            try
            {
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                object sc = Call(shell, "CreateShortcut", lnk);
                t = (string)Get(sc, "TargetPath") ?? "";
                if (!t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) t = "";
            }
            catch (Exception ex) { Log.Error(ex); }
            targetCache[lnk] = t;
            return t;
        }

        static List<string> ReadOrder()
        {
            return File.Exists(OrderFile) ? File.ReadAllLines(OrderFile).Where(l => l.Trim().Length > 0).ToList() : new List<string>();
        }

        static void WriteOrder(List<string> names)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OrderFile));
            File.WriteAllLines(OrderFile, names);
        }

        static void Append(string name)
        {
            var names = Load().Select(x => Path.GetFileName(x.Lnk)).Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)).ToList();
            names.Add(name);
            WriteOrder(names);
        }

        // Late-bound calls into the built-in WScript.Shell COM object (no extra references needed).
        static object Call(object o, string method, params object[] args)
        {
            return o.GetType().InvokeMember(method, System.Reflection.BindingFlags.InvokeMethod, null, o, args);
        }

        static object Get(object o, string prop)
        {
            return o.GetType().InvokeMember(prop, System.Reflection.BindingFlags.GetProperty, null, o, null);
        }

        static void Set(object o, string prop, object value)
        {
            o.GetType().InvokeMember(prop, System.Reflection.BindingFlags.SetProperty, null, o, new[] { value });
        }
    }
}
