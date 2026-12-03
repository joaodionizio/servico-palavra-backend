# Deploy

Este documento resume configuracao operacional para desenvolvimento, Render e PostgreSQL/Neon.

## Providers De Banco

SQLite local:

```bash
DATABASE_PROVIDER=sqlite
ConnectionStrings__DefaultConnection="Data Source=servico-palavra-dev.db"
```

PostgreSQL/Neon:

```bash
DATABASE_PROVIDER=postgresql
ConnectionStrings__DefaultConnection="<configurada no provedor, fora do repositorio>"
```

Nunca versionar connection string real.

## Migrations

Criar migration:

```bash
dotnet ef migrations add NomeDaMigration \
  --project src/ServicoPalavra.Infrastructure \
  --startup-project src/ServicoPalavra.Infrastructure \
  --output-dir Persistence/Migrations
```

Aplicar migration:

```bash
dotnet ef database update \
  --project src/ServicoPalavra.Infrastructure \
  --startup-project src/ServicoPalavra.Infrastructure
```

Use `ServicoPalavra.Infrastructure` como startup project para que o EF use a factory design-time sem inicializar a API.

A recuperacao de senha usa os token providers do ASP.NET Core Identity e nao exige migration propria.

## Render

Para Docker Web Service, use o `Dockerfile` do repositorio. Ele fixa o SDK 10.0.404 e o runtime ASP.NET Core 10.0.15 em imagens Ubuntu 24.04.

A Entrega 1.5.2.1 mantém o schema e as migrations existentes. Preserve o banco, o certificado e as configurações de Data Protection ao alternar imagens. O suporte ao .NET 8 terminou em 10/11/2026. O retorno a esse runtime foi avaliado apenas como teste de compatibilidade em ambiente descartável.

Variaveis esperadas:

- `ASPNETCORE_ENVIRONMENT=Production`
- `DATABASE_PROVIDER=postgresql`
- `ConnectionStrings__DefaultConnection=<secret do provedor>`
- `ALLOWED_ORIGINS=<dominios reais do frontend separados por virgula>`
- `INITIAL_ADMIN_EMAIL`, `INITIAL_ADMIN_PASSWORD`, `INITIAL_ADMIN_NAME` apenas para bootstrap controlado.

A API aceita `PORT`, `ASPNETCORE_URLS` ou `urls` e deve escutar em `0.0.0.0:{PORT}` em producao.

## Recuperação de senha — Entrega 2.3.2

O backend seleciona o transporte por `Email__PasswordReset__Provider`. O valor padrão `smtp` preserva configurações existentes. O Render Free bloqueia as portas SMTP 25, 465 e 587. Para um piloto autorizado do Brevo via HTTPS, configure no backend:

```dotenv
Email__PasswordReset__Provider=brevo
FRONTEND_BASE_URL=https://seu-app.vercel.app
Email__Brevo__ApiKey=<secret>
Email__Brevo__FromAddress=<remetente-verificado-no-Brevo>
Email__Brevo__FromName="Serviço da Palavra — Sentinelas da Manhã"
Email__Brevo__BodyFormat=html
Email__Brevo__TimeoutSeconds=10
```

Use a origem HTTPS do frontend, sem caminho, query, fragmento ou credenciais. `Email__PasswordReset__FrontendBaseUrl` tem precedência sobre `FRONTEND_BASE_URL`. Remetente, nome de exibição e chave são obrigatórios com Brevo. O timeout vale para a tentativa HTTP completa e aceita de 1 a 60 segundos. Os formatos `html` e `text` enviam uma versão por chamada, conforme o contrato do corpo inline do Brevo. Guarde a chave como segredo do backend.

Antes de aprovar o piloto, valide o remetente e a ativação transacional no Brevo. Confirme a entrega para destinatários externos em caixas de teste autorizadas e inspecione a mensagem original para verificar o link direto e a ausência de pixel. O adaptador não insere recursos de rastreamento e solicita ausência de consentimento e remoção do pixel. O Brevo documenta que o Free ignora `removeTrackingPixel` e pode registrar aberturas agregadas. Se houver pixel ou link de rastreamento na mensagem entregue, use a alternativa Mailjet para a próxima validação. [Integração Brevo](https://developers.brevo.com/docs/send-a-transactional-email) · [Remoção de pixel](https://developers.brevo.com/changelog/2026/10/29) · [Controles do Mailjet](https://dev.mailjet.com/docs/email-api/send-api-v3/send-api-v3-to-31)

O link compatível com o frontend atual continua sendo:

```text
/redefinir-senha?userId=<guid>&token=<token-url-safe>
```

O token de redefinição expira em uma hora. O contrato público continua com a resposta genérica de solicitação e a validação pelo Identity. A seleção do transporte não exige alteração no frontend.

O resultado interno distingue aceitação pelo provedor de entrega. Quando a tentativa falha, o worker registra somente a categoria, o status HTTP e o tempo de espera quando disponível. Configuração ou credenciais inválidas exigem correção operacional. A classificação distingue rejeição definitiva, falha transitória, timeout, resposta inesperada, limite de chamadas e falta de créditos. A fila em memória faz uma tentativa por item. Em caso de timeout ou resposta inesperada, a aceitação pode ser incerta. Na próxima etapa, use o `RetryAfter` do resultado de falha para agendar a próxima tentativa elegível e trate a duplicidade diante de aceitação incerta.

Para o transporte legado, continuam disponíveis `FRONTEND_BASE_URL`, `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_FROM_ADDRESS`, `SMTP_FROM_NAME` e `SMTP_ENABLE_SSL`.

## Admin Inicial

Em producao, nenhum admin padrao deve ser criado sem variaveis de bootstrap.

Use senha unica, troque apos o primeiro acesso e remova/rotacione as variaveis.

```bash
INITIAL_ADMIN_EMAIL=<email>
INITIAL_ADMIN_PASSWORD=<senha-temporaria-forte>
INITIAL_ADMIN_NAME=<nome>
```

## Validacao De Deploy

Antes de publicar:

```bash
bash tools/verify.sh
```

Smoke tests esperados:

- `GET /health`
- `GET /`
- `GET /api/auth/csrf`
- register/login/logout
- solicitar recuperacao de senha com conta existente e inexistente, confirmando resposta publica indistinguivel
- redefinir senha com token valido em ambiente de teste controlado
- uma escrita admin
- criacao/listagem de plano biblico, se a BaseBiblica estiver importada.

## BaseBiblica Em Producao

A BaseBiblica nao e importada automaticamente no startup normal da API.

Para importar no Neon com seguranca:

1. Fazer backup/snapshot.
2. Confirmar migrations aplicadas.
3. Rodar testes localmente.
4. Validar JSONs.
5. Executar modo `import-base-biblica-v2` com connection string via secret/env var.

Exemplo:

```bash
env DATABASE_PROVIDER=postgresql \
  ConnectionStrings__DefaultConnection="$NEON_CONNECTION_STRING" \
  dotnet run --project src/ServicoPalavra.Api -- \
  --run-mode=import-base-biblica-v2
```

## Seguranca Operacional

- Nao usar SQLite como banco persistente em producao.
- Nao gravar secrets em `appsettings*.json`, README, `.http`, scripts ou logs.
- CORS deve usar allowlist real; nao usar `*` com credenciais.
- Cookies devem permanecer HttpOnly.
- Escritas devem manter validacao CSRF.
- Logs nao devem expor connection strings, tokens, cookies, links completos de recuperacao ou senhas.
