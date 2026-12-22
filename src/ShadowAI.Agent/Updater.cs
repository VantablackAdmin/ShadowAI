using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace ShadowAI.Agent;

/// <summary>
/// Replaces this agent with the build the hub offers. The new build has to pass its own test first, so a broken
/// one never takes over.
/// </summary>
public static class Updater
{
    private static readonly string Program = Environment.ProcessPath!;
    private static readonly string App = Path.GetDirectoryName(Program)!;
    // Inside the app folder, where only administrators can write.
    private static readonly string Staging = Path.Combine(App, "update");

    public static string Os => OperatingSystem.IsWindows() ? "windows" : "linux";

    /// <summary>The build this agent runs, by the hash of its program file.</summary>
    public static string Build { get; } = HashOf(Program);

    /// <summary>Returns once the new files are in place. Throws and changes nothing when the new build is no good.</summary>
    public static async Task InstallAsync(Stream package, string build, CancellationToken stop)
    {
        Clean();
        Directory.CreateDirectory(Staging);
        try
        {
            var zip = Path.Combine(Staging, "package.zip");
            await using (var target = File.Create(zip)) await package.CopyToAsync(target, stop);

            var names = new List<string>();
            using (var archive = ZipFile.OpenRead(zip))
                foreach (var entry in archive.Entries)
                {
                    if (entry.Name.Length == 0 || entry.Name != entry.FullName || entry.Name.Contains('\\'))
                        throw new InvalidDataException("The update holds an unexpected path.");
                    entry.ExtractToFile(Path.Combine(Staging, entry.Name));
                    names.Add(entry.Name);
                }

            var program = Path.Combine(Staging, Path.GetFileName(Program));
            if (!names.Contains(Path.GetFileName(Program)) || HashOf(program) != build)
                throw new InvalidDataException("The update does not match the build the hub offered.");
            if (!OperatingSystem.IsWindows())
                foreach (var name in names)
                    File.SetUnixFileMode(Path.Combine(Staging, name), (UnixFileMode)Convert.ToInt32("755", 8));

            await TestAsync(program, stop);
            Swap(names);
        }
        finally { if (Directory.Exists(Staging)) Directory.Delete(Staging, true); }
    }

    // A running program cannot be overwritten on Windows, but it can be renamed. The program itself goes last.
    private static void Swap(List<string> names)
    {
        var done = new List<string>();
        try
        {
            foreach (var name in names.OrderBy(n => n == Path.GetFileName(Program)))
            {
                var place = Path.Combine(App, name);
                if (File.Exists(place)) File.Move(place, place + ".old", overwrite: true);
                done.Add(place);
                File.Move(Path.Combine(Staging, name), place);
            }
        }
        catch
        {
            foreach (var place in done.Where(p => File.Exists(p + ".old"))) File.Move(place + ".old", place, overwrite: true);
            throw;
        }
    }

    private static async Task TestAsync(string program, CancellationToken stop)
    {
        using var test = Process.Start(new ProcessStartInfo(program, "--self-test") { UseShellExecute = false, RedirectStandardError = true })!;
        var error = test.StandardError.ReadToEndAsync(stop);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        try { await test.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            test.Kill(entireProcessTree: true);
            throw new InvalidDataException("The new build did not finish its test.");
        }
        if (test.ExitCode != 0)
            throw new InvalidDataException($"The new build failed its test. {(await error).Split('\n')[0].Trim()}");
    }

    /// <summary>What the new build runs before it takes over: can it start, read its files and reach the hub?</summary>
    public static async Task<int> SelfTestAsync(StateFile file)
    {
        try
        {
            using (var db = new SqliteConnection("Data Source=:memory:")) db.Open();
            var settings = file.ReadSettings() ?? throw new InvalidDataException("agent.json is missing.");
            using var http = Worker.Client(settings, TimeSpan.FromSeconds(30));
            using var request = Worker.Authorized(HttpMethod.Get, "api/agent/policy", file.Load());
            (await http.SendAsync(request)).EnsureSuccessStatusCode();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    /// <summary>Removes what the last update left behind.</summary>
    public static void Clean()
    {
        try
        {
            if (Directory.Exists(Staging)) Directory.Delete(Staging, true);
            foreach (var old in Directory.EnumerateFiles(App, "*.old")) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Still in use. The next start gets it.
    }

    private static string HashOf(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
