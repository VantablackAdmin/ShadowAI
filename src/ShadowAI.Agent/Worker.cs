using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Win32;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

public class Worker(StateFile file, IConfiguration config, ILogger<Worker> log) : BackgroundService
{
    // The same app and user is reported once an hour, not every cycle.
    private readonly Dictionary<(string Tool, string Details, string User), DateTimeOffset> _reported = [];
    private readonly Visits _visits = new(file.Folder);
    private string? _problem;
    private string? _updateError;
    // Blocks put back but not reported yet.
    private readonly List<AgentEvent> _restored = [];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var settings = file.ReadSettings();
        if (settings is null)
        {
            log.LogError("agent.json is missing. Download the agent from the hub again.");
            return;
        }

        Updater.Clean();
        using var http = Client(settings, TimeSpan.FromSeconds(30));
        var wait = TimeSpan.FromSeconds(config.GetValue("IntervalSeconds", 60));
        while (!stop.IsCancellationRequested)
        {
            try { await CycleAsync(http, settings, stop); }
            // A hub that is off must not stop the agent. The last block list stays in place.
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                log.LogWarning("{Message}", e.Message);
                // Cutting the hub off must not be a way around the blocks, so keep guarding the last list.
                try { if (file.Load().LastPolicy is { } last) Enforce(last); }
                catch (Exception inner) { log.LogWarning("{Message}", inner.Message); }
            }
            await Task.Delay(wait, stop);
        }
    }

    private void Enforce(Policy policy)
    {
        var (problem, restored) = Blocklist.Apply(policy.BlockedDomains, policy.UserBlocks, file);
        if (problem is not null && problem != _problem) log.LogWarning("{Problem}", problem);
        _problem = problem;
        foreach (var what in restored)
        {
            log.LogWarning("{What} was changed on this device. The block was put back.", what);
            _restored.Add(new(DateTimeOffset.UtcNow, AgentEvents.PutBack, "", $"{what} was changed on this device, and the agent put the block back."));
        }
    }

    private async Task CycleAsync(HttpClient http, Settings settings, CancellationToken stop)
    {
        var state = file.Load();
        if (state.DeviceKey.Length == 0)
        {
            var reply = await http.PostAsJsonAsync("api/agent/enroll",
                new EnrollRequest(settings.EnrollmentToken, MachineId(), Environment.MachineName), stop);
            if (!reply.IsSuccessStatusCode)
            {
                log.LogError("The hub refused this device: {Reason}", await reply.Content.ReadAsStringAsync(stop));
                return;
            }
            var enrolled = (await reply.Content.ReadFromJsonAsync<EnrollResponse>(stop))!;
            state.DeviceId = enrolled.DeviceId;
            state.DeviceKey = enrolled.DeviceKey;
            file.Save(state);
        }

        var accounts = Accounts.All();
        using var request = Authorized(HttpMethod.Post, "api/agent/policy", state);
        request.Content = JsonContent.Create(new CheckIn([.. accounts.Select(a => a.Name)], _problem, Updater.Os, Updater.Build, _updateError));
        var response = await http.SendAsync(request, stop);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Removed on the hub: lift the blocks and stay quiet.
            Blocklist.Apply([], null, file);
            state = file.Load();
            state.LastPolicy = null;
            file.Save(state);
            log.LogError("This device was removed from the hub.");
            return;
        }
        response.EnsureSuccessStatusCode();
        _updateError = null; // Delivered.
        var policy = (await response.Content.ReadFromJsonAsync<Policy>(stop))!;
        // Something an admin set aside is watched again, so report it at once and not an hour after the last time.
        foreach (var name in (state.LastPolicy?.NotAi ?? []).Except(policy.NotAi ?? []))
            foreach (var key in _reported.Keys.Where(k => k.Tool == name).ToList()) _reported.Remove(key);
        state.LastPolicy = policy;
        file.Save(state);
        Enforce(policy);

        state = file.Load(); // Enforce keeps its own notes there.
        var now = DateTimeOffset.UtcNow;
        var running = Processes.Running(policy.Watched)
            .Select(p => new AgentEvent(now, p.Tool, p.User, $"Running: {p.Path}"));
        var visited = _visits.New(accounts, policy.Watched, policy.NotAi, state.LastVisit, state.Joined)
            .Select(v => new AgentEvent(v.Time, v.Tool, v.User, $"Visited {v.Domain} in {v.Browser}"));

        // One report an hour for the same thing, not one for every page.
        var events = new List<AgentEvent>();
        foreach (var e in running.Concat(visited))
        {
            if (_reported.TryGetValue((e.Tool, e.Details, e.User), out var last) && e.Time - last < TimeSpan.FromHours(1)) continue;
            _reported[(e.Tool, e.Details, e.User)] = e.Time;
            events.Add(e);
        }

        events.AddRange(_restored);

        if (events.Count > 0)
        {
            using var post = Authorized(HttpMethod.Post, "api/agent/events", state);
            post.Content = JsonContent.Create(events);
            try { (await http.SendAsync(post, stop)).EnsureSuccessStatusCode(); }
            catch
            {
                // Not delivered, so forget it was reported. LastVisit is not saved yet either.
                foreach (var e in events) _reported.Remove((e.Tool, e.Details, e.User));
                _visits.Forget();
                throw;
            }
            _restored.Clear();
        }
        file.Save(state);

        if (policy.UpdateTo is { } build && build != Updater.Build) await UpdateAsync(settings, build, state, stop);
    }

    private async Task UpdateAsync(Settings settings, string build, State state, CancellationToken stop)
    {
        try
        {
            using var http = Client(settings, TimeSpan.FromMinutes(15));
            using var request = Authorized(HttpMethod.Get, "api/agent/update", state);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            response.EnsureSuccessStatusCode();
            await using var package = await response.Content.ReadAsStreamAsync(stop);
            await Updater.InstallAsync(package, build, stop);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            log.LogError("The update did not go in: {Message}", e.Message);
            _updateError = e.Message;
            return;
        }
        log.LogWarning("Updated. Restarting into the new build.");
        // systemd and the Windows service manager both start it again after an exit with an error code.
        Environment.Exit(1);
    }

    // Trusts one certificate, the hub's, and no other.
    public static HttpClient Client(Settings settings, TimeSpan timeout) => new(new HttpClientHandler
    {
        UseProxy = false,
        ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            certificate?.GetCertHashString(HashAlgorithmName.SHA256) == settings.CertificateHash,
    })
    {
        BaseAddress = new Uri(settings.HubUrl),
        Timeout = timeout,
    };

    public static HttpRequestMessage Authorized(HttpMethod method, string path, State state)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(AgentHeaders.DeviceId, state.DeviceId);
        request.Headers.Add(AgentHeaders.DeviceKey, state.DeviceKey);
        return request;
    }

    // Computers cloned from one image can share an ID, so the name is part of it.
    private static string MachineId() => $"{InstallId()}/{Environment.MachineName}";

    // Each Windows or Linux install has an ID that survives reinstalling the agent.
    private static string InstallId()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string id) return id;
        }
        if (File.Exists("/etc/machine-id")) return File.ReadAllText("/etc/machine-id").Trim();
        return "";
    }
}
