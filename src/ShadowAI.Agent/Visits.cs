using Microsoft.Data.Sqlite;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

public record Visit(string Tool, string Domain, string Browser, string User, DateTimeOffset Time);

/// <summary>
/// Finds visits to listed AI sites in browser history. Everything else in the history is ignored and never
/// leaves the device. Private windows keep no history, so they are not seen.
/// </summary>
public class Visits(string workFolder)
{
    private static readonly (string Browser, string Folder)[] Browsers = OperatingSystem.IsWindows()
        ?
        [
            ("Edge", @"AppData\Local\Microsoft\Edge\User Data"),
            ("Chrome", @"AppData\Local\Google\Chrome\User Data"),
            ("Brave", @"AppData\Local\BraveSoftware\Brave-Browser\User Data"),
        ]
        :
        [
            ("Edge", ".config/microsoft-edge"),
            ("Chrome", ".config/google-chrome"),
            ("Chromium", ".config/chromium"),
            ("Chromium", "snap/chromium/common/chromium"),
            ("Brave", ".config/BraveSoftware/Brave-Browser"),
        ];

    private const long SizeLimit = 1L << 30;
    private readonly Dictionary<string, DateTime> _unchanged = [];

    /// <summary>Visits since the last call. "last" keeps the newest visit time read from each history file.</summary>
    public List<Visit> New(IEnumerable<Account> accounts, List<WatchedTool> tools, Dictionary<string, long> last, DateTimeOffset since)
    {
        var found = new List<Visit>();
        foreach (var account in accounts)
            foreach (var (browser, folder) in Browsers)
            {
                var root = Path.Combine(account.Home, folder);
                if (!Directory.Exists(root)) continue;
                // One folder per browser profile: Default, Profile 1 and so on.
                foreach (var file in Directory.EnumerateDirectories(root).Select(d => Path.Combine(d, "History")))
                {
                    try { found.AddRange(Read(file, browser, account.Name, tools, last, since)); }
                    // Copied in the middle of a write, or locked. The next cycle tries again from the same point.
                    catch (Exception e) when (e is IOException or SqliteException or UnauthorizedAccessException) { }
                }
            }
        return found;
    }

    /// <summary>Reads every history file again next time, changed or not.</summary>
    public void Forget() => _unchanged.Clear();

    private List<Visit> Read(string path, string browser, string user, List<WatchedTool> tools, Dictionary<string, long> last, DateTimeOffset since)
    {
        // The user controls this file and the agent runs with full rights, so take plain files of a sane size only.
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || info.Length is 0 or > SizeLimit) return [];
        var written = info.LastWriteTimeUtc;
        if (_unchanged.TryGetValue(path, out var seen) && seen == written) return [];

        // The browser keeps its history open, so read a copy.
        Directory.CreateDirectory(workFolder);
        var copy = Path.Combine(workFolder, "history.tmp");
        try
        {
            using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var to = File.Create(copy))
                from.CopyTo(to);

            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = copy, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema = OFF";
            command.ExecuteNonQuery();
            // visit_source lists visits that were synced from the user's other devices or imported. Leave those out.
            command.CommandText = """
                SELECT u.url, v.visit_time FROM visits v JOIN urls u ON u.id = v.url
                WHERE v.visit_time > $after AND v.id NOT IN (SELECT id FROM visit_source)
                ORDER BY v.visit_time
                """;
            var newest = last.GetValueOrDefault(path, ToChrome(since));
            command.Parameters.AddWithValue("$after", newest);

            var found = new List<Visit>();
            using (var row = command.ExecuteReader())
                while (row.Read())
                {
                    newest = row.GetInt64(1);
                    if (Match(row.GetString(0), tools) is var (tool, domain))
                        found.Add(new(tool, domain, browser, user, FromChrome(newest)));
                }
            last[path] = newest;
            _unchanged[path] = written;
            return found;
        }
        finally { File.Delete(copy); }
    }

    /// <summary>The listed tool and domain a URL belongs to. Subdomains count, and the longest listed domain wins.</summary>
    public static (string Tool, string Domain)? Match(string url, List<WatchedTool> tools)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        var host = uri.IdnHost.ToLowerInvariant();
        return tools.SelectMany(t => t.Domains, (t, d) => ((string, string)?)(t.Name, d))
            .Where(x => host == x!.Value.Item2 || host.EndsWith("." + x.Value.Item2, StringComparison.Ordinal))
            .MaxBy(x => x!.Value.Item2.Length);
    }

    // Chrome counts microseconds from 1601, which is also where Windows file time starts.
    public static long ToChrome(DateTimeOffset time) => time.ToFileTime() / 10;
    private static DateTimeOffset FromChrome(long time) => DateTimeOffset.FromFileTime(time * 10).ToUniversalTime();
}
