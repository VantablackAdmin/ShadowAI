using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShadowAI.Agent;

/// <summary>Firefox takes its block list as match patterns. On Linux it reads one shared policy file.</summary>
public static class FirefoxPolicy
{
    // Firefox ESR on Debian reads this folder too, not /etc/firefox-esr.
    public const string LinuxPath = "/etc/firefox/policies/policies.json";

    /// <summary>Matches the domain and its subdomains.</summary>
    public static string Pattern(string domain) => $"*://*.{domain}/*";

    /// <summary>
    /// Adds the domains to the file and keeps everything else in it. Returns what got in the way, if anything.
    /// Adds to restored when someone had taken the entries out.
    /// </summary>
    public static string? WriteLinux(List<string> domains, string path, State state, StateFile file, List<string> restored)
    {
        var before = state.Added.GetValueOrDefault(path) ?? [];
        if (domains.Count == 0 && before.Count == 0) return null;

        JsonObject root;
        try { root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : []; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException)
        {
            return $"Firefox is not blocked here. {path} is not valid, so fix or delete it.";
        }

        var policies = root["policies"] as JsonObject ?? [];
        var filter = policies["WebsiteFilter"] as JsonObject ?? [];
        var current = (filter["Block"] as JsonArray ?? []).Select(n => n?.ToString() ?? "").ToList();

        if (before.Any(p => !current.Contains(p))) restored.Add("Firefox policy");

        // Someone else's entries stay, and only the ones this agent added are swapped.
        var others = current.Where(p => !before.Contains(p)).ToList();
        var added = domains.Select(Pattern).Where(p => !others.Contains(p)).ToList();
        List<string> wanted = [.. others, .. added];

        if (!wanted.SequenceEqual(current))
        {
            // Noted first, so a crash halfway cannot leave a block nobody can lift.
            state.Added[path] = [.. before.Union(added)];
            file.Save(state);

            if (wanted.Count > 0) filter["Block"] = new JsonArray([.. wanted.Select(p => (JsonNode)p)]);
            else filter.Remove("Block");
            Place(policies, "WebsiteFilter", filter);
            Place(root, "policies", policies);

            if (root.Count == 0) File.Delete(path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                // Firefox runs as the user, so it must be able to read this.
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(path + ".tmp", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                File.Move(path + ".tmp", path, overwrite: true);
            }
        }
        state.Added[path] = added;
        file.Save(state);
        return null;
    }

    // Keeps a section only while it holds something.
    private static void Place(JsonObject parent, string name, JsonObject value)
    {
        if (value.Count == 0) parent.Remove(name);
        else if (value.Parent is null) parent[name] = value;
    }
}
