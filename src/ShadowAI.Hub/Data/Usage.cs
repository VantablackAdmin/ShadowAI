using ShadowAI.Shared;

namespace ShadowAI.Hub.Data;

/// <summary>Who used a tool in the last 30 days, in one line.</summary>
public static class Usage
{
    public static Dictionary<string, (string Text, int People)> ByTool(IEnumerable<StoredEvent> events) =>
        events.Where(e => e.Tool != AgentEvents.PutBack && e.Time > DateTimeOffset.UtcNow.AddDays(-30))
            .GroupBy(e => e.Tool)
            .ToDictionary(g => g.Key, g =>
            {
                var people = g.Select(e => e.User).Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var who = people.Count switch { 0 => "Seen", 1 => $"Used by {people[0]}", 2 => $"Used by {people[0]} and {people[1]}", _ => $"Used by {people.Count} people" };
                return ($"{who}, last {When(g.Max(e => e.Time))}", people.Count);
            });

    public static string When(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        var clock = local.ToString("h:mm tt");
        if (local.Date == DateTime.Today) return $"today at {clock}";
        return local.Date == DateTime.Today.AddDays(-1) ? $"yesterday at {clock}" : $"{local:MMM d} at {clock}";
    }
}
