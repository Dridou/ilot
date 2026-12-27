using System;
using System.Runtime.InteropServices;

namespace Ilot
{
    internal static class Native
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
        internal const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [StructLayout(LayoutKind.Sequential)]
        private struct MemStatus
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
        }
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemStatus m);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        /// Message private to Ilot: "pulse now". It carries no data.
        internal static readonly int WM_PULSE = RegisterWindowMessage("Ilot.Pulse");
        /// To every window named "Ilot": a broadcast skips windows that are not in the taskbar, like the island.
        /// Any other window with that name ignores the message.
        internal static void SendPulse()
        {
            for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "Ilot"); h != IntPtr.Zero; h = FindWindowEx(IntPtr.Zero, h, null, "Ilot"))
                PostMessage(h, WM_PULSE, IntPtr.Zero, IntPtr.Zero);
        }

        // ───── Alarm: "--alarm <text>" hands a short text to the running island ─────

        [StructLayout(LayoutKind.Sequential)]
        private struct CopyData { public IntPtr Tag; public int Bytes; public IntPtr Data; }
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
        private static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, ref CopyData l, uint flags, uint ms, out IntPtr result);
        [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);

        internal const int WM_COPYDATA = 0x004A;
        private static readonly IntPtr AlarmTag = new(0x494C4F41);
        private const int AlarmMaxChars = 60;
        /// Message private to Ilot: "stop the alarm". It carries no data.
        internal static readonly int WM_ALARM_STOP = RegisterWindowMessage("Ilot.AlarmStop");

        internal static Point Cursor() { GetCursorPos(out Point p); return p; }

        /// One line, no control characters, 60 characters at most.
        internal static string CleanAlarmText(string text)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in text) sb.Append(char.IsControl(c) ? ' ' : c);
            string t = sb.ToString().Trim();
            if (t.Length > AlarmMaxChars) t = t[..(AlarmMaxChars - 1)].TrimEnd() + "…";
            return t.Length == 0 ? "NEW" : t;
        }

        /// Returns how many islands took the alarm (0: Ilot is not running, or is an older version).
        internal static int SendAlarm(string text)
        {
            text = CleanAlarmText(text);
            int taken = 0;
            IntPtr mem = Marshal.StringToHGlobalUni(text);
            try
            {
                var cd = new CopyData { Tag = AlarmTag, Bytes = (text.Length + 1) * 2, Data = mem };
                for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "Ilot"); h != IntPtr.Zero; h = FindWindowEx(IntPtr.Zero, h, null, "Ilot"))
                    if (SendMessageTimeout(h, WM_COPYDATA, IntPtr.Zero, ref cd, 0x0002 /* abort if hung */, 2000, out IntPtr r) != IntPtr.Zero && r == new IntPtr(1))
                        taken++;
            }
            finally { Marshal.FreeHGlobal(mem); }
            return taken;
        }

        /// The alarm text carried by a WM_COPYDATA message, or null if the message is not an Ilot alarm.
        internal static string? ReadAlarm(IntPtr l)
        {
            try
            {
                var cd = Marshal.PtrToStructure<CopyData>(l);
                if (cd.Tag != AlarmTag || cd.Data == IntPtr.Zero || cd.Bytes < 2 || cd.Bytes > 4096) return null;
                return CleanAlarmText(Marshal.PtrToStringUni(cd.Data, cd.Bytes / 2).TrimEnd('\0'));
            }
            catch { return null; }
        }

        internal static void SendAlarmStop()
        {
            for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "Ilot"); h != IntPtr.Zero; h = FindWindowEx(IntPtr.Zero, h, null, "Ilot"))
                PostMessage(h, WM_ALARM_STOP, IntPtr.Zero, IntPtr.Zero);
        }

        /// Not in the taskbar, not in Alt+Tab, never takes focus.
        internal static void MakePassive(IntPtr hwnd)
        {
            int s = GetWindowLong(hwnd, GWL_EXSTYLE);
            s = (s | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
            SetWindowLong(hwnd, GWL_EXSTYLE, s);
        }

        /// Puts the window back on top of the stack, without moving or activating it.
        internal static void KeepOnTop(IntPtr hwnd) =>
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);

        /// True when a fullscreen game or video is running: the island hides.
        internal static bool FullscreenAppRunning()
        {
            if (SHQueryUserNotificationState(out int s) != 0) return false;
            return s == 2 || s == 3 || s == 4; // BUSY, fullscreen D3D, presentation mode
        }

        private static long _lastIdle, _lastTotal;
        internal static int CpuPercent()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
            long total = kernel + user; // kernel includes idle
            long dIdle = idle - _lastIdle, dTotal = total - _lastTotal;
            _lastIdle = idle; _lastTotal = total;
            if (dTotal <= 0) return 0;
            return (int)Math.Round(100.0 * (dTotal - dIdle) / dTotal);
        }

        internal static int RamPercent()
        {
            var m = new MemStatus { Length = (uint)Marshal.SizeOf<MemStatus>() };
            return GlobalMemoryStatusEx(ref m) ? (int)m.MemoryLoad : 0;
        }

        // ───── VRAM: Windows "GPU Adapter Memory" counter (works for all cards) ─────

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? src, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

        private static IntPtr _vramQuery, _vramCounter;
        private static double _vramTotal = -1;

        /// VRAM used and total, in GB (0,0 if unavailable).
        internal static (double used, double total) VramGb()
        {
            try
            {
                if (_vramQuery == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out _vramQuery) != 0) return (0, 0);
                    PdhAddEnglishCounter(_vramQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _vramCounter);
                }
                if (_vramTotal < 0) _vramTotal = VramTotalBytes() / G;
                if (PdhCollectQueryData(_vramQuery) != 0) return (0, _vramTotal);

                const uint PDH_FMT_LARGE = 0x400;
                uint size = 0;
                PdhGetFormattedCounterArray(_vramCounter, PDH_FMT_LARGE, ref size, out _, IntPtr.Zero);
                if (size == 0) return (0, _vramTotal);
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (PdhGetFormattedCounterArray(_vramCounter, PDH_FMT_LARGE, ref size, out uint n, buf) != 0) return (0, _vramTotal);
                    // PDH_FMT_COUNTERVALUE_ITEM (x64) : name (8) + status (4) + padding (4) + value (8) = 24 bytes
                    long sum = 0;
                    for (int i = 0; i < n; i++) sum += Marshal.ReadInt64(buf, i * 24 + 16);
                    return (sum / G, _vramTotal);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { return (0, 0); }
        }

        private static IntPtr _procVramQuery, _procVramCounter;

        /// VRAM actually used by each process ("GPU Process Memory \ Local Usage" counter), in bytes, per pid.
        /// (Per-process "Dedicated Usage" gives wrong values, hence "Local Usage".)
        internal static System.Collections.Generic.Dictionary<int, long> ProcessVramBytes()
        {
            var map = new System.Collections.Generic.Dictionary<int, long>();
            try
            {
                if (_procVramQuery == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out _procVramQuery) != 0) return map;
                    PdhAddEnglishCounter(_procVramQuery, @"\GPU Process Memory(*)\Local Usage", IntPtr.Zero, out _procVramCounter);
                }
                if (PdhCollectQueryData(_procVramQuery) != 0) return map;
                const uint PDH_FMT_LARGE = 0x400;
                uint size = 0;
                PdhGetFormattedCounterArray(_procVramCounter, PDH_FMT_LARGE, ref size, out _, IntPtr.Zero);
                if (size == 0) return map;
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (PdhGetFormattedCounterArray(_procVramCounter, PDH_FMT_LARGE, ref size, out uint n, buf) != 0) return map;
                    for (int i = 0; i < n; i++)
                    {
                        string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf, i * 24));
                        long v = Marshal.ReadInt64(buf, i * 24 + 16);
                        // name: pid_1234_luid_0x..._phys_0
                        if (name == null || !name.StartsWith("pid_") || v <= 0) continue;
                        int end = name.IndexOf('_', 4);
                        if (end > 4 && int.TryParse(name.AsSpan(4, end - 4), out int pid))
                            map[pid] = map.TryGetValue(pid, out long old) ? old + v : v;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { }
            return map;
        }

        private static double VramTotalBytes()
        {
            long best = 0;
            try
            {
                using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                if (cls == null) return 0;
                foreach (var name in cls.GetSubKeyNames())
                {
                    try
                    {
                        using var k = cls.OpenSubKey(name);
                        if (k?.GetValue("HardwareInformation.qwMemorySize") is long v && v > best) best = v;
                    }
                    catch { }
                }
            }
            catch { }
            return best;
        }

        // ───── Path of an exe, even for a protected process ─────

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder name, ref int size);

        internal static string? ExePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        private const double G = 1024.0 * 1024 * 1024;

        /// Memory used and total, in GB.
        internal static (double used, double total) RamGb()
        {
            var m = new MemStatus { Length = (uint)Marshal.SizeOf<MemStatus>() };
            if (!GlobalMemoryStatusEx(ref m)) return (0, 0);
            return ((m.TotalPhys - m.AvailPhys) / G, m.TotalPhys / G);
        }
    }
}
