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

    /// <summary>The built agent, its install scripts, and the settings that point it at this hub.</summary>
    public byte[] Package(string token, bool linux)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in Directory.EnumerateFiles(linux ? LinuxBuildDirectory : BuildDirectory))
                if (!file.EndsWith(".pdb") && !file.EndsWith(".dbg") && Path.GetFileName(file) != "agent.json")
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

    public static Policy PolicyFor(List<AiTool> tools, List<HubUser> users)
    {
        List<string> Domains(Func<AiTool, bool> blocked) => tools.Where(blocked).SelectMany(t => t.Domains).Order().ToList();

        var everyone = Domains(t => t.Status == ToolStatus.Blocked);
        var perUser = users.ToDictionary(u => u.Name, u => Domains(u.Blocks));
        return new(everyone,
            tools.Select(t => new WatchedTool(t.Name, t.Signatures, t.Domains)).ToList(),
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
