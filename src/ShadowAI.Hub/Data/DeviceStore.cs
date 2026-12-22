using System.Security.Cryptography;
using System.Text;
using ShadowAI.Shared;

namespace ShadowAI.Hub.Data;

public class Device
{
    public string Id { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";
    public DateTimeOffset LastSeen { get; set; }

    /// <summary>"windows" or "linux". Null for an agent from before updates.</summary>
    public string? Os { get; set; }
    /// <summary>Hash of the agent program that runs there.</summary>
    public string? Build { get; set; }
    /// <summary>An admin asked for an update and it has not gone in yet.</summary>
    public bool Updating { get; set; }
    public string? UpdateError { get; set; }

    /// <summary>What stopped the policy from applying there, in the agent's words.</summary>
    public string? Problem { get; set; }

    /// <summary>Agents check in every minute. 5 allows for a slow network.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Online => DateTimeOffset.UtcNow - LastSeen < TimeSpan.FromMinutes(5);
}

public record StoredEvent(string Device, DateTimeOffset Time, string Tool, string User, string Details, bool Blocked = false);

public record EnrollmentToken(string Hash, DateTimeOffset Expires);

public class DeviceStore(string directory)
{
    public const int FreeLimit = 5;

    private readonly JsonFile<List<Device>> _devices = new(Path.Combine(directory, "devices.json"));
    private readonly JsonFile<List<EnrollmentToken>> _tokens = new(Path.Combine(directory, "tokens.json"));
    private readonly EventLog _events = new(directory);
    private readonly Lock _gate = new();

    public List<Device> All()
    {
        lock (_gate) return (_devices.Read() ?? []).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public List<StoredEvent> RecentEvents(int count)
    {
        return _events.All().Take(count).ToList();
    }

    /// <summary>One token installs any number of devices until it expires.</summary>
    public string CreateToken(TimeSpan life)
    {
        var token = Secret();
        lock (_gate)
        {
            var tokens = (_tokens.Read() ?? []).Where(t => t.Expires > DateTimeOffset.UtcNow).ToList();
            tokens.Add(new(Hash(token), DateTimeOffset.UtcNow + life));
            _tokens.Write(tokens);
        }
        return token;
    }

    /// <summary>Returns the new key, or why the device was refused.</summary>
    public (EnrollResponse? Response, string? Error) Enroll(EnrollRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.MachineId))
            return (null, "Missing token or machine ID.");

        lock (_gate)
        {
            var hash = Hash(request.Token);
            if (!(_tokens.Read() ?? []).Any(t => t.Hash == hash && t.Expires > DateTimeOffset.UtcNow))
                return (null, "The install package has expired. Download a new one from the hub.");

            var devices = _devices.Read() ?? [];
            // A reinstall on the same machine keeps its slot.
            var device = devices.FirstOrDefault(d => d.MachineId == request.MachineId);
            if (device is null)
            {
                if (devices.Count >= FreeLimit) return (null, $"The free limit is {FreeLimit} devices.");
                device = new Device { Id = Guid.NewGuid().ToString("N"), MachineId = request.MachineId };
                devices.Add(device);
            }

            var key = Secret();
            device.Name = Trim(request.Name, 64);
            device.KeyHash = Hash(key);
            device.LastSeen = DateTimeOffset.UtcNow;
            _devices.Write(devices);
            return (new(device.Id, key), null);
        }
    }

    /// <summary>Checks a device key and notes when it was last heard from.</summary>
    public Device? Authenticate(string? id, string? key)
    {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(key)) return null;
        lock (_gate)
        {
            var devices = _devices.Read() ?? [];
            var device = devices.FirstOrDefault(d => d.Id == id);
            if (device is null || !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(device.KeyHash), Encoding.ASCII.GetBytes(Hash(key))))
                return null;

            device.LastSeen = DateTimeOffset.UtcNow;
            _devices.Write(devices);
            return device;
        }
    }

    public void AddEvents(Device device, IEnumerable<AgentEvent> incoming, Func<AgentEvent, bool> blocked) =>
        _events.Add([.. incoming.Take(200).Select(e =>
            new StoredEvent(device.Name, e.Time, Trim(e.Tool, 100), Trim(e.User, 100), Trim(e.Details, 200), blocked(e)))]);

    /// <summary>Notes what the agent says about itself. Returns the build to move to, if an update is waiting.</summary>
    public string? CheckIn(string id, CheckIn news, Func<string?, string?> offered)
    {
        lock (_gate)
        {
            var devices = _devices.Read() ?? [];
            if (devices.FirstOrDefault(d => d.Id == id) is not { } device) return null;
            device.Problem = news.Problem is null ? null : Trim(news.Problem, 300);
            device.Os = news.Os is "windows" or "linux" ? news.Os : null;
            device.Build = news.Build is null ? null : Trim(news.Build, 64);
            var target = offered(device.Os);
            if (news.UpdateError is not null)
            {
                // Stop here, or it would download the same bad build every minute.
                device.UpdateError = Trim(news.UpdateError, 300);
                device.Updating = false;
            }
            else if (device.Updating && (target is null || target == device.Build))
            {
                device.Updating = false;
                device.UpdateError = null;
            }
            _devices.Write(devices);
            return device.Updating ? target : null;
        }
    }

    public void StartUpdate(Func<Device, bool> which)
    {
        lock (_gate)
        {
            var devices = _devices.Read() ?? [];
            foreach (var device in devices.Where(which))
            {
                device.Updating = true;
                device.UpdateError = null;
            }
            _devices.Write(devices);
        }
    }

    /// <summary>Frees the slot. The device's key stops working.</summary>
    public void Remove(string id)
    {
        lock (_gate)
        {
            var devices = _devices.Read() ?? [];
            if (devices.RemoveAll(d => d.Id == id) > 0) _devices.Write(devices);
        }
    }

    private static string Trim(string? text, int max) => text is null ? "" : text.Length <= max ? text : text[..max];
    private static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
