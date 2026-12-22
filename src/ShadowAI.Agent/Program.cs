using ShadowAI.Agent;

var data = Environment.GetEnvironmentVariable("SHADOWAI_AGENT_DATA")
    ?? (OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ShadowAI Agent")
        : "/var/lib/shadowai-agent");
var state = new StateFile(data);

// Uninstall runs this so blocked sites do not stay blocked afterwards.
if (args.Contains("--remove-policy"))
{
    Blocklist.Apply([], null, state);
    Blocklist.ClearSignedOut(state);
    return;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "ShadowAIAgent");
builder.Services.AddSystemd();
builder.Services.AddSingleton(state);
builder.Services.AddHostedService<Worker>();
builder.Build().Run();
