using System.Text;

namespace ShadowAI.Hub.Data;

/// <summary>Everything the agents reported about one person. An empty name holds reports about a device itself.</summary>
public record Cluster(string Person, List<StoredEvent> Events)
{
    public string Title => Person.Length > 0 ? Person : "Device reports";
    public List<string> Tools => [.. Events.GroupBy(e => e.Tool).OrderByDescending(g => g.Count()).Select(g => g.Key)];
    public List<string> Devices => [.. Events.Select(e => e.Device).Distinct().Order()];

    /// <summary>One cluster per person, most recent first. A new person gets one with their first report.</summary>
    public static List<Cluster> From(IEnumerable<StoredEvent> newestFirst) =>
        [.. newestFirst.GroupBy(e => e.User, StringComparer.OrdinalIgnoreCase).Select(g => new Cluster(g.Key, [.. g])).OrderBy(c => c.Person.Length == 0)];
}

public static class Export
{
    public static byte[] Csv(IEnumerable<StoredEvent> events)
    {
        var text = new StringBuilder("Time,Person,Device,Tool,Blocked at the time,Details\r\n");
        foreach (var e in events)
            text.AppendJoin(',', new[]
                { e.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"), e.User, e.Device, e.Tool, e.Blocked ? "Yes" : "No", e.Details }.Select(Cell)).Append("\r\n");
        // The mark at the start tells Excel the file is UTF-8.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    // Names and paths come from the devices. Excel runs a cell that starts like a formula, so a quote mark goes first.
    private static string Cell(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return value.AsSpan().ContainsAny(",\"\r\n") ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    public static string FileName(string? person)
    {
        var name = person is null ? "everyone" : person.Length == 0 ? "devices" : person;
        var safe = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-'));
        return $"shadowai-{safe}-{DateTime.Now:yyyy-MM-dd}.csv";
    }

    /// <summary>Both days count, in the hub's own time zone.</summary>
    public static IEnumerable<StoredEvent> Between(IEnumerable<StoredEvent> events, DateOnly? from, DateOnly? to) =>
        events.Where(e => DateOnly.FromDateTime(e.Time.ToLocalTime().Date) is var day && (from is null || day >= from) && (to is null || day <= to));
}
