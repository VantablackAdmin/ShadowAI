using Microsoft.AspNetCore.Identity;

namespace ShadowAI.Hub.Data;

public class AdminStore(string directory)
{
    public const int MinimumLength = 12;
    private readonly JsonFile<Admin> _file = new(Path.Combine(directory, "admin.json"));
    private readonly PasswordHasher<string> _hasher = new();
    private readonly Lock _gate = new();

    public bool IsSetUp => _file.Read() is not null;

    /// <summary>Sets the first password. Does nothing once one exists.</summary>
    public bool Create(string password)
    {
        lock (_gate)
        {
            if (password.Length < MinimumLength || IsSetUp) return false;
            _file.Write(new Admin(_hasher.HashPassword("admin", password)));
            return true;
        }
    }

    public bool Verify(string password) =>
        _file.Read() is { } admin &&
        _hasher.VerifyHashedPassword("admin", admin.PasswordHash, password) != PasswordVerificationResult.Failed;

    private record Admin(string PasswordHash);
}
