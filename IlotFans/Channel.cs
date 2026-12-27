using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace IlotFans;

internal enum Command { Invalid, Get, Auto, Set }

/// What the SYSTEM service accepts from its pipe, and who may open it. Anything else is refused.
internal static class Channel
{
    public static (Command Kind, int Percent) Parse(string cmd)
    {
        if (cmd == "GET") return (Command.Get, 0);
        if (cmd == "AUTO") return (Command.Auto, 0);
        if (cmd.StartsWith("SET ", StringComparison.Ordinal) && cmd.Length <= 7 && int.TryParse(cmd.AsSpan(4), out int p) && p is >= 0 and <= 100)
            return (Command.Set, p);
        return (Command.Invalid, 0);
    }

    /// Read and write for one account, everything for SYSTEM, nothing from the network.
    public static PipeSecurity Rights(SecurityIdentifier user)
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return ps;
    }
}