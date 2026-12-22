using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace ShadowAI.Agent;

/// <summary>Problem is what stopped part of the policy. Restored names blocks that someone had changed.</summary>
public record Applied(string? Problem, List<string> Restored);

/// <summary>Blocks sites with the policies built into Edge, Chrome, Brave and Firefox, and with the hosts file.</summary>
public static class Blocklist
{
    private static readonly string[] Keys =
    [
        @"SOFTWARE\Policies\Microsoft\Edge\URLBlocklist",
        @"SOFTWARE\Policies\Google\Chrome\URLBlocklist",
        @"SOFTWARE\Policies\BraveSoftware\Brave\URLBlocklist",
        FirefoxKey,
    ];

    private const string FirefoxKey = @"SOFTWARE\Policies\Mozilla\Firefox\WebsiteFilter\Block";

    public const string LinuxProblem = "User rules do not apply here. More than one person uses this Linux device and their rules differ, but its browsers take one list for all. Everyone gets the company setting.";
    public const string GroupPolicyProblem = "User rules do not apply here. Group Policy already sets a site block list for the whole device, and browsers then ignore lists for single users.";

    /// <summary>
    /// Works out the new list. Entries someone else set, such as by Group Policy, are left alone.
    /// Policy entries are registry values named 1, 2, 3 and so on.
    /// </summary>
    public static (Dictionary<string, string> Entries, List<string> Added) Merge(
        IReadOnlyDictionary<string, string> current, IEnumerable<string> ours, IEnumerable<string> wanted)
    {
        var mine = ours.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = current.Where(e => !mine.Contains(e.Value)).ToDictionary(e => e.Key, e => e.Value);
        var added = new List<string>();
        var index = 1;
        foreach (var domain in wanted.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (entries.Values.Contains(domain, StringComparer.OrdinalIgnoreCase)) continue;
            while (entries.ContainsKey(index.ToString())) index++;
            entries[index.ToString()] = domain;
            added.Add(domain);
        }
        return (entries, added);
    }

    /// <summary>
    /// Applies the list for everyone, or one list per user when perUser is set. Safe to run again and again: it
    /// changes only what is not as it should be.
    /// </summary>
    public static Applied Apply(List<string> everyone, Dictionary<string, List<string>>? perUser, StateFile file)
    {
        var restored = new List<string>();
        var problems = new List<string>();
        var state = file.Load();

        // Each block stands alone. One that cannot be written, such as a locked file, must not stop the others.
        void Try(string what, Action set)
        {
            try { set(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                problems.Add($"{what} could not be set. {e.Message}");
            }
        }
        Applied Result() => new(problems.Count == 0 ? null : string.Join(" ", problems.Distinct()), restored);

        if (OperatingSystem.IsLinux())
        {
            if (perUser is not null) problems.Add(LinuxProblem);
            Try("Chrome and Edge policy", () =>
            {
                var before = state.Added.GetValueOrDefault("chrome") ?? [];
                if (WriteLinux(everyone, LinuxFolders) && before.Count > 0 && before.SequenceEqual(everyone)) restored.Add("Chrome and Edge policy");
                state.Added["chrome"] = everyone;
            });
            Try("Firefox policy", () =>
            {
                if (FirefoxPolicy.WriteLinux(everyone, FirefoxPolicy.LinuxPath, state, file, restored) is { } firefox) problems.Add(firefox);
            });
            Try("The hosts file", () =>
            {
                if (Hosts.Apply(everyone, Hosts.FilePath, state, file)) restored.Add("Hosts file");
            });
            file.Save(state);
            return Result();
        }
        if (!OperatingSystem.IsWindows()) return Result();

        var wholeDevice = perUser is null;
        foreach (var path in Keys)
            Try($"{Product(path)} policy", () =>
            {
                // A list for the device makes the browser ignore the lists for users, so only one kind can be in place.
                var split = perUser is not null;
                if (split && SetByOthers(path, state))
                {
                    split = false;
                    wholeDevice = true;
                    problems.Add(GroupPolicyProblem);
                }
                // Signed out users have no registry loaded. Theirs is updated after they sign in.
                foreach (var account in Accounts.All())
                {
                    using var hive = Registry.Users.OpenSubKey(account.Sid);
                    if (hive is null) continue;
                    var list = split ? perUser!.GetValueOrDefault(account.Name) ?? everyone : [];
                    var userPath = $@"{account.Sid}\{path}";
                    if (Write(Registry.Users, userPath, userPath, list, state, file)) restored.Add($"{Product(path)} policy for {account.Name}");
                }
                if (Write(Registry.LocalMachine, path, path, split ? [] : everyone, state, file)) restored.Add($"{Product(path)} policy");
            });

        // The hosts file is shared by everyone on the device, so it takes only what is blocked for all of them.
        var shared = wholeDevice ? everyone
            : perUser!.Values.Aggregate((IEnumerable<string>)everyone.Union(perUser.Values.SelectMany(l => l)), (all, list) => all.Intersect(list)).Order().ToList();
        Try("The hosts file", () =>
        {
            if (Hosts.Apply(shared, Hosts.FilePath, state, file)) restored.Add("Hosts file");
        });
        return Result();
    }

    private static string Product(string path) => path.Contains("Edge") ? "Edge" : path.Contains("Chrome") ? "Chrome" : path.Contains("Brave") ? "Brave" : "Firefox";

    /// <summary>For uninstall: lifts blocks from users who are signed out, by loading their registry for a moment.</summary>
    public static void ClearSignedOut(StateFile file)
    {
        if (!OperatingSystem.IsWindows()) return;
        const string mount = "ShadowAI-Uninstall";
        var state = file.Load();
        foreach (var account in Accounts.All())
        {
            var mine = Keys.Where(k => state.Added.GetValueOrDefault($@"{account.Sid}\{k}") is { Count: > 0 }).ToList();
            if (mine.Count == 0 || !Reg("load", $@"HKU\{mount}", Path.Combine(account.Home, "NTUSER.DAT"))) continue;
            try
            {
                foreach (var key in mine) Write(Registry.Users, $@"{mount}\{key}", $@"{account.Sid}\{key}", [], state, file);
            }
            finally { Reg("unload", $@"HKU\{mount}"); }
        }
    }

    private static bool Reg(params string[] arguments)
    {
        using var process = System.Diagnostics.Process.Start(Path.Combine(Environment.SystemDirectory, "reg.exe"), arguments);
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    [SupportedOSPlatform("windows")]
    private static bool SetByOthers(string path, State state)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        var mine = state.Added.GetValueOrDefault(path) ?? [];
        return key is not null && key.GetValueNames().Any(n => !mine.Contains(key.GetValue(n)?.ToString() ?? "", StringComparer.OrdinalIgnoreCase));
    }

    // Where Chrome, Chromium (two package layouts) and Edge look for managed policy.
    private static readonly string[] LinuxFolders =
    [
        "/etc/opt/chrome/policies/managed",
        "/etc/chromium/policies/managed",
        "/etc/chromium-browser/policies/managed",
        "/etc/opt/edge/policies/managed",
        "/etc/brave/policies/managed",
    ];

    /// <summary>
    /// Linux browsers read JSON files from a folder. The agent owns one file in each and touches no other.
    /// Returns true when it had to change a file.
    /// </summary>
    public static bool WriteLinux(List<string> domains, IEnumerable<string> folders)
    {
        var changed = false;
        foreach (var folder in folders)
        {
            var path = Path.Combine(folder, "shadowai.json");
            if (domains.Count == 0)
            {
                if (!File.Exists(path)) continue;
                File.Delete(path);
                changed = true;
                continue;
            }
            var json = JsonSerializer.Serialize(new Dictionary<string, List<string>> { ["URLBlocklist"] = domains });
            if (File.Exists(path) && File.ReadAllText(path) == json) continue;
            changed = true;
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, json);
            // The browser runs as the user, so it must be able to read this.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        return changed;
    }

    [SupportedOSPlatform("windows")]
    private static bool Write(RegistryKey root, string path, string owner, List<string> domains, State state, StateFile file)
    {
        var firefox = path.EndsWith(FirefoxKey);
        if (firefox) domains = [.. domains.Select(FirefoxPolicy.Pattern)];
        var before = state.Added.GetValueOrDefault(owner) ?? [];
        if (domains.Count == 0 && before.Count == 0) return false;

        bool empty, restored;
        using (var key = root.CreateSubKey(path))
        {
            var current = key.GetValueNames().ToDictionary(n => n, n => key.GetValue(n)?.ToString() ?? "");
            restored = before.Any(d => !current.Values.Contains(d, StringComparer.OrdinalIgnoreCase));
            var (entries, added) = Merge(current, before, domains);

            // Note what is ours before touching the registry. A crash halfway must not leave a block nobody can lift.
            state.Added[owner] = [.. before.Union(added)];
            file.Save(state);

            foreach (var name in current.Keys.Where(n => !entries.ContainsKey(n))) key.DeleteValue(name);
            foreach (var (name, value) in entries)
                if (current.GetValueOrDefault(name) != value) key.SetValue(name, value, RegistryValueKind.String);
            state.Added[owner] = added;
            empty = entries.Count == 0 && key.SubKeyCount == 0;
        }
        // An empty list for the device still counts as a list, and would hide the lists for users.
        if (empty)
        {
            root.DeleteSubKey(path, throwOnMissingSubKey: false);
            // For Firefox the same goes for WebsiteFilter, the key above it.
            var parent = Path.GetDirectoryName(path)!;
            using (var key = firefox ? root.OpenSubKey(parent) : null) empty = key is { SubKeyCount: 0, ValueCount: 0 };
            if (empty) root.DeleteSubKey(parent, throwOnMissingSubKey: false);
        }
        file.Save(state);
        return restored;
    }
}
