using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ilot
{
    /// The user's own microphone mute in the Discord desktop app, read and toggled through Discord's
    /// documented local RPC (pipe discord-ipc-N). Needs a Discord application of the user's own
    /// (Settings.DiscordAppId, with redirect http://localhost and "Public Client" on) and one click on
    /// Authorize in Discord. No client secret: the code is exchanged with PKCE. The tokens stay on this
    /// PC, encrypted for the Windows user (DPAPI) in %APPDATA%\Ilot\discord.bin.
    public sealed class DiscordMic : IDisposable
    {
        private const string Redirect = "http://localhost";
        private static readonly string[] Scopes = { "rpc", "rpc.voice.read", "rpc.voice.write" };
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

        private readonly string _appId;
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _waiting = new();
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private volatile TaskCompletionSource<bool>? _linkAsk;
        private NamedPipeClientStream? _pipe;

        /// Raised from a background thread whenever Linked, NeedsLink or Muted changes.
        public event Action? Changed;
        /// Discord is running and answers: Muted is real.
        public bool Linked { get; private set; }
        /// Discord is running but the user has not authorized this application yet (or the authorization expired).
        public bool NeedsLink { get; private set; }
        public bool Muted { get; private set; }

        public DiscordMic(string appId) : this(appId, "discord-ipc-", DefaultTokenFile) { }

        /// For the tests: another pipe name and another token file, so that neither Discord nor the real tokens are touched.
        internal DiscordMic(string appId, string pipePrefix, string tokenFile) { _appId = appId; _pipePrefix = pipePrefix; _tokenFile = tokenFile; }

        private static string DefaultTokenFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ilot", "discord.bin");
        private readonly string _pipePrefix, _tokenFile;

        public void Start() => _ = Task.Run(RunAsync);

        /// Asks Discord to show its Authorize window. Only ever called from a click of the user.
        public void Link() => _linkAsk?.TrySetResult(true);

        public async Task ToggleAsync()
        {
            if (!Linked) return;
            try { ReadVoice(await CallAsync("SET_VOICE_SETTINGS", new { mute = !Muted }, null, 4000)); }
            catch { }
        }

        public void Dispose() { _stop.Cancel(); try { _pipe?.Dispose(); } catch { } }

        private async Task RunAsync()
        {
            var ct = _stop.Token;
            while (!ct.IsCancellationRequested)
            {
                try { await SessionAsync(ct); }
                catch { }
                try { _pipe?.Dispose(); } catch { }
                _pipe = null;
                foreach (var w in _waiting.Values) w.TrySetCanceled();
                _waiting.Clear();
                Set(linked: false, needsLink: false);
                try { await Task.Delay(5000, ct); } catch { return; }
            }
        }

        /// One connection to Discord, from the handshake until the pipe closes.
        private async Task SessionAsync(CancellationToken ct)
        {
            _pipe = await ConnectAsync(ct);
            if (_pipe == null) return;
            await WriteAsync(0, new { v = 1, client_id = _appId });
            var first = await ReadFrameAsync(ct);
            if (first == null || first.Value.op != 1) return;
            var reader = ReadLoopAsync(ct);

            var tokens = Tokens.Load(_tokenFile);
            if (tokens != null && tokens.Expires < DateTime.UtcNow.AddDays(2)) tokens = await RefreshAsync(tokens) ?? tokens;
            if (tokens != null && !await AuthenticateAsync(tokens.Access))
            {
                tokens = await RefreshAsync(tokens);
                if (tokens != null && !await AuthenticateAsync(tokens.Access)) tokens = null;
            }
            while (tokens == null)
            {
                Set(linked: false, needsLink: true);
                var ask = _linkAsk = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (await Task.WhenAny(ask.Task, reader) == reader) return; // Discord closed while waiting
                _linkAsk = null;
                tokens = await AuthorizeAsync();
                if (tokens != null && !await AuthenticateAsync(tokens.Access)) tokens = null;
            }

            ReadVoice(await CallAsync("GET_VOICE_SETTINGS", new { }, null, 4000));
            await CallAsync("SUBSCRIBE", new { }, "VOICE_SETTINGS_UPDATE", 4000);
            Set(linked: true, needsLink: false);
            await reader;
        }

        private async Task<NamedPipeClientStream?> ConnectAsync(CancellationToken ct)
        {
            for (int i = 0; i < 10; i++)
            {
                if (!File.Exists(@"\\.\pipe\" + _pipePrefix + i)) continue;
                var p = new NamedPipeClientStream(".", _pipePrefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                try { await p.ConnectAsync(400, ct); return p; }
                catch { p.Dispose(); }
            }
            return null;
        }

        private async Task<bool> AuthenticateAsync(string access)
        {
            try { await CallAsync("AUTHENTICATE", new { access_token = access }, null, 6000); return true; }
            catch { return false; }
        }

        /// Discord shows its own window; the user accepts; the code is exchanged without any secret (PKCE).
        private async Task<Tokens?> AuthorizeAsync()
        {
            try
            {
                string verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
                string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                var answer = await CallAsync("AUTHORIZE", new { client_id = _appId, scopes = Scopes, code_challenge = challenge, code_challenge_method = "S256" }, null, 300000);
                string? code = answer.GetProperty("code").GetString();
                if (code == null) return null;
                return await TokenRequestAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["client_id"] = _appId, ["redirect_uri"] = Redirect, ["code_verifier"] = verifier });
            }
            catch { return null; }
        }

        private Task<Tokens?> RefreshAsync(Tokens old) =>
            string.IsNullOrEmpty(old.Refresh) ? Task.FromResult<Tokens?>(null)
            : TokenRequestAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = old.Refresh, ["client_id"] = _appId });

        private async Task<Tokens?> TokenRequestAsync(Dictionary<string, string> form)
        {
            try
            {
                using var r = await Http.PostAsync("https://discord.com/api/oauth2/token", new FormUrlEncodedContent(form));
                if (!r.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                var t = new Tokens
                {
                    Access = root.GetProperty("access_token").GetString() ?? "",
                    Refresh = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? "" : "",
                    Expires = DateTime.UtcNow.AddSeconds(root.TryGetProperty("expires_in", out var ex) ? ex.GetDouble() : 0),
                };
                if (t.Access.Length == 0) return null;
                t.Save(_tokenFile);
                return t;
            }
            catch { return null; }
        }

        /// For a check from the command line: renews the stored tokens now. True if Discord accepted.
        public static async Task<bool> RefreshStoredAsync(string appId)
        {
            var mic = new DiscordMic(appId);
            var t = Tokens.Load(mic._tokenFile);
            return t != null && await mic.RefreshAsync(t) != null;
        }

        // ── Frames: int32 opcode, int32 length, JSON ──

        private async Task<JsonElement> CallAsync(string cmd, object args, string? evt, int timeoutMs)
        {
            string nonce = Guid.NewGuid().ToString();
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting[nonce] = tcs;
            try
            {
                var frame = new Dictionary<string, object> { ["cmd"] = cmd, ["args"] = args, ["nonce"] = nonce };
                if (evt != null) frame["evt"] = evt;
                await WriteAsync(1, frame);
                if (await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)) != tcs.Task) throw new TimeoutException(cmd);
                return await tcs.Task;
            }
            finally { _waiting.TryRemove(nonce, out _); }
        }

        private async Task WriteAsync(int op, object payload)
        {
            var pipe = _pipe ?? throw new IOException("not connected");
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload);
            byte[] frame = new byte[8 + body.Length];
            BitConverter.TryWriteBytes(frame.AsSpan(0, 4), op);
            BitConverter.TryWriteBytes(frame.AsSpan(4, 4), body.Length);
            body.CopyTo(frame, 8);
            await _writeLock.WaitAsync();
            try { await pipe.WriteAsync(frame); await pipe.FlushAsync(); }
            finally { _writeLock.Release(); }
        }

        private async Task<(int op, JsonElement json)?> ReadFrameAsync(CancellationToken ct)
        {
            var pipe = _pipe;
            if (pipe == null) return null;
            byte[] head = new byte[8];
            if (!await FillAsync(pipe, head, ct)) return null;
            int op = BitConverter.ToInt32(head, 0), len = BitConverter.ToInt32(head, 4);
            if (len < 0 || len > 1 << 20) return null;
            byte[] body = new byte[len];
            if (!await FillAsync(pipe, body, ct)) return null;
            using var doc = JsonDocument.Parse(body);
            return (op, doc.RootElement.Clone());
        }

        private static async Task<bool> FillAsync(Stream s, byte[] buffer, CancellationToken ct)
        {
            int done = 0;
            while (done < buffer.Length)
            {
                int n = await s.ReadAsync(buffer.AsMemory(done), ct);
                if (n == 0) return false;
                done += n;
            }
            return true;
        }

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            try
            {
                while (await ReadFrameAsync(ct) is { } f)
                {
                    if (f.op == 2) return; // Discord closes
                    if (f.op == 3) { await WriteAsync(4, f.json); continue; } // ping
                    if (f.op != 1) continue;
                    string? evt = f.json.TryGetProperty("evt", out var e) ? e.GetString() : null;
                    string? nonce = f.json.TryGetProperty("nonce", out var n) ? n.GetString() : null;
                    f.json.TryGetProperty("data", out var data);
                    if (nonce != null && _waiting.TryGetValue(nonce, out var tcs))
                    {
                        if (evt == "ERROR") tcs.TrySetException(new IOException("Discord refused"));
                        else tcs.TrySetResult(data);
                    }
                    else if (evt == "VOICE_SETTINGS_UPDATE") ReadVoice(data);
                }
            }
            catch { }
        }

        private void ReadVoice(JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("mute", out var m)) return;
            bool muted = m.ValueKind == JsonValueKind.True;
            if (muted == Muted) return;
            Muted = muted;
            Changed?.Invoke();
        }

        private void Set(bool linked, bool needsLink)
        {
            if (Linked == linked && NeedsLink == needsLink) return;
            Linked = linked; NeedsLink = needsLink;
            Changed?.Invoke();
        }

        private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// The OAuth tokens, encrypted for this Windows user only.
        private sealed class Tokens
        {
            public string Access { get; set; } = "";
            public string Refresh { get; set; } = "";
            public DateTime Expires { get; set; }

            public static Tokens? Load(string file)
            {
                try
                {
                    if (!File.Exists(file)) return null;
                    byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
                    var t = JsonSerializer.Deserialize<Tokens>(clear);
                    return t is { Access.Length: > 0 } ? t : null;
                }
                catch { return null; }
            }

            public void Save(string file)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllBytes(file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser));
                }
                catch { }
            }
        }
    }
}
