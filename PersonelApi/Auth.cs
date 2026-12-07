using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;

sealed class ApiFailure(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

static class Input
{
    public static string Required(string? value, int max, string name, bool trim = true)
    {
        if (trim) value = value?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Length > max)
            throw new ApiFailure(400, $"{name} alanı 1–{max} karakter olmalıdır.");
        return value;
    }

    public static string NewPassword(string? raw) => Required(raw, 150, "Yeni parola", false);

    public static string Bearer(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : "";
    }
}

static class Credentials
{
    private const int Iterations = 600_000;
    private static readonly byte[] EmptySalt = new byte[16];
    private static readonly byte[] EmptyHash = new byte[32];

    public static string NewToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static bool IsToken(string value)
    {
        if (value.Length != 43 || value.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not '-' and not '_'))
            return false;
        var bytes = WebEncoders.Base64UrlDecode(value);
        return bytes.Length == 32 && WebEncoders.Base64UrlEncode(bytes) == value;
    }
    // This domain is longer than a tablet token's 32 decoded bytes.
    internal const string AdminScannerDomain = "PersonelTakip/admin-session-scanner/v1/";

    public static byte[] Digest(string token) => SHA256.HashData(WebEncoders.Base64UrlDecode(token));

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return string.Join('$', "pbkdf2-sha256", Iterations.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    public static bool Verify(string password, string? stored)
    {
        var parts = stored?.Split('$');
        if (parts is not { Length: 4 } || parts[0] != "pbkdf2-sha256" ||
            !int.TryParse(parts[1], out var iterations) || iterations is < 100_000 or > 2_000_000)
        {
            var dummy = Rfc2898DeriveBytes.Pbkdf2(password, EmptySalt, Iterations, HashAlgorithmName.SHA256, 32);
            _ = CryptographicOperations.FixedTimeEquals(dummy, EmptyHash);
            return false;
        }
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            if (salt.Length is < 16 or > 64 || expected.Length != 32) return false;
            var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(hash, expected);
        }
        catch (FormatException) { return false; }
    }
}

sealed record Session(int UserId, string PasswordHash, DateTimeOffset Expiry, DateTimeOffset SeenAt);

sealed class SessionStore
{
    private readonly ConcurrentDictionary<string, Session> sessions = new();
    public (string Token, DateTimeOffset Expiry) Create(UserRow user)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in sessions.Where(x => x.Value.Expiry <= now))
            sessions.TryRemove(pair.Key, out _);
        if (sessions.Count >= 4096) throw new ApiFailure(503, "Oturum sınırına ulaşıldı.");
        var token = Credentials.NewToken();
        var expiry = now.AddHours(12);
        sessions[Key(token)] = new Session(user.Id, user.PasswordHash, expiry, now);
        return (token, expiry);
    }
    public Session Get(string token)
    {
        if (!Credentials.IsToken(token) || !sessions.TryGetValue(Key(token), out var session) ||
            session.Expiry <= DateTimeOffset.UtcNow)
            throw new ApiFailure(401, "Oturum geçersiz. Yeniden giriş yapın.");
        return session;
    }
    public void MarkPresent(string token)
    {
        if (!Credentials.IsToken(token)) return;
        var key = Key(token);
        var now = DateTimeOffset.UtcNow;
        if (sessions.TryGetValue(key, out var current) && current.Expiry > now)
            sessions.TryUpdate(key, current with { SeenAt = now }, current);
    }

    public HashSet<int> OnlineUsers()
    {
        var now = DateTimeOffset.UtcNow;
        var cutoff = now.AddSeconds(-45);
        return sessions.Values.Where(session => session.Expiry > now && session.SeenAt >= cutoff)
            .Select(session => session.UserId).ToHashSet();
    }

    public void Remove(string token)
    {
        if (Credentials.IsToken(token)) sessions.TryRemove(Key(token), out _);
    }
    public void RemoveFor(int userId)
    {
        foreach (var pair in sessions.Where(x => x.Value.UserId == userId))
            sessions.TryRemove(pair.Key, out _);
    }
    private static string Key(string token) => Convert.ToHexString(Credentials.Digest(token));
}

static class Auth
{
    public static async Task<UserRow> User(HttpContext context, SqlStore store, SessionStore sessions,
        CancellationToken ct, bool allowPasswordChange = false)
    {
        var session = sessions.Get(Input.Bearer(context));
        var user = await store.User(session.UserId, ct);
        if (user is null || !user.Active || !string.Equals(session.PasswordHash, user.PasswordHash, StringComparison.Ordinal))
            throw new ApiFailure(401, "Oturum geçersiz. Yeniden giriş yapın.");
        if (!await store.IsLinkedDevice(DeviceAndTargets.DeviceSecret(context), ct, user.Id))
            throw new ApiFailure(401, "Cihaz bağlantısı değişmiş. Yeniden giriş yapın.");
        if (user.MustChange && !allowPasswordChange) throw new ApiFailure(403, "Önce geçici parolanızı değiştirin.");
        return user;
    }
    public static async Task<UserRow> Admin(HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct)
    {
        var user = await User(context, store, sessions, ct);
        if (user.Role != "ADMIN") throw new ApiFailure(403, "Yönetici yetkisi gerekiyor.");
        return user;
    }
}

sealed record UserRow(int Id, int? EmployeeId, string PasswordHash, string Role, bool MustChange, bool Active, string Username = "", bool AdminWorkEnabled = false)
{
    public bool CanWork => EmployeeId.HasValue && (Role == "PERSONEL" || (Role == "ADMIN" && AdminWorkEnabled));
    public bool IsPrimaryAdmin => Role == "ADMIN" && Username.Equals("admin", StringComparison.Ordinal);
}
