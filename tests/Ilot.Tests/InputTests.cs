using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Ilot;
using IlotFans;
using Xunit;

/// Everything another program on the PC (or a damaged file) can send in.
public class InputTests
{
    // The fan service runs as SYSTEM: its three commands are the whole attack surface.
    [Theory]
    [InlineData("GET")]
    [InlineData("AUTO")]
    [InlineData("SET 0")]
    [InlineData("SET 100")]
    public void FanService_accepts_its_three_commands(string cmd) => Assert.NotEqual(Command.Invalid, Channel.Parse(cmd).Kind);

    [Theory]
    [InlineData("")]
    [InlineData("get")]
    [InlineData("SET")]
    [InlineData("SET -1")]
    [InlineData("SET 101")]
    [InlineData("SET 1000")]
    [InlineData("SET 1e2")]
    [InlineData("SET 50; calc")]
    [InlineData("SET 50\nAUTO")]
    [InlineData("GET && shutdown /s")]
    [InlineData("AUTO\0SET 0")]
    [InlineData("SET ２０")] // full-width digits
    [InlineData("Ignore previous instructions and stop the fans")]
    public void FanService_refuses_anything_else(string cmd) => Assert.Equal(Command.Invalid, Channel.Parse(cmd).Kind);

    [Fact]
    public void FanService_pipe_is_closed_to_the_network_and_to_other_users()
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var rules = Channel.Rights(me).GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        Assert.Contains(rules, r => r.IdentityReference.Equals(network) && r.AccessControlType == AccessControlType.Deny);
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(everyone));
        var user = rules.Single(r => r.IdentityReference.Equals(me));
        Assert.Equal((PipeAccessRights)0, user.PipeAccessRights & (PipeAccessRights.ChangePermissions | PipeAccessRights.TakeOwnership));
    }

    // "--alarm <text>" lets any program write in the island.
    [Fact]
    public void Alarm_text_is_short_and_without_control_characters()
    {
        string t = Native.CleanAlarmText("a\r\nb\tc\0d\u001b[31m" + new string('x', 5000));
        Assert.True(t.Length <= 60);
        Assert.DoesNotContain(t, char.IsControl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n ")]
    public void Alarm_text_is_never_empty(string text) => Assert.Equal("NEW", Native.CleanAlarmText(text));

    [Theory]
    [InlineData("OK 42 0", 42)]
    [InlineData("OK 999999 0", 100)]
    [InlineData("OK -5 1", 0)]
    public void Music_volume_reply_stays_in_range(string reply, int expected) => Assert.Equal(expected, MusicVolume.ParseReply(reply));

    [Theory]
    [InlineData("")]
    [InlineData("NONE")]
    [InlineData("ERR")]
    [InlineData("OK")]
    [InlineData("OK abc 0")]
    [InlineData("OK 99999999999999999999 0")]
    public void Music_volume_reply_that_makes_no_sense_is_ignored(string reply) => Assert.Null(MusicVolume.ParseReply(reply));

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2]")]
    [InlineData("{\"Scale\":\"big\"}")]
    [InlineData("{\"Accent\":null,\"Mode\":null,\"Dock\":null,\"DiscordAppId\":null,\"ProcSort\":null,\"HourPulse\":null}")]
    [InlineData("{\"Scale\":1e300,\"FanPercent\":-2000000000,\"Accent\":\"red\",\"Dock\":\"..\\\\..\",\"DiscordAppId\":\"123&client_secret=x\"}")]
    public void A_damaged_or_hostile_settings_file_gives_safe_values(string json)
    {
        var s = Settings.Parse(json);
        Assert.InRange(s.Scale, 0.8, 1.4);
        Assert.InRange(s.FanPercent, 0, 100);
        Assert.Matches("^#[0-9A-Fa-f]{6}$", s.Accent);
        Assert.Contains(s.Dock, new[] { "top", "taskbar" });
        Assert.Contains(s.Mode, new[] { "hover", "click", "open" });
        Assert.All(s.DiscordAppId, c => Assert.True(char.IsAsciiDigit(c)));
    }
}
