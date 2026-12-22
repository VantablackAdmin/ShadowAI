using System.Text;

namespace ShadowAI.Agent;

/// <summary>
/// Blocks sites in the hosts file, below the browser. This covers every browser and app on the device,
/// including ones that ignore browser policy, and takes effect without a restart.
/// </summary>
public static class Hosts
{
    private const string Mark = "# ShadowAI";

    public static string FilePath => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts")
        : "/etc/hosts";

    /// <summary>
    /// The file with this agent's lines at the top, where they win over later ones. Other lines stay as they are.
    /// The hosts file has no wildcards, so only the domain and its www name are covered.
    /// </summary>
    public static string Merge(string text, IEnumerable<string> domains)
    {
        var end = text.Contains("\r\n") ? "\r\n" : "\n";
        var others = text.Split('\n').Where(l => !l.TrimEnd().EndsWith(Mark));
        var ours = domains.Select(d => d.StartsWith("www.") ? d : $"{d} www.{d}")
            .SelectMany(names => new[] { $"0.0.0.0 {names} {Mark}{end}", $":: {names} {Mark}{end}" });
        return string.Concat(ours) + string.Join('\n', others);
    }

    /// <summary>Returns true when someone had changed the lines and they were put back.</summary>
    public static bool Apply(List<string> domains, string path, State state, StateFile file)
    {
        if (domains.Count == 0 && state.Hosts.Count == 0) return false;

        // Latin1 keeps every byte of the other lines, whatever encoding they use.
        var current = File.Exists(path) ? File.ReadAllText(path, Encoding.Latin1) : "";
        var wanted = Merge(current, domains);
        var restored = wanted != current && domains.SequenceEqual(state.Hosts);
        if (wanted != current) File.WriteAllText(path, wanted, Encoding.Latin1);
        state.Hosts = domains;
        file.Save(state);
        return restored;
    }
}
