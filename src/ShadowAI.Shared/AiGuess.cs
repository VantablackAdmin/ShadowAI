namespace ShadowAI.Shared;

/// <summary>Spots sites that look like AI from their address alone, for tools too new for any list.</summary>
public static class AiGuess
{
    /// <summary>The domain to list the site under, or null when nothing in the address points to AI.</summary>
    public static string? Domain(string host)
    {
        host = host.ToLowerInvariant().TrimEnd('.');
        if (host.StartsWith("www.")) host = host[4..];
        var labels = host.Split('.');
        if (labels.Length < 2) return null;

        // Everything under one .ai name is one site. A few, such as com.ai, work like co.uk and need one more part.
        if (labels[^1] == "ai")
        {
            var parts = labels[^2] is "com" or "net" or "org" or "off" ? 3 : 2;
            return labels.Length < parts ? null : string.Join('.', labels[^parts..]);
        }

        var words = labels[..^1].SelectMany(l => l.Split('-'));
        return words.Any(w => w is "ai" or "llm" or "genai" || w.Contains("gpt") || w.Contains("chatbot") || w.Contains("copilot")) ? host : null;
    }
}
