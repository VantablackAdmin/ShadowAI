namespace ShadowAI.Hub.Models;

// Review is first so a new tool is never approved by accident.
public enum ToolStatus { Review, Approved, Blocked }

public static class Categories
{
    public static readonly string[] All = ["Chat", "Coding assistant", "Image generation", "API", "Local model", "Other"];
}

public class AiTool
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "Chat";
    public ToolStatus Status { get; set; } = ToolStatus.Review;
    public List<string> Domains { get; set; } = [];
    /// <summary>Process names or app paths the endpoint agent will look for.</summary>
    public List<string> Signatures { get; set; } = [];
}
