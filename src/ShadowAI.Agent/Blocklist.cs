using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace ShadowAI.Agent;

/// <summary>Blocks sites with the URLBlocklist policy built into Edge and Chrome.</summary>
public static class Blocklist
{
    private static readonly string[] Keys =
    [
        @"SOFTWARE\Policies\Microsoft\Edge\URLBlocklist",
        @"SOFTWARE\Policies\Google\Chrome\URLBlocklist",
    ];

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

    public static void Apply(List<string> domains, StateFile file)
    {
        if (OperatingSystem.IsLinux()) WriteLinux(domains, LinuxFolders);
        if (!OperatingSystem.IsWindows()) return;
        var state = file.Load();
        foreach (var path in Keys) Write(path, domains, state, file);
    }

    // Where Chrome, Chromium (two package layouts) and Edge look for managed policy.
    private static readonly string[] LinuxFolders =
    [
        "/etc/opt/chrome/policies/managed",
        "/etc/chromium/policies/managed",
        "/etc/chromium-browser/policies/managed",
        "/etc/opt/edge/policies/managed",
    ];

    /// <summary>
    /// Linux browsers read JSON files from a folder. The agent owns one file in each and touches no other.
    /// </summary>
    public static void WriteLinux(List<string> domains, IEnumerable<string> folders)
    {
        foreach (var folder in folders)
        {
            var path = Path.Combine(folder, "shadowai.json");
            if (domains.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                continue;
            }
            var json = JsonSerializer.Serialize(new Dictionary<string, List<string>> { ["URLBlocklist"] = domains });
            if (File.Exists(path) && File.ReadAllText(path) == json) continue;
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, json);
            // The browser runs as the user, so it must be able to read this.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Write(string path, List<string> domains, State state, StateFile file)
    {
        using var key = Registry.LocalMachine.CreateSubKey(path);
        var current = key.GetValueNames().ToDictionary(n => n, n => key.GetValue(n)?.ToString() ?? "");
        var before = state.Added.GetValueOrDefault(path) ?? [];
        var (entries, added) = Merge(current, before, domains);

        // Note what is ours before touching the registry. A crash halfway must not leave a block nobody can lift.
        state.Added[path] = [.. before.Union(added)];
        file.Save(state);

        foreach (var name in current.Keys.Where(n => !entries.ContainsKey(n))) key.DeleteValue(name);
        foreach (var (name, value) in entries)
            if (current.GetValueOrDefault(name) != value) key.SetValue(name, value, RegistryValueKind.String);
        state.Added[path] = added;
        file.Save(state);
    }
}
