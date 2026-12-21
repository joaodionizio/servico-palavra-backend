using ServicoPalavra.Infrastructure.Email;

namespace ServicoPalavra.IntegrationTests;

public sealed class PasswordResetLinkBuilderTests
{
    [Fact]
    public void Build_creates_expected_frontend_reset_url()
    {
        var userId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        var url = PasswordResetLinkBuilder.Build(
            "https://app.vercel.app/",
            userId,
            "abc-_123");

        Assert.Equal(
            "https://app.vercel.app/redefinir-senha#userId=11111111-2222-3333-4444-555555555555&token=abc-_123",
            url);
    }

    [Fact]
    public void Build_escapes_fragment_values()
    {
        var userId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        var url = PasswordResetLinkBuilder.Build(
            "https://app.vercel.app",
            userId,
            "token with spaces&value");

        Assert.Contains("token=token%20with%20spaces%26value", url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://app.vercel.app")]
    [InlineData("https://app.vercel.app.evil.example")]
    [InlineData("https://app.vercel.app@evil.example")]
    [InlineData("https://app.vercel.app:444")]
    [InlineData("https://app.vercel.app/path")]
    [InlineData("https://app.vercel.app?token=x")]
    [InlineData("https://app.vercel.app/#token=x")]
    public void Rejects_invalid_origins(string origin) =>
        Assert.Throws<ArgumentException>(() => PasswordResetLinkBuilder.Build(origin, Guid.NewGuid(), "token"));
}
