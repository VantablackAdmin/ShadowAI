using System.Runtime.InteropServices;

namespace ShadowAI.Agent;

/// <summary>
/// Finds the tool behind a process that is only Node, Python or the like. Only the script's own path or name is
/// used. The rest of the command line can hold prompts and passwords, so it is never kept or sent.
/// </summary>
public static class Launch
{
    // Options that are followed by a value, so the value is not taken for the script.
    private static readonly HashSet<string> TakesValue =
        ["-r", "--require", "--import", "--loader", "--experimental-loader", "-C", "--conditions", "--env-file", "-W", "-X", "--cwd", "--config"];

    /// <summary>True for node, python3.12, bun, deno and so on.</summary>
    public static bool IsRunner(string program)
    {
        var name = Processes.ProcessName(FileName(program)).ToLowerInvariant();
        return name is "node" or "nodejs" or "bun" or "deno" or "pythonw" || name.StartsWith("python") && name[6..].All(c => char.IsDigit(c) || c == '.');
    }

    /// <summary>The script or module a runner was started with, or null when there is none.</summary>
    public static string? Script(IReadOnlyList<string> arguments)
    {
        for (var i = 1; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument == "-m") return i + 1 < arguments.Count ? arguments[i + 1].Split('.')[0] : null;
            // Code given on the command line itself. There is no script.
            if (argument is "-c" or "-e" or "--eval" or "-p" or "--print" or "-") return null;
            if (TakesValue.Contains(argument)) i++;
            // "bun run x" and "deno run x"
            else if (!argument.StartsWith('-') && !(i == 1 && argument == "run")) return argument;
        }
        return null;
    }

    /// <summary>
    /// Does this path belong to one of the packages? Matches a package folder, as in node_modules/@openai/codex/ or
    /// site-packages/aider/, and a Python module started by name.
    /// </summary>
    public static bool InPackage(string path, IEnumerable<string> packages)
    {
        var slashed = path.Replace('\\', '/');
        return packages.Any(p => slashed == p
            || slashed.Contains($"/node_modules/{p}/", StringComparison.OrdinalIgnoreCase)
            || slashed.Contains($"/site-packages/{p}/", StringComparison.OrdinalIgnoreCase)
            || slashed.Contains($"/dist-packages/{p}/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The command a script stands for: "/usr/local/bin/aider" and "C:\x\aider.py" are both aider.</summary>
    public static string Command(string script)
    {
        var name = FileName(script);
        foreach (var end in new[] { ".js", ".mjs", ".cjs", ".py", ".pyw", ".exe" })
            if (name.EndsWith(end, StringComparison.OrdinalIgnoreCase)) return name[..^end.Length];
        return name;
    }

    // Works for both kinds of slash on either system.
    private static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    /// <summary>The command line of a running process. Empty when it is gone or closed to us.</summary>
    public static string[] Arguments(int id)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return File.ReadAllText($"/proc/{id}/cmdline").TrimEnd('\0').Split('\0');
            return WindowsArguments(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string[] WindowsArguments(int id)
    {
        var text = AskForCommandLine(id) ?? ReadCommandLine(id);
        if (string.IsNullOrWhiteSpace(text)) return [];
        var list = CommandLineToArgvW(text, out var count);
        if (list == IntPtr.Zero) return [];
        try { return [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * IntPtr.Size)) ?? "")]; }
        finally { LocalFree(list); }
    }

    // The direct way, in Windows 8.1 and later. It needs only the right to ask for basic facts.
    private static string? AskForCommandLine(int id)
    {
        var process = OpenProcess(0x1000, false, id);
        if (process == IntPtr.Zero) return null;
        var buffer = IntPtr.Zero;
        try
        {
            // 60 asks for the command line. The first call says how much room it needs.
            _ = NtQueryInformationProcess(process, 60, IntPtr.Zero, 0, out var size);
            if (size is <= 0 or > 1 << 20) return null;
            buffer = Marshal.AllocHGlobal(size);
            if (NtQueryInformationProcess(process, 60, buffer, size, out _) != 0) return null;
            // It answers with a length, then a pointer to the text.
            return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, IntPtr.Size), (ushort)Marshal.ReadInt16(buffer) / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(process);
        }
    }

    // The older way: every process keeps its command line in its own memory, at a fixed place on 64-bit Windows.
    private static string? ReadCommandLine(int id)
    {
        if (!Environment.Is64BitProcess) return null;
        // 0x0410 is the right to query it and to read its memory.
        var process = OpenProcess(0x0410, false, id);
        if (process == IntPtr.Zero) return null;
        try
        {
            var basic = new long[6];
            if (NtQueryBasicInformation(process, 0, basic, 48, out _) != 0) return null;
            if (Read(process, basic[1] + 0x20, 8) is not { } parameters) return null;
            if (Read(process, BitConverter.ToInt64(parameters) + 0x70, 16) is not { } line) return null;
            return Read(process, BitConverter.ToInt64(line, 8), BitConverter.ToUInt16(line)) is { } text
                ? System.Text.Encoding.Unicode.GetString(text) : null;
        }
        finally { CloseHandle(process); }
    }

    private static byte[]? Read(IntPtr process, long address, int size)
    {
        var bytes = new byte[size];
        return ReadProcessMemory(process, (IntPtr)address, bytes, size, out var read) && read == size ? bytes : null;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int what, IntPtr buffer, int size, out int needed);
    [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationProcess")] private static extern int NtQueryBasicInformation(IntPtr process, int what, [Out] long[] facts, int size, out int needed);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, [Out] byte[] bytes, IntPtr size, out IntPtr read);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CommandLineToArgvW(string line, out int count);
}
