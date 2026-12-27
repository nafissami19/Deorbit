// Installed apps, startup entries and live readings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Deorbit
{
    public class AppInfo
    {
        public string Name, Publisher, Version, Uninstall, Folder, KeyPath, Icon;
        public long Size;
        public DateTime Installed;
        public RegistryHive Hive;
        public RegistryView View;
    }

    public static class Apps
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

        public static List<AppInfo> List()
        {
            List<AppInfo> all = new List<AppInfo>();
            Read(RegistryHive.LocalMachine, RegistryView.Registry64, all);
            Read(RegistryHive.LocalMachine, RegistryView.Registry32, all);
            Read(RegistryHive.CurrentUser, RegistryView.Registry64, all);
            all = all.GroupBy(a => a.Name + "|" + a.Version, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(a => a.Size).First()).ToList();
            // Many apps do not report a size: measure their folder instead.
            Work.Each(all.Where(a => a.Size == 0 && MeasurableFolder(a.Folder)), a => { a.Size = Walk.Measure(a.Folder).Size; });
            return all.OrderByDescending(a => a.Size).ToList();
        }

        static bool MeasurableFolder(string f)
        {
            return !string.IsNullOrEmpty(f) && f.Length > 4 && f.Count(c => c == '\\') >= 2 && Directory.Exists(f)
                && !Guard.Same(f, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) && !Guard.Under(Env.Profile, f);
        }

        static void Read(RegistryHive hive, RegistryView view, List<AppInfo> into)
        {
            using (RegistryKey b = RegistryKey.OpenBaseKey(hive, view))
            using (RegistryKey k = b.OpenSubKey(Key))
            {
                if (k == null) return;
                foreach (string sub in k.GetSubKeyNames())
                    using (RegistryKey a = k.OpenSubKey(sub))
                    {
                        if (a == null) continue;
                        string name = a.GetValue("DisplayName") as string, un = a.GetValue("UninstallString") as string;
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(un)) continue;
                        if (Equals(a.GetValue("SystemComponent"), 1) || a.GetValue("ParentKeyName") != null) continue;
                        AppInfo i = new AppInfo { Name = name.Trim(), Uninstall = un.Trim(), Hive = hive, View = view, KeyPath = Key + "\\" + sub };
                        i.Publisher = a.GetValue("Publisher") as string ?? "";
                        i.Version = a.GetValue("DisplayVersion") as string ?? "";
                        i.Folder = (a.GetValue("InstallLocation") as string ?? "").Trim().Trim('"').TrimEnd('\\');
                        i.Icon = (a.GetValue("DisplayIcon") as string ?? "").Trim();
                        object s = a.GetValue("EstimatedSize");
                        if (s is int) i.Size = (long)(uint)(int)s * 1024;
                        DateTime d;
                        if (DateTime.TryParseExact(a.GetValue("InstallDate") as string ?? "", "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out d)) i.Installed = d;
                        into.Add(i);
                    }
            }
        }

        public static bool StillInstalled(AppInfo a)
        {
            using (RegistryKey b = RegistryKey.OpenBaseKey(a.Hive, a.View))
            using (RegistryKey k = b.OpenSubKey(a.KeyPath)) return k != null;
        }

        /// <summary>Splits an uninstall command into program and arguments, quoted or not.</summary>
        public static bool Split(string cmd, out string exe, out string args)
        {
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            exe = null; args = "";
            Match m = Regex.Match(cmd, "^\"([^\"]+)\"\\s*(.*)$");
            if (!m.Success) m = Regex.Match(cmd, @"^(.+?\.(?:exe|cmd|bat))(?:\s+(.*))?$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            exe = m.Groups[1].Value; args = m.Groups[2].Value;
            if (Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
                args = Regex.Replace(args, @"/I(?=\s*\{)", "/X", RegexOptions.IgnoreCase); // some entries say "modify"
            return true;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SHDefExtractIconW(string file, int index, uint flags, out IntPtr big, IntPtr small, uint size);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        /// <summary>The app's own icon, or null.</summary>
        public static System.Windows.Media.ImageSource LoadIcon(AppInfo a)
        {
            string f = Environment.ExpandEnvironmentVariables(a.Icon ?? "").Replace("\"", ""); int index = 0, comma = f.LastIndexOf(',');
            if (comma > 2 && int.TryParse(f.Substring(comma + 1), out index)) f = f.Substring(0, comma);
            if (!File.Exists(f))
            {
                index = 0;
                try { f = MeasurableFolder(a.Folder) ? Directory.GetFiles(a.Folder, "*.exe").Where(x => x.IndexOf("unins", StringComparison.OrdinalIgnoreCase) < 0).OrderByDescending(x => new FileInfo(x).Length).FirstOrDefault() : null; }
                catch (IOException) { f = null; }
                catch (UnauthorizedAccessException) { f = null; }
            }
            string un, rest;
            if (string.IsNullOrEmpty(f) && Split(a.Uninstall, out un, out rest) && un.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) < 0 && File.Exists(un)) f = un;
            IntPtr h;
            if (string.IsNullOrEmpty(f) || SHDefExtractIconW(f, index, 0, out h, IntPtr.Zero, 48) != 0 || h == IntPtr.Zero) return null;
            try
            {
                System.Windows.Media.Imaging.BitmapSource b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(h, System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                b.Freeze(); return b;
            }
            finally { DestroyIcon(h); }
        }

        /// <summary>Folders an uninstalled app left behind. Exact names only: a near match is not proof.</summary>
        public static List<string> LeftBehind(AppInfo a)
        {
            List<string> c = new List<string>();
            if (!string.IsNullOrEmpty(a.Folder)) c.Add(a.Folder);
            string bare = Regex.Replace(a.Name, @"\s+(\(.*\)|v?\d[\d.]*)$", "").Trim();
            if (bare.Length >= 4 && bare.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                foreach (string root in new string[] { Env.Local, Env.Roaming, Path.Combine(Env.Local, "Programs") }) c.Add(Path.Combine(root, bare));
            return c.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).Where(p => Guard.Check(p) == null)
                .Where(p => p.Count(ch => ch == '\\') >= 3).ToList();
        }
    }

    public class StartupItem
    {
        public string Name, Command, Where, ApprovedKey, ApprovedName;
        public bool Enabled, NeedsAdmin;
    }

    public static class Startup
    {
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static List<StartupItem> List()
        {
            List<StartupItem> l = new List<StartupItem>();
            FromRun(RegistryHive.CurrentUser, RegistryView.Registry64, "Run", false, l);
            FromRun(RegistryHive.LocalMachine, RegistryView.Registry64, "Run", true, l);
            FromRun(RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", true, l);
            FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), false, l);
            FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true, l);
            return l.OrderByDescending(i => i.Enabled).ThenBy(i => i.Name).ToList();
        }

        static void FromRun(RegistryHive hive, RegistryView view, string approved, bool admin, List<StartupItem> into)
        {
            using (RegistryKey b = RegistryKey.OpenBaseKey(hive, view))
            using (RegistryKey k = b.OpenSubKey(Run))
            {
                if (k == null) return;
                foreach (string n in k.GetValueNames())
                    if (n.Length > 0) into.Add(Make(n, n, Convert.ToString(k.GetValue(n)), admin ? "All users" : "Your account", approved, admin));
            }
        }
        static void FromFolder(string dir, bool admin, List<StartupItem> into)
        {
            if (string.IsNullOrEmpty(dir)) return;
            foreach (Entry e in Native.List(dir))
                if (!e.IsDir && !e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    into.Add(Make(Path.GetFileNameWithoutExtension(e.Name), e.Name, Path.Combine(dir, e.Name), admin ? "Startup folder, all users" : "Startup folder", "StartupFolder", admin));
        }
        static StartupItem Make(string name, string approvedName, string cmd, string where, string approved, bool admin)
        {
            StartupItem i = new StartupItem { Name = Pretty(name), ApprovedName = approvedName, Command = cmd, Where = where, ApprovedKey = Approved + approved, NeedsAdmin = admin };
            using (RegistryKey b = RegistryKey.OpenBaseKey(admin ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64))
            using (RegistryKey k = b.OpenSubKey(i.ApprovedKey))
            {
                byte[] v = k == null ? null : k.GetValue(approvedName) as byte[];
                i.Enabled = v == null || v.Length == 0 || (v[0] & 1) == 0; // odd first byte = disabled
            }
            return i;
        }
        static string Pretty(string n)
        {
            Match m = Regex.Match(n, @"^(.*?)(AutoLaunch)?[_-][0-9A-F]{16,}$");
            if (!m.Success) return n;
            return Regex.Replace(m.Groups[1].Value.TrimEnd('_', '-'), "(?<=[a-z])(?=[A-Z])", " ").Replace('-', ' ');
        }

        /// <summary>Same switch Task Manager uses, so either can undo the other. Nothing is deleted.</summary>
        public static void Set(StartupItem i, bool on)
        {
            byte[] v = new byte[12];
            v[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(v, 4);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(i.ApprovedKey)) k.SetValue(i.ApprovedName, v, RegistryValueKind.Binary);
            i.Enabled = on;
        }
    }

    public class ProcUse { public string Name; public double Cpu; public long Memory; public int Count; }

    public class Reading
    {
        public double Cpu, Down, Up;
        public long MemUsed, MemTotal;
        public string GpuName;
        public double Gpu = -1, GpuTemp, GpuMemUsed, GpuMemTotal;
        public List<ProcUse> Top = new List<ProcUse>();
        public TimeSpan Uptime;
    }

    /// <summary>Take() is called about once a second from a single background task.</summary>
    public class Monitor
    {
        long idle, total, rx, tx;
        DateTime last = DateTime.MinValue;
        Dictionary<int, TimeSpan> cpuBefore = new Dictionary<int, TimeSpan>();
        int tick;
        Reading gpu = new Reading();
        readonly string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");

        public Reading Take()
        {
            Reading r = new Reading();
            long i, t;
            Native.CpuTimes(out i, out t);
            if (total > 0 && t > total) r.Cpu = 100.0 * (1 - (double)(i - idle) / (t - total));
            idle = i; total = t;

            Native.MemInfo m = Native.Memory();
            r.MemTotal = (long)m.Total; r.MemUsed = (long)(m.Total - m.Avail);

            DateTime now = DateTime.UtcNow;
            double secs = last == DateTime.MinValue ? 0 : (now - last).TotalSeconds;
            last = now;

            long nrx = 0, ntx = 0;
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                // VPN and virtual adapters would count the same traffic twice.
                if (n.NetworkInterfaceType != NetworkInterfaceType.Ethernet && n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                if (Regex.IsMatch(n.Description, "virtual|vpn|tap|tunnel|hyper-v|wintun|filter|wfp|qos", RegexOptions.IgnoreCase)) continue;
                try { IPv4InterfaceStatistics s = n.GetIPv4Statistics(); nrx += s.BytesReceived; ntx += s.BytesSent; }
                catch (NetworkInformationException) { }
            }
            if (secs > 0 && rx > 0) { r.Down = Math.Max(0, nrx - rx) / secs; r.Up = Math.Max(0, ntx - tx) / secs; }
            rx = nrx; tx = ntx;

            Dictionary<int, TimeSpan> cpuNow = new Dictionary<int, TimeSpan>();
            Dictionary<string, ProcUse> by = new Dictionary<string, ProcUse>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                using (p)
                {
                    if (p.Id == 0) continue;
                    ProcUse u;
                    string name = p.ProcessName;
                    if (!by.TryGetValue(name, out u)) by[name] = u = new ProcUse { Name = name };
                    u.Count++;
                    try
                    {
                        u.Memory += p.WorkingSet64;
                        TimeSpan c = p.TotalProcessorTime, b;
                        cpuNow[p.Id] = c;
                        if (secs > 0 && cpuBefore.TryGetValue(p.Id, out b) && c > b) u.Cpu += (c - b).TotalSeconds / secs / Environment.ProcessorCount * 100;
                    }
                    catch (System.ComponentModel.Win32Exception) { }  // protected system process
                    catch (InvalidOperationException) { }              // exited meanwhile
                }
            }
            cpuBefore = cpuNow;
            r.Top = by.Values.OrderByDescending(u => u.Memory).ToList();
            r.Uptime = TimeSpan.FromMilliseconds(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

            if (tick++ % 3 == 0) ReadGpu();
            r.GpuName = gpu.GpuName; r.Gpu = gpu.Gpu; r.GpuTemp = gpu.GpuTemp; r.GpuMemUsed = gpu.GpuMemUsed; r.GpuMemTotal = gpu.GpuMemTotal;
            return r;
        }

        void ReadGpu()
        {
            if (!File.Exists(smi)) return;
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(smi, "--query-gpu=name,utilization.gpu,temperature.gpu,memory.used,memory.total --format=csv,noheader,nounits");
                si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true;
                using (Process p = Process.Start(si))
                {
                    if (!p.WaitForExit(2000)) { p.Kill(); return; }
                    string[] f = (p.StandardOutput.ReadLine() ?? "").Split(',');
                    if (f.Length < 5) return;
                    System.Globalization.CultureInfo c = System.Globalization.CultureInfo.InvariantCulture;
                    Reading g = new Reading();
                    g.GpuName = f[0].Trim().Replace("NVIDIA ", "").Replace("GeForce ", "");
                    double x;
                    if (!double.TryParse(f[1], System.Globalization.NumberStyles.Any, c, out x)) return;
                    g.Gpu = x;
                    double.TryParse(f[2], System.Globalization.NumberStyles.Any, c, out g.GpuTemp);
                    double.TryParse(f[3], System.Globalization.NumberStyles.Any, c, out g.GpuMemUsed);
                    double.TryParse(f[4], System.Globalization.NumberStyles.Any, c, out g.GpuMemTotal);
                    gpu = g;
                }
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
        }
    }
}
