using System.Diagnostics;
using System.Runtime.InteropServices;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

public static class Processes
{
    /// <summary>Watched tools that are running now, with the signed in user who runs each.</summary>
    public static IEnumerable<(string Tool, string Path, string User)> Running(IEnumerable<WatchedTool> watched)
    {
        // One name can belong to several tools, and the list is long, so look at each process once.
        var list = watched.ToList();
        var tools = list.SelectMany(t => t.Processes, (t, name) => (Name: ProcessName(name), Tool: t.Name))
            .ToLookup(x => x.Name, x => x.Tool, StringComparer.OrdinalIgnoreCase);
        var packaged = list.Where(t => t.Packages is { Count: > 0 }).ToList();
        var found = new HashSet<(string, string, string)>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                string name;
                try { name = ProcessName(process.ProcessName); }
                catch (InvalidOperationException) { continue; } // It exited while we looked.
                var path = ProgramOf(process) ?? name;

                // Node and Python run other people's programs, so the script says what this is.
                if (Launch.IsRunner(path) && Launch.Script(Launch.Arguments(process.Id)) is { } script)
                {
                    path = script;
                    name = Launch.Command(script);
                }
                var matches = tools[name].Concat(packaged.Where(t => Launch.InPackage(path, t.Packages!)).Select(t => t.Name)).Distinct().ToList();
                foreach (var tool in matches) found.Add((tool, path, UserOf(process)));
            }
        return found;
    }

    /// <summary>"claude.exe" and "claude" both mean claude. Other dots, as in python3.12, are part of the name.</summary>
    public static string ProcessName(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    // The path tells apart apps that share a name, such as Claude Code and the Claude desktop app.
    private static string? ProgramOf(Process process)
    {
        try { return OperatingSystem.IsWindows() ? process.MainModule?.FileName : new FileInfo($"/proc/{process.Id}/exe").LinkTarget; }
        // It exited, it is closed to us, or it belongs to the system itself.
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { return null; }
    }

    private static string UserOf(Process process)
    {
        if (!OperatingSystem.IsWindows()) return LinuxUser(process.Id);
        try
        {
            // DOMAIN\name, the same form the list of accounts uses.
            var name = Session(process.SessionId, 5);
            return name.Length == 0 ? "" : $@"{Session(process.SessionId, 7)}\{name}";
        }
        catch (InvalidOperationException) { return ""; } // It exited while we looked.
    }

    // 5 is the user name of a Windows session, 7 is its domain.
    private static string Session(int id, int what)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, id, what, out var buffer, out _)) return "";
        try { return Marshal.PtrToStringUni(buffer) ?? ""; }
        finally { WTSFreeMemory(buffer); }
    }

    // The agent runs as root, so ask the kernel who owns the process.
    private static string LinuxUser(int pid)
    {
        try
        {
            var uid = File.ReadLines($"/proc/{pid}/status").First(l => l.StartsWith("Uid:"))
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1];
            var account = File.ReadLines("/etc/passwd").Select(l => l.Split(':')).FirstOrDefault(f => f.Length > 2 && f[2] == uid);
            // Directory accounts are not in passwd, so fall back to the number.
            return account?[0] ?? $"uid {uid}";
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { return ""; } // It exited while we looked.
    }

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
