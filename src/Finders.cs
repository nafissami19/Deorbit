// Read-only searches over the user's own files: disk map, duplicates, archives, installers, projects.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Deorbit
{
    public class Node
    {
        public string Name;
        public Node Parent;
        public long Size, Files;
        public int Open;                // folders below that are still being read
        public bool HoldsDisk;          // a virtual disk is somewhere inside
        public bool IsDir, IsRest;      // IsRest: the pile of small files inside a folder
        public List<Node> Children;
        public string Path
        {
            get
            {
                if (Parent == null) return Name;
                return Parent.Path.TrimEnd('\\') + "\\" + Name;
            }
        }
    }

    public class DiskMap
    {
        const long SmallFile = 512 * 1024;
        public Node Root;
        public long Unreadable;
        public long FilesSeen, BytesSeen;

        public static DiskMap Scan(string root, CancellationToken ct, Action<long, long> progress)
        {
            DiskMap map = new DiskMap();
            map.Root = new Node { Name = root, IsDir = true };
            ConcurrentStack<Node> todo = new ConcurrentStack<Node>();
            todo.Push(map.Root);
            int pending = 1;
            Work.Run(Work.Threads, () =>
                {
                    Node n; Native.Reader f = new Native.Reader(); List<Node> below = new List<Node>();
                    while (Volatile.Read(ref pending) > 0 && !ct.IsCancellationRequested)
                    {
                        if (!todo.TryPop(out n)) { Thread.Sleep(1); continue; }
                        try
                        {
                            List<Node> kids = new List<Node>(); below.Clear();
                            long rest = 0, restCount = 0, here = 0, seen = 0;
                            f.Open(n.Path);
                            while (f.Next())
                            {
                                seen++;
                                if (f.Now.IsLink) continue;
                                if (f.Now.IsDir)
                                {
                                    Node c = new Node { Name = f.Name, Parent = n, IsDir = true };
                                    kids.Add(c); below.Add(c);
                                    continue;
                                }
                                long size = f.Now.IsCloudOnly ? 0 : f.Now.Size;
                                here += size;
                                if (size < SmallFile) { rest += size; restCount++; continue; }
                                Node big = new Node { Name = f.Name, Parent = n, Size = size, Files = 1 };
                                big.HoldsDisk = IsVirtualDisk(big.Name); kids.Add(big);
                            }
                            if (!f.Ok) Interlocked.Increment(ref map.Unreadable);
                            if (restCount > 0) kids.Add(new Node { Parent = n, Size = rest, Files = restCount, IsRest = true });
                            n.Children = kids;
                            long bytes = Interlocked.Add(ref map.BytesSeen, here), total = Interlocked.Add(ref map.FilesSeen, seen);
                            n.Open = below.Count;       // must be known before any folder below can finish
                            if (below.Count == 0) Finish(n);
                            else { Interlocked.Add(ref pending, below.Count); todo.PushRange(below.ToArray()); }
                            if (progress != null && (total & 0x3FF) < seen) progress(total, bytes);
                        }
                        finally { Interlocked.Decrement(ref pending); }
                    }
                });
            ct.ThrowIfCancellationRequested();
            return map;
        }

        /// <summary>Adds a folder up as soon as everything below it is read, so small folders are let go during the scan.</summary>
        static void Finish(Node n)
        {
            while (n != null)
            {
                n.Size = 0; n.Files = 0;
                foreach (Node c in n.Children) { n.Size += c.Size; n.Files += c.Files; if (c.HoldsDisk) n.HoldsDisk = true; }
                Shrink(n);
                n = n.Parent; if (n == null || Interlocked.Decrement(ref n.Open) != 0) return;
            }
        }

        /// <summary>Folders under 1 MB join the pile of small files: that is most folders, and nobody looks for space in them.</summary>
        static void Shrink(Node n)
        {
            Node pile = n.Children.FirstOrDefault(c => c.IsRest); long size = 0, files = 0; int gone = 0;
            foreach (Node c in n.Children) if (c.IsDir && c.Size < 1 << 20 && !c.HoldsDisk) { size += c.Size; files += c.Files; gone++; }
            if (gone > 0)
            {
                n.Children.RemoveAll(c => c.IsDir && c.Size < 1 << 20 && !c.HoldsDisk);
                if (pile == null && files > 0) n.Children.Add(pile = new Node { Parent = n, IsRest = true });
                if (pile != null) { pile.Size += size; pile.Files += files; }
            }
            if (pile != null) pile.Name = Fmt.Count(pile.Files, "small file", "small files");
            n.Children.Sort((a, b) => b.Size.CompareTo(a.Size)); n.Children.TrimExcess();
        }

        public static List<Node> Largest(Node root, int count)
        {
            List<Node> files = new List<Node>();
            Stack<Node> todo = new Stack<Node>();
            todo.Push(root);
            while (todo.Count > 0)
            {
                Node n = todo.Pop();
                if (n.Children == null) continue;
                foreach (Node c in n.Children)
                    if (c.IsDir) todo.Push(c); else if (!c.IsRest && c.Size >= 50L << 20) files.Add(c);
            }
            return files.OrderByDescending(f => f.Size).Take(count).ToList();
        }

        /// <summary>Virtual disks hold whole systems (WSL, emulators) and must be removed by the app that owns them.</summary>
        public static bool HoldsVirtualDisk(Node n)
        {
            return n.HoldsDisk || (!n.IsDir && IsVirtualDisk(n.Name));
        }
        public static bool IsVirtualDisk(string name)
        {
            string e = System.IO.Path.GetExtension(name).ToLowerInvariant();
            return e == ".vhdx" || e == ".vhd" || e == ".vmdk" || e == ".vdi" || e == ".qcow2";
        }

        /// <summary>Takes a deleted node out of the map and corrects every parent's total.</summary>
        public static void Remove(Node n)
        {
            if (n.Parent == null) return;
            n.Parent.Children.Remove(n);
            for (Node p = n.Parent; p != null; p = p.Parent) { p.Size -= n.Size; p.Files -= n.Files; }
        }
    }

    public class Finding
    {
        public string Path, Identity, Note, Group;
        public long Size;
        public DateTime Write;
        public bool Sure;       // safe to suggest: checked against the unpacked files, or an obvious "(1)" copy
        public string Hash;
    }

    public static class Finders
    {
        static readonly string[] ArchiveExt = { ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".xz" };
        static readonly string[] SetupWords = { "setup", "install", "installer", "_x64", "-x64", "x86_64", "win64", "amd64" };

        static bool Real(string p, Entry e) { return !e.IsLink && !e.IsCloudOnly && Guard.Check(p) == null; }

        // ---- Archives whose contents are already unpacked next to them ----------------------

        public static List<Finding> ExtractedArchives(string root)
        {
            List<Finding> found = new List<Finding>();
            Stack<KeyValuePair<string, int>> todo = new Stack<KeyValuePair<string, int>>();
            todo.Push(new KeyValuePair<string, int>(root, 0));
            while (todo.Count > 0)
            {
                KeyValuePair<string, int> at = todo.Pop();
                List<Entry> list = Native.List(at.Key);
                Dictionary<string, Entry> dirs = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                foreach (Entry e in list) if (e.IsDir && !e.IsLink) dirs[e.Name] = e;
                foreach (Entry e in list)
                {
                    string p = Path.Combine(at.Key, e.Name);
                    if (e.IsDir) { if (!e.IsLink && at.Value < 2) todo.Push(new KeyValuePair<string, int>(p, at.Value + 1)); continue; }
                    string ext = Path.GetExtension(e.Name).ToLowerInvariant();
                    if (!ArchiveExt.Contains(ext) || e.Size < 1 << 20 || !Real(p, e)) continue;
                    string stem = Path.GetFileNameWithoutExtension(e.Name);
                    if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) stem = stem.Substring(0, stem.Length - 4);
                    Finding f = new Finding { Path = p, Size = e.Size, Write = e.Write };
                    if (ext == ".zip")
                    {
                        string where = ZipUnpackedAt(p, at.Key, Path.Combine(at.Key, stem));
                        if (where == null) continue;
                        f.Sure = true;
                        f.Note = "Unpacked in " + Path.GetFileName(where);
                    }
                    else
                    {
                        if (!dirs.ContainsKey(stem) || Walk.Measure(Path.Combine(at.Key, stem)).Size < e.Size) continue;
                        f.Note = "Probably unpacked, but not verified";
                    }
                    f.Identity = Native.Identity(p);
                    found.Add(f);
                }
            }
            return found.OrderByDescending(f => f.Size).ToList();
        }

        /// <summary>The folder holding every file of the zip at its original size, or null.</summary>
        public static string ZipUnpackedAt(string zip, string parent, string sameName)
        {
            try
            {
                using (ZipArchive z = ZipFile.OpenRead(zip))
                {
                    List<ZipArchiveEntry> files = z.Entries.Where(x => x.Name.Length > 0).ToList();
                    if (files.Count == 0) return null;
                    foreach (string root in new string[] { sameName, parent })
                    {
                        if (!Directory.Exists(root)) continue;
                        bool all = true;
                        foreach (ZipArchiveEntry x in files)
                        {
                            string rel = x.FullName.Replace('/', '\\');
                            Entry e;
                            if (rel.Contains("..") || !Native.Stat(root + "\\" + rel, out e) || e.IsDir || e.Size != x.Length) { all = false; break; }
                        }
                        if (all) return root == parent && files[0].FullName.IndexOf('/') > 0 ? Path.Combine(parent, files[0].FullName.Split('/')[0]) : root;
                    }
                }
            }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            return null;
        }

        // ---- Setup files and broken downloads -----------------------------------------------

        public static List<Finding> Installers(string root, int minDays)
        {
            List<KeyValuePair<string, Entry>> files = new List<KeyValuePair<string, Entry>>();
            Stack<KeyValuePair<string, int>> todo = new Stack<KeyValuePair<string, int>>();
            todo.Push(new KeyValuePair<string, int>(root, 0));
            while (todo.Count > 0)
            {
                KeyValuePair<string, int> at = todo.Pop();
                List<Entry> list = Native.List(at.Key);
                // Beside DLLs, an .exe belongs to an unpacked program rather than being a download.
                if (at.Value > 0 && list.Any(e => e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) continue;
                foreach (Entry e in list)
                {
                    string p = Path.Combine(at.Key, e.Name);
                    if (e.IsDir) { if (!e.IsLink && at.Value < 2) todo.Push(new KeyValuePair<string, int>(p, at.Value + 1)); }
                    else if ((DateTime.UtcNow - e.Write).TotalDays >= minDays && e.Size >= 256 * 1024) files.Add(new KeyValuePair<string, Entry>(p, e));
                }
            }
            // The virus scanner checks a program the first time it is opened, which can take seconds. So remember the answers.
            ConcurrentDictionary<string, string> known = LoadKnown(); int before = known.Count;
            ConcurrentBag<Finding> found = new ConcurrentBag<Finding>();
            Work.Each(files, f =>
            {
                string note = SetupNote(f.Key, f.Value, known);
                if (note != null && Real(f.Key, f.Value)) found.Add(new Finding { Path = f.Key, Size = f.Value.Size, Write = f.Value.Write, Note = note, Identity = Native.Identity(f.Key) });
            });
            if (known.Count != before) SaveKnown(known);
            return found.OrderByDescending(f => f.Size).ToList();
        }

        static string KnownFile { get { return Path.Combine(Env.Data, "programs.txt"); } }
        static ConcurrentDictionary<string, string> LoadKnown()
        {
            ConcurrentDictionary<string, string> d = new ConcurrentDictionary<string, string>();
            try { if (File.Exists(KnownFile)) foreach (string l in File.ReadAllLines(KnownFile)) { int t = l.IndexOf('\t'); if (t > 0) d[l.Substring(t + 1)] = l.Substring(0, t); } }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return d;
        }
        static void SaveKnown(ConcurrentDictionary<string, string> d)
        {
            try { Directory.CreateDirectory(Env.Data); File.WriteAllLines(KnownFile, d.Reverse().Take(3000).Select(k => k.Value + "\t" + k.Key)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static string SetupNote(string p, Entry e, ConcurrentDictionary<string, string> known)
        {
            string ext = Path.GetExtension(e.Name).ToLowerInvariant(), n = e.Name.ToLowerInvariant();
            if (ext == ".msi" || ext == ".msix" || ext == ".msixbundle" || ext == ".appx" || ext == ".appxbundle") return "Windows installer package";
            if (ext == ".crdownload" || ext == ".part" || ext == ".partial" || ext == ".opdownload") return "Download that never finished";
            if (ext != ".exe") return null;
            if (SetupWords.Any(w => n.Contains(w))) return "Setup program";
            if (e.IsCloudOnly) return null;
            string key = p + "|" + e.Size + "|" + e.Write.Ticks, was;
            if (known.TryGetValue(key, out was)) return was == "setup" ? "Setup program" : null;
            try
            {
                System.Diagnostics.FileVersionInfo v = System.Diagnostics.FileVersionInfo.GetVersionInfo(p);
                string d = ((v.FileDescription ?? "") + " " + (v.InternalName ?? "") + " " + (v.OriginalFilename ?? "") + " " + (v.Comments ?? "")).ToLowerInvariant();
                bool yes = d.Contains("setup") || d.Contains("install"); known[key] = yes ? "setup" : "other";
                return yes ? "Setup program" : null;
            }
            catch (IOException) { return null; }
        }

        // ---- Duplicates -----------------------------------------------------------------------

        /// <summary>Kinds of file people save twice by accident. Data files of games and mods are often identical on purpose.</summary>
        static readonly HashSet<string> Personal = new HashSet<string>((".pdf .doc .docx .ppt .pptx .xls .xlsx .odt .txt .csv .rtf .epub .jpg .jpeg .png .gif .webp .heic .tif .tiff .psd .ai .svg "
            + ".mp4 .mkv .mov .avi .webm .wmv .m4v .mp3 .wav .flac .m4a .aac .ogg .zip .rar .7z .iso .exe .msi .apk").Split(' '), StringComparer.OrdinalIgnoreCase);

        /// <summary>Inside a program, game or code project identical files are normal and needed.</summary>
        static bool IsProgramFolder(List<Entry> l)
        {
            return l.Any(e => e.IsDir ? (e.Name == ".git" || e.Name == "node_modules" || e.Name.EndsWith("_Data", StringComparison.Ordinal))
                : (e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || e.Name == "package.json" || e.Name == "Cargo.toml" || e.Name == "pyvenv.cfg"
                   || e.Name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".ftex", StringComparison.OrdinalIgnoreCase)));
        }

        public static List<Finding> Duplicates(IEnumerable<string> roots, long minSize, CancellationToken ct, Action<string> progress)
        {
            Dictionary<long, List<Finding>> bySize = new Dictionary<long, List<Finding>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots.Where(Directory.Exists))
            {
                Stack<string> todo = new Stack<string>();
                todo.Push(root);
                while (todo.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    string d = todo.Pop();
                    if (!seen.Add(d)) continue;
                    List<Entry> l = Native.List(d);
                    if (d != root && IsProgramFolder(l)) continue;
                    foreach (Entry e in l)
                    {
                        string p = d.TrimEnd('\\') + "\\" + e.Name;
                        if (e.IsDir) { if (!e.IsLink && !e.Name.StartsWith(".", StringComparison.Ordinal)) todo.Push(p); continue; }
                        if (e.Size < minSize || e.IsLink || e.IsCloudOnly || !Personal.Contains(Path.GetExtension(e.Name))) continue; // hashing a cloud file would download it
                        List<Finding> same;
                        if (!bySize.TryGetValue(e.Size, out same)) bySize[e.Size] = same = new List<Finding>();
                        same.Add(new Finding { Path = p, Size = e.Size, Write = e.Write });
                    }
                }
            }
            List<Finding> cand = bySize.Values.Where(v => v.Count > 1).SelectMany(v => v).ToList();
            if (progress != null) progress("Comparing " + Fmt.Count(cand.Count, "file", "files"));
            Work.Each(cand, f => { f.Identity = Native.Identity(f.Path); f.Hash = HashFile(f.Path, true, ct); });
            // Two names for one file (hard links) free nothing, so only one of them counts.
            cand = cand.Where(f => f.Hash != null && f.Identity != null).GroupBy(f => f.Identity).Select(g => g.First()).ToList();
            cand = cand.GroupBy(f => f.Size + "|" + f.Hash).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
            long todoBytes = cand.Sum(f => f.Size), doneBytes = 0;
            Work.Each(cand, f =>
            {
                f.Hash = HashFile(f.Path, false, ct);
                long now = Interlocked.Add(ref doneBytes, f.Size);
                if (progress != null) progress("Comparing contents, " + Fmt.Size(now) + " of " + Fmt.Size(todoBytes));
            });
            List<Finding> result = new List<Finding>();
            foreach (IGrouping<string, Finding> g in cand.Where(f => f.Hash != null).GroupBy(f => f.Size + "|" + f.Hash)
                .Where(g => g.Count() > 1).OrderByDescending(g => g.First().Size * (g.Count() - 1)))
            {
                // Suggest keeping the one with the plainest name: "report.pdf" over "report (1).pdf".
                List<Finding> l = g.OrderBy(f => LooksLikeCopy(f.Path) ? 1 : 0).ThenBy(f => f.Write).ThenBy(f => f.Path.Length).ToList();
                foreach (Finding f in l) { f.Group = g.Key; f.Sure = f != l[0] && LooksLikeCopy(f.Path); f.Note = f == l[0] ? "Keep" : "Identical copy"; }
                result.AddRange(l);
            }
            return result;
        }

        public static bool LooksLikeCopy(string path)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(path), @"(\(\d+\)|[ _-]copy( \d+)?|_\d)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        public static string HashFile(string path, bool sampleOnly, CancellationToken ct)
        {
            try
            {
                using (FileStream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
                using (SHA256 sha = new SHA256Cng())   // Windows' own, several times faster than the .NET one
                {
                    byte[] buf = new byte[sampleOnly ? 1 << 16 : 1 << 20];
                    if (sampleOnly)
                    {
                        foreach (long pos in new long[] { 0, s.Length / 2, Math.Max(0, s.Length - buf.Length) })
                        {
                            s.Position = pos;
                            int n = s.Read(buf, 0, buf.Length);
                            sha.TransformBlock(buf, 0, n, null, 0);
                        }
                    }
                    else
                    {
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); sha.TransformBlock(buf, 0, n, null, 0); }
                    }
                    sha.TransformFinalBlock(buf, 0, 0);
                    return BitConverter.ToString(sha.Hash).Replace("-", "");
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        /// <summary>
        /// Recycles the chosen copies, but only while another identical copy that is not being
        /// removed still exists. If someone picks every copy, the last one always stays.
        /// </summary>
        public static void RemoveDuplicates(List<Finding> all, List<Finding> chosen, Outcome o, IntPtr owner)
        {
            HashSet<Finding> gone = new HashSet<Finding>();
            foreach (Finding f in chosen)
            {
                Entry now;
                if (!Native.Stat(f.Path, out now) || now.Size != f.Size || now.Write != f.Write) { o.Skip(f.Path, "changed since the scan"); continue; }
                bool survivor = all.Any(x => x != f && x.Group == f.Group && !gone.Contains(x) && StillSame(x));
                if (!survivor) { o.Skip(f.Path, "last remaining copy, kept"); continue; }
                int before = o.Done;
                Deleter.Delete(f.Path, f.Identity, HowToDelete.Recycle, "Duplicate", o, owner);
                if (o.Done > before) gone.Add(f);
            }
        }
        static bool StillSame(Finding x)
        {
            Entry e;
            return Native.Stat(x.Path, out e) && e.Size == x.Size && e.Write == x.Write && Native.Identity(x.Path) == x.Identity;
        }

        // ---- Rebuildable folders in code projects ---------------------------------------------

        public static List<Finding> Projects(IEnumerable<string> roots)
        {
            ConcurrentBag<Finding> found = new ConcurrentBag<Finding>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots.Where(Directory.Exists)) Look(root, 0, seen, found);
            Work.Each(found, f =>
            {
                f.Size = Walk.Measure(f.Path).Size;
                f.Identity = Native.Identity(f.Path);
                f.Write = ProjectTouched(Path.GetDirectoryName(f.Path));
            });
            return found.Where(f => f.Size > 0 && f.Identity != null).OrderByDescending(f => f.Size).ToList();
        }

        static void Look(string dir, int depth, HashSet<string> seen, ConcurrentBag<Finding> found)
        {
            if (depth > 8 || !seen.Add(dir)) return;
            List<Entry> l = Native.List(dir);
            Func<string, bool> has = n => l.Any(e => !e.IsDir && string.Equals(e.Name, n, StringComparison.OrdinalIgnoreCase));
            foreach (Entry e in l)
            {
                if (!e.IsDir || e.IsLink) continue;
                string p = dir.TrimEnd('\\') + "\\" + e.Name, note = null;
                bool sure = true, artifact = true;
                switch (e.Name)
                {
                    case "node_modules": note = "npm install brings it back"; sure = has("package.json"); break;
                    case ".next": case ".nuxt": case ".turbo": case ".parcel-cache":
                        note = "Rebuilt on the next run"; sure = has("package.json"); break;
                    case "target": artifact = has("Cargo.toml"); note = "cargo build brings it back"; break;
                    case ".venv": case "venv":
                        artifact = File.Exists(Path.Combine(p, "pyvenv.cfg"));
                        sure = has("requirements.txt") || has("pyproject.toml");
                        note = sure ? "Can be reinstalled" : "Cannot be recreated automatically";
                        break;
                    default:
                        artifact = false;
                        if (e.Name.EndsWith(Deleter.Suffix, StringComparison.OrdinalIgnoreCase)) { artifact = true; note = "Unfinished cleanup"; }
                        break;
                }
                if (artifact)
                {
                    if (e.Name == "node_modules" && !sure) note = "May belong to an installed tool";
                    if (Guard.Check(p) == null && !Deleter.IsActive(p)) found.Add(new Finding { Path = p, Note = note, Sure = sure });
                    continue;
                }
                // Hidden folders hold installed tools, not projects. T3 keeps its projects in .t3.
                if (e.Name.StartsWith(".", StringComparison.Ordinal) && e.Name != ".t3") continue;
                if (depth <= 1 && (e.Name == "AppData" || e.Name == "tools")) continue;
                Look(p, depth + 1, seen, found);
            }
        }

        /// <summary>Last time the project's own files changed, ignoring what was installed into it.</summary>
        static DateTime ProjectTouched(string dir)
        {
            DateTime newest = DateTime.MinValue;
            Stack<KeyValuePair<string, int>> todo = new Stack<KeyValuePair<string, int>>();
            todo.Push(new KeyValuePair<string, int>(dir, 0));
            while (todo.Count > 0)
            {
                KeyValuePair<string, int> at = todo.Pop();
                foreach (Entry e in Native.List(at.Key))
                {
                    if (!e.IsDir) { if (e.Write > newest) newest = e.Write; }
                    else if (!e.IsLink && at.Value < 3 && !e.Name.StartsWith(".", StringComparison.Ordinal) && e.Name != "node_modules" && e.Name != "venv" && e.Name != "target")
                        todo.Push(new KeyValuePair<string, int>(at.Key + "\\" + e.Name, at.Value + 1));
                }
            }
            return newest;
        }
    }
}
