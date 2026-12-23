namespace ServicoPalavra.Infrastructure.Email;

public static class PasswordResetLinkBuilder
{
    public static bool IsValidOrigin([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort && uri.Host.EndsWith(".vercel.app", StringComparison.OrdinalIgnoreCase)
        && uri.UserInfo.Length == 0 && uri.PathAndQuery == "/" && uri.Fragment.Length == 0;

    public static string Build(string frontendBaseUrl, Guid userId, string encodedToken)
    {
        if (!IsValidOrigin(frontendBaseUrl))
        {
            throw new ArgumentException("An HTTPS Vercel origin is required.", nameof(frontendBaseUrl));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("User id is required.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(encodedToken))
        {
            throw new ArgumentException("Reset token is required.", nameof(encodedToken));
        }

        var baseUrl = frontendBaseUrl.TrimEnd('/');
        return $"{baseUrl}/redefinir-senha#userId={Uri.EscapeDataString(userId.ToString())}&token={Uri.EscapeDataString(encodedToken)}";
    }
}
