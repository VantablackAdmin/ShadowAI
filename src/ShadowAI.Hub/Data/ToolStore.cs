using ShadowAI.Hub.Models;

namespace ShadowAI.Hub.Data;

public class ToolStore(string directory)
{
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
            });
            _file.Write(others);
            tool.Id = id;
            return null;
        }
    }

    public void SetStatus(long id, ToolStatus status)
    {
        lock (_gate)
        {
            var tools = _file.Read() ?? [];
            if (tools.FirstOrDefault(t => t.Id == id) is not { } tool) return;
            tool.Status = status;
            _file.Write(tools);
        }
    }

    public void Delete(long id)
    {
        lock (_gate)
        {
            var tools = _file.Read() ?? [];
            if (tools.RemoveAll(t => t.Id == id) > 0) _file.Write(tools);
        }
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
