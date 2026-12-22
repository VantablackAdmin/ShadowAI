using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShadowAI.Hub.Data;

/// <summary>Reads and writes one JSON file in the data folder.</summary>
public class JsonFile<T>(string path) where T : class
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public T? Read() => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;

    // Write a temporary file first, so a crash cannot leave half a file behind.
    public void Write(T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
