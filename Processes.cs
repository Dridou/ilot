using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace Ilot
{
    public sealed record ProcRow(string Name, int Count, double Cpu, double RamGb, double VramGb, ImageSource? Icon);

    /// Relève CPU et RAM par programme (regroupés par nom : tous les « claude » ensemble, etc.).
    public sealed class ProcessSampler
    {
        private Dictionary<int, TimeSpan> _lastCpu = new();
        private long _lastStamp;
        private readonly Dictionary<string, (string name, ImageSource? icon)> _info = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "Idle", "System", "Memory Compression", "Registry" };

        /// sort : "ram", "cpu" ou "vram".
        public List<ProcRow> Sample(string sort, int count)
        {
            long stamp = Stopwatch.GetTimestamp();
            double elapsed = _lastStamp == 0 ? 0 : (stamp - _lastStamp) / (double)Stopwatch.Frequency;
            _lastStamp = stamp;

            var groups = new Dictionary<string, (double cpuSec, long ram, long vram, int n, int pid)>(StringComparer.OrdinalIgnoreCase);
            var vramByPid = Native.ProcessVramBytes();
            var nextCpu = new Dictionary<int, TimeSpan>();

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string key = p.ProcessName;
                    if (Skip.Contains(key)) continue;
                    double delta = 0;
                    try
                    {
                        var t = p.TotalProcessorTime;
                        nextCpu[p.Id] = t;
                        if (_lastCpu.TryGetValue(p.Id, out var before)) delta = Math.Max(0, (t - before).TotalSeconds);
                    }
                    catch { } // processus protégé : RAM seulement
                    long ram = p.WorkingSet64;
                    groups.TryGetValue(key, out var g);
                    // On garde le pid du plus gros processus du groupe pour trouver son nom et son icône.
                    int pid = g.n == 0 || ram > g.ram / Math.Max(1, g.n) ? p.Id : g.pid;
                    vramByPid.TryGetValue(p.Id, out long vram);
                    groups[key] = (g.cpuSec + delta, g.ram + ram, g.vram + vram, g.n + 1, pid);
                }
                catch { }
                finally { p.Dispose(); }
            }
            _lastCpu = nextCpu;

            int cores = Environment.ProcessorCount;
            var rows = groups.Select(kv => new
            {
                Key = kv.Key,
                Cpu = elapsed > 0 ? 100.0 * kv.Value.cpuSec / elapsed / cores : 0,
                Ram = kv.Value.ram / (1024.0 * 1024 * 1024),
                Vram = kv.Value.vram / (1024.0 * 1024 * 1024),
                kv.Value.n,
                kv.Value.pid
            });
            rows = sort switch
            {
                "cpu" => rows.OrderByDescending(r => r.Cpu).ThenByDescending(r => r.Ram),
                "vram" => rows.OrderByDescending(r => r.Vram).ThenByDescending(r => r.Ram),
                _ => rows.OrderByDescending(r => r.Ram),
            };

            return rows.Take(count).Select(r =>
            {
                var (name, icon) = Info(r.Key, r.pid);
                return new ProcRow(name, r.n, r.Cpu, r.Ram, r.Vram, icon);
            }).ToList();
        }

        private (string name, ImageSource? icon) Info(string key, int pid)
        {
            if (_info.TryGetValue(key, out var cached)) return cached;
            string name = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(key);
            ImageSource? icon = null;
            try
            {
                string? path = Native.ExePath(pid);
                if (path != null)
                {
                    try
                    {
                        string? desc = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                        if (!string.IsNullOrEmpty(desc) && desc.Length <= 22) name = desc;
                    }
                    catch { }
                    try
                    {
                        using var ico = Drawing.Icon.ExtractAssociatedIcon(path);
                        if (ico != null)
                        {
                            var src = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                            src.Freeze();
                            icon = src;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            _info[key] = (name, icon);
            return (name, icon);
        }
    }
}
