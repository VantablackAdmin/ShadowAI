using System.Text;
using System.Text.Json;

namespace ShadowAI.Hub.Data;

/// <summary>Who did it, from which address, and what they did.</summary>
public record AuditEntry(DateTimeOffset Time, string Who, string From, string Action);

/// <summary>What people did in the hub, one JSON line each. Entries are only ever added.</summary>
public class AuditLog
{
    public const string FileName = "audit.jsonl";
    private readonly string _path;
    private readonly IHttpContextAccessor? _http;
    private readonly List<AuditEntry> _entries;
    private readonly Dictionary<string, DateTimeOffset> _viewed = [];
    private readonly Lock _gate = new();

    public AuditLog(string directory, IHttpContextAccessor? http = null)
    {
        _path = Path.Combine(directory, FileName);
        _http = http;
        _entries = Read(_path);
        // A line that a crash cut short would swallow the next one, so end it.
        if (File.Exists(_path) && File.ReadAllText(_path) is { Length: > 0 } text && !text.EndsWith('\n')) File.AppendAllText(_path, "\n");
    }

    /// <summary>Notes an action by the person who sent the current request. Name someone else for a failed sign in or a device.</summary>
    public void Add(string action, string? who = null)
    {
        var context = _http?.HttpContext;
        var entry = new AuditEntry(DateTimeOffset.UtcNow, who ?? context?.User.Identity?.Name ?? "admin",
            context?.Connection.RemoteIpAddress is { } ip ? System.Net.IPAddress.IsLoopback(ip) ? "this computer" : ip.MapToIPv4().ToString() : "",
            action.Length > 500 ? action[..500] : action);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, JsonSerializer.Serialize(entry) + "\n");
            _entries.Add(entry);
        }
    }

    /// <summary>For looking at something. Paging and filtering would fill the log, so each is noted once an hour.</summary>
    public void AddView(string action)
    {
        lock (_gate)
        {
            if (_viewed.TryGetValue(action, out var last) && DateTimeOffset.UtcNow - last < TimeSpan.FromHours(1)) return;
            _viewed[action] = DateTimeOffset.UtcNow;
        }
        Add(action);
    }

    /// <summary>Newest first.</summary>
    public List<AuditEntry> All()
    {
        lock (_gate) return _entries.AsEnumerable().Reverse().ToList();
    }

    private static List<AuditEntry> Read(string path)
    {
        var entries = new List<AuditEntry>();
        if (!File.Exists(path)) return entries;
        foreach (var line in File.ReadLines(path))
            try { if (JsonSerializer.Deserialize<AuditEntry>(line) is { } e) entries.Add(e); }
            catch (JsonException) { }
        return entries;
    }

    /// <summary>For a restore: keeps the entries of both files, so going back to an old backup does not erase what was done since.</summary>
    public static void Merge(string from, string into) =>
        File.WriteAllLines(into, Read(from).Concat(Read(into)).Distinct().OrderBy(e => e.Time).Select(e => JsonSerializer.Serialize(e)));

    public static byte[] Csv(IEnumerable<AuditEntry> entries)
    {
        var text = new StringBuilder("Time,Who,From,Action\r\n");
        foreach (var e in entries)
            text.AppendJoin(',', new[] { e.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"), e.Who, e.From, e.Action }.Select(Export.Cell)).Append("\r\n");
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }
}
