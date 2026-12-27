// What "Clean" looks for. Each rule returns a group of concrete paths; nothing here deletes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Deorbit
{
    public class CleanItem
    {
        public string Path, Identity;
        public long Size, Files;
        public bool InUse;
        public HowToDelete How;
    }

    public class CleanGroup
    {
        public string Key, Section, Title, Detail, Owner;
        public bool OnByDefault = true;
        public List<CleanItem> Items = new List<CleanItem>();
        public long Free { get { return Items.Where(i => !i.InUse).Sum(i => i.Size); } }
        public long Busy { get { return Items.Where(i => i.InUse).Sum(i => i.Size); } }
    }

    public static class CleanRules
    {
        public const int TempDays = 3;
        /// <summary>Bytes found so far that will be ticked by default; the screen reads it while a scan runs.</summary>
        public static long Found;
        static readonly string[] CacheNames = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "CachedData", "CachedExtensionVSIXs" };

        public static List<CleanGroup> Scan()
        {
            System.Threading.Interlocked.Exchange(ref Found, 0);
            Guard.UserProtected(); // throws if the protection list is unreadable: better no scan than an unsafe one
            Func<IEnumerable<CleanGroup>>[] rules = { TempFolder, Updaters, AppCaches, DevCaches, Leftovers, Bin };
            List<CleanGroup>[] found = new List<CleanGroup>[rules.Length];
            Work.Each(Enumerable.Range(0, rules.Length), i => { found[i] = rules[i]().ToList(); });
            return found.SelectMany(x => x).Where(g => g.Items.Count > 0 && g.Items.Sum(i => i.Size) > 0).ToList();
        }

        static CleanItem Make(string path, HowToDelete how)
        {
            if (Guard.Check(path) != null || Deleter.IsActive(path)) return null;
            Entry e;
            if (!Native.Stat(path, out e) || e.IsLink) return null;
            string id = Native.Identity(path);
            if (id == null) return null;
            Measured m = Walk.Measure(path);
            CleanItem it = new CleanItem();
            it.Path = path; it.Identity = id; it.Size = m.Size; it.Files = m.Files; it.How = how;
            return it;
        }

        static void AddAll(CleanGroup g, IEnumerable<string> paths, HowToDelete how)
        {
            List<string> list = paths.ToList();
            CleanItem[] made = new CleanItem[list.Count];
            Work.Each(Enumerable.Range(0, list.Count), i =>
            {
                made[i] = Make(list[i], how);
                if (made[i] != null && g.OnByDefault) System.Threading.Interlocked.Add(ref Found, made[i].Size);
            });
            g.Items.AddRange(made.Where(m => m != null && m.Size > 0));
        }

        // ---- Temp folder -------------------------------------------------------------------

        /// <summary>A Chrome/Edge profile that a test or automation run created and never removed.</summary>
        public static bool IsThrowawayProfile(string dir)
        {
            List<Entry> l = Native.List(dir);
            return l.Any(e => !e.IsDir && e.Name == "Local State")
                && l.Any(e => e.IsDir && e.Name == "Default")
                && l.Any(e => e.Name == "Last Version" || e.Name == "Crashpad" || e.Name == "ShaderCache");
        }

        static IEnumerable<CleanGroup> TempFolder()
        {
            CleanGroup prof = new CleanGroup { Key = "temp-profiles", Section = "Temporary files", Title = "Abandoned browser test profiles",
                Detail = "Left in Temp by automated browser runs. Not your real Chrome or Edge profiles." };
            CleanGroup old = new CleanGroup { Key = "temp-old", Section = "Temporary files", Title = "Old temporary files",
                Detail = "Anything in your Temp folder that has not changed for " + TempDays + " days." };
            List<Entry> top = Native.List(Env.Temp);
            object gate = new object();
            Work.Each(top, e =>
            {
                if (e.IsLink) return;
                string p = Path.Combine(Env.Temp, e.Name);
                if (Guard.Check(p) != null || Deleter.IsActive(p)) return;
                Measured m = Walk.Measure(p);
                if (m.Size == 0) return;
                double hours = (DateTime.UtcNow - m.Newest).TotalHours;
                CleanItem it = new CleanItem { Path = p, Size = m.Size, Files = m.Files, How = HowToDelete.Whole };
                CleanGroup g;
                if (e.IsDir && (e.Name.EndsWith(Deleter.Suffix, StringComparison.OrdinalIgnoreCase))) g = old;
                else if (e.IsDir && hours >= 1 && IsThrowawayProfile(p))
                {
                    g = prof;
                    it.InUse = File.Exists(Path.Combine(p, "lockfile")) && Native.IsLocked(Path.Combine(p, "lockfile"));
                }
                else if (hours >= TempDays * 24) g = old;
                else return;
                it.Identity = Native.Identity(p);
                if (it.Identity == null) return;
                if (!it.InUse) System.Threading.Interlocked.Add(ref Found, it.Size);
                lock (gate) g.Items.Add(it);
            });
            yield return prof;
            yield return old;
        }

        // ---- Installers that auto-updaters keep -------------------------------------------

        static IEnumerable<CleanGroup> Updaters()
        {
            CleanGroup g = new CleanGroup { Key = "updaters", Section = "Apps and browsers", Title = "Leftover app updates",
                Detail = "Setup files that apps keep after updating themselves. The next update may be a bigger download." };
            List<string> files = new List<string>();
            foreach (Entry e in Native.List(Env.Local).Where(x => x.IsDir && !x.IsLink && x.Name.EndsWith("-updater", StringComparison.OrdinalIgnoreCase)))
            {
                string dir = Path.Combine(Env.Local, e.Name);
                if (File.Exists(Path.Combine(dir, "installer.exe"))) files.Add(Path.Combine(dir, "installer.exe"));
                // "pending" may be an update waiting to install, so only stale ones count.
                string pending = Path.Combine(dir, "pending");
                if (Directory.Exists(pending) && (DateTime.UtcNow - Walk.Measure(pending).Newest).TotalDays > 7) files.Add(pending);
            }
            AddAll(g, files, HowToDelete.Whole);
            yield return g;
        }

        // ---- Chromium-based browsers and apps ----------------------------------------------

        /// <summary>Finds every folder that is laid out like a Chromium profile and holds caches.</summary>
        public static List<string> FindProfiles()
        {
            List<string> hits = new List<string>();
            foreach (string root in new string[] { Env.Local, Env.Roaming })
            {
                List<string> tops = Native.List(root).Where(e => e.IsDir && !e.IsLink).Select(e => e.Name)
                    .Where(n => n != "Temp" && n != "Packages" && n != "Programs" && n != "Package Cache" && n != "Deorbit")
                    .Select(n => Path.Combine(root, n)).ToList();
                Work.Each(tops, t =>
                {
                    List<string> mine = new List<string>();
                    Probe(t, 0, mine);
                    lock (hits) hits.AddRange(mine);
                });
            }
            return hits;
        }
        static void Probe(string dir, int depth, List<string> hits)
        {
            List<Entry> l = Native.List(dir);
            int caches = l.Count(e => e.IsDir && CacheNames.Contains(e.Name));
            bool profile = caches >= 1 && l.Any(e => (e.IsDir && e.Name == "Local Storage") || (!e.IsDir && e.Name == "Preferences"));
            if (profile) hits.Add(dir);
            if (depth >= 5) return;
            foreach (Entry e in l)
            {
                if (!e.IsDir || e.IsLink || e.Name == "node_modules" || CacheNames.Contains(e.Name)) continue;
                if (profile && e.Name != "Partitions" && e.Name != "EBWebView") continue;
                Probe(dir + "\\" + e.Name, depth + 1, hits);
            }
        }

        public static bool ProfileInUse(string profile)
        {
            foreach (string f in new string[] { @"Local Storage\leveldb\LOCK", @"Cache\Cache_Data\index", @"Cache\Cache_Data\data_0", @"GPUCache\index" })
                if (Native.IsLocked(Path.Combine(profile, f))) return true;
            return false;
        }

        static string AppName(string profile)
        {
            string root = Guard.Under(profile, Env.Roaming) ? Env.Roaming : Env.Local;
            string rel = profile.Substring(root.Length + 1);
            string[][] known = {
                new string[] { @"Google\Chrome\", "Chrome" }, new string[] { @"Microsoft\Edge\", "Edge" },
                new string[] { @"BraveSoftware\Brave-Browser\", "Brave" }, new string[] { @"AVAST Software\Browser\", "Avast Browser" },
                new string[] { "Antigravity IDE", "Antigravity" }, new string[] { "t3code", "T3 Code" }, new string[] { "Tefor.exe", "Tefor" } };
            foreach (string[] k in known) if (rel.StartsWith(k[0], StringComparison.OrdinalIgnoreCase)) return k[1];
            string[] p = rel.Split('\\');
            return p.Length > 1 && (p[0] == "Microsoft" || p[0] == "Google") ? p[0] + " " + p[1] : p[0];
        }

        static IEnumerable<CleanGroup> AppCaches()
        {
            List<string> profiles = FindProfiles();
            Dictionary<string, CleanGroup> byApp = new Dictionary<string, CleanGroup>(StringComparer.OrdinalIgnoreCase);
            CleanGroup offline = new CleanGroup { Key = "offline", Section = "Optional", Title = "Offline website data", OnByDefault = false,
                Detail = "Copies that sites like YouTube, WhatsApp Web or Docs keep for offline use. Logins stay; sites download it again." };
            object gate = new object();
            Work.Each(profiles, p =>
            {
                bool busy = ProfileInUse(p);
                string app = AppName(p);
                List<CleanItem> items = CacheNames.Concat(CacheNames.Select(n => n + Deleter.Suffix)).Select(n => Path.Combine(p, n)).Where(Directory.Exists)
                    .Select(d => Make(d, HowToDelete.Whole)).Where(i => i != null && i.Size > 0).ToList();
                if (!busy) System.Threading.Interlocked.Add(ref Found, items.Sum(i => i.Size));
                CleanItem sw = Make(Path.Combine(p, @"Service Worker\CacheStorage"), HowToDelete.Whole);
                lock (gate)
                {
                    CleanGroup g;
                    if (!byApp.TryGetValue(app, out g))
                        byApp[app] = g = new CleanGroup { Key = "app-" + app, Section = "Apps and browsers", Title = app + " cache", Owner = app,
                            Detail = "Logins, history and settings stay." };
                    foreach (CleanItem i in items) { i.InUse = busy; g.Items.Add(i); }
                    if (sw != null && sw.Size > 0) { sw.InUse = busy; offline.Items.Add(sw); }
                }
            });
            // Many apps hold only a few MB; one row for all of them keeps the list readable.
            CleanGroup small = new CleanGroup { Key = "app-small", Section = "Apps and browsers", Title = "Other app caches", Owner = "these apps",
                Detail = "Small caches from apps built on Chromium." };
            foreach (CleanGroup g in byApp.Values.OrderByDescending(x => x.Free + x.Busy))
            {
                if (g.Free + g.Busy >= 25L << 20) yield return g; else small.Items.AddRange(g.Items);
            }
            yield return small;
            yield return offline;
        }

        // ---- Developer caches ---------------------------------------------------------------

        static IEnumerable<CleanGroup> DevCaches()
        {
            yield return One("npm", "Developer tools", "npm download cache", "Packages are downloaded again when a project needs them.", true,
                Path.Combine(Env.Local, @"npm-cache\_cacache"), Path.Combine(Env.Local, @"npm-cache\_logs"));
            yield return One("pip", "Developer tools", "pip and uv download cache", "Python packages are downloaded again when needed. Installed ones stay.", true,
                Path.Combine(Env.Local, @"pip\cache"), Path.Combine(Env.Local, @"uv\cache"));
            CleanGroup claude = new CleanGroup { Key = "claude", Section = "Developer tools", Title = "Old Claude Code versions", Detail = "Every version except the newest." };
            AddAll(claude, OldVersions(Path.Combine(Env.Profile, @".local\share\claude\versions")), HowToDelete.Whole);
            yield return claude;
            yield return One("gradle", "Optional", "Gradle cache", "Your next Android or Java build will be slower while it downloads again.", false,
                Path.Combine(Env.Profile, @".gradle\caches"), Path.Combine(Env.Profile, @".gradle\daemon"));
        }

        public static List<string> OldVersions(string dir)
        {
            List<KeyValuePair<Version, string>> all = new List<KeyValuePair<Version, string>>();
            foreach (Entry e in Native.List(dir))
            {
                Version v;
                if (!e.IsLink && Version.TryParse(e.Name, out v)) all.Add(new KeyValuePair<Version, string>(v, Path.Combine(dir, e.Name)));
            }
            return all.OrderByDescending(x => x.Key).Skip(1).Select(x => x.Value).ToList();
        }

        static CleanGroup One(string key, string section, string title, string detail, bool on, params string[] paths)
        {
            CleanGroup g = new CleanGroup { Key = key, Section = section, Title = title, Detail = detail, OnByDefault = on };
            // Include anything an interrupted clean left behind under its temporary name.
            AddAll(g, paths.Concat(paths.Select(p => p + Deleter.Suffix)), HowToDelete.Whole);
            return g;
        }

        // ---- Everything else ----------------------------------------------------------------

        static IEnumerable<CleanGroup> Leftovers()
        {
            CleanGroup crash = new CleanGroup { Key = "crash", Section = "Temporary files", Title = "Crash reports", Detail = "Memory dumps and error reports from apps that crashed." };
            AddAll(crash, new string[] { Path.Combine(Env.Local, "CrashDumps"), Path.Combine(Env.Local, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(Env.Local, @"Microsoft\Windows\WER\ReportQueue") }, HowToDelete.Contents);
            yield return crash;
            CleanGroup gpu = new CleanGroup { Key = "gpu", Section = "Optional", Title = "Graphics shader cache", OnByDefault = false,
                Detail = "Games may stutter briefly while they rebuild it. Worth clearing after a driver update or for visual glitches." };
            AddAll(gpu, new string[] { Path.Combine(Env.Local, @"NVIDIA\DXCache"), Path.Combine(Env.Local, @"NVIDIA\GLCache"),
                Path.Combine(Env.Local, "D3DSCache"), Path.Combine(Env.Local, @"AMD\DxCache"), Path.Combine(Env.Local, @"AMD\DxcCache") }, HowToDelete.Contents);
            yield return gpu;
        }

        public const string BinPath = "Recycle Bin";
        static IEnumerable<CleanGroup> Bin()
        {
            if (Env.Sandboxed) yield break; // tests must never see the real bin
            long n; long size = Native.RecycleBinSize(out n);
            CleanGroup g = new CleanGroup { Key = "bin", Section = "Optional", Title = "Recycle Bin", OnByDefault = false, Detail = "Empties it for good, on every drive." };
            if (size > 0) g.Items.Add(new CleanItem { Path = BinPath, Size = size, Files = n });
            yield return g;
        }

        /// <summary>Everything at once and to the end, crumbs included.</summary>
        public static void Clean(CleanGroup g, Outcome o) { Deleter.Sweep(Quick(new List<CleanGroup> { g }, o), o); }

        /// <summary>Frees nearly all the space within seconds. What it returns still has to be swept (Deleter.Sweep).</summary>
        public static List<Deleter.Aside> Quick(List<CleanGroup> groups, Outcome o)
        {
            List<Deleter.Aside> aside = new List<Deleter.Aside>();
            foreach (CleanGroup g in groups)
                Work.Each(g.Items, i =>
                {
                    try { CleanOne(g, i, o, aside); }
                    catch (Exception e) { o.Skip(i.Path, e.Message); }   // one bad item must not stop the rest
                }, Deleter.Threads);
            if (aside.Count > 0) Deleter.FreeBig(aside, o);
            return aside;
        }

        static void CleanOne(CleanGroup g, CleanItem i, Outcome o, List<Deleter.Aside> aside)
        {
            if (i.Path == BinPath)
            {
                if (Native.EmptyRecycleBin()) { o.Free(i.Size); o.Finish(); Log.Write(g.Title, i.Path, i.Size, "emptied"); }
                else o.Skip(i.Path, "could not be emptied");
                return;
            }
            // The scan may be minutes old: an app can have opened, or a temp folder come back to life.
            if (g.Owner != null || g.Key == "offline")
            {
                string profile = Path.GetDirectoryName(i.Path);
                if (g.Key == "offline") profile = Path.GetDirectoryName(profile);
                if (ProfileInUse(profile)) { o.Skip(i.Path, "app is open"); return; }
            }
            if (g.Key == "temp-old" && !i.Path.EndsWith(Deleter.Suffix, StringComparison.OrdinalIgnoreCase)
                && (DateTime.UtcNow - Walk.Measure(i.Path).Newest).TotalHours < TempDays * 24) { o.Skip(i.Path, "changed since the scan"); return; }
            if (g.Key == "temp-profiles" && ((DateTime.UtcNow - Walk.Measure(i.Path).Newest).TotalHours < 1 || !IsThrowawayProfile(i.Path)))
            { o.Skip(i.Path, "changed since the scan"); return; }
            if (i.How == HowToDelete.Whole && Directory.Exists(i.Path))
            {
                Deleter.Aside a = Deleter.SetAside(i.Path, i.Identity, g.Title, i.Size, o);
                if (a != null) lock (aside) aside.Add(a);
            }
            else Deleter.Delete(i.Path, i.Identity, i.How, g.Title, o, IntPtr.Zero);
        }
    }
}
