// The only place Deorbit deletes anything. Every deletion passes Guard.Check, is re-checked
// against the item that was shown on screen, never follows links, and is written to the log.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Deorbit
{
    /// <summary>Folder locations, replaceable so the tests can run against a sandbox.</summary>
    public static class Env
    {
        public static string Profile, Local, Roaming, Temp, Downloads, Desktop, Documents, Data;

        public static bool Sandboxed;
        static Env() { UseReal(); }

        public static void UseReal()
        {
            Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            Temp = Path.Combine(Local, "Temp");
            Data = Path.Combine(Local, "Deorbit");
            object d = null;
            try
            {
                d = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                    "{374DE290-123F-4565-9164-39C4925E467B}", null);
            }
            catch { }
            string s = d as string;
            Downloads = string.IsNullOrEmpty(s) ? Path.Combine(Profile, "Downloads") : Environment.ExpandEnvironmentVariables(s);
        }

        public static void UseSandbox(string root)
        {
            Sandboxed = true;
            Profile = Path.Combine(root, "home");
            Local = Path.Combine(Profile, @"AppData\Local");
            Roaming = Path.Combine(Profile, @"AppData\Roaming");
            Temp = Path.Combine(Local, "Temp");
            Desktop = Path.Combine(Profile, "Desktop");
            Documents = Path.Combine(Profile, "Documents");
            Downloads = Path.Combine(Profile, "Downloads");
            Data = Path.Combine(Local, "Deorbit");
            foreach (string d in new string[] { Temp, Roaming, Desktop, Documents, Downloads, Data }) Directory.CreateDirectory(d);
        }
    }

    public static class Guard
    {
        static readonly object Gate = new object();
        static List<string> userProtected;

        static string ProtectFile { get { return Path.Combine(Env.Data, "protected.txt"); } }

        public static List<string> UserProtected()
        {
            lock (Gate)
            {
                if (userProtected == null)
                {
                    // An unreadable list must stop cleaning, not silently protect nothing: let it throw.
                    userProtected = File.Exists(ProtectFile)
                        ? File.ReadAllLines(ProtectFile).Where(l => l.Trim().Length > 0).Select(l => l.Trim()).ToList()
                        : new List<string>();
                }
                return userProtected.ToList();
            }
        }
        static void Save(List<string> list)
        {
            Directory.CreateDirectory(Env.Data);
            File.WriteAllLines(ProtectFile, list.ToArray());
            userProtected = list;
        }
        public static void Protect(string path)
        {
            List<string> l = UserProtected();
            if (l.Any(x => Same(x, path))) return;
            l.Add(path);
            lock (Gate) Save(l);
        }
        public static void Unprotect(string path)
        {
            List<string> l = UserProtected();
            l.RemoveAll(x => Same(x, path));
            lock (Gate) Save(l);
        }
        public static void Reload() { lock (Gate) userProtected = null; }

        public static bool Same(string a, string b)
        {
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        public static bool Under(string path, string root)
        {
            return path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Folders that may not be removed, although things inside them may be.</summary>
        static IEnumerable<string> Anchors()
        {
            yield return Env.Profile; yield return Env.Local; yield return Env.Roaming; yield return Env.Temp;
            yield return Path.Combine(Env.Profile, @"AppData\LocalLow");
            yield return Env.Downloads; yield return Env.Desktop; yield return Env.Documents; yield return Env.Data;
            foreach (string n in new string[] { "Pictures", "Music", "Videos", "OneDrive", @"OneDrive\Pictures", "Saved Games" })
                yield return Path.Combine(Env.Profile, n);
        }

        /// <summary>Folders where nothing at all may be removed.</summary>
        static IEnumerable<string> Sealed()
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            foreach (string n in new string[] { ".ssh", ".gnupg", ".aws", ".azure", ".kube" })
                yield return Path.Combine(Env.Profile, n);
            foreach (string root in new string[] { Env.Local, Env.Roaming })
                foreach (string n in new string[] { "Credentials", "Protect", "Vault", "Crypto", "SystemCertificates" })
                    yield return Path.Combine(root, "Microsoft", n);
            yield return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        }

        /// <summary>Returns null when the path may be deleted, otherwise the reason it may not.</summary>
        public static string Check(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 4 || path[1] != ':' || path[2] != '\\' || !char.IsLetter(path[0]))
                return "not a normal local path";
            if (path.IndexOfAny(new char[] { '*', '?', '/', '"', '<', '>', '|' }) >= 0 || path.IndexOf(':', 2) >= 0)
                return "unusual characters in path";
            string[] parts = path.Substring(3).TrimEnd('\\').Split('\\');
            foreach (string p in parts)
                if (p.Length == 0 || p == "." || p == ".." || p.EndsWith(".", StringComparison.Ordinal) || p.EndsWith(" ", StringComparison.Ordinal))
                    return "ambiguous path";
            string top = parts[0].ToLowerInvariant();
            if (top == "$recycle.bin" || top == "system volume information" || top == "recovery" || top == "boot" || top == "$winreagent")
                return "system folder";

            foreach (string s in Sealed())
                if (!string.IsNullOrEmpty(s) && (Same(path, s) || Under(path, s) || Under(s, path))) return "protected system or credential folder";
            foreach (string a in Anchors())
                if (Same(path, a) || Under(a, path)) return "protected folder";
            string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (Under(path, Path.GetDirectoryName(me)) && !Under(path, me)) return "belongs to another user";
            foreach (string u in UserProtected())
                if (Same(path, u) || Under(path, u) || Under(u, path)) return "you protected this";

            if (DiskMap.IsVirtualDisk(path)) return "virtual disk, remove it with the app that owns it";

            // No parent may be a link: the real location could be anywhere.
            string cur = path.Substring(0, 3);
            for (int i = 0; i < parts.Length - 1; i++)
            {
                cur = Path.Combine(cur, parts[i]);
                Entry e;
                if (!Native.Stat(cur, out e)) return "no longer there";
                if (e.IsLink) return "reached through a link";
            }
            return null;
        }
    }

    public enum HowToDelete
    {
        Whole,      // rename first (fails if anything inside is open), then delete: all or nothing
        Contents,   // delete what is not in use, keep the folder
        Recycle     // Recycle Bin, for anything that is the user's own
    }

    public class Outcome
    {
        public long Freed;
        public int Done, Skipped;
        public List<string> Problems = new List<string>();
        public void Skip(string path, string why)
        {
            Skipped++;
            if (Problems.Count < 200) Problems.Add(path + " - " + why);
        }
    }

    public static class Deleter
    {
        public const string Suffix = ".deorbit-deleting";

        /// <param name="identity">Identity captured at scan time; a different item at that path is left alone.</param>
        public static void Delete(string path, string identity, HowToDelete how, string label, Outcome outcome, IntPtr owner)
        {
            string why = Guard.Check(path);
            if (why == null)
            {
                string now = Native.Identity(path);
                if (now == null) why = "no longer there";
                else if (identity != null && now != identity) why = "changed since the scan";
            }
            if (why != null) { outcome.Skip(path, why); Log.Write(label, path, 0, "skipped: " + why); return; }

            Entry e;
            if (!Native.Stat(path, out e)) { outcome.Skip(path, "no longer there"); return; }

            long freed = 0; int left = 0;
            if (how == HowToDelete.Recycle)
            {
                long size = e.IsDir ? Walk.Measure(path).Size : (e.IsCloudOnly ? 0 : e.Size);
                if (!Native.Recycle(path, owner)) { outcome.Skip(path, "Windows could not move it to the Recycle Bin"); Log.Write(label, path, 0, "failed"); return; }
                freed = size;
            }
            else if (e.IsLink) { outcome.Skip(path, "is a link"); return; }
            else if (!e.IsDir)
            {
                if (!Native.DeleteFile(path)) { outcome.Skip(path, "in use"); Log.Write(label, path, 0, "skipped: in use"); return; }
                freed = e.Size;
            }
            else if (how == HowToDelete.Whole)
            {
                string target = path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) ? path : path + Suffix;
                if (target != path && !Native.Rename(path, target)) { outcome.Skip(path, "in use"); Log.Write(label, path, 0, "skipped: in use"); return; }
                Tree(target, true, ref freed, ref left);
            }
            else Tree(path, false, ref freed, ref left);

            outcome.Freed += freed;
            outcome.Done++;
            if (left > 0) outcome.Skip(path, Fmt.Count(left, "file was", "files were") + " in use and left in place");
            Log.Write(label, path, freed, how == HowToDelete.Recycle ? "recycled" : left > 0 ? "partly deleted" : "deleted");
        }

        static void Tree(string dir, bool removeSelf, ref long freed, ref int left)
        {
            bool ok;
            foreach (Entry e in Native.List(dir, out ok))
            {
                string p = dir + "\\" + e.Name;
                if (e.IsDir)
                {
                    if (e.IsLink) { if (!Native.RemoveDir(p)) left++; }   // drops the link, not its target
                    else Tree(p, true, ref freed, ref left);
                }
                else if (Native.DeleteFile(p)) freed += e.IsCloudOnly ? 0 : e.Size;
                else left++;
            }
            if (!ok) left++;
            if (removeSelf) Native.RemoveDir(dir);
        }
    }

    public struct Measured { public long Size; public long Files; public DateTime Newest; public bool Complete; }

    public static class Walk
    {
        /// <summary>Real size on disk of a tree, without entering links.</summary>
        public static Measured Measure(string path)
        {
            Measured m = new Measured();
            m.Complete = true;
            Entry self;
            if (!Native.Stat(path, out self)) { m.Complete = false; return m; }
            m.Newest = self.Touched;
            if (self.IsLink) return m;
            if (!self.IsDir) { m.Size = self.IsCloudOnly ? 0 : self.Size; m.Files = 1; return m; }
            Stack<string> todo = new Stack<string>();
            todo.Push(path);
            Native.Reader f = new Native.Reader();
            while (todo.Count > 0)
            {
                string d = todo.Pop();
                f.Open(d);
                while (f.Next())
                {
                    if (f.Now.Touched > m.Newest) m.Newest = f.Now.Touched;
                    if (f.Now.IsDir) { if (!f.Now.IsLink) todo.Push(d + "\\" + f.Name); }
                    else { m.Files++; if (!f.Now.IsCloudOnly) m.Size += f.Now.Size; }
                }
                if (!f.Ok) m.Complete = false;
            }
            return m;
        }
    }

    public static class Log
    {
        static readonly object Gate = new object();
        public static string File { get { return Path.Combine(Env.Data, "history.tsv"); } }

        public static void Write(string label, string path, long bytes, string result)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Env.Data);
                    System.IO.File.AppendAllText(File, string.Join("\t", new string[] {
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), label, path, bytes.ToString(), result }) + "\r\n", Encoding.UTF8);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        public static List<string[]> Read()
        {
            lock (Gate)
            {
                if (!System.IO.File.Exists(File)) return new List<string[]>();
                return System.IO.File.ReadAllLines(File, Encoding.UTF8).Select(l => l.Split('\t')).Where(a => a.Length == 5).ToList();
            }
        }
    }
}
