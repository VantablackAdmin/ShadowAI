namespace ShadowAI.Shared;

// What the agent and the hub say to each other. Both sides build from this file.

public record EnrollRequest(string Token, string MachineId, string Name);

public record EnrollResponse(string DeviceId, string DeviceKey);

/// <summary>Domains to block in the browser, and process names to watch for.</summary>
public record Policy(List<string> BlockedDomains, List<WatchedTool> Watched);

public record WatchedTool(string Name, bool Blocked, List<string> Processes);

public record AgentEvent(DateTimeOffset Time, string Tool, string User, string Details);

public static class AgentHeaders
{
    public const string DeviceId = "X-Device-Id";
    public const string DeviceKey = "X-Device-Key";
}
