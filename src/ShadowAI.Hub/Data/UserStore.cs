using ShadowAI.Hub.Models;

namespace ShadowAI.Hub.Data;

public class HubUser
{
    public string Name { get; set; } = "";
    public List<string> DeviceIds { get; set; } = [];
    /// <summary>Tool ID, then true to block or false to allow. No entry means the same as everyone.</summary>
    public Dictionary<long, bool> Rules { get; set; } = [];

    public bool Blocks(AiTool tool) => Rules.TryGetValue(tool.Id, out var blocked) ? blocked : tool.Status == ToolStatus.Blocked;
}

/// <summary>People the agents have found on devices, and the rules set for each.</summary>
public class UserStore(string directory)
{
    private readonly JsonFile<List<HubUser>> _file = new(Path.Combine(directory, "users.json"));
    private readonly Lock _gate = new();

    public List<HubUser> All()
    {
        lock (_gate) return (_file.Read() ?? []).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public HubUser? Find(string? name) => All().FirstOrDefault(u => Same(u.Name, name));

    /// <summary>Notes who has an account on a device, and returns those people.</summary>
    public List<HubUser> Seen(string deviceId, IEnumerable<string> names)
    {
        // The limits stop one bad device from filling the file.
        var here = names.Where(n => !string.IsNullOrWhiteSpace(n) && n.Length <= 200)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(200).ToList();
        lock (_gate)
        {
            var users = _file.Read() ?? [];
            var changed = false;
            foreach (var name in here.Where(n => !users.Any(u => Same(u.Name, n))))
            {
                users.Add(new HubUser { Name = name });
                changed = true;
            }
            foreach (var user in users)
            {
                var present = here.Any(n => Same(n, user.Name));
                if (present == user.DeviceIds.Contains(deviceId)) continue;
                if (present) user.DeviceIds.Add(deviceId); else user.DeviceIds.Remove(deviceId);
                changed = true;
            }
            if (changed) Write(users);
            return users.Where(u => u.DeviceIds.Contains(deviceId)).ToList();
        }
    }

    public void SetRules(string name, Dictionary<long, bool> rules) => Change(users =>
    {
        if (users.FirstOrDefault(u => Same(u.Name, name)) is { } user) user.Rules = rules;
    });

    public void ForgetDevice(string deviceId) => Change(users => users.ForEach(u => u.DeviceIds.Remove(deviceId)));

    /// <summary>A later tool can get the same ID, so its old rules must go with it.</summary>
    public void ForgetTool(long toolId) => Change(users => users.ForEach(u => u.Rules.Remove(toolId)));

    private void Change(Action<List<HubUser>> change)
    {
        lock (_gate)
        {
            var users = _file.Read() ?? [];
            change(users);
            Write(users);
        }
    }

    // Someone on no device is kept only while a rule is waiting for them.
    private void Write(List<HubUser> users) => _file.Write(users.Where(u => u.DeviceIds.Count > 0 || u.Rules.Count > 0).ToList());

    private static bool Same(string a, string? b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
