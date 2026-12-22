namespace ShadowAI.Shared;

// What the agent and the hub say to each other. Both sides build from this file.

public record EnrollRequest(string Token, string MachineId, string Name);

public record EnrollResponse(string DeviceId, string DeviceKey);

/// <summary>Sent every cycle: who has an account on the device, and anything that stopped the policy from applying.</summary>
public record CheckIn(List<string> Users, string? Problem);

/// <summary>
/// BlockedDomains is the list for everyone. UserBlocks holds each user's full list, and is null
/// when nobody on the device has a rule of their own.
/// </summary>
public record Policy(List<string> BlockedDomains, List<WatchedTool> Watched, Dictionary<string, List<string>>? UserBlocks = null);

public record WatchedTool(string Name, List<string> Processes, List<string> Domains);

public record AgentEvent(DateTimeOffset Time, string Tool, string User, string Details);

public static class AgentEvents
{
    /// <summary>The tool name on a report that someone changed a block on the device and the agent put it back.</summary>
    public const string PutBack = "Block put back";
}

public static class AgentHeaders
{
    public const string DeviceId = "X-Device-Id";
    public const string DeviceKey = "X-Device-Key";
}
