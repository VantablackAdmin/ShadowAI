using Microsoft.AspNetCore.Antiforgery;
using ShadowAI.Hub.Data;
using ShadowAI.Shared;

namespace ShadowAI.Hub;

public static class AgentApi
{
    public static void MapAgentApi(this WebApplication app)
    {
        // Agents sign in with a token or a device key, not a cookie, so no antiforgery token here.
        var api = app.MapGroup("/api/agent").DisableAntiforgery();

        api.MapPost("/enroll", (EnrollRequest request, DeviceStore devices, AuditLog audit) =>
        {
            var known = devices.All().Select(d => d.Id).ToHashSet();
            var (response, error) = devices.Enroll(request);
            if (response is not null)
                audit.Add(known.Contains(response.DeviceId) ? "Agent installed again on this device" : "Joined as a new device", devices.All().First(d => d.Id == response.DeviceId).Name);
            return response is null ? Results.Text(error, statusCode: 403) : Results.Ok(response);
        });

        api.MapPost("/policy", (CheckIn checkIn, HttpContext ctx, DeviceStore devices, ToolStore tools, UserStore users, AgentAccess access) =>
        {
            if (Device(ctx, devices) is not { } device) return Results.Unauthorized();
            var update = devices.CheckIn(device.Id, checkIn, access.BuildFor);
            return Results.Ok(AgentAccess.PolicyFor(tools.All(), users.Seen(device.Id, checkIn.Users ?? []), tools.Watched())
                with { UpdateTo = update, NotAi = [.. tools.AllIgnored().SelectMany(i => i.Domains.Append(i.Name)).Distinct()] });
        });

        api.MapGet("/update", (HttpContext ctx, DeviceStore devices, AgentAccess access) =>
            Device(ctx, devices) is not { } device ? Results.Unauthorized()
                : access.UpdateFile(device.Os) is { } path ? Results.File(path, "application/zip") : Results.NotFound());

        // Agents from before user rules ask this way. They get the company setting.
        api.MapGet("/policy", (HttpContext ctx, DeviceStore devices, ToolStore tools) =>
            Device(ctx, devices) is null ? Results.Unauthorized() : Results.Ok(AgentAccess.PolicyFor(tools.All(), [])));

        api.MapPost("/events", (List<AgentEvent> events, HttpContext ctx, DeviceStore devices, ToolStore tools, UserStore users) =>
        {
            if (Device(ctx, devices) is not { } device) return Results.Unauthorized();
            // A tool nobody listed yet joins the list here, before its first report is stored.
            events = [.. events.Where(e => e.Tool == AgentEvents.PutBack || tools.Discover(e.Tool ?? ""))];
            var list = tools.All();
            var people = users.All();
            devices.AddEvents(device, events, e =>
                list.FirstOrDefault(t => t.Name == e.Tool) is { } tool &&
                (people.FirstOrDefault(u => u.Name.Equals(e.User, StringComparison.OrdinalIgnoreCase))?.Blocks(tool)
                    ?? tool.Status == ShadowAI.Hub.Models.ToolStatus.Blocked));
            return Results.Ok();
        });

        // GET, because it changes nothing. Leave person out for everyone, or send it empty for reports about devices.
        app.MapGet("/activity/export", (string? person, DateOnly? from, DateOnly? to, HttpContext ctx, DeviceStore devices, AuditLog audit) =>
        {
            var name = ctx.Request.Query.ContainsKey("person") ? person ?? "" : null;
            var events = devices.RecentEvents(int.MaxValue).Where(e => name is null || e.User.Equals(name, StringComparison.OrdinalIgnoreCase));
            var days = from is null && to is null ? "" : $", {(from is null ? "start" : $"{from:yyyy-MM-dd}")} to {(to is null ? "now" : $"{to:yyyy-MM-dd}")}";
            audit.Add($"Exported the log of {(name is null ? "everyone" : name.Length == 0 ? "device reports" : name)}{days}");
            return Results.File(Export.Csv(Export.Between(events, from, to)), "text/csv; charset=utf-8", Export.FileName(name));
        }).RequireAuthorization();

        app.MapGet("/activity/admin/export", (AuditLog audit) =>
        {
            audit.Add("Exported the admin log");
            return Results.File(AuditLog.Csv(audit.All()), "text/csv; charset=utf-8", Export.FileName("admin-log"));
        }).RequireAuthorization();

        app.MapPost("/devices/package", async (HttpContext ctx, IAntiforgery antiforgery, AgentAccess access, DeviceStore devices, AuditLog audit) =>
        {
            if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();
            var linux = ctx.Request.Query["os"] == "linux";
            if (access.Port == 0 || !(linux ? access.LinuxBuilt : access.Built)) return Results.Redirect("/devices");
            audit.Add($"Downloaded the {(linux ? "Linux" : "Windows")} agent");
            var token = devices.CreateToken(TimeSpan.FromHours(24));
            return Results.File(access.Package(token, linux), "application/zip",
                linux ? "ShadowAI-Agent-Linux.zip" : "ShadowAI-Agent-Windows.zip");
        }).RequireAuthorization();
    }

    private static Device? Device(HttpContext ctx, DeviceStore devices) =>
        devices.Authenticate(ctx.Request.Headers[AgentHeaders.DeviceId], ctx.Request.Headers[AgentHeaders.DeviceKey]);
}
