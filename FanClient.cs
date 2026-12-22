using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ilot
{
    /// Parle au service IlotFans (pipe local). Trois commandes seulement : GET, SET n, AUTO.
    public static class FanClient
    {
        public sealed class FanInfo { public string Name { get; set; } = ""; public int Rpm { get; set; } public bool Gpu { get; set; } }
        public sealed class Snapshot
        {
            public List<FanInfo> Fans { get; set; } = new();
            public float? Cpu { get; set; }
            public float? Gpu { get; set; }
            public int? Target { get; set; }
            public int? Applied { get; set; }
            public int Floor { get; set; }
            public bool Hot { get; set; }
        }

        private static readonly SemaphoreSlim One = new(1, 1);

        public static async Task<Snapshot?> GetAsync()
        {
            string? r = await SendAsync("GET");
            if (r == null) return null;
            try { return JsonSerializer.Deserialize<Snapshot>(r); } catch { return null; }
        }

        public static Task<string?> SetAsync(int percent) => SendAsync("SET " + Math.Clamp(percent, 0, 100));
        public static Task<string?> AutoAsync() => SendAsync("AUTO");

        private static async Task<string?> SendAsync(string cmd)
        {
            await One.WaitAsync();
            try
            {
                using var pipe = new NamedPipeClientStream(".", "IlotFans", PipeDirection.InOut, PipeOptions.Asynchronous);
                using var cts = new CancellationTokenSource(1500);
                await pipe.ConnectAsync(400, cts.Token);
                await pipe.WriteAsync(Encoding.ASCII.GetBytes(cmd), cts.Token);
                await pipe.FlushAsync(cts.Token);
                var sb = new StringBuilder();
                var buf = new byte[4096];
                while (sb.Length < 65536)
                {
                    int n = await pipe.ReadAsync(buf, cts.Token);
                    if (n == 0) break;
                    sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                    if (sb.Length > 0 && sb[^1] == '\n') break;
                }
                return sb.ToString().Trim();
            }
            catch { return null; } // service absent ou occupé
            finally { One.Release(); }
        }
    }
}
