using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Win32;
using ShadowAI.Shared;

namespace ShadowAI.Agent;

public class Worker(StateFile file, IConfiguration config, ILogger<Worker> log) : BackgroundService
{
    // The same app and user is reported once an hour, not every cycle.
    private readonly Dictionary<(string Details, string User), DateTimeOffset> _reported = [];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var settings = file.ReadSettings();
        if (settings is null)
        {
            log.LogError("agent.json is missing. Download the agent from the hub again.");
            return;
        }

        using var http = Client(settings);
        var wait = TimeSpan.FromSeconds(config.GetValue("IntervalSeconds", 300));
        while (!stop.IsCancellationRequested)
        {
            try { await CycleAsync(http, settings, stop); }
            // A hub that is off must not stop the agent. The last block list stays in place.
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogWarning("{Message}", e.Message); }
            await Task.Delay(wait, stop);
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

        using var request = Authorized(HttpMethod.Get, "api/agent/policy", state);
        var response = await http.SendAsync(request, stop);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Removed on the hub: lift the blocks and stay quiet.
            Blocklist.Apply([], file);
            log.LogError("This device was removed from the hub.");
            return;
        }
        response.EnsureSuccessStatusCode();
        var policy = (await response.Content.ReadFromJsonAsync<Policy>(stop))!;
        Blocklist.Apply(policy.BlockedDomains, file);

        var now = DateTimeOffset.UtcNow;
        var events = Processes.Running(policy.Watched)
            .Select(p => new AgentEvent(now, p.Tool, p.User,
                $"Running: {p.Path}{(p.Blocked ? " (marked Blocked)" : "")}"))
            .Where(e => !_reported.TryGetValue((e.Details, e.User), out var last) || now - last >= TimeSpan.FromHours(1))
            .ToList();
        if (events.Count == 0) return;

        using var post = Authorized(HttpMethod.Post, "api/agent/events", state);
        post.Content = JsonContent.Create(events);
        (await http.SendAsync(post, stop)).EnsureSuccessStatusCode();
        foreach (var e in events) _reported[(e.Details, e.User)] = now;
    }

    // Trusts one certificate, the hub's, and no other.
    private static HttpClient Client(Settings settings) => new(new HttpClientHandler
    {
        UseProxy = false,
        ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            certificate?.GetCertHashString(HashAlgorithmName.SHA256) == settings.CertificateHash,
    })
    {
        BaseAddress = new Uri(settings.HubUrl),
        Timeout = TimeSpan.FromSeconds(30),
    };

    private static HttpRequestMessage Authorized(HttpMethod method, string path, State state)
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
