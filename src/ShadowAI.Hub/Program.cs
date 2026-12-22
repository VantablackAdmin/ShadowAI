using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using ShadowAI.Hub;
using ShadowAI.Hub.Components;
using ShadowAI.Hub.Data;
using ShadowAI.Hub.Models;

var builder = WebApplication.CreateBuilder(args);

// Your own settings. Git ignores this file.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true);

var directory = builder.Configuration["DataDirectory"];
if (string.IsNullOrWhiteSpace(directory))
    directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShadowAIHub");

// The folder holds the password hash and the hub's private key, so only this account may open it.
if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
else
{
    Directory.CreateDirectory(directory);
    File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
}

Backup.ApplyRestore(directory);
var backup = new Backup(directory, builder.Configuration["BackupDirectory"] is { Length: > 0 } folder ? folder : Path.Combine(directory, "backups"));
builder.Services.AddSingleton(backup);
builder.Services.AddHostedService<DailyBackup>();
// Tells systemd when the hub is ready. Does nothing when it runs any other way.
builder.Services.AddSystemd();
// Keeps people signed in across restarts, also when the service cannot write to the home folder.
builder.Services.AddDataProtection().SetApplicationName("ShadowAI").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(directory, "keys")));

builder.Services.AddSingleton(new ToolStore(directory));
builder.Services.AddSingleton(new AdminStore(directory));
builder.Services.AddSingleton(new DeviceStore(directory));
builder.Services.AddSingleton(new UserStore(directory));
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(s => new AuditLog(directory, s.GetRequiredService<IHttpContextAccessor>()));

var agents = new AgentAccess(builder.Configuration, builder.Environment.ContentRootPath, directory);
builder.Services.AddSingleton(agents);
var adminPort = builder.Configuration.GetValue("AdminPort", 5100);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    // The admin pages stay on this computer. Only the agent port faces the network.
    kestrel.ListenLocalhost(adminPort);
    if (agents.Port > 0) kestrel.ListenAnyIP(agents.Port, listen => listen.UseHttps(agents.Certificate!));
    kestrel.Limits.MaxRequestBodySize = 256 * 1024;
});

builder.Services.AddRazorComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorization();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.LoginPath = "/login";
    o.Cookie.Name = "shadowai";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
});

// Slows password guessing: 10 sign in attempts a minute from one address.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        HttpMethods.IsPost(ctx.Request.Method) && (ctx.Request.Path.StartsWithSegments("/login") || ctx.Request.Path.StartsWithSegments("/api/agent/enroll"))
            ? RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })
            : RateLimitPartition.GetNoLimiter(""));
});

var app = builder.Build();
app.Services.GetRequiredService<ToolStore>().Seed();

// The network port answers agents and nothing else.
app.Use(async (ctx, next) =>
{
    if (agents.Port > 0 && ctx.Connection.LocalPort == agents.Port && !ctx.Request.Path.StartsWithSegments("/api/agent"))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

// Other machines must use HTTPS, so the password never crosses the network in clear text.
app.Use(async (ctx, next) =>
{
    var remote = ctx.Connection.RemoteIpAddress;
    if (!ctx.Request.IsHttps && remote is not null && !IPAddress.IsLoopback(remote))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsync("Use HTTPS to reach this hub from another machine.");
        return;
    }
    await next();
});

// Serves wwwroot straight from disk. MapStaticAssets sent browsers an empty stylesheet under a plain dotnet run.
// no-cache makes the browser check for a newer file, so an update shows up after a restart.
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapRazorComponents<App>();
app.MapAgentApi();
app.MapPost("/backup/download", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, Backup backups, AuditLog audit) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    var form = await ctx.Request.ReadFormAsync();
    var passphrase = form["passphrase"].ToString();
    if (passphrase.Length < Backup.MinimumLength || passphrase != form["repeat"]) return Results.Redirect("/backup?result=passphrase");
    audit.Add("Downloaded a backup");
    return Results.File(backups.Encrypted(passphrase), "application/octet-stream", $"shadowai-{DateTime.Now:yyyy-MM-dd}.saibak");
}).RequireAuthorization();
app.MapPost("/backup/restore", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, Backup backups, IHostApplicationLifetime life, AuditLog audit) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    var form = await ctx.Request.ReadFormAsync();
    if (form.Files["file"] is not { Length: > 0 } upload) return Results.Redirect("/backup?result=nofile");
    using var buffer = new MemoryStream();
    await upload.CopyToAsync(buffer);
    if (backups.PrepareRestore(buffer.ToArray(), form["passphrase"].ToString()) is { } problem)
        return Results.Redirect("/backup?result=" + (problem.StartsWith("Wrong") ? "wrong" : "bad"));
    audit.Add($"Restored a backup, {upload.FileName}");
    if (!Microsoft.Extensions.Hosting.Systemd.SystemdHelpers.IsSystemdService()) return Results.Redirect("/backup?result=restart");
    // systemd starts it again within seconds, and the restore goes in then.
    ctx.Response.OnCompleted(() => { life.StopApplication(); return Task.CompletedTask; });
    return Results.Content("<!doctype html><meta charset=utf-8><meta http-equiv=refresh content='12;url=/login'><title>Restoring</title><p>Restoring the backup. The sign in page opens in a few seconds.", "text/html");
}).RequireAuthorization().WithMetadata(new RequestSizeLimitAttribute(120_000_000));
app.MapPost("/tools/ignore", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, ToolStore tools, UserStore users, AuditLog audit) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    var form = await ctx.Request.ReadFormAsync();
    if (long.TryParse(form["id"], out var id) && tools.Find(id) is { } tool)
    {
        audit.Add($"Ignored {tool.Name}");
        tools.Delete(id);
        users.ForgetTool(id);
    }
    if (form["again"].ToString() is { Length: > 0 } name)
    {
        tools.WatchAgain(i => i.Name == name);
        audit.Add($"Set {name} to be watched again");
    }
    return Results.Redirect(form["back"] == "overview" ? "/" : "/tools");
}).RequireAuthorization();
app.MapPost("/tools/status", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, ToolStore tools, AuditLog audit) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    var form = await ctx.Request.ReadFormAsync();
    if (long.TryParse(form["id"], out var id) && Enum.TryParse<ToolStatus>(form["status"], out var status) && Enum.IsDefined(status)
        && tools.SetStatus(id, status) is { } tool)
        audit.Add($"Set {tool.Name} to {status.Label()}");
    return Results.Redirect(form["back"] == "overview" ? "/" : "/tools");
}).RequireAuthorization();
app.MapPost("/logout", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, AuditLog audit) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    if (ctx.User.Identity?.IsAuthenticated == true) audit.Add("Signed out");
    await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(ctx);
    return Results.Redirect("/login");
});

app.Run();
