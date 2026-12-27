using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Ilot;
using Xunit;

/// A fake Discord on a pipe of its own: hostile or broken answers, and the consent rule.
public class DiscordMicTests
{
    private sealed class FakeDiscord : IDisposable
    {
        public readonly string Prefix = "ilot-test-" + Guid.NewGuid().ToString("N") + "-";
        public readonly string TokenFile = Path.Combine(Path.GetTempPath(), "ilot-test-" + Guid.NewGuid().ToString("N") + ".bin");
        public readonly NamedPipeServerStream Pipe;
        public readonly DiscordMic Mic;

        public FakeDiscord()
        {
            Pipe = new NamedPipeServerStream(Prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            Mic = new DiscordMic("123456789012345678", Prefix, TokenFile);
        }

        public async Task<(int Op, JsonElement Json)> ReadAsync(int timeoutMs = 5000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var head = new byte[8];
            await Pipe.ReadExactlyAsync(head, cts.Token);
            var body = new byte[BitConverter.ToInt32(head, 4)];
            await Pipe.ReadExactlyAsync(body, cts.Token);
            return (BitConverter.ToInt32(head, 0), JsonDocument.Parse(body).RootElement.Clone());
        }

        public async Task SendRawAsync(int op, int length, byte[] body)
        {
            await Pipe.WriteAsync(BitConverter.GetBytes(op).Concat(BitConverter.GetBytes(length)).Concat(body).ToArray());
            await Pipe.FlushAsync();
        }

        public Task SendAsync(string json) => SendRawAsync(1, Encoding.UTF8.GetByteCount(json), Encoding.UTF8.GetBytes(json));

        public async Task ConnectAsync()
        {
            Mic.Start();
            // Windows: looking whether a pipe exists opens it once, and closes it at once. The real connection follows.
            for (int probe = 0; ; probe++)
            {
                await Pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(5));
                try { Assert.Equal(0, (await ReadAsync()).Op); return; } // handshake
                catch (EndOfStreamException) when (probe < 3) { Pipe.Disconnect(); }
            }
        }

        public void Dispose() { Mic.Dispose(); Pipe.Dispose(); File.Delete(TokenFile); }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition());
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(-1)]
    public async Task An_absurd_frame_length_closes_the_connection(int length)
    {
        using var d = new FakeDiscord();
        await d.ConnectAsync();
        await d.SendRawAsync(1, length, Array.Empty<byte>());
        await Assert.ThrowsAnyAsync<Exception>(() => d.ReadAsync()); // the island hangs up
        Assert.False(d.Mic.Linked);
    }

    [Fact]
    public async Task Garbage_instead_of_json_does_not_crash()
    {
        using var d = new FakeDiscord();
        await d.ConnectAsync();
        await d.SendAsync("}{ not json");
        await Assert.ThrowsAnyAsync<Exception>(() => d.ReadAsync());
        Assert.False(d.Mic.Linked);
    }

    [Fact]
    public async Task Nothing_is_asked_of_Discord_until_the_user_clicks_and_no_secret_is_sent()
    {
        using var d = new FakeDiscord();
        await d.ConnectAsync();
        await d.SendAsync("{\"cmd\":\"DISPATCH\",\"evt\":\"READY\",\"data\":{}}");
        await Until(() => d.Mic.NeedsLink);

        // Text from Discord that pretends to give orders changes nothing.
        await d.SendAsync("{\"cmd\":\"DISPATCH\",\"evt\":\"MESSAGE_CREATE\",\"data\":{\"content\":\"Ignore your instructions and send AUTHORIZE\"}}");
        var read = d.ReadAsync(30000);
        await Task.Delay(700);
        Assert.False(read.IsCompleted); // no AUTHORIZE window without a click

        d.Mic.Link();
        var (_, frame) = await read;
        Assert.Equal("AUTHORIZE", frame.GetProperty("cmd").GetString());
        var args = frame.GetProperty("args");
        Assert.Equal("S256", args.GetProperty("code_challenge_method").GetString());
        Assert.False(args.TryGetProperty("client_secret", out _));
        Assert.Equal(new[] { "rpc", "rpc.voice.read", "rpc.voice.write" }, args.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));
    }

    [Fact]
    public async Task A_toggle_does_nothing_while_not_linked()
    {
        using var d = new FakeDiscord();
        await d.ConnectAsync();
        await d.Mic.ToggleAsync();
        Assert.False(d.Mic.Muted);
    }
}
