using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ShadowAI.Hub.Data;
using ShadowAI.Hub.Models;
using ShadowAI.Shared;

namespace ShadowAI.Hub;

/// <summary>Settings and files for agent connections.</summary>
public class AgentAccess
{
    public AgentAccess(IConfiguration config, string contentRoot, string dataDirectory)
    {
        Port = config.GetValue("AgentPort", 0);
        Host = config["AgentHost"] is { Length: > 0 } host ? host : Environment.MachineName;
        BuildDirectory = config["AgentDirectory"] is { Length: > 0 } dir
            ? dir : Path.GetFullPath(Path.Combine(contentRoot, "..", "..", "agent-build"));
        LinuxBuildDirectory = BuildDirectory.TrimEnd('/', '\\') + "-linux";
        _updates = Path.Combine(dataDirectory, "updates");
        if (Port > 0) Certificate = LoadOrCreate(Path.Combine(dataDirectory, "hub-cert.pfx"), Host);
    }

    /// <summary>0 means agents cannot connect.</summary>
    public int Port { get; }
    public string Host { get; }
    public string BuildDirectory { get; }
    public X509Certificate2? Certificate { get; }

    public string LinuxBuildDirectory { get; }

    public bool Built => File.Exists(Path.Combine(BuildDirectory, "ShadowAI.Agent.exe"));
    public bool LinuxBuilt => File.Exists(Path.Combine(LinuxBuildDirectory, "ShadowAI.Agent"));

    private readonly Dictionary<string, (DateTime Written, string Hash)> _hashes = [];
    private readonly Lock _gate = new();
    private readonly string _updates;

    /// <summary>The build this hub can hand out for a system, by the hash of the program file. Null when there is none.</summary>
    public string? BuildFor(string? os)
    {
        var path = os switch
        {
            "windows" => Path.Combine(BuildDirectory, "ShadowAI.Agent.exe"),
            "linux" => Path.Combine(LinuxBuildDirectory, "ShadowAI.Agent"),
            _ => null,
        };
        if (path is null || !File.Exists(path)) return null;
        lock (_gate)
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (_hashes.TryGetValue(path, out var known) && known.Written == written) return known.Hash;
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            _hashes[path] = (written, hash);
            return hash;
        }
    }

    public bool CanUpdate(Device device) => device.Build is not null && BuildFor(device.Os) is { } build && build != device.Build;

    /// <summary>A zip of the current build without settings or tokens. Made once and kept, since many devices ask for it.</summary>
    public string? UpdateFile(string? os)
    {
        if (BuildFor(os) is not { } build) return null;
        lock (_gate)
        {
            var path = Path.Combine(_updates, $"{os}-{build}.zip");
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(_updates);
            foreach (var old in Directory.EnumerateFiles(_updates, os + "-*")) File.Delete(old);
            using (var zip = ZipFile.Open(path + ".tmp", ZipArchiveMode.Create))
                foreach (var file in BuildFiles(os == "linux").Where(f => !Path.GetFileName(f).StartsWith("install.")))
                    zip.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.Fastest);
            File.Move(path + ".tmp", path);
            return path;
        }
    }

    private IEnumerable<string> BuildFiles(bool linux) =>
        Directory.EnumerateFiles(linux ? LinuxBuildDirectory : BuildDirectory)
            .Where(f => !f.EndsWith(".pdb") && !f.EndsWith(".dbg") && Path.GetFileName(f) != "agent.json");

    /// <summary>The built agent, its install scripts, and the settings that point it at this hub.</summary>
    public byte[] Package(string token, bool linux)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in BuildFiles(linux))
                zip.CreateEntryFromFile(file, Path.GetFileName(file));

            using var writer = new StreamWriter(zip.CreateEntry("agent.json").Open());
            writer.Write(JsonSerializer.Serialize(new
            {
                HubUrl = $"https://{Host}:{Port}",
                CertificateHash = Certificate!.GetCertHashString(HashAlgorithmName.SHA256),
                EnrollmentToken = token,
            }));
        }
        return buffer.ToArray();
    }

    public static Policy PolicyFor(List<AiTool> tools, List<HubUser> users, List<WatchedTool>? watched = null)
    {
        List<string> Domains(Func<AiTool, bool> blocked) => tools.Where(blocked).SelectMany(t => t.Domains).Order().ToList();

        var everyone = Domains(t => t.Status == ToolStatus.Blocked);
        var perUser = users.ToDictionary(u => u.Name, u => Domains(u.Blocks));
        // One person, or people with the same rules: their list can be the list for the whole device. That works on
        // Linux too, and in every browser.
        if (perUser.Count > 0 && perUser.Values.All(list => list.SequenceEqual(perUser.Values.First()))) everyone = perUser.Values.First();
        return new(everyone,
            watched ?? tools.Select(t => new WatchedTool(t.Name, t.Signatures, t.Domains)).ToList(),
            // Lists per user only where someone differs. One list for the device is the stronger block.
            perUser.Values.All(list => list.SequenceEqual(everyone)) ? null : perUser);
    }

    // Self-signed. Agents accept only this certificate, by its hash, so no certificate authority is needed.
    private static X509Certificate2 LoadOrCreate(string path, string host)
    {
        if (!File.Exists(path))
        {
            using var key = RSA.Create(3072);
            var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(host);
            request.CertificateExtensions.Add(names.Build());
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, null);
    }
}
