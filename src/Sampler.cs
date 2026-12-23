using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PulseApp
{
    public class Proc
    {
        public int Pid; public long Created; public string Name, Path, Display; public ImageSource Icon;
        public int Threads; public double Cpu, Gpu, Io; public long Mem;
        public long LastCpu, LastIo;
    }

    public class Snapshot
    {
        public List<Proc> Procs = new List<Proc>();
        public double Cpu, Ghz, Gpu, Disk, DiskR, DiskW, NetDown, NetUp;
        public double[] Cores = new double[0];
        public long MemTotal, MemAvail, CommitTotal, CommitUsed, GpuDed, GpuShared, DiskFree, DiskSize, SessDown, SessUp;
        public int Threads; public long Handles; public string NetName = "";
        public TimeSpan Uptime;
    }

    /// Lit l'état du système. Toujours appelé depuis le même thread d'arrière-plan.
    public class Sampler
    {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(IntPtr h, uint code);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetPriorityClass(IntPtr h, uint cls);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attr, ref ShFile info, uint size, uint flags);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string src, IntPtr user, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr q, string path, IntPtr user, out IntPtr c);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr c, uint fmt, IntPtr type, out PdhVal v);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint size, ref uint count, IntPtr buf);

        [StructLayout(LayoutKind.Sequential)] struct PdhVal { public uint Status; public double Value; }
        [StructLayout(LayoutKind.Sequential)] struct MemStatus { public uint Len, Load; public long TotPhys, AvPhys, TotPage, AvPage, TotVirt, AvVirt, AvExt; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShFile { public IntPtr Icon; public int Index; public uint Attr; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type; }

        const uint FmtDouble = 0x200 | 0x8000;
        readonly IntPtr _q, _idle, _read, _write, _perf, _gpu, _gded, _gsh;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        double _last;
        IntPtr _buf = IntPtr.Zero; int _bufLen = 1 << 20;
        Dictionary<int, Proc> _prev = new Dictionary<int, Proc>();
        long[] _coreIdle, _coreTot;
        string _netId; long _rx, _tx, _sessRx, _sessTx;
        readonly double _baseMhz;
        class Meta { public string Display; public ImageSource Icon; }
        readonly Dictionary<string, Meta> _meta = new Dictionary<string, Meta>(StringComparer.OrdinalIgnoreCase);

        public Sampler(double baseMhz)
        {
            _baseMhz = baseMhz;
            _buf = Marshal.AllocHGlobal(_bufLen);
            PdhOpenQueryW(null, IntPtr.Zero, out _q);
            _idle = Add(@"\PhysicalDisk(_Total)\% Idle Time");
            _read = Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
            _write = Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
            _perf = Add(@"\Processor Information(_Total)\% Processor Performance");
            _gpu = Add(@"\GPU Engine(*)\Utilization Percentage");
            _gded = Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
            _gsh = Add(@"\GPU Adapter Memory(*)\Shared Usage");
        }

        IntPtr Add(string path) { IntPtr c; return PdhAddEnglishCounterW(_q, path, IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero; }

        static double Val(IntPtr c, double fallback)
        {
            PdhVal v;
            if (c == IntPtr.Zero || PdhGetFormattedCounterValue(c, FmtDouble, IntPtr.Zero, out v) != 0 || v.Status > 1) return fallback;
            return v.Value;
        }

        static List<KeyValuePair<string, double>> Arr(IntPtr c)
        {
            var res = new List<KeyValuePair<string, double>>();
            if (c == IntPtr.Zero) return res;
            uint size = 0, n = 0;
            if (PdhGetFormattedCounterArrayW(c, FmtDouble, ref size, ref n, IntPtr.Zero) != 0x800007D2) return res;
            IntPtr b = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(c, FmtDouble, ref size, ref n, b) != 0) return res;
                for (int i = 0; i < n; i++)
                {
                    IntPtr p = IntPtr.Add(b, i * 24);
                    if ((uint)Marshal.ReadInt32(p, 8) > 1) continue;
                    res.Add(new KeyValuePair<string, double>(Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)), BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p, 16))));
                }
            }
            finally { Marshal.FreeHGlobal(b); }
            return res;
        }

        bool Query(int cls, out int len)
        {
            for (int i = 0; i < 6; i++)
            {
                // La classe 8 exige une taille multiple de 48.
                int st = NtQuerySystemInformation(cls, _buf, _bufLen / 48 * 48, out len);
                if (st == 0) return true;
                if (st != unchecked((int)0xC0000004) || len < _bufLen / 48 * 48) return false;
                _bufLen = len + (1 << 18);
                Marshal.FreeHGlobal(_buf);
                _buf = Marshal.AllocHGlobal(_bufLen);
            }
            len = 0; return false;
        }

        public Snapshot Next()
        {
            var s = new Snapshot();
            double now = _clock.Elapsed.TotalSeconds, dt = Math.Max(0.05, now - _last);
            bool first = _last == 0; _last = now;
            PdhCollectQueryData(_q);
            Cpu(s);
            Memory(s);

            var gpuPid = new Dictionary<int, double>();
            var engines = new Dictionary<string, double>();
            foreach (var kv in Arr(_gpu))
            {
                // pid_1234_luid_0x..._phys_0_eng_3_engtype_3D
                int us = kv.Key.IndexOf('_', 4), pid;
                if (us < 0 || !int.TryParse(kv.Key.Substring(4, us - 4), out pid)) continue;
                double v; string eng = kv.Key.Substring(us);
                engines.TryGetValue(eng, out v); engines[eng] = v + kv.Value;
                gpuPid.TryGetValue(pid, out v); gpuPid[pid] = Math.Max(v, kv.Value);
            }
            foreach (double v in engines.Values) s.Gpu = Math.Max(s.Gpu, Math.Min(100, v));
            foreach (var kv in Arr(_gded)) s.GpuDed += (long)kv.Value;
            foreach (var kv in Arr(_gsh)) s.GpuShared += (long)kv.Value;

            s.Disk = Math.Max(0, Math.Min(100, 100 - Val(_idle, 100)));
            s.DiskR = Val(_read, 0); s.DiskW = Val(_write, 0);
            s.Ghz = _baseMhz * Val(_perf, 100) / 100000.0;
            try { var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)); s.DiskFree = d.AvailableFreeSpace; s.DiskSize = d.TotalSize; } catch (IOException) { }
            Network(s, dt);
            Processes(s, dt, first, gpuPid);
            s.Uptime = TimeSpan.FromMilliseconds(GetTickCount64());
            return s;
        }

        void Cpu(Snapshot s)
        {
            int len;
            if (!Query(8, out len)) return;
            int n = len / 48;
            bool ok = _coreIdle != null && _coreIdle.Length == n;
            if (!ok) { _coreIdle = new long[n]; _coreTot = new long[n]; }
            s.Cores = new double[n];
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                IntPtr p = IntPtr.Add(_buf, i * 48);
                long idle = Marshal.ReadInt64(p), tot = Marshal.ReadInt64(p, 8) + Marshal.ReadInt64(p, 16);
                long dT = tot - _coreTot[i], dI = idle - _coreIdle[i];
                if (ok && dT > 0) s.Cores[i] = Math.Max(0, Math.Min(100, 100.0 * (dT - dI) / dT));
                _coreIdle[i] = idle; _coreTot[i] = tot; sum += s.Cores[i];
            }
            s.Cpu = n > 0 ? sum / n : 0;
        }

        static void Memory(Snapshot s)
        {
            var m = new MemStatus(); m.Len = (uint)Marshal.SizeOf(typeof(MemStatus));
            GlobalMemoryStatusEx(ref m);
            s.MemTotal = m.TotPhys; s.MemAvail = m.AvPhys; s.CommitTotal = m.TotPage; s.CommitUsed = m.TotPage - m.AvPage;
        }

        void Network(Snapshot s, double dt)
        {
            try
            {
                // L'interface qui porte la passerelle : évite de compter deux fois les cartes virtuelles.
                NetworkInterface best = null;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue;
                    if (best == null || ni.Id == _netId) best = ni;
                }
                if (best == null) { _netId = null; s.NetName = "Hors ligne"; }
                else
                {
                    var st = best.GetIPStatistics();
                    long dr = st.BytesReceived - _rx, dx = st.BytesSent - _tx;
                    if (best.Id == _netId && dr >= 0 && dx >= 0)
                    {
                        s.NetDown = dr / dt; s.NetUp = dx / dt; _sessRx += dr; _sessTx += dx;
                    }
                    _netId = best.Id; _rx = st.BytesReceived; _tx = st.BytesSent; s.NetName = best.Name;
                }
            }
            catch (NetworkInformationException) { s.NetName = "Indisponible"; }
            s.SessDown = _sessRx; s.SessUp = _sessTx;
        }

        void Processes(Snapshot s, double dt, bool first, Dictionary<int, double> gpu)
        {
            int len;
            if (!Query(5, out len)) return;
            var cur = new Dictionary<int, Proc>();
            double cap = dt * 1e7 * Environment.ProcessorCount;
            // Offsets x64 de SYSTEM_PROCESS_INFORMATION
            for (IntPtr p = _buf; ; )
            {
                int pid = (int)Marshal.ReadInt64(p, 80);
                if (pid != 0)
                {
                    long created = Marshal.ReadInt64(p, 32);
                    long cpu = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
                    long io = Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240);
                    Proc old; _prev.TryGetValue(pid, out old);
                    if (old != null && old.Created != created) old = null;
                    var pr = new Proc { Pid = pid, Created = created, LastCpu = cpu, LastIo = io };
                    if (old != null)
                    {
                        pr.Name = old.Name; pr.Path = old.Path; pr.Display = old.Display; pr.Icon = old.Icon;
                        pr.Cpu = Math.Max(0, Math.Min(100, 100.0 * (cpu - old.LastCpu) / cap));
                        pr.Io = Math.Max(0, (io - old.LastIo) / dt);
                    }
                    else
                    {
                        int nl = Marshal.ReadInt16(p, 56); IntPtr np = Marshal.ReadIntPtr(p, 64);
                        pr.Name = np != IntPtr.Zero && nl > 0 ? Marshal.PtrToStringUni(np, nl / 2) : (pid == 4 ? "System" : "PID " + pid);
                        Describe(pr);
                    }
                    pr.Threads = Marshal.ReadInt32(p, 4);
                    pr.Mem = Marshal.ReadInt64(p, 8);
                    double g; if (gpu.TryGetValue(pid, out g)) pr.Gpu = Math.Min(100, g);
                    s.Threads += pr.Threads; s.Handles += Marshal.ReadInt32(p, 96);
                    cur[pid] = pr; s.Procs.Add(pr);
                }
                int next = Marshal.ReadInt32(p);
                if (next == 0) break;
                p = IntPtr.Add(p, next);
            }
            _prev = cur;
        }

        void Describe(Proc pr)
        {
            IntPtr h = OpenProcess(0x1000, false, pr.Pid);
            if (h != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024); int n = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref n)) pr.Path = sb.ToString();
                CloseHandle(h);
            }
            // Chemin inaccessible : System32 sert seulement à trouver un nom lisible et une icône.
            string file = pr.Path ?? Path.Combine(Environment.SystemDirectory, pr.Name);
            Meta m;
            if (!_meta.TryGetValue(file, out m))
            {
                m = new Meta();
                if (File.Exists(file))
                {
                    try { m.Display = FileVersionInfo.GetVersionInfo(file).FileDescription; } catch (Exception) { }
                    m.Icon = LoadIcon(file, false);
                }
                if (string.IsNullOrWhiteSpace(m.Display)) m.Display = pr.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? pr.Name.Substring(0, pr.Name.Length - 4) : pr.Name;
                m.Display = m.Display.Trim();
                if (m.Icon == null) m.Icon = LoadIcon("x.exe", true);
                _meta[file] = m;
            }
            pr.Display = m.Display; pr.Icon = m.Icon;
        }

        static ImageSource LoadIcon(string file, bool generic)
        {
            var fi = new ShFile();
            SHGetFileInfo(file, 0x80, ref fi, (uint)Marshal.SizeOf(typeof(ShFile)), 0x100u | (generic ? 0x10u : 0u));
            if (fi.Icon == IntPtr.Zero) return null;
            try { var b = Imaging.CreateBitmapSourceFromHIcon(fi.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); b.Freeze(); return b; }
            catch (Exception) { return null; }
            finally { DestroyIcon(fi.Icon); }
        }

        /// Ouvre le processus en vérifiant que le PID n'a pas été réattribué entre-temps.
        static int With(int pid, long created, uint access, Func<IntPtr, bool> act)
        {
            IntPtr h = OpenProcess(access | 0x1000, false, pid);
            if (h == IntPtr.Zero) { int e = Marshal.GetLastWin32Error(); return e == 87 ? 0 : e; } // 87 : déjà terminé
            try
            {
                long c, e, k, u;
                if (!GetProcessTimes(h, out c, out e, out k, out u) || c != created) return 0;
                return act(h) ? 0 : Marshal.GetLastWin32Error();
            }
            finally { CloseHandle(h); }
        }
        public static int Kill(int pid, long created) { return With(pid, created, 0x0001, delegate(IntPtr h) { return TerminateProcess(h, 1); }); }
        public static int Priority(int pid, long created, uint cls) { return With(pid, created, 0x0200, delegate(IntPtr h) { return SetPriorityClass(h, cls); }); }
    }
}
