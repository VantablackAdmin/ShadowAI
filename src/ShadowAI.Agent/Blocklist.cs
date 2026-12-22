using System.Runtime.Versioning;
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
        if (!OperatingSystem.IsWindows()) return;
        var state = file.Load();
        foreach (var path in Keys) Write(path, domains, state);
        file.Save(state);
    }

    [SupportedOSPlatform("windows")]
    private static void Write(string path, List<string> domains, State state)
    {
        using var key = Registry.LocalMachine.CreateSubKey(path);
        var current = key.GetValueNames().ToDictionary(n => n, n => key.GetValue(n)?.ToString() ?? "");
        var (entries, added) = Merge(current, state.Added.GetValueOrDefault(path) ?? [], domains);

        foreach (var name in current.Keys.Where(n => !entries.ContainsKey(n))) key.DeleteValue(name);
        foreach (var (name, value) in entries)
            if (current.GetValueOrDefault(name) != value) key.SetValue(name, value, RegistryValueKind.String);
        state.Added[path] = added;
    }
}
