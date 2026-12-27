// Thin, long-path-safe wrappers over the Win32 file APIs. Everything that walks or
// deletes files goes through here so links and cloud placeholders are handled once.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Deorbit
{
    public struct Entry
    {
        public string Name;
        public long Size;
        public DateTime Write;
        public DateTime Touched;      // later of written and created: unpacked files keep old write dates
        public bool IsDir;
        public bool IsLink;       // junction / symlink: never entered
        public bool IsCloudOnly;  // OneDrive placeholder: takes no disk space
    }

    public static class Native
    {
        const uint ATTR_READONLY = 0x1, ATTR_DIR = 0x10, ATTR_NORMAL = 0x80, ATTR_REPARSE = 0x400;
        const uint ATTR_OFFLINE = 0x1000, ATTR_RECALL_OPEN = 0x40000, ATTR_RECALL_DATA = 0x400000;
        const uint INVALID_ATTR = 0xFFFFFFFF;

        // Plain memory, so listing a million files does not create two strings and a copy for each one.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        unsafe struct FindData
        {
            public uint Attr;
            public uint CreateLo, CreateHi, AccessLo, AccessHi, WriteLo, WriteHi;
            public uint SizeHi, SizeLo, Tag, Reserved1;
            public fixed char Name[260];
            public fixed char Alt[14];
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HandleInfo
        {
            public uint Attr, CreateLo, CreateHi, AccessLo, AccessHi, WriteLo, WriteHi;
            public uint Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string name, int level, out FindData data, int op, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextFileW(IntPtr h, out FindData data);
        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFileW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool RemoveDirectoryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileExW(string from, string to, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetFileAttributesW(string path, uint attr);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out HandleInfo info);

        public static string Long(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        }

        static bool Classify(uint attr, uint tag, out bool cloudOnly)
        {
            cloudOnly = (attr & (ATTR_OFFLINE | ATTR_RECALL_OPEN | ATTR_RECALL_DATA)) != 0;
            if ((attr & ATTR_REPARSE) == 0) return false;
            bool cloudTag = (tag & 0xFFFF0FFF) == 0x9000001A;
            if (cloudTag) return false;
            // Any other reparse directory is treated as a link; files only when name-surrogate.
            return (attr & ATTR_DIR) != 0 || (tag & 0x20000000) != 0;
        }

        static unsafe bool IsDots(ref FindData d)
        {
            fixed (char* n = d.Name) return n[0] == '.' && (n[1] == 0 || (n[1] == '.' && n[2] == 0));
        }

        /// <summary>Reads folders one entry at a time and makes no text for a name unless it is asked for.
        /// A scan passes millions of files; naming each one is what made the window stutter.</summary>
        public sealed class Reader
        {
            FindData d; IntPtr h = new IntPtr(-1); bool first;
            public Entry Now;            // without its name
            public bool Ok;              // false when the folder could not be read completely
            public unsafe string Name { get { fixed (char* n = d.Name) return new string(n); } }
            public void Open(string dir)
            {
                h = FindFirstFileExW(Long(dir.EndsWith("\\", StringComparison.Ordinal) ? dir + "*" : dir + @"\*"), 1, out d, 0, IntPtr.Zero, 2);
                first = true; Ok = false;
            }
            public bool Next()
            {
                if (h == new IntPtr(-1)) return false;
                while (true)
                {
                    if (!first && !FindNextFileW(h, out d)) { Ok = Marshal.GetLastWin32Error() == 18; FindClose(h); h = new IntPtr(-1); return false; }
                    first = false;
                    if (IsDots(ref d)) continue;
                    Now = ToEntry(ref d, false); return true;
                }
            }
        }

        static unsafe Entry ToEntry(ref FindData d, bool named = true)
        {
            Entry e = new Entry();
            bool cloud;
            if (named) fixed (char* n = d.Name) e.Name = new string(n);
            e.IsLink = Classify(d.Attr, d.Tag, out cloud);
            e.IsDir = (d.Attr & ATTR_DIR) != 0;
            e.IsCloudOnly = cloud && !e.IsDir;
            e.Size = e.IsDir ? 0 : ((long)d.SizeHi << 32) | d.SizeLo;
            long ft = ((long)d.WriteHi << 32) | d.WriteLo;
            try { e.Write = DateTime.FromFileTimeUtc(ft); } catch { e.Write = DateTime.MinValue; }
            long ct = ((long)d.CreateHi << 32) | d.CreateLo;
            try { e.Touched = DateTime.FromFileTimeUtc(Math.Max(ft, ct)); } catch { e.Touched = e.Write; }
            return e;
        }

        /// <summary>Lists a folder. ok=false means it could not be read completely.</summary>
        public static List<Entry> List(string dir, out bool ok)
        {
            List<Entry> result = new List<Entry>();
            FindData d;
            IntPtr h = FindFirstFileExW(Long(dir.TrimEnd('\\') + @"\*"), 1, out d, 0, IntPtr.Zero, 2);
            if (h == new IntPtr(-1)) { ok = false; return result; }
            try
            {
                do
                {
                    if (IsDots(ref d)) continue;
                    result.Add(ToEntry(ref d));
                } while (FindNextFileW(h, out d));
                ok = Marshal.GetLastWin32Error() == 18; // ERROR_NO_MORE_FILES
            }
            finally { FindClose(h); }
            return result;
        }

        public static List<Entry> List(string dir) { bool ok; return List(dir, out ok); }

        /// <summary>Reads one entry's own metadata, without following it if it is a link.</summary>
        public static bool Stat(string path, out Entry e)
        {
            e = new Entry();
            FindData d;
            IntPtr h = FindFirstFileExW(Long(path.TrimEnd('\\')), 1, out d, 0, IntPtr.Zero, 0);
            if (h == new IntPtr(-1)) return false;
            FindClose(h);
            e = ToEntry(ref d);
            return true;
        }

        /// <summary>Volume + file index: tells a file apart from a different one at the same path.</summary>
        public static string Identity(string path)
        {
            using (SafeFileHandle h = CreateFileW(Long(path), 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            {
                HandleInfo i;
                if (h.IsInvalid || !GetFileInformationByHandle(h, out i)) return null;
                return i.Volume + ":" + i.IndexHi + ":" + i.IndexLo;
            }
        }

        /// <summary>True when another process holds the file open.</summary>
        public static bool IsLocked(string file)
        {
            using (SafeFileHandle h = CreateFileW(Long(file), 0x80000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (!h.IsInvalid) return false;
                int err = Marshal.GetLastWin32Error();
                return err == 32 || err == 33;
            }
        }

        static void ClearReadOnly(string longPath)
        {
            uint a = GetFileAttributesW(longPath);
            if (a != INVALID_ATTR && (a & ATTR_READONLY) != 0)
                SetFileAttributesW(longPath, (a & ~ATTR_READONLY) == 0 ? ATTR_NORMAL : a & ~ATTR_READONLY);
        }

        public static bool DeleteFile(string path)
        {
            string p = Long(path);
            if (DeleteFileW(p)) return true;
            if (Marshal.GetLastWin32Error() != 5) return false;
            uint before = GetFileAttributesW(p);
            if (before == INVALID_ATTR || (before & ATTR_READONLY) == 0) return false;
            ClearReadOnly(p);
            if (DeleteFileW(p)) return true;
            SetFileAttributesW(p, before);
            return false;
        }

        /// <summary>Removes an empty folder, or a junction itself (never what it points to).</summary>
        public static bool RemoveDir(string path)
        {
            string p = Long(path);
            if (RemoveDirectoryW(p)) return true;
            ClearReadOnly(p);
            return RemoveDirectoryW(p);
        }

        /// <summary>Same-folder rename. Windows refuses this while anything inside is open.</summary>
        public static bool Rename(string from, string to) { return MoveFileExW(Long(from), Long(to), 0); }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShFileOp
        {
            public IntPtr Hwnd; public uint Func;
            public string From; public string To;
            public ushort Flags; public bool Aborted;
            public IntPtr Map; public string Title;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperationW(ref ShFileOp op);

        /// <summary>Moves to the Recycle Bin. Windows itself asks if the item is too big for it.</summary>
        public static bool Recycle(string path, IntPtr owner)
        {
            if (path.Length >= 259) return false;
            ShFileOp op = new ShFileOp();
            op.Hwnd = owner;
            op.Func = 3;                                  // FO_DELETE
            op.From = path + "\0\0";
            op.Flags = 0x40 | 0x10 | 0x4 | 0x4000;        // ALLOWUNDO | NOCONFIRMATION | SILENT | WANTNUKEWARNING
            int r = SHFileOperationW(ref op);
            Entry e;
            return r == 0 && !op.Aborted && !Stat(path, out e);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BinInfo { public int Size; public long Bytes; public long Items; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string root, ref BinInfo info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBinW(IntPtr hwnd, string root, uint flags);

        public static long RecycleBinSize(out long items)
        {
            BinInfo b = new BinInfo();
            b.Size = Marshal.SizeOf(typeof(BinInfo));
            items = 0;
            if (SHQueryRecycleBinW(null, ref b) != 0) return 0;
            items = b.Items;
            return b.Bytes;
        }
        public static bool EmptyRecycleBin() { return SHEmptyRecycleBinW(IntPtr.Zero, null, 7) == 0; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MemInfo
        {
            public uint Length, Load;
            public ulong Total, Avail, PageTotal, PageAvail, VirtTotal, VirtAvail, Ext;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemInfo m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        public static MemInfo Memory()
        {
            MemInfo m = new MemInfo();
            m.Length = (uint)Marshal.SizeOf(typeof(MemInfo));
            GlobalMemoryStatusEx(ref m);
            return m;
        }
        public static void CpuTimes(out long idle, out long total)
        {
            long k, u;
            GetSystemTimes(out idle, out k, out u);
            total = k + u; // kernel time already includes idle
        }

        /// <summary>Empties the DNS cache. Unlike ipconfig /flushdns this needs no administrator rights.</summary>
        [DllImport("dnsapi.dll")] public static extern bool DnsFlushResolverCache();

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    }

    /// <summary>Spreads scanning over a few low-priority threads, so the window always gets the processor first.</summary>
    public static class Work
    {
        public static readonly int Threads = Math.Max(2, Math.Min(6, Environment.ProcessorCount / 2 - 1));
        public static void Each<T>(IEnumerable<T> source, Action<T> body, int threads = 0)
        {
            List<T> items = new List<T>(source);
            int next = -1; List<Exception> errors = new List<Exception>();
            Run(Math.Min(threads > 0 ? threads : Threads, items.Count), () =>
            {
                int i;
                while ((i = System.Threading.Interlocked.Increment(ref next)) < items.Count && errors.Count == 0)
                    try { body(items[i]); } catch (Exception e) { lock (errors) errors.Add(e); }
            });
            if (errors.Count > 0) throw new AggregateException(errors);
        }
        public static void Run(int threads, Action body)
        {
            System.Threading.Thread[] t = new System.Threading.Thread[threads];
            for (int i = 0; i < threads; i++)
            {
                t[i] = new System.Threading.Thread(() => body(), 512 * 1024) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal };
                t[i].Start();
            }
            foreach (System.Threading.Thread x in t) x.Join();
        }
    }

    public static class Fmt
    {
        public static string Size(long b)
        {
            if (b >= 1L << 40) return (b / (double)(1L << 40)).ToString("0.00") + " TB";
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString(b >= 10L << 30 ? "0.0" : "0.00") + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0") + " MB";
            if (b >= 1L << 10) return (b / (double)(1L << 10)).ToString("0") + " KB";
            return b + " B";
        }
        public static string Count(long n, string one, string many) { return n.ToString("N0") + " " + (n == 1 ? one : many); }
        public static string Age(DateTime utc)
        {
            double d = (DateTime.UtcNow - utc).TotalDays;
            if (d < 1) return "today";
            if (d < 2) return "yesterday";
            if (d < 60) return (int)d + " days ago";
            if (d < 730) return (int)(d / 30.4) + " months ago";
            return (int)(d / 365.25) + " years ago";
        }
    }
}
