using ShadowAI.Hub.Models;
using ShadowAI.Shared;

namespace ShadowAI.Hub.Data;

/// <summary>A tool or site an admin set aside. It is not reported or added again.</summary>
public record Ignored(string Name, List<string> Domains);

public class ToolStore(string directory)
{
    // Found tools stop here, so one bad device cannot fill the list.
    private const int FoundLimit = 500;
    private readonly JsonFile<List<Ignored>> _ignored = new(Path.Combine(directory, "ignored.json"));
    private readonly JsonFile<List<AiTool>> _file = new(Path.Combine(directory, "tools.json"));
    // Two browser tabs can save at once, so reads and writes take turns.
    private readonly Lock _gate = new();

    public List<AiTool> All()
    {
        lock (_gate)
            return (_file.Read() ?? []).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public AiTool? Find(long id) => All().FirstOrDefault(t => t.Id == id);

    /// <summary>Adds or updates a tool. Returns what is wrong, or null when it saved.</summary>
    public string? Save(AiTool tool)
    {
        var name = tool.Name.Trim();
        if (name.Length == 0) return "Enter a name.";
        if (!Categories.All.Contains(tool.Category)) return "Pick a category from the list.";
        if (!Enum.IsDefined(tool.Status)) return "Pick a status from the list.";

        var domains = new List<string>();
        foreach (var raw in tool.Domains.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            var domain = Domain.Normalize(raw);
            if (domain is null) return $"'{raw.Trim()}' is not a domain.";
            if (!domains.Contains(domain)) domains.Add(domain);
        }
        if (tool.Signatures.FirstOrDefault(s => s.Contains('/') || s.Contains('\\')) is { } path)
            return $"'{path.Trim()}' is a path. Enter only the app's process name, such as claude.exe.";
        var signatures = tool.Signatures.Select(s => s.Trim()).Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        lock (_gate)
        {
            var tools = _file.Read() ?? [];
            var others = tools.Where(t => t.Id != tool.Id).ToList();
            if (tool.Id != 0 && others.Count == tools.Count) return "That tool no longer exists.";
            if (others.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return $"'{name}' is already on the list.";

            // One domain belongs to one tool, so a log line can only match one.
            foreach (var domain in domains)
                if (others.FirstOrDefault(t => t.Domains.Contains(domain)) is { } owner)
                    return $"{domain} already belongs to {owner.Name}.";

            var id = tool.Id != 0 ? tool.Id : tools.Select(t => t.Id).DefaultIfEmpty().Max() + 1;
            others.Add(new AiTool
            {
                Id = id, Name = name, Category = tool.Category, Status = tool.Status,
                Domains = domains, Signatures = signatures,
                Found = tools.FirstOrDefault(t => t.Id == tool.Id)?.Found ?? tool.Found,
            });
            _file.Write(others);
            // Adding something by hand means it should be watched after all.
            WatchAgain(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || i.Domains.Intersect(domains).Any());
            tool.Id = id;
            return null;
        }
    }

    /// <summary>Returns the tool, or null when it is gone or already has that status.</summary>
    public AiTool? SetStatus(long id, ToolStatus status)
    {
        lock (_gate)
        {
            var tools = _file.Read() ?? [];
            if (tools.FirstOrDefault(t => t.Id == id) is not { } tool || tool.Status == status) return null;
            tool.Status = status;
            _file.Write(tools);
            return tool;
        }
    }

    /// <summary>Removes a tool and sets it aside, or the agents would find it again at the next visit.</summary>
    public void Delete(long id)
    {
        lock (_gate)
        {
            var tools = _file.Read() ?? [];
            if (tools.FirstOrDefault(t => t.Id == id) is not { } tool) return;
            tools.Remove(tool);
            _file.Write(tools);
            _ignored.Write([.. _ignored.Read() ?? [], new(tool.Name, tool.Domains)]);
        }
    }

    public List<Ignored> AllIgnored()
    {
        lock (_gate) return (_ignored.Read() ?? []).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void WatchAgain(Func<Ignored, bool> which)
    {
        lock (_gate)
        {
            var ignored = _ignored.Read() ?? [];
            if (ignored.RemoveAll(i => which(i)) > 0) _ignored.Write(ignored);
        }
    }

    /// <summary>
    /// What to look for: the list, then catalog tools that are not on it. Domains someone moved to another tool or
    /// set aside are left out.
    /// </summary>
    public List<WatchedTool> Watched()
    {
        var tools = All();
        var ignored = AllIgnored();
        var taken = tools.SelectMany(t => t.Domains).Concat(ignored.SelectMany(i => i.Domains)).ToHashSet();
        var names = tools.Select(t => t.Name).Concat(ignored.Select(i => i.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // An app name can be on the list under another tool too.
        var apps = tools.SelectMany(t => t.Signatures).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. tools.Select(t =>
            {
                // The catalog fills in app and package names. A tool someone renamed still shares a site with its entry.
                var known = Catalog.All.FirstOrDefault(c => c.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase) || c.Domains.Intersect(t.Domains).Any());
                return new WatchedTool(t.Name, [.. t.Signatures, .. (known?.Processes ?? []).Where(p => !apps.Contains(p))], t.Domains, known?.Packages);
            }),
            .. Catalog.All.Where(c => !names.Contains(c.Name))
                .Select(c => new WatchedTool(c.Name, 
                    // With its site on another tool, its apps and packages are already watched there.
                    c.Domains.Any(taken.Contains) ? [] : [.. c.Processes.Where(p => !apps.Contains(p))],
                    [.. c.Domains.Where(d => !taken.Contains(d))],
                    c.Domains.Any(taken.Contains) ? [] : c.Packages))
                .Where(w => w.Processes.Count + w.Domains.Count + w.Packages!.Count > 0),
        ];
    }

    /// <summary>
    /// Puts a tool an agent reported on the list, in Needs review. Returns false when the report should be dropped.
    /// Only catalog names and addresses that look like AI are taken, whatever a device sends.
    /// </summary>
    public bool Discover(string name)
    {
        var tools = All();
        if (tools.Any(t => t.Name == name)) return true;
        var ignored = AllIgnored();
        if (ignored.Any(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || i.Domains.Contains(name))) return false;
        if (tools.Count(t => t.Found != Found.None) >= FoundLimit) return false;

        if (Watched().FirstOrDefault(w => w.Name == name) is { } known)
            return Save(new AiTool
            {
                Name = name, Category = Catalog.All.First(c => c.Name == name).Category,
                Domains = known.Domains, Signatures = known.Processes, Found = Found.Known,
            }) is null;
        return Domain.Normalize(name) == name && AiGuess.Domain(name) == name
            && Save(new AiTool { Name = name, Category = "Other", Domains = [name], Found = Found.Guess }) is null;
    }

    /// <summary>Matches a host or any subdomain of a listed domain. The longest listed domain wins.</summary>
    public static AiTool? Match(IEnumerable<AiTool> tools, string host)
    {
        var name = Domain.Normalize(host);
        if (name is null) return null;

        return tools.SelectMany(t => t.Domains, (tool, domain) => (tool, domain))
            .Where(x => name == x.domain || name.EndsWith("." + x.domain, StringComparison.Ordinal))
            .OrderByDescending(x => x.domain.Length)
            .Select(x => x.tool)
            .FirstOrDefault();
    }

    /// <summary>Fills an empty list with common tools, all set to Review.</summary>
    public void Seed()
    {
        // Only on first run. An admin who empties the list keeps it empty.
        if (_file.Read() is not null) return;

        (string Name, string Category, string[] Domains, string[] Signatures)[] starter =
        [
            ("ChatGPT", "Chat", ["chatgpt.com", "chat.openai.com"], []),
            ("Claude", "Chat", ["claude.ai"], []),
            ("Claude Code", "Coding assistant", ["api.anthropic.com"], ["claude"]),
            ("Gemini", "Chat", ["gemini.google.com"], []),
            ("Microsoft Copilot", "Chat", ["copilot.microsoft.com"], []),
            ("Perplexity", "Chat", ["perplexity.ai"], []),
            ("GitHub Copilot", "Coding assistant", ["githubcopilot.com"], []),
            ("OpenAI API", "API", ["api.openai.com"], []),
            ("Ollama", "Local model", ["ollama.com"], ["ollama"]),
        ];

        foreach (var (name, category, domains, signatures) in starter)
            Save(new AiTool { Name = name, Category = category, Domains = [.. domains], Signatures = [.. signatures] });
    }
}
