using System;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Ilot
{
    /// The volume slider of the YouTube Music page itself, through the local pipe of Kitsu Music
    /// (github.com/Dridou/kitsu-music). Two commands: GET, SET n. Nothing shows when that program is not running.
    public static class MusicVolume
    {
        private static readonly SemaphoreSlim One = new(1, 1);

        /// Volume of the page (0-100), or null when there is no page to drive.
        public static Task<int?> GetAsync() => SendAsync("GET");
        public static Task<int?> SetAsync(int volume) => SendAsync("SET " + Math.Clamp(volume, 0, 100));

        /// "OK <volume> <muted>", or "NONE" when the page is not open.
        internal static int? ParseReply(string reply)
        {
            string[] parts = reply.Trim().Split(' ');
            return parts.Length >= 2 && parts[0] == "OK" && int.TryParse(parts[1], out int v) ? Math.Clamp(v, 0, 100) : null;
        }

        private static async Task<int?> SendAsync(string cmd)
        {
            await One.WaitAsync();
            try
            {
                using var pipe = new NamedPipeClientStream(".", "KitsuMusic", PipeDirection.InOut, PipeOptions.Asynchronous);
                using var cts = new CancellationTokenSource(1500);
                await pipe.ConnectAsync(150, cts.Token);
                await pipe.WriteAsync(Encoding.ASCII.GetBytes(cmd + "\n"), cts.Token);
                await pipe.FlushAsync(cts.Token);
                var sb = new StringBuilder();
                var buf = new byte[64];
                while (sb.Length < 64)
                {
                    int n = await pipe.ReadAsync(buf, cts.Token);
                    if (n == 0) break;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    if (sb[^1] == '\n') break;
                }
                return ParseReply(sb.ToString());
            }
            catch { return null; } // program not running, or busy
            finally { One.Release(); }
        }
    }
}
