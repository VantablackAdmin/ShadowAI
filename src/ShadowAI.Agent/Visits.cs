using Microsoft.Data.Sqlite;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

public record Visit(string Tool, string Domain, string Browser, string User, DateTimeOffset Time);

/// <summary>
/// Finds visits to AI sites in browser history: ones the hub lists, and ones whose address looks like AI.
/// Everything else in the history is ignored and never leaves the device. Private windows keep no history, so they are not seen.
/// </summary>
public class Visits(string workFolder)
{
    /// <summary>Folder holds one folder per browser profile, and each of those holds the history file.</summary>
    private record Browser(string Name, string Folder, bool Firefox = false)
    {
        public string File => Firefox ? "places.sqlite" : "History";
    }

    private static readonly Browser[] Browsers = OperatingSystem.IsWindows()
        ?
        [
            new("Edge", @"AppData\Local\Microsoft\Edge\User Data"),
            new("Chrome", @"AppData\Local\Google\Chrome\User Data"),
            new("Brave", @"AppData\Local\BraveSoftware\Brave-Browser\User Data"),
            new("Firefox", @"AppData\Roaming\Mozilla\Firefox\Profiles", Firefox: true),
        ]
        :
        [
            new("Edge", ".config/microsoft-edge"),
            new("Chrome", ".config/google-chrome"),
            new("Chromium", ".config/chromium"),
            new("Chromium", "snap/chromium/common/chromium"),
            new("Brave", ".config/BraveSoftware/Brave-Browser"),
            new("Firefox", ".mozilla/firefox", Firefox: true),
            new("Firefox", ".config/mozilla/firefox", Firefox: true),
            new("Firefox", "snap/firefox/common/.mozilla/firefox", Firefox: true),
            new("Firefox", ".var/app/org.mozilla.firefox/.mozilla/firefox", Firefox: true),
        ];

    // visit_source lists visits that were synced from the user's other devices or imported. Leave those out.
    private const string ChromeQuery = """
        SELECT u.url, v.visit_time FROM visits v JOIN urls u ON u.id = v.url
        WHERE v.visit_time > $after AND v.id NOT IN (SELECT id FROM visit_source)
        ORDER BY v.visit_time
        """;

    // Firefox does not mark synced visits, so those cannot be told apart.
    private const string FirefoxQuery = """
        SELECT p.url, v.visit_date FROM moz_historyvisits v JOIN moz_places p ON p.id = v.place_id
        WHERE v.visit_date > $after
        ORDER BY v.visit_date
        """;

    private const long SizeLimit = 1L << 30;
    private readonly Dictionary<string, DateTime> _unchanged = [];

    /// <summary>Visits since the last call. "last" keeps the newest visit time read from each history file.</summary>
    public List<Visit> New(IEnumerable<Account> accounts, List<WatchedTool> tools, List<string>? notAi, Dictionary<string, long> last, DateTimeOffset since)
    {
        var found = new List<Visit>();
        foreach (var account in accounts)
            foreach (var browser in Browsers)
            {
                List<string> files;
                try
                {
                    var root = Path.Combine(account.Home, browser.Folder);
                    files = Directory.Exists(root) ? [.. Directory.EnumerateDirectories(root).Select(d => Path.Combine(d, browser.File))] : [];
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

                foreach (var file in files)
                {
                    try { found.AddRange(Read(file, browser, account.Name, tools, notAi, last, since)); }
                    // Copied in the middle of a write, locked, or not a real history. The next cycle tries again from
                    // the same point. One person's odd file must not stop the reports about everyone else.
                    catch (Exception) { }
                }
            }
        return found;
    }

    private List<Visit> Read(string path, Browser browser, string user, List<WatchedTool> tools, List<string>? notAi, Dictionary<string, long> last, DateTimeOffset since)
    {
        // The user controls this file and the agent runs with full rights, so take plain files of a sane size only.
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || info.Length is 0 or > SizeLimit) return [];
        // Firefox keeps recent changes in a second file next to it.
        var recent = new FileInfo(path + "-wal");
        var hasRecent = browser.Firefox && recent.Exists && recent.LinkTarget is null && recent.Length is > 0 and <= SizeLimit;
        var written = hasRecent && recent.LastWriteTimeUtc > info.LastWriteTimeUtc ? recent.LastWriteTimeUtc : info.LastWriteTimeUtc;
        if (_unchanged.TryGetValue(path, out var seen) && seen == written) return [];

        // The browser keeps its history open, so work on a copy.
        Directory.CreateDirectory(workFolder);
        var copy = Path.Combine(workFolder, "history.tmp");
        try
        {
            Copy(path, copy);
            if (hasRecent) Copy(recent.FullName, copy + "-wal");

            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = copy, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
            db.Open();
            // The user can put anything in this file, also a query that never ends.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            SQLitePCL.raw.sqlite3_progress_handler(db.Handle, 10_000, _ => clock.Elapsed > TimeSpan.FromSeconds(20) ? 1 : 0, null);
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema = OFF";
            command.ExecuteNonQuery();
            command.CommandText = browser.Firefox ? FirefoxQuery : ChromeQuery;
            var newest = last.GetValueOrDefault(path, browser.Firefox ? since.ToUnixTimeMilliseconds() * 1000 : ToChrome(since));
            command.Parameters.AddWithValue("$after", newest);

            var found = new List<Visit>();
            using (var row = command.ExecuteReader())
                while (row.Read())
                {
                    newest = row.GetInt64(1);
                    if ((Match(row.GetString(0), tools) ?? Guess(row.GetString(0), notAi)) is var (tool, domain))
                        found.Add(new(tool, domain, browser.Name, user, browser.Firefox ? DateTimeOffset.UnixEpoch.AddMicroseconds(newest) : FromChrome(newest)));
                }
            last[path] = newest;
            _unchanged[path] = written;
            return found;
        }
        finally
        {
            foreach (var end in new[] { "", "-wal", "-shm", "-journal" }) File.Delete(copy + end);
        }
    }

    private static void Copy(string source, string target)
    {
        using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var to = File.Create(target);
        from.CopyTo(to);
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

    /// <summary>A site on no list whose address looks like AI. It goes by its domain until an admin names it.</summary>
    public static (string Tool, string Domain)? Guess(string url, List<string>? notAi)
    {
        if (notAi is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        var host = uri.IdnHost.ToLowerInvariant();
        return AiGuess.Domain(host) is { } domain && !notAi.Any(n => host == n || host.EndsWith("." + n, StringComparison.Ordinal)) ? (domain, domain) : null;
    }

    // Chrome counts microseconds from 1601, which is also where Windows file time starts.
    public static long ToChrome(DateTimeOffset time) => time.ToFileTime() / 10;
    private static DateTimeOffset FromChrome(long time) => DateTimeOffset.FromFileTime(time * 10).ToUniversalTime();
}
