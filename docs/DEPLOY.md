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

Para Docker Web Service, use o `Dockerfile` do repositorio. Ele fixa o SDK 10.0.405 e o runtime ASP.NET Core 10.0.16 em imagens Ubuntu 24.04.

A Entrega 1.5.2.1 mantém o schema e as migrations existentes. Preserve o banco, o certificado e as configurações de Data Protection ao alternar imagens. O suporte ao .NET 8 terminou em 10/11/2026. O retorno a esse runtime foi avaliado apenas como teste de compatibilidade em ambiente descartável.

Variaveis esperadas:

- `ASPNETCORE_ENVIRONMENT=Production`
- `DATABASE_PROVIDER=postgresql`
- `ConnectionStrings__DefaultConnection=<secret do provedor>`
- `ALLOWED_ORIGINS=<dominios reais do frontend separados por virgula>`
- `INITIAL_ADMIN_EMAIL`, `INITIAL_ADMIN_PASSWORD`, `INITIAL_ADMIN_NAME` apenas para bootstrap controlado.

A API aceita `PORT`, `ASPNETCORE_URLS` ou `urls` e deve escutar em `0.0.0.0:{PORT}` em producao.

## Recuperação de senha — Entrega 2.3.2.1

O backend seleciona um único transporte por `Email__PasswordReset__Provider`. O padrão é `mailjet`. Configurações legadas que dependiam do SMTP implícito precisam selecionar `smtp` explicitamente. O valor `brevo` também exige seleção explícita. O Render Free bloqueia as portas SMTP 25, 465 e 587.

### Mailjet Free — piloto prioritário

Em um futuro piloto autorizado, configure no backend:

```dotenv
Email__PasswordReset__Provider=mailjet
FRONTEND_BASE_URL=https://seu-app.vercel.app
Email__Mailjet__ApiKey=<secret>
Email__Mailjet__SecretKey=<secret>
Email__Mailjet__FromAddress=<remetente-verificado-no-Mailjet>
Email__Mailjet__FromName="Serviço da Palavra — Sentinelas da Manhã"
Email__Mailjet__TimeoutSeconds=10
```

As duas chaves, o endereço e o nome de exibição são obrigatórios. Use a origem HTTPS do frontend, sem caminho, query, fragmento ou credenciais. `Email__PasswordReset__FrontendBaseUrl` tem precedência sobre `FRONTEND_BASE_URL`. O timeout cobre a tentativa HTTP completa, com duração de 1 a 60 segundos. Guarde as chaves exclusivamente no backend. O Send API v3.1 recebe uma mensagem por chamada, com HTML e texto simples e `TrackOpens` e `TrackClicks` definidos como `disabled`. [Autenticação](https://dev.mailjet.com/docs/email-api/email-api-overview/authentication) · [Propriedades da API](https://dev.mailjet.com/docs/email-api/send-api-v3/send-api-v3-to-31)

Para o piloto, use o plano Free sem cadastrar cartão. Verifique um endereço de remetente sob controle do proprietário em Senders & Domains pelo link de confirmação do Mailjet. A verificação individual permite operar sem domínio próprio, mas remetentes de Gmail, Outlook e outros serviços gratuitos podem ter mensagens rejeitadas ou classificadas como spam porque o proprietário não controla a autenticação DNS do domínio. Contas novas também podem ter limites adicionais de envio. Em caixas externas autorizadas, verifique a entrega e o conteúdo original, incluindo as duas partes MIME, o link direto e a ausência de pixels ou outros recursos de rastreamento. A ausência de rastreamento depende dessa evidência. [Validação do remetente](https://documentation.mailjet.com/hc/en-us/articles/360042759253-How-to-add-a-sender-address) · [Restrições de conta](https://documentation.mailjet.com/hc/en-us/articles/360042624754-Blocked-or-Limited-Account-Reasons-and-How-to-Restore-Full-Functionality)

O HTTP 200 precisa conter um único resultado com `Status: success` e a identificação da mensagem do destinatário solicitado. Erros individuais são classificados pelo respectivo `StatusCode`, inclusive quando o status HTTP externo é 200. O `429` documentado corresponde a limitação de chamadas. Os limites de mensagens do Free podem resultar em aceitação e enfileiramento pelo provedor. As categorias `TimedOut`, `InvalidResponse` e falhas de rede ou servidor podem envolver aceitação incerta. Cada tentativa usa um único provedor. [Resposta da API](https://dev.mailjet.com/docs/email-api/getting-started/send-first-email) · [Erros](https://dev.mailjet.com/docs/email-api/send-api-v31/send-api-errors) · [Rate limits](https://dev.mailjet.com/docs/email-api/email-api-overview/rate-limits)

#### Cotas gratuitas e Entrega 2.3.3

Em 20/12/2026, o Free oferece 200 e-mails por dia, 6.000 por mês e até 1.000 contatos armazenados. O excedente diário pode permanecer na fila do Mailjet por até três dias, com entrega posterior quando houver capacidade. O link de recuperação pode chegar expirado. O limite mensal também se aplica, e o excedente de contatos pode bloquear envios. [Cotas Free](https://documentation.mailjet.com/hc/en-us/articles/19154256993051-Understanding-Mailjet-Free-Plan-Limits) · [Preços](https://www.mailjet.com/pricing/)

Para a Entrega 2.3.3, planejar:

- reservar atomicamente a cota diária e mensal antes de despachar ao Mailjet, com margem abaixo das franquias e contadores persistentes entre reinícios e envios concorrentes;
- contabilizar aceitação conhecida e incerta conservadoramente, reconciliar com o estado no provedor e confirmar as janelas de reinício das cotas no piloto;
- contabilizar outros envios da mesma conta, manter o limite de contatos e tratar bloqueios operacionais. Preferir uso exclusivo para facilitar a reconciliação;
- expirar pedidos pendentes e limitar despacho à janela útil do token. Evitar retentativas de resultado incerto sem reconciliação e respeitar `RetryAfter` quando informado;
- manter resposta pública genérica ao atingir os limites. Validar saturação, restart e concorrência em ambiente isolado.

### Brevo

Para selecionar o adaptador anterior em um piloto autorizado, configure:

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

O Brevo documenta que o Free ignora `removeTrackingPixel` e pode registrar aberturas agregadas. Por essa limitação, o Mailjet foi priorizado para validação. [Integração Brevo](https://developers.brevo.com/docs/send-a-transactional-email) · [Remoção de pixel](https://developers.brevo.com/changelog/2026/10/29)

### Contrato de recuperação e operação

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
