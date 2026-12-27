// Safety tests. They run in a throwaway sandbox and never touch real files.
//   build.ps1 -Test            run them
//   Tests.exe scan             read-only report of what Deorbit would find on this PC
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Deorbit;

static class Tests
{
    static int passed, failed;
    static void Is(bool ok, string what)
    {
        if (ok) passed++; else { failed++; Console.WriteLine("  FAIL  " + what); }
    }
    static string Put(string path, int bytes, double ageDays)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        byte[] b = new byte[bytes];
        new Random(path.Length * 31 + bytes).NextBytes(b);
        File.WriteAllBytes(path, b);
        File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
        return path;
    }
    static void Age(string dir, double days)
    {
        foreach (string d in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories)) { Directory.SetCreationTimeUtc(d, DateTime.UtcNow.AddDays(-days)); Directory.SetLastWriteTimeUtc(d, DateTime.UtcNow.AddDays(-days)); }
        Directory.SetCreationTimeUtc(dir, DateTime.UtcNow.AddDays(-days)); Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow.AddDays(-days));
    }
    static void Junction(string link, string target)
    {
        ProcessStartInfo i = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"");
        i.UseShellExecute = false; i.CreateNoWindow = true; i.RedirectStandardOutput = true;
        using (Process p = Process.Start(i)) p.WaitForExit();
        if (!Directory.Exists(link)) throw new Exception("could not create junction");
    }
    static Outcome Del(string path, HowToDelete how) { Outcome o = new Outcome(); Deleter.Delete(path, Native.Identity(path), how, "test", o, IntPtr.Zero); return o; }

    static int Main(string[] a)
    {
        if (a.Length > 0 && a[0] == "recycle") return RecycleOnce();
        if (a.Length > 0 && a[0] == "scan") { Report(a.Length > 1 ? a[1] : null); return 0; }
        string box = Path.Combine(Path.GetTempPath(), "deorbit-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Env.UseSandbox(box);
        try
        {
            GuardRefuses(); Deleting(box); TempRules(); Caches(); OtherRules(); ArchivesAndInstallers(); Duplicates(); ProjectsAndMap(box); Misc();
        }
        finally { Native.Rename(box, box); long f = 0; Wipe(box); if (f != 0) { } }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
    static void Wipe(string d)
    {
        foreach (Entry e in Native.List(d))
        {
            string p = d + "\\" + e.Name;
            if (e.IsDir) { if (e.IsLink) Native.RemoveDir(p); else Wipe(p); } else Native.DeleteFile(p);
        }
        Native.RemoveDir(d);
    }

    static void GuardRefuses()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (string p in new string[] { null, "", "C:", @"C:\", @"C:\\", "relative", @"\\server\share\x", @"\\?\C:\x", win, win + @"\Temp\x", pf, pf + @"\App",
            @"C:\ProgramData\x", @"C:\Users", @"C:\Users\Public\x", @"C:\$Recycle.Bin\x", Env.Profile, Env.Local, Env.Roaming, Env.Temp, Env.Downloads,
            Env.Desktop, Env.Documents, Env.Profile + @"\AppData", Env.Profile + @"\.ssh", Env.Profile + @"\.ssh\id_rsa", Env.Roaming + @"\Microsoft\Protect\x",
            Env.Roaming + @"\Microsoft", Env.Temp + @"\..\..\x", Env.Temp + @"\x ", Env.Temp + @"\x.", Env.Temp + @"\*", Env.Temp + @"\a:b", Env.Temp + "/x" })
            Is(Guard.Check(p) != null, "guard must refuse: " + p);
        Is(Guard.Check(Put(Env.Profile + @"\vm\ext4.vhdx", 10, 9)) != null, "guard must refuse a virtual disk");
        string ok = Put(Env.Temp + @"\fine.tmp", 10, 9);
        Is(Guard.Check(ok) == null, "guard should allow a temp file");
        Guard.Protect(Env.Temp + @"\keep");
        Put(Env.Temp + @"\keep\a.bin", 10, 9);
        Is(Guard.Check(Env.Temp + @"\keep\a.bin") != null, "user-protected child refused");
        Is(Guard.Check(Env.Temp + @"\KEEP") != null, "user protection ignores case");
        Guard.Reload();
        Is(Guard.Check(Env.Temp + @"\keep") != null, "user protection is saved to disk");
        Guard.Unprotect(Env.Temp + @"\keep");
        Is(Guard.Check(Env.Temp + @"\keep") == null, "user protection can be removed");
        File.Delete(ok);
        Wipe(Env.Temp + @"\keep");
    }

    static void Deleting(string box)
    {
        string prize = Put(Env.Documents + @"\thesis\final.docx", 5000, 1);
        string d = Env.Temp + @"\withlink";
        Put(d + @"\junk.bin", 3000, 9);
        Junction(d + @"\link", Env.Documents + @"\thesis");
        Is(Guard.Check(d + @"\link\final.docx") != null, "path through a junction refused");
        Is(Walk.Measure(d).Size == 3000, "junction target not counted");
        Outcome o = Del(d, HowToDelete.Whole);
        Is(!Directory.Exists(d) && File.Exists(prize), "junction dropped, its target untouched");
        Is(o.Freed == 3000, "freed counts only real files");

        string busy = Env.Temp + @"\busy";
        Put(busy + @"\sub\open.bin", 100, 9); Put(busy + @"\other.bin", 100, 9);
        using (new FileStream(busy + @"\sub\open.bin", FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            o = Del(busy, HowToDelete.Whole);
            Is(o.Done == 0 && File.Exists(busy + @"\other.bin") && File.Exists(busy + @"\sub\open.bin"), "whole delete leaves everything when one file is open");
            o = Del(busy, HowToDelete.Contents);
            Is(File.Exists(busy + @"\sub\open.bin") && !File.Exists(busy + @"\other.bin") && o.Skipped == 1, "contents delete skips only the open file");
        }
        Is(Del(busy, HowToDelete.Contents).Skipped == 0 && Directory.Exists(busy), "contents delete keeps the folder itself");

        string swap = Put(Env.Temp + @"\swap.bin", 10, 9);
        string id = Native.Identity(swap);
        File.Move(swap, swap + ".old"); Put(swap, 20, 0);
        o = new Outcome();
        Deleter.Delete(swap, id, HowToDelete.Whole, "test", o, IntPtr.Zero);
        Is(File.Exists(swap) && o.Skipped == 1, "a different file at the same path is left alone");

        string ro = Put(Env.Temp + @"\readonly\r.bin", 10, 9);
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        Del(Env.Temp + @"\readonly", HowToDelete.Whole);
        Is(!Directory.Exists(Env.Temp + @"\readonly"), "read-only files are handled");

        // Many threads on one big tree: a crowded folder, nested ones, a junction, a read-only file and one that is open.
        string crowd = Env.Temp + @"\crowd"; long sum = 0;
        for (int i = 0; i < 1300; i++) { Put(crowd + (i < 900 ? @"\f" + i : @"\d" + i % 40 + @"\e" + i % 7 + @"\f" + i), 100 + i, 9); sum += 100 + i; }
        File.SetAttributes(crowd + @"\f5", FileAttributes.ReadOnly); Junction(crowd + @"\d3\link", Env.Documents + @"\thesis");
        using (new FileStream(crowd + @"\d4\e2\f" + Directory.GetFiles(crowd + @"\d4\e2")[0].Split('f').Last(), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            long held = new FileInfo(Directory.GetFiles(crowd + @"\d4\e2")[0]).Length;
            o = Del(crowd, HowToDelete.Contents);
            Is(o.Freed == sum - held && o.Skipped == 1 && Directory.GetFiles(crowd, "*", SearchOption.AllDirectories).Length == 1, "parallel delete frees exactly everything but the open file");
        }
        o = Del(crowd, HowToDelete.Whole);
        Is(!Directory.Exists(crowd) && File.Exists(prize), "parallel delete finishes the job and leaves the junction's target alone");
        CleanGroup many = new CleanGroup { Key = "x", Title = "many" }; long all = 0;
        for (int i = 0; i < 60; i++) { string q = Env.Temp + @"\many" + i; for (int k = 0; k < 12; k++) { Put(q + @"\s" + k % 3 + @"\f" + k, 50 + i, 9); all += 50 + i; } many.Items.Add(new CleanItem { Path = q, Identity = i == 7 ? "someone else" : Native.Identity(q), Files = 12, How = HowToDelete.Whole }); }
        o = new Outcome(); CleanRules.Clean(many, o);
        Is(o.Done == 59 && o.Skipped == 1 && o.Freed == all - 12 * 57 && Directory.Exists(Env.Temp + @"\many7"), "items cleaned side by side are counted exactly, and a swapped one is kept");
        Wipe(Env.Temp + @"\many7");

        // Quick mode: big files first, crumbs later, and a sweep that was cut short is finished by the next start.
        string q1 = Env.Temp + @"\quick"; Put(q1 + @"\a\big.bin", 900000, 9); Put(q1 + @"\a\b\tiny.txt", 40, 9); Junction(q1 + @"\a\link", Env.Documents + @"\thesis");
        CleanGroup quick = new CleanGroup { Key = "x", Title = "quick" }; quick.Items.Add(new CleanItem { Path = q1, Identity = Native.Identity(q1), Size = 900040, How = HowToDelete.Whole });
        o = new Outcome(); List<Deleter.Aside> crumbs = CleanRules.Quick(new List<CleanGroup> { quick }, o); string aside = crumbs[0].Path;
        Is(o.Freed == 900000 && !Directory.Exists(q1) && File.Exists(aside + @"\a\b\tiny.txt"), "quick mode frees the big file and leaves the crumb for later");
        Is(!CleanRules.Scan().SelectMany(x => x.Items).Any(i => i.Path == aside), "a folder on its way out is not offered again");
        Put(q1 + @"\new.txt", 10, 9); Is(Deleter.SetAside(q1, null, "test", 10, new Outcome()).Path != aside, "a new folder of the same name gets its own place");
        string notes = Env.Data + @"\pending.txt", innocent = Env.Documents + @"\mine"; Put(innocent + @"\keep.txt", 10, 9);
        Is(File.ReadAllText(notes).Contains(aside), "the unfinished sweep is written down");
        File.AppendAllText(notes, innocent + "\r\n" + Env.Documents + "\r\n"); Deleter.Resume();
        Is(!Directory.Exists(aside) && File.Exists(prize) && File.Exists(innocent + @"\keep.txt"), "resume finishes the sweep and touches nothing it did not rename itself");
        Wipe(q1 + Deleter.Suffix); Wipe(q1 + ".2" + Deleter.Suffix); Wipe(innocent); if (File.Exists(notes)) File.Delete(notes);

        string deep = Env.Temp + @"\deep", cur = deep;
        Directory.CreateDirectory(deep);
        for (int i = 0; i < 12; i++) { cur += "\\" + new string((char)('a' + i), 30); Mk(cur); }
        Is(cur.Length > 260 && Walk.Measure(deep).Complete, "paths over 260 characters can be read");
        Del(deep, HowToDelete.Whole);
        Is(!Directory.Exists(deep), "paths over 260 characters can be deleted");
        Is(Log.Read().Count > 0, "deletions are logged");
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool CreateDirectoryW(string p, IntPtr s);
    static void Mk(string p) { CreateDirectoryW(@"\\?\" + p, IntPtr.Zero); }

    static string FakeProfile(string name, double days)
    {
        string d = Env.Temp + "\\" + name;
        Put(d + @"\Local State", 50, days); Put(d + @"\Last Version", 10, days); Put(d + @"\Default\Cache\x", 4000, days);
        Age(d, days);
        return d;
    }
    static void TempRules()
    {
        string stale = FakeProfile("toon-aaa", 0.5), fresh = FakeProfile("toon-bbb", 0), live = FakeProfile("toon-ccc", 0.5);
        Put(live + @"\lockfile", 1, 0.5); Age(live, 0.5);
        string old = Put(Env.Temp + @"\old\a.bin", 500, 10); Age(Env.Temp + @"\old", 10);
        string justUnpacked = Put(Env.Temp + @"\unpacked-today.bin", 500, 10); File.SetCreationTimeUtc(justUnpacked, DateTime.UtcNow);
        string mixed = Env.Temp + @"\mixed"; Put(mixed + @"\a.bin", 500, 10); Put(mixed + @"\sub\new.bin", 5, 0);
        using (new FileStream(live + @"\lockfile", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            List<CleanGroup> g = CleanRules.Scan();
            CleanGroup p = g.First(x => x.Key == "temp-profiles"), t = g.First(x => x.Key == "temp-old");
            Is(p.Items.Any(i => i.Path == stale && !i.InUse), "stale test profile found");
            Is(!p.Items.Any(i => i.Path == fresh), "profile used in the last hour is not offered");
            Is(p.Items.Any(i => i.Path == live && i.InUse), "profile with a held lock is marked in use");
            Is(t.Items.Any(i => i.Path == Env.Temp + @"\old"), "old temp folder found");
            Is(!t.Items.Any(i => i.Path == mixed), "temp folder with one recent file is not offered");
            Is(!t.Items.Any(i => i.Path == justUnpacked), "a file that arrived today is kept even if its date is old");
            Is(CleanRules.Found == g.Where(x => x.OnByDefault).Sum(x => x.Free), "live counter ends at the final total");
            File.WriteAllText(old, "touched again");
            Outcome o = new Outcome(); CleanRules.Clean(t, o); CleanRules.Clean(p, o);
            Is(File.Exists(old), "temp folder that changed after the scan is kept");
            Is(!Directory.Exists(stale), "stale test profile removed");
            Is(Directory.Exists(live) && Directory.Exists(fresh), "live and fresh profiles kept");
        }
    }

    static void Caches()
    {
        string ud = Env.Local + @"\Google\Chrome\User Data";
        foreach (string n in new string[] { "Default", "Profile 2" })
        {
            Put(ud + "\\" + n + @"\Preferences", 10, 1); Put(ud + "\\" + n + @"\Login Data", 10, 1); Put(ud + "\\" + n + @"\History", 10, 1);
            Put(ud + "\\" + n + @"\Cache\Cache_Data\index", 100, 1); Put(ud + "\\" + n + @"\Cache\Cache_Data\f_1", 30 << 20, 1);
            Put(ud + "\\" + n + @"\Local Storage\leveldb\LOCK", 1, 1);
            Put(ud + "\\" + n + @"\Service Worker\CacheStorage\x", 900, 1);
        }
        Put(Env.Roaming + @"\PlainApp\Cache\important.db", 5000, 1);
        CleanGroup c, off;
        using (new FileStream(ud + @"\Default\Local Storage\leveldb\LOCK", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            List<CleanGroup> g = CleanRules.Scan();
            c = g.First(x => x.Title == "Chrome cache"); off = g.First(x => x.Key == "offline");
            Is(c.Items.Any(i => i.Path.Contains("Default") && i.InUse), "open browser profile marked in use");
            Is(c.Items.Any(i => i.Path.Contains("Profile 2") && !i.InUse), "closed profile can be cleaned while the browser is open");
            Is(!off.OnByDefault, "offline website data is off by default");
            Is(!g.SelectMany(x => x.Items).Any(i => i.Path.Contains("PlainApp")), "a Cache folder in an unknown app is not touched");
            Is(!g.SelectMany(x => x.Items).Any(i => i.Path.EndsWith("Login Data") || i.Path.EndsWith("History") || i.Path.EndsWith("Preferences")), "browser data files never listed");
            Outcome o = new Outcome(); CleanRules.Clean(c, o);
            Is(Directory.Exists(ud + @"\Default\Cache") && !Directory.Exists(ud + @"\Profile 2\Cache"), "only the closed profile's cache was removed");
            Is(File.Exists(ud + @"\Profile 2\Login Data") && File.Exists(ud + @"\Profile 2\History"), "logins and history kept");
        }
    }

    static void OtherRules()
    {
        string v = Env.Profile + @"\.local\share\claude\versions";
        foreach (string n in new string[] { "2.1.9", "2.1.10", "2.0.99", "notes.txt" }) Put(v + "\\" + n, 100, 1);
        List<string> old = CleanRules.OldVersions(v);
        Is(old.Count == 2 && !old.Any(x => x.EndsWith("2.1.10")) && !old.Any(x => x.EndsWith("notes.txt")), "newest version kept, compared as numbers");
        Put(Env.Local + @"\app-updater\installer.exe", 100, 1); Put(Env.Local + @"\app-updater\pending\new.exe", 100, 1);
        CleanGroup g = CleanRules.Scan().First(x => x.Key == "updaters");
        Is(g.Items.Count == 1 && g.Items[0].Path.EndsWith("installer.exe"), "an update waiting to install is not offered");
    }

    static void ArchivesAndInstallers()
    {
        string d = Env.Downloads;
        Put(d + @"\src\big.bin", 2 << 20, 20); Put(d + @"\src\n\small.txt", 50, 20);
        ZipFile.CreateFromDirectory(d + @"\src", d + @"\good.zip"); ZipFile.ExtractToDirectory(d + @"\good.zip", d + @"\good");
        ZipFile.CreateFromDirectory(d + @"\src", d + @"\partial.zip"); ZipFile.ExtractToDirectory(d + @"\partial.zip", d + @"\partial");
        File.Delete(d + @"\partial\n\small.txt");
        ZipFile.CreateFromDirectory(d + @"\src", d + @"\alone.zip");
        Put(d + @"\thing.rar", 2 << 20, 20); Put(d + @"\thing\x.bin", 3 << 20, 20);
        Put(d + @"\short.rar", 2 << 20, 20); Put(d + @"\short\x.bin", 100, 20);
        List<Finding> f = Finders.ExtractedArchives(d);
        Is(f.Any(x => x.Path.EndsWith("good.zip") && x.Sure), "fully extracted zip verified");
        Is(!f.Any(x => x.Path.EndsWith("partial.zip")), "zip with one file missing is not offered");
        Is(!f.Any(x => x.Path.EndsWith("alone.zip")), "zip that was never extracted is not offered");
        Is(f.Any(x => x.Path.EndsWith("thing.rar") && !x.Sure), "rar matched by name is marked as not compared");
        Is(!f.Any(x => x.Path.EndsWith("short.rar")), "rar beside a smaller folder is not offered");
        Put(d + @"\CoolSetup.exe", 300 << 10, 30); Put(d + @"\NewSetup.exe", 300 << 10, 1); Put(d + @"\portable.exe", 300 << 10, 30);
        Put(d + @"\prog\install-helper.exe", 300 << 10, 30); Put(d + @"\prog\lib.dll", 10, 30); Put(d + @"\movie.crdownload", 300 << 10, 30);
        f = Finders.Installers(d, 14);
        Is(f.Count == 2 && f.Any(x => x.Path.EndsWith("CoolSetup.exe")) && f.Any(x => x.Path.EndsWith(".crdownload")), "only old setup files and broken downloads listed");
    }

    static void Duplicates()
    {
        string d = Env.Documents + @"\dup";
        string one = Put(d + @"\report.pdf", 3 << 20, 5);
        File.Copy(one, d + @"\report (1).pdf"); File.Copy(one, d + @"\sub-report.pdf");
        byte[] b = File.ReadAllBytes(one); b[1000000] ^= 1; File.WriteAllBytes(d + @"\near.pdf", b);
        Directory.CreateDirectory(d + @"\mod"); File.Copy(one, d + @"\mod\a.bin"); File.Copy(one, d + @"\mod\b.bin");
        Directory.CreateDirectory(d + @"\game"); File.Copy(one, d + @"\game\asset.bin"); Put(d + @"\game\engine.dll", 10, 5);
        List<Finding> f = Finders.Duplicates(new string[] { d }, 1 << 20, CancellationToken.None, null);
        Is(f.Count == 3, "three identical files found, near match and game folder ignored (got " + f.Count + ")");
        Is(f.Count > 0 && f[0].Path == one && f[0].Note == "Keep", "original suggested to keep");
        Is(f.Count(x => x.Sure) == 1 && f.First(x => x.Sure).Path.EndsWith("(1).pdf"), "only the obvious copy is suggested");
        // Select every copy: guard must keep one. Recycling is stubbed out by making the others vanish from the choice.
        Outcome o = new Outcome();
        foreach (Finding x in f.Skip(1)) File.Delete(x.Path);
        Finders.RemoveDuplicates(f, new List<Finding> { f[0] }, o, IntPtr.Zero);
        Is(File.Exists(one) && o.Skipped == 1, "last remaining copy is never removed");
    }

    static void ProjectsAndMap(string box)
    {
        string r = Env.Profile + @"\code";
        Put(r + @"\web\package.json", 10, 40); Put(r + @"\web\node_modules\a\index.js", 2000, 1);
        Put(r + @"\loose\node_modules\a\index.js", 2000, 1);
        Put(r + @"\rs\Cargo.toml", 10, 1); Put(r + @"\rs\target\debug\x", 3000, 1);
        Put(r + @"\photos\target\holiday.jpg", 3000, 1);
        Put(r + @"\py\venv\pyvenv.cfg", 10, 1); Put(r + @"\fake\venv\diary.txt", 10, 1);
        List<Finding> f = Finders.Projects(new string[] { r });
        Is(f.Any(x => x.Path.EndsWith(@"web\node_modules") && x.Sure), "node_modules with package.json found");
        Is(f.Any(x => x.Path.EndsWith(@"loose\node_modules") && !x.Sure), "node_modules without package.json flagged");
        Is(f.Any(x => x.Path.EndsWith(@"rs\target")) && !f.Any(x => x.Path.Contains("photos")), "target only counts beside Cargo.toml");
        Is(f.Any(x => x.Path.EndsWith(@"py\venv") && !x.Sure) && !f.Any(x => x.Path.Contains("fake")), "venv needs pyvenv.cfg, flagged without requirements");
        Is((DateTime.UtcNow - f.First(x => x.Path.EndsWith(@"web\node_modules")).Write).TotalDays > 30, "project age ignores installed packages");

        Put(r + @"\big.bin", 1 << 20, 1);
        DiskMap m = DiskMap.Scan(r, CancellationToken.None, null);
        long real = Directory.GetFiles(r, "*", SearchOption.AllDirectories).Sum(x => new FileInfo(x).Length);
        Is(m.Root.Size == real, "disk map total equals the real total");
        Node n = m.Root.Children.First(x => x.Name == "big.bin");
        Is(n.Path == r + @"\big.bin", "disk map rebuilds full paths");
        DiskMap.Remove(n);
        Is(m.Root.Size == real - (1 << 20), "removing an item corrects the totals");
    }

    static void Misc()
    {
        string e, x;
        Is(Apps.Split("\"C:\\Program Files\\A\\un.exe\" /S", out e, out x) && e == @"C:\Program Files\A\un.exe" && x == "/S", "quoted uninstall command");
        Is(Apps.Split(@"C:\Program Files\A\un.exe /S", out e, out x) && e == @"C:\Program Files\A\un.exe" && x == "/S", "unquoted uninstall command with spaces");
        Is(Apps.Split("MsiExec.exe /I{ABC}", out e, out x) && x == "/X{ABC}", "msi modify command becomes uninstall");
        // Uses a made-up name in the real registry key, and removes it again.
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        StartupItem s = new StartupItem { ApprovedKey = key, ApprovedName = "DeorbitSelfTest" };
        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key))
        {
            Startup.Set(s, false); byte[] off = (byte[])k.GetValue("DeorbitSelfTest");
            Startup.Set(s, true); byte[] on = (byte[])k.GetValue("DeorbitSelfTest");
            k.DeleteValue("DeorbitSelfTest");
            Is(off.Length == 12 && off[0] == 3 && on.Length == 12 && on[0] == 2, "startup switch writes what Task Manager writes");
        }
        Put(Env.Roaming + @"\Some Tool\s.ini", 10, 1); Put(Env.Roaming + @"\Some\s.ini", 10, 1);
        List<string> l = Apps.LeftBehind(new AppInfo { Name = "Some Tool 2.4", Folder = @"C:\Windows" });
        Is(l.Count == 1 && l[0].EndsWith("Some Tool"), "leftovers match the exact name only");
    }

    /// <summary>Sends one tiny file to the real Recycle Bin, checks it can be restored, then removes only that file.</summary>
    [STAThread]
    static int RecycleOnce()
    {
        string p = Put(Path.Combine(Path.GetTempPath(), "deorbit-recycle-" + Guid.NewGuid().ToString("N") + ".bin"), 1234, 0);
        Outcome o = null;
        Thread t = new Thread(() => { o = new Outcome(); Deleter.Delete(p, Native.Identity(p), HowToDelete.Recycle, "test", o, IntPtr.Zero); });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        string info = Directory.GetFiles(Path.GetPathRoot(p) + @"$Recycle.Bin\" + sid, "$I*").FirstOrDefault(f => System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(f)).Contains(Path.GetFileName(p)));
        Is(o.Done == 1 && o.Freed == 1234 && !File.Exists(p), "file left its folder");
        string data = info == null ? null : Path.Combine(Path.GetDirectoryName(info), "$R" + Path.GetFileName(info).Substring(2));
        Is(data != null && new FileInfo(data).Length == 1234, "file is restorable from the Recycle Bin");
        if (data != null) { File.Delete(data); File.Delete(info); }
        Console.WriteLine("recycle: " + passed + " passed, " + failed + " failed");
        return failed;
    }

    static void Report(string disk)
    {
        Stopwatch w = Stopwatch.StartNew();
        foreach (CleanGroup g in CleanRules.Scan())
        {
            Console.WriteLine("{0,10} free {1,10} in use  {2}{3}  ({4} items)", Fmt.Size(g.Free), Fmt.Size(g.Busy), g.OnByDefault ? "" : "[off] ", g.Title, g.Items.Count);
        }
        Console.WriteLine("clean scan " + w.ElapsedMilliseconds + " ms"); w.Restart();
        foreach (Finding f in Finders.ExtractedArchives(Env.Downloads)) Console.WriteLine("{0,10} {1} {2}", Fmt.Size(f.Size), f.Sure ? "VERIFIED" : "likely  ", Path.GetFileName(f.Path));
        Console.WriteLine("archives " + w.ElapsedMilliseconds + " ms"); w.Restart();
        List<Finding> ins = Finders.Installers(Env.Downloads, 14);
        Console.WriteLine("installers: " + ins.Count + ", " + Fmt.Size(ins.Sum(f => f.Size)) + ", " + w.ElapsedMilliseconds + " ms"); w.Restart();
        List<Finding> pr = Finders.Projects(new string[] { Env.Profile });
        foreach (Finding f in pr) Console.WriteLine("{0,10} {1} {2}  {3}", Fmt.Size(f.Size), f.Sure ? "ok   " : "check", f.Path, Fmt.Age(f.Write));
        Console.WriteLine("projects " + w.ElapsedMilliseconds + " ms"); w.Restart();
        List<AppInfo> apps = Apps.List();
        Console.WriteLine("apps: " + apps.Count + ", biggest " + string.Join(", ", apps.Take(4).Select(x => x.Name + " " + Fmt.Size(x.Size))) + ", " + w.ElapsedMilliseconds + " ms"); w.Restart();
        foreach (StartupItem s in Startup.List()) Console.WriteLine("  startup {0} {1} ({2})", s.Enabled ? "on " : "off", s.Name, s.Where);
        Deorbit.Monitor m = new Deorbit.Monitor(); m.Take(); Thread.Sleep(1000); w.Restart(); Reading r = m.Take();
        Console.WriteLine("cpu {0:0}% mem {1}/{2} gpu {3} {4}% {5}C, reading took {6} ms", r.Cpu, Fmt.Size(r.MemUsed), Fmt.Size(r.MemTotal), r.GpuName, r.Gpu, r.GpuTemp, w.ElapsedMilliseconds);
        if (disk == null) return;
        w.Restart();
        DiskMap map = DiskMap.Scan(disk, CancellationToken.None, null);
        Console.WriteLine(disk + " " + Fmt.Size(map.Root.Size) + ", " + map.Root.Files.ToString("N0") + " files, " + map.Unreadable + " unreadable, " + w.ElapsedMilliseconds + " ms");
        foreach (Node n in map.Root.Children.Take(8)) Console.WriteLine("{0,10} {1}", Fmt.Size(n.Size), n.Name);
        w.Restart();
        List<Finding> d = Finders.Duplicates(new string[] { Env.Downloads, Env.Documents, Env.Desktop, Path.Combine(Env.Profile, "Videos"), Path.Combine(Env.Profile, "Pictures") }, 1 << 20, CancellationToken.None, null);
        Console.WriteLine("duplicates: " + d.Count(f => f.Note != "Keep") + " extra copies, " + Fmt.Size(d.Where(f => f.Note != "Keep").Sum(f => f.Size)) + ", " + w.ElapsedMilliseconds + " ms");
        foreach (Finding f in d.Take(12)) Console.WriteLine("{0,10} {1,-14} {2}", Fmt.Size(f.Size), f.Note, f.Path.Replace(Env.Profile, "~"));
    }
}
