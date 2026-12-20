namespace ServicoPalavra.Infrastructure.Email;

public enum PasswordResetEmailState
{
    Pending,
    Processing,
    Accepted,
    DefinitiveFailure,
    Expired,
    Indeterminate
}

public sealed class PasswordResetEmailWork
{
    public string IdentityKey { get; set; } = string.Empty;
    public Guid RequestId { get; set; }
    public Guid? UserId { get; set; }
    public string? StampFingerprint { get; set; }
    public DateTime RequestedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public Guid? LeaseId { get; set; }
    public bool DispatchStarted { get; set; }
    public int Attempts { get; set; }
    public PasswordResetEmailState State { get; set; }
}

public sealed class PasswordResetEmailReservation
{
    public Guid Id { get; set; }
    public DateTime ReservedAt { get; set; }
}
