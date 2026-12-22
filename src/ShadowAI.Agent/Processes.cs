using System.Diagnostics;
using System.Runtime.InteropServices;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

public static class Processes
{
    /// <summary>Watched tools that are running now, with the signed in user who runs each.</summary>
    public static IEnumerable<(string Tool, bool Blocked, string Process, string User)> Running(IEnumerable<WatchedTool> watched)
    {
        var found = new HashSet<(string, bool, string, string)>();
        foreach (var tool in watched)
            foreach (var name in tool.Processes)
                foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name)))
                    using (process)
                        found.Add((tool.Name, tool.Blocked, name, UserOf(process)));
        return found;
    }

    private static string UserOf(Process process)
    {
        if (!OperatingSystem.IsWindows()) return Environment.UserName;
        try
        {
            // 5 asks Windows for the user name of the session.
            if (!WTSQuerySessionInformation(IntPtr.Zero, process.SessionId, 5, out var buffer, out _)) return "";
            try { return Marshal.PtrToStringUni(buffer) ?? ""; }
            finally { WTSFreeMemory(buffer); }
        }
        catch (InvalidOperationException) { return ""; } // It exited while we looked.
    }

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
