using System.Net;

namespace ServicoPalavra.Infrastructure.Email;

internal sealed record PasswordResetEmailMessage(string Html, string Text)
{
    internal const string Identity = "Serviço da Palavra — Sentinelas da Manhã";
    internal const string Subject = "Redefinição de senha — Serviço da Palavra";

    internal static PasswordResetEmailMessage Create(string nome, string resetUrl)
    {
        var greeting = string.IsNullOrWhiteSpace(nome) ? "Olá!" : $"Olá, {nome.Trim()}!";
        const string request = "Recebemos uma solicitação para redefinir a senha da sua conta.";
        const string button = "Redefinir minha senha";
        const string expiry = "Este link é válido por uma hora.";
        const string ignore = "Se você não solicitou a alteração, pode ignorar esta mensagem.";

        var html = $$"""
            <!doctype html>
            <html lang="pt-BR">
              <body style="margin:0;padding:24px;background:#eef4fa;color:#1f2937;font:16px/1.6 Arial,sans-serif">
                <div style="max-width:560px;margin:auto;padding:24px;background:#ffffff;border-top:5px solid #004b87">
                  <h1 style="margin-top:0;color:#003a70;font-size:22px">{{Identity}}</h1>
                  <p>{{WebUtility.HtmlEncode(greeting)}}</p>
                  <p>{{request}}</p>
                  <p><a href="{{WebUtility.HtmlEncode(resetUrl)}}" style="display:inline-block;padding:12px 20px;background:#004b87;color:#ffffff;border-radius:6px;font-weight:700;text-decoration:none">{{button}}</a></p>
                  <p>{{expiry}} {{ignore}}</p>
                </div>
              </body>
            </html>
            """;
        var text = $"""
            {Identity}

            {greeting}

            {request}
            {button}
            {resetUrl}

            {expiry}
            {ignore}
            """;

        return new PasswordResetEmailMessage(html, text);
    }
}
