using System.Text.Json;
using ShadowAI.Shared;

namespace ShadowAI.Hub.Data;

public record CatalogEntry(string Name, string Category, List<string> Domains, List<string> Processes, List<string> Packages);

/// <summary>AI tools the hub knows about. One joins the tool list the first time someone uses it.</summary>
public static class Catalog
{
    public static readonly List<CatalogEntry> All = Load();

    private static List<CatalogEntry> Load()
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream("catalog.json")!;
        return JsonSerializer.Deserialize<List<CatalogEntry>>(stream, JsonSerializerOptions.Web)!;
    }
}
