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

        /// Pas dans la barre des tâches, pas dans Alt+Tab, ne prend jamais le focus.
        internal static void MakePassive(IntPtr hwnd)
        {
            int s = GetWindowLong(hwnd, GWL_EXSTYLE);
            s = (s | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
            SetWindowLong(hwnd, GWL_EXSTYLE, s);
        }

        /// Remet la fenêtre tout en haut de la pile, sans la déplacer ni l'activer.
        internal static void KeepOnTop(IntPtr hwnd) =>
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);

        /// Vrai quand un jeu ou une vidéo plein écran tourne : l'îlot se cache.
        internal static bool FullscreenAppRunning()
        {
            if (SHQueryUserNotificationState(out int s) != 0) return false;
            return s == 2 || s == 3 || s == 4; // BUSY, D3D plein écran, mode présentation
        }

        private static long _lastIdle, _lastTotal;
        internal static int CpuPercent()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
            long total = kernel + user; // kernel inclut idle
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

        // ───── VRAM : compteur Windows « GPU Adapter Memory » (marche pour toutes les cartes) ─────

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? src, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

        private static IntPtr _vramQuery, _vramCounter;
        private static double _vramTotal = -1;

        /// VRAM utilisée et totale, en Go (0,0 si indisponible).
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
                    // PDH_FMT_COUNTERVALUE_ITEM (x64) : nom (8) + statut (4) + bourrage (4) + valeur (8) = 24 octets
                    long sum = 0;
                    for (int i = 0; i < n; i++) sum += Marshal.ReadInt64(buf, i * 24 + 16);
                    return (sum / G, _vramTotal);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { return (0, 0); }
        }

        private static IntPtr _procVramQuery, _procVramCounter;

        /// VRAM réellement occupée par chaque processus (compteur « GPU Process Memory \ Local Usage »), en octets, par pid.
        /// (« Dedicated Usage » par processus donne des valeurs fausses, d'où « Local Usage ».)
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
                        // nom : pid_1234_luid_0x..._phys_0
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

        // ───── Chemin d'un exe, même pour un processus protégé ─────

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

        /// Mémoire utilisée et totale, en Go.
        internal static (double used, double total) RamGb()
        {
            var m = new MemStatus { Length = (uint)Marshal.SizeOf<MemStatus>() };
            if (!GlobalMemoryStatusEx(ref m)) return (0, 0);
            return ((m.TotalPhys - m.AvailPhys) / G, m.TotalPhys / G);
        }
    }
}
