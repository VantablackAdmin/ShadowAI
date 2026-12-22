using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using ShadowAI.Hub;
using ShadowAI.Hub.Components;
using ShadowAI.Hub.Data;

var builder = WebApplication.CreateBuilder(args);

// Your own settings. Git ignores this file.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true);

var directory = builder.Configuration["DataDirectory"];
if (string.IsNullOrWhiteSpace(directory))
    directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShadowAIHub");

// The folder holds the password hash and the hub's private key, so only this account may open it.
if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

builder.Services.AddSingleton(new ToolStore(directory));
builder.Services.AddSingleton(new AdminStore(directory));
builder.Services.AddSingleton(new DeviceStore(directory));
builder.Services.AddSingleton(new UserStore(directory));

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
app.MapPost("/tools/ignore", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, ToolStore tools, UserStore users) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    var form = await ctx.Request.ReadFormAsync();
    if (long.TryParse(form["id"], out var id))
    {
        tools.Delete(id);
        users.ForgetTool(id);
    }
    if (form["again"].ToString() is { Length: > 0 } name) tools.WatchAgain(i => i.Name == name);
    return Results.Redirect(form["back"] == "overview" ? "/" : "/tools");
}).RequireAuthorization();
app.MapPost("/tools/status", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery, ToolStore tools) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    var form = await ctx.Request.ReadFormAsync();
    if (long.TryParse(form["id"], out var id) && Enum.TryParse<ShadowAI.Hub.Models.ToolStatus>(form["status"], out var status) && Enum.IsDefined(status))
        tools.SetStatus(id, status);
    return Results.Redirect(form["back"] == "overview" ? "/" : "/tools");
}).RequireAuthorization();
app.MapPost("/logout", async (HttpContext ctx, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
    await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(ctx);
    return Results.Redirect("/login");
});

app.Run();
