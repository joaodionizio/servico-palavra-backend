namespace ServicoPalavra.Application.Auth;

// The rollback artifact never enables the historical dispatcher in its service registration.
public sealed record PasswordRecoveryAvailability(bool Enabled);
