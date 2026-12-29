using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using ServicoPalavra.Application.Common;

namespace ServicoPalavra.Infrastructure.Email;

public sealed class PasswordResetQueueOptions
{
    private readonly byte[]? _key;

    public PasswordResetQueueOptions(IConfiguration configuration, MaintenanceSettings? maintenance = null, bool allowPasswordRecoveryForTests = false)
    {
        FeatureEnabled = allowPasswordRecoveryForTests && (maintenance ?? MaintenanceSettings.Read(configuration)).Mode == MaintenanceMode.Open
            && bool.TryParse(configuration["Email:PasswordReset:Enabled"], out var enabled) && enabled;
        var section = configuration.GetSection("Email:PasswordReset:Queue");
        var key = section["HmacKey"];
        if (key is { Length: 64 } && key.All(Uri.IsHexDigit)
            && !string.Equals(key, configuration["TRUSTED_CLIENT_IDENTITY_KEY"], StringComparison.OrdinalIgnoreCase))
        {
            _key = Convert.FromHexString(key);
        }

        Cooldown = TimeSpan.FromMinutes(ReadLimit(section["CooldownMinutes"], 5, 60, 5));
        DailyLimit = ReadLimit(section["DailyLimit"], 150, 199);
        MonthlyLimit = ReadLimit(section["MonthlyLimit"], 4500, 5999);
    }

    private bool FeatureEnabled { get; }
    public bool Enabled => FeatureEnabled && _key is not null && Cooldown > TimeSpan.Zero && DailyLimit > 0 && MonthlyLimit > 0;
    public TimeSpan Cooldown { get; }
    public int DailyLimit { get; }
    public int MonthlyLimit { get; }
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Retention = TimeSpan.FromDays(1);
    public static readonly TimeSpan DailyWindow = TimeSpan.FromDays(1) + LeaseDuration;
    public static readonly TimeSpan MonthlyWindow = TimeSpan.FromDays(31) + LeaseDuration;
    public const int ActiveCapacity = 100;
    public const int IdentityCapacity = 10000;
    public const int MaxAttempts = 3;

    public string IdentityKey(string normalizedEmail) => Fingerprint($"email:{normalizedEmail}");
    public string StampFingerprint(Guid userId, string stamp) => Fingerprint($"stamp:{userId:N}:{stamp}");

    private string Fingerprint(string value) => Convert.ToHexString(
        HMACSHA256.HashData(_key ?? throw new InvalidOperationException("Recovery queue is disabled."), Encoding.UTF8.GetBytes(value)));

    private static int ReadLimit(string? value, int defaultValue, int maximum, int minimum = 1) =>
        value is null ? defaultValue : int.TryParse(value, out var parsed) && parsed >= minimum && parsed <= maximum ? parsed : 0;
}
