namespace ShadowAI.Hub.Models;

// Review is first so a new tool is never approved by accident.
public enum ToolStatus { Review, Approved, Blocked }

public static class StatusText
{
    public static string Label(this ToolStatus status) => status == ToolStatus.Review ? "Needs review" : status.ToString();
    /// <summary>What the button that sets it says.</summary>
    public static string Verb(this ToolStatus status) => status switch { ToolStatus.Approved => "Approve", ToolStatus.Blocked => "Block", _ => "Review again" };
}

public static class Categories
{
    public static readonly string[] All = ["Chat", "Coding assistant", "Image generation", "Video and audio", "Writing", "Meeting notes", "API", "Local model", "Other"];
}

/// <summary>Known came from the catalog, Guess only looks like AI, and None was added by hand.</summary>
public enum Found { None, Known, Guess }

public class AiTool
{
    /// <summary>How it got on the list, when an agent found it.</summary>
    public Found Found { get; set; }
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "Chat";
    public ToolStatus Status { get; set; } = ToolStatus.Review;
    public List<string> Domains { get; set; } = [];
    /// <summary>Process names the agent looks for.</summary>
    public List<string> Signatures { get; set; } = [];
}
