using System.Diagnostics;
using System.Runtime.InteropServices;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

public static class Processes
{
    /// <summary>Watched tools that are running now, with the signed in user who runs each.</summary>
    public static IEnumerable<(string Tool, bool Blocked, string Path, string User)> Running(IEnumerable<WatchedTool> watched)
    {
        var found = new HashSet<(string, bool, string, string)>();
        foreach (var tool in watched)
            foreach (var name in tool.Processes)
                foreach (var process in Process.GetProcessesByName(ProcessName(name)))
                    using (process)
                        found.Add((tool.Name, tool.Blocked, PathOf(process) ?? name, UserOf(process)));
        return found;
    }

    /// <summary>"claude.exe" and "claude" both mean claude. Other dots, as in python3.12, are part of the name.</summary>
    public static string ProcessName(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    // The path tells apart apps that share a name, such as Claude Code and the Claude desktop app.
    private static string? PathOf(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static string UserOf(Process process)
    {
        if (!OperatingSystem.IsWindows()) return LinuxUser(process.Id);
        try
        {
            // 5 asks Windows for the user name of the session.
            if (!WTSQuerySessionInformation(IntPtr.Zero, process.SessionId, 5, out var buffer, out _)) return "";
            try { return Marshal.PtrToStringUni(buffer) ?? ""; }
            finally { WTSFreeMemory(buffer); }
        }
        catch (InvalidOperationException) { return ""; } // It exited while we looked.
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
