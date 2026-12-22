namespace ShadowAI.Hub.Models;

public static class Domain
{
    /// <summary>Accepts "https://Chat.Example.com/path" or "example.com." and returns a bare host, or null.</summary>
    public static string? Normalize(string? input)
    {
        var text = input?.Trim().ToLowerInvariant() ?? "";
        if (text.Contains("://"))
            text = Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri.Host : "";
        text = text.Split('/')[0].TrimEnd('.');

        // A single label such as "com" would match half the internet.
        return text.Contains('.') && Uri.CheckHostName(text) == UriHostNameType.Dns ? text : null;
    }
}
