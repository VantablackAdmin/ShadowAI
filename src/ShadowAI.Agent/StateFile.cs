using System.Text.Json;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

/// <summary>Written by the hub into the download.</summary>
public record Settings(string HubUrl, string CertificateHash, string EnrollmentToken);

/// <summary>What this machine remembers between restarts.</summary>
public class State
{
    public string DeviceId { get; set; } = "";
    public string DeviceKey { get; set; } = "";
    /// <summary>Browser blocklist entries this agent added, so it only ever removes its own.</summary>
    public Dictionary<string, List<string>> Added { get; set; } = [];
    /// <summary>Domains this agent blocks in the hosts file.</summary>
    public List<string> Hosts { get; set; } = [];
    /// <summary>Reports the hub has not taken yet, such as from a laptop away from the network.</summary>
    public List<AgentEvent> Pending { get; set; } = [];
    /// <summary>Kept so the blocks are still guarded while the hub cannot be reached.</summary>
    public Policy? LastPolicy { get; set; }
    /// <summary>When this device joined. Browser history from before that is never read.</summary>
    public DateTimeOffset Joined { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>The newest visit already read from each browser history file.</summary>
    public Dictionary<string, long> LastVisit { get; set; } = [];
}

public class StateFile(string directory)
{
    public string Folder => directory;

    public Settings? ReadSettings() => Read<Settings>("agent.json");
    public State Load() => Read<State>("state.json") ?? new State();

    public void Save(State state)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "state.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(state));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private T? Read<T>(string name) where T : class
    {
        var path = Path.Combine(directory, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
    }
}
