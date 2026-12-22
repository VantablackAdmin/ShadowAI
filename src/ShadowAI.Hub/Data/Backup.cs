using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ShadowAI.Hub.Data;

/// <summary>
/// Copies of everything the hub knows, including the certificate its agents trust. Without that certificate every
/// agent has to be installed again.
/// </summary>
public class Backup(string data, string folder)
{
    public const int MinimumLength = 12;
    public const int Kept = 14;
    private const long SizeLimit = 300_000_000;
    private const int Rounds = 600_000;
    private static readonly byte[] Magic = "SHADOWAI1"u8.ToArray();
    private static readonly string[] Files =
        ["admin.json", AuditLog.FileName, "devices.json", "events.jsonl", "hub-cert.pfx", "ignored.json", "tokens.json", "tools.json", "users.json"];

    public string Folder => folder;
    /// <summary>Why the last automatic backup failed, if it did.</summary>
    public string? Problem { get; private set; }

    public DateTimeOffset? Latest => Automatic().FirstOrDefault() is { } newest ? File.GetLastWriteTimeUtc(newest) : null;

    private IEnumerable<string> Automatic() =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "shadowai-*.zip").OrderDescending() : [];

    /// <summary>Makes today's automatic backup if there is none, and drops the oldest ones.</summary>
    public void RunDaily()
    {
        try
        {
            var path = Path.Combine(folder, $"shadowai-{DateTime.Now:yyyy-MM-dd}.zip");
            if (File.Exists(path)) return;
            Directory.CreateDirectory(folder);
            using (var file = new FileStream(path + ".tmp", Private(FileMode.Create))) file.Write(Zip());
            File.Move(path + ".tmp", path);
            foreach (var old in Automatic().Skip(Kept).ToList()) File.Delete(old);
            Problem = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem = e.Message; }
    }

    // The files hold the hub's private key, so only this account may read them.
    private static FileStreamOptions Private(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }

    private byte[] Zip()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in Files.Where(n => File.Exists(Path.Combine(data, n))))
            {
                using var from = new FileStream(Path.Combine(data, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = zip.CreateEntry(name).Open();
                from.CopyTo(to);
            }
        return buffer.ToArray();
    }

    /// <summary>One encrypted file to keep somewhere else: AES-GCM with a key made from the passphrase.</summary>
    public byte[] Encrypted(string passphrase)
    {
        var plain = Zip();
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var secret = new byte[plain.Length];
        using var aes = new AesGcm(Key(passphrase, salt), 16);
        aes.Encrypt(nonce, plain, secret, tag, Magic);
        return [.. Magic, .. salt, .. nonce, .. tag, .. secret];
    }

    private static byte[] Key(string passphrase, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, Rounds, HashAlgorithmName.SHA256, 32);

    /// <summary>
    /// Checks a backup and sets it ready for the next start. Returns what is wrong with it, or null. The running hub
    /// is not touched, because it holds these files in memory.
    /// </summary>
    public string? PrepareRestore(byte[] file, string passphrase)
    {
        try
        {
            if (file.AsSpan().StartsWith(Magic))
            {
                var body = file.AsSpan(Magic.Length);
                var plain = new byte[body.Length - 44];
                using var aes = new AesGcm(Key(passphrase, body[..16].ToArray()), 16);
                aes.Decrypt(body[16..28], body[44..], body[28..44], plain, Magic);
                file = plain;
            }
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException or OverflowException)
        {
            return "Wrong passphrase, or the file is damaged.";
        }

        var staged = Path.Combine(data, "restore");
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file));
            if (zip.Entries.Any(e => !Files.Contains(e.FullName)) || zip.Entries.Sum(e => e.Length) > SizeLimit) return "This is not a ShadowAI backup.";
            if (zip.GetEntry("admin.json") is null || zip.GetEntry("tools.json") is null) return "This backup is not complete.";

            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            Directory.CreateDirectory(staged);
            foreach (var entry in zip.Entries)
            {
                using var content = entry.Open();
                using var buffer = new MemoryStream();
                content.CopyTo(buffer);
                var bytes = buffer.ToArray();
                if (entry.FullName.EndsWith(".json")) JsonDocument.Parse(bytes).Dispose();
                if (entry.FullName.EndsWith(".pfx")) X509CertificateLoader.LoadPkcs12(bytes, null).Dispose();
                using var target = new FileStream(Path.Combine(staged, entry.FullName), Private(FileMode.Create));
                target.Write(bytes);
            }
            // Written last, so a half finished copy is never used.
            File.WriteAllText(Path.Combine(staged, "ready"), "");
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or CryptographicException)
        {
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            return "The file is damaged, or it is not a ShadowAI backup.";
        }
    }

    /// <summary>At start, before anything is read: puts a prepared restore in place and keeps what was there.</summary>
    public static void ApplyRestore(string data)
    {
        var staged = Path.Combine(data, "restore");
        if (!File.Exists(Path.Combine(staged, "ready"))) return;
        var before = Path.Combine(data, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(before);
        foreach (var name in Files)
        {
            var place = Path.Combine(data, name);
            if (name == AuditLog.FileName)
            {
                if (File.Exists(Path.Combine(staged, name))) AuditLog.Merge(Path.Combine(staged, name), place);
                continue;
            }
            if (File.Exists(place)) File.Move(place, Path.Combine(before, name));
            if (File.Exists(Path.Combine(staged, name))) File.Move(Path.Combine(staged, name), place);
        }
        Directory.Delete(staged, true);
        // Ends every session, so people sign in with the password from the backup.
        if (Directory.Exists(Path.Combine(data, "keys"))) Directory.Delete(Path.Combine(data, "keys"), true);
    }
}

/// <summary>Runs the automatic backup once a day.</summary>
public class DailyBackup(Backup backup, ILogger<DailyBackup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            backup.RunDaily();
            if (backup.Problem is not null) log.LogError("The automatic backup failed: {Problem}", backup.Problem);
            await Task.Delay(TimeSpan.FromHours(1), stop);
        }
    }
}
