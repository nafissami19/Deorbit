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
        // Several threads report here at once.
        public void Free(long bytes) { System.Threading.Interlocked.Add(ref Freed, bytes); }
        public void Finish() { System.Threading.Interlocked.Increment(ref Done); }
        public void Skip(string path, string why)
        {
            lock (Problems)
            {
                Skipped++;
                if (Problems.Count < 200) Problems.Add(path + " - " + why);
            }
        }
    }

    public static class Deleter
    {
        public const string Suffix = ".deorbit-deleting";

        /// <summary>Files deleted side by side. Measured on an NVMe SSD: 8 is over three times as fast as 1, and more adds nothing.</summary>
        public const int Threads = 8;

        /// <param name="identity">Identity captured at scan time; a different item at that path is left alone.</param>
        public static void Delete(string path, string identity, HowToDelete how, string label, Outcome outcome, IntPtr owner, int threads = Threads)
        {
            Entry e;
            if (!Allowed(path, identity, label, outcome, out e)) return;

            long freed = 0; int left = 0;
            if (how == HowToDelete.Recycle)
            {
                long size = e.IsDir ? Walk.Measure(path).Size : (e.IsCloudOnly ? 0 : e.Size);
                if (!Native.Recycle(path, owner)) { outcome.Skip(path, "Windows could not move it to the Recycle Bin"); Log.Write(label, path, 0, "failed"); return; }
                freed = size; outcome.Free(size);
            }
            else if (e.IsLink) { outcome.Skip(path, "is a link"); return; }
            else if (!e.IsDir)
            {
                if (!Native.DeleteFile(path)) { outcome.Skip(path, "in use"); Log.Write(label, path, 0, "skipped: in use"); return; }
                freed = e.Size; outcome.Free(e.Size);
            }
            else if (how == HowToDelete.Whole)
            {
                string target = path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) ? path : path + Suffix;
                if (target != path && !Native.Rename(path, target)) { outcome.Skip(path, "in use"); Log.Write(label, path, 0, "skipped: in use"); return; }
                Tree(target, true, threads, outcome, out freed, out left);
            }
            else Tree(path, false, threads, outcome, out freed, out left);

            outcome.Finish();
            if (left > 0) outcome.Skip(path, Fmt.Count(left, "file was", "files were") + " in use and left in place");
            Log.Write(label, path, freed, how == HowToDelete.Recycle ? "recycled" : left > 0 ? "partly deleted" : "deleted");
        }

        /// <summary>The checks every deletion goes through, right before it happens.</summary>
        static bool Allowed(string path, string identity, string label, Outcome outcome, out Entry e)
        {
            e = new Entry();
            string why = Guard.Check(path);
            if (why == null)
            {
                string now = Native.Identity(path);
                if (now == null || !Native.Stat(path, out e)) why = "no longer there";
                else if (identity != null && now != identity) why = "changed since the scan";
            }
            if (why == null) return true;
            outcome.Skip(path, why); Log.Write(label, path, 0, "skipped: " + why); return false;
        }

        // ---- Quick deletion -----------------------------------------------------------------------------------------
        // Windows removes tiny files and folders slowly, however it is asked. But a few big files hold nearly all the space.
        // So: set each folder aside under a temporary name, free the big files of all of them, and sweep up the crumbs later.

        public class Aside { public string Path, Was, Label; public long Size; }
        const long Big = 32 * 1024;
        static readonly HashSet<string> active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string PendingFile { get { return System.IO.Path.Combine(Env.Data, "pending.txt"); } }

        /// <summary>True for a folder that is already on its way out, so a new scan does not offer it again.</summary>
        public static bool IsActive(string path) { lock (active) return active.Contains(path); }

        static void Track(IEnumerable<string> paths, bool add)
        {
            lock (active)
            {
                foreach (string p in paths) if (add) active.Add(p); else active.Remove(p);
                try
                {
                    if (active.Count == 0) { if (File.Exists(PendingFile)) File.Delete(PendingFile); return; }
                    Directory.CreateDirectory(Env.Data); File.WriteAllLines(PendingFile, active.ToArray());
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>Checks a folder and renames it, which fails if anything in it is open. Null when it was left alone.</summary>
        public static Aside SetAside(string path, string identity, string label, long size, Outcome outcome)
        {
            Entry e;
            if (!Allowed(path, identity, label, outcome, out e)) return null;
            if (e.IsLink || !e.IsDir) { outcome.Skip(path, "is not a plain folder"); return null; }
            string to = path; Entry there;
            if (!path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            {
                to = path + Suffix;
                for (int n = 2; n < 100 && Native.Stat(to, out there); n++) to = path + "." + n + Suffix;   // an earlier one is still being swept
                if (!Native.Rename(path, to)) { outcome.Skip(path, "in use"); Log.Write(label, path, 0, "skipped: in use"); return null; }
            }
            outcome.Finish();
            return new Aside { Path = to, Was = path, Label = label, Size = size };
        }

        class BigFile { public string Dir, Name; public long Size; }
        public static void FreeBig(List<Aside> aside, Outcome outcome)
        {
            Track(aside.Select(a => a.Path), true);
            List<BigFile> big = new List<BigFile>();
            Work.Each(aside, a =>
            {
                List<BigFile> mine = new List<BigFile>(); Native.Reader f = new Native.Reader();
                Stack<string> todo = new Stack<string>(); todo.Push(a.Path);
                while (todo.Count > 0)
                {
                    string d = todo.Pop(); f.Open(d);
                    while (f.Next())
                    {
                        if (f.Now.IsDir) { if (!f.Now.IsLink) todo.Push(d + "\\" + f.Name); }
                        else if (f.Now.Size >= Big && !f.Now.IsLink && !f.Now.IsCloudOnly) mine.Add(new BigFile { Dir = d, Name = f.Name, Size = f.Now.Size });
                    }
                }
                lock (big) big.AddRange(mine);
            }, Threads);
            Work.Each(big.OrderByDescending(b => b.Size), b => { if (Native.DeleteFile(b.Dir + "\\" + b.Name)) outcome.Free(b.Size); }, Threads);
            foreach (Aside a in aside) Log.Write(a.Label, a.Was, a.Size, "deleted");
        }

        /// <summary>Removes what is left of folders that were set aside. Can be stopped at any moment; Resume picks it up again.</summary>
        public static void Sweep(List<Aside> aside, Outcome outcome)
        {
            int side = Math.Max(1, Math.Min(Threads, aside.Count));
            Work.Each(aside, a =>
            {
                long freed; int left;
                Tree(a.Path, true, Math.Max(1, Threads / side), outcome, out freed, out left);
                if (left > 0) { outcome.Skip(a.Was, Fmt.Count(left, "file was", "files were") + " in use and left in place"); Log.Write(a.Label, a.Path, 0, "leftovers in use"); }
                Track(new string[] { a.Path }, false);
            }, side);
        }

        /// <summary>Finishes a sweep that was cut short because the app was closed. Only touches folders it had renamed itself.</summary>
        public static void Resume()
        {
            string[] lines;
            try { if (!File.Exists(PendingFile)) return; lines = File.ReadAllLines(PendingFile); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            Entry e;
            List<Aside> l = lines.Where(p => p.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) && Guard.Check(p) == null && Native.Stat(p, out e) && e.IsDir && !e.IsLink)
                .Select(p => new Aside { Path = p, Was = p, Label = "Unfinished sweep" }).ToList();
            Track(l.Select(a => a.Path), true);
            Sweep(l, new Outcome());
            Track(new string[0], false);
        }

        class Job { public string Dir; public List<Entry> Files; public int From, To; }

        /// <summary>Empties a folder with several threads: each takes a folder to list, or a batch of files from a crowded one.</summary>
        static void Tree(string root, bool removeSelf, int threads, Outcome outcome, out long freedBytes, out int leftBehind)
        {
            const int Batch = 200;
            Stack<Job> jobs = new Stack<Job>(); List<string> dirs = new List<string>();   // parents are always listed before their children
            int open = 1; long freed = 0; int left = 0;
            jobs.Push(new Job { Dir = root });
            Action work = () =>
            {
                while (true)
                {
                    Job j;
                    lock (jobs)
                    {
                        while (jobs.Count == 0) { if (open == 0) return; System.Threading.Monitor.Wait(jobs); }
                        j = jobs.Pop();
                    }
                    List<Job> more = new List<Job>(); long got = 0; int stuck = 0;
                    try
                    {
                        if (j.Files == null)
                        {
                            bool ok; List<Entry> files = new List<Entry>();
                            foreach (Entry e in Native.List(j.Dir, out ok))
                            {
                                if (!e.IsDir) { files.Add(e); continue; }
                                string p = j.Dir + "\\" + e.Name;
                                if (e.IsLink) { if (!Native.RemoveDir(p)) stuck++; }   // drops the link, not its target
                                else more.Add(new Job { Dir = p });
                            }
                            if (!ok) stuck++;
                            j.Files = files; j.From = 0; j.To = Math.Min(Batch, files.Count);
                            for (int i = Batch; i < files.Count; i += Batch) more.Add(new Job { Dir = j.Dir, Files = files, From = i, To = Math.Min(i + Batch, files.Count) });
                            if (more.Count > 0) lock (jobs)
                            {
                                foreach (Job m in more) { if (m.Files == null) dirs.Add(m.Dir); jobs.Push(m); }
                                open += more.Count; System.Threading.Monitor.PulseAll(jobs);
                            }
                        }
                        for (int i = j.From; i < j.To; i++)
                        {
                            Entry e = j.Files[i];
                            if (!Native.DeleteFile(j.Dir + "\\" + e.Name)) { stuck++; continue; }
                            if (!e.IsCloudOnly) { got += e.Size; outcome.Free(e.Size); }
                        }
                    }
                    finally { lock (jobs) { freed += got; left += stuck; if (--open == 0) System.Threading.Monitor.PulseAll(jobs); } }
                }
            };
            if (threads <= 1) work(); else Work.Run(threads, work);
            for (int i = dirs.Count - 1; i >= 0; i--) Native.RemoveDir(dirs[i]);   // only succeeds on empty folders
            if (removeSelf) Native.RemoveDir(root);
            freedBytes = freed; leftBehind = left;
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
