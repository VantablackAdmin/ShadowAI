using System.Text.Json;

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
}

public class StateFile(string directory)
{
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
