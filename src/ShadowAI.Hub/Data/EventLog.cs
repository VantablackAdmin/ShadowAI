using System.Text.Json;

namespace ShadowAI.Hub.Data;

/// <summary>
/// Every report from the agents, one JSON line each. New lines are added at the end, so the file is never rewritten
/// while the hub runs. A copy stays in memory for the pages.
/// </summary>
public class EventLog
{
    // About a year for 25 people.
    private const int Limit = 100_000;
    private readonly string _path;
    private readonly List<StoredEvent> _events = [];
    private readonly Lock _gate = new();

    public EventLog(string directory)
    {
        _path = Path.Combine(directory, "events.jsonl");
        var read = 0;
        if (File.Exists(_path))
            foreach (var line in File.ReadLines(_path))
            {
                read++;
                // A crash can cut the last line short. The rest is still good.
                try { if (JsonSerializer.Deserialize<StoredEvent>(line) is { } e) _events.Add(e); }
                catch (JsonException) { }
            }

        // Hubs from before this file kept the last 5,000 in events.json.
        var old = Path.Combine(directory, "events.json");
        var moved = File.Exists(old);
        if (moved) _events.InsertRange(0, new JsonFile<List<StoredEvent>>(old).Read() ?? []);

        if (_events.Count > Limit) _events.RemoveRange(0, _events.Count - Limit);
        if (moved || _events.Count != read)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllLines(_path + ".tmp", _events.Select(e => JsonSerializer.Serialize(e)));
            File.Move(_path + ".tmp", _path, overwrite: true);
            if (moved) File.Move(old, old + ".moved", overwrite: true);
        }
    }

    public void Add(IReadOnlyCollection<StoredEvent> events)
    {
        if (events.Count == 0) return;
        lock (_gate)
        {
            File.AppendAllLines(_path, events.Select(e => JsonSerializer.Serialize(e)));
            _events.AddRange(events);
        }
    }

    /// <summary>Newest first.</summary>
    public List<StoredEvent> All()
    {
        lock (_gate) return _events.OrderByDescending(e => e.Time).ToList();
    }
}
