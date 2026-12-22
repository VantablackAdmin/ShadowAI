using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;

namespace ShadowAI.Agent;

/// <summary>A person's account on this device. Sid is Windows only.</summary>
public record Account(string Name, string Home, string Sid = "");

public static class Accounts
{
    public static List<Account> All() => OperatingSystem.IsWindows() ? Windows() : Linux(File.ReadLines("/etc/passwd"));

    public static List<Account> Linux(IEnumerable<string> passwd) =>
        [.. passwd.Select(l => l.Split(':'))
            // People start at 1000. Lower numbers are services, and 65534 is "nobody".
            .Where(f => f.Length > 6 && int.TryParse(f[2], out var uid) && uid is >= 1000 and < 65534)
            // Build and service accounts often sit above 1000 too, but cannot sign in.
            .Where(f => !f[6].EndsWith("/nologin") && !f[6].EndsWith("/false"))
            .Select(f => new Account(f[0], f[5]))];

    [SupportedOSPlatform("windows")]
    private static List<Account> Windows()
    {
        var found = new List<Account>();
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        foreach (var sid in list?.GetSubKeyNames() ?? [])
        {
            // Local and domain accounts, then Entra accounts. The rest are Windows services.
            if (!sid.StartsWith("S-1-5-21-") && !sid.StartsWith("S-1-12-1-")) continue;
            using var profile = list!.OpenSubKey(sid);
            if (profile?.GetValue("ProfileImagePath") is not string home) continue;
            try { found.Add(new(new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value, home, sid)); }
            // A deleted account, a leftover ".bak" profile, or a domain that cannot be reached.
            catch (Exception e) when (e is IdentityNotMappedException or ArgumentException or SystemException) { }
        }
        return found;
    }
}
