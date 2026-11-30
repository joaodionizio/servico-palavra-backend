# Entrega 1.5.2.1 — Atualização para .NET 10 LTS

Branch `integration/security-hardening`. A comparação parte do backend `686402ce88e3` e do frontend `dc21af784823`. A integração futura pode começar pelo backend com o frontend atual. O contrato HTTP, o esquema PostgreSQL, o certificado e a configuração de Data Protection devem permanecer compatíveis entre imagens. A entrega foi validada com dados sintéticos.

## Versões

| Componente | Baseline | Entrega |
| --- | --- | --- |
| Target framework, SDK e runtime Docker | `net8.0`, 8.0.428, 8.0.34 | `net10.0`, 10.0.404, 10.0.15 |
| ASP.NET Core Identity, Data Protection EF, EF Core e MVC Testing | 8.0.11 | 10.0.15 |
| Provider EF para PostgreSQL e driver Npgsql | 8.0.11 e 8.0.6 | 10.0.4 e 10.0.4 |
| Criptografia Xml e Pkcs | 8.0.5 e 8.0.2 | 10.0.15 e 10.0.15 |
| Microsoft.NET.Test.Sdk | 17.14.1 | 18.12.0 |
| Swashbuckle e Microsoft.OpenApi | 6.6.2 e 1.6.14 | 6.6.2 e 1.6.14 |
| xUnit, adaptador VS e coverlet | 2.9.3, 3.1.4, 6.0.4 | 2.9.3, 3.1.4, 6.0.4 |

O `global.json` fixa a faixa do SDK estável e é usado também no GitHub Actions. As imagens Docker fixam os patches do SDK e do runtime. A linha 10 é LTS e tem suporte até 14/11/2028. [Política de suporte .NET](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) · [Metadados oficiais](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)

## Compatibilidade

- O ASP.NET Core 9 ignora cabeçalhos encaminhados por proxies desconhecidos. No 10, a API interna migrou para `KnownIPNetworks`, com as mesmas chaves de configuração, os mesmos CIDRs validados e o mesmo limite de encaminhamento. Os handlers existentes de cookies continuam devolvendo 401 e 403. [ASP.NET Core 9](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/9/overview) · [ASP.NET Core 10](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/10/overview?view=aspnetcore-10.0)
- Desde o EF Core 9, `MigrateAsync` rejeita divergência entre o modelo e o snapshot. O snapshot existente de `AppDbContext` coincide com o modelo atual. O contexto de Data Protection tinha uma migration sem snapshot e agora tem um snapshot que descreve a tabela existente. Dois testes verificam os snapshots PostgreSQL sem abrir conexão. A suíte também cobre o efeito das mudanças nas traduções SQL do EF Core e Npgsql. [EF Core 9](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-9.0/breaking-changes) · [EF Core 10](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-10.0/breaking-changes) · [Npgsql EF Core 9](https://www.npgsql.org/efcore/release-notes/9.0.html) · [Npgsql EF Core 10](https://www.npgsql.org/efcore/release-notes/10.0.html)
- A imagem padrão passou de Debian para Ubuntu 24.04. As mudanças gerais do .NET 9 e 10 foram revisadas. O gerador Swashbuckle existente preservou o documento OpenAPI 3.0.1 integralmente, com 36 caminhos e 16 schemas. [Breaking changes do .NET 9](https://learn.microsoft.com/en-us/dotnet/core/compatibility/9.0) · [Breaking changes do .NET 10](https://learn.microsoft.com/en-us/dotnet/core/compatibility/10) · [Imagens oficiais](https://learn.microsoft.com/en-us/dotnet/core/compatibility/containers/10.0/default-images-use-ubuntu)

## Verificação local

- Restore com caches vazios e auditoria direta e transitiva, sem advisories. A atualização de Data Protection resolve Xml e Pkcs 10.0.15 transitivamente e permite retirar a referência explícita a Xml 8.0.5.
- Build Release sem avisos ou erros. `tools/verify.sh` passou em macOS e Linux amd64 com PostgreSQL 18.6 descartável. Foram 4 testes unitários e 135 de integração, sem skips.
- O frontend passou typecheck, lint, build e 140 E2E Chromium. O teste integrado Chromium → Next.js → backend .NET 10 → PostgreSQL 18.6 cobriu sessão, autorização administrativa, isolamento, cookies, CSRF, HMAC em modo `required`, rate limiting e cold start simulado. A auditoria npm retornou zero vulnerabilidades.
- ESLint 9.39.5 foi mantido com Next.js e `eslint-config-next` 16.4.5. A publicação estável 16.4.6 ainda depende de `eslint-plugin-react` 7.37.5, `eslint-plugin-import` 2.32.0 e `eslint-plugin-jsx-a11y` 6.10.2, cujos metadados excluem ESLint 10. [config do Next.js](https://www.npmjs.com/package/eslint-config-next/v/16.4.6) · [React](https://www.npmjs.com/package/eslint-plugin-react/v/7.37.5) · [Import](https://www.npmjs.com/package/eslint-plugin-import/v/2.32.0) · [JSX a11y](https://www.npmjs.com/package/eslint-plugin-jsx-a11y/v/6.10.2)

## Continuidade de sessões e dados

O ensaio executou as duas imagens Docker linux/amd64 com a mesma origem HTTPS, o mesmo PostgreSQL 18.6 e um certificado sintético de Data Protection. Cookies `HttpOnly` e `Secure`, tokens CSRF, perfil autenticado e redefinição de senha funcionaram na atualização, no reinício do .NET 10 e no retorno ao .NET 8. Uma escrita sem CSRF retornou HTTP 400. A contagem e o hash das chaves criptografadas permaneceram iguais durante toda a sequência.

O dump de schema e as seis entradas do histórico EF coincidiram antes e depois. As fixtures foram preparadas com a estrutura gerada do modelo da baseline e histórico sintético. Nenhuma migration foi criada ou aplicada. O .NET 8 permanece fora de suporte desde 10/11/2026. O retorno à imagem anterior demonstra compatibilidade técnica em laboratório. [Política de suporte .NET](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)

## Desempenho e Render Free

Docker linux/amd64 emulado no host Apple Silicon, com 0,1 CPU, limite de 512 MB sem swap, PostgreSQL 18.6 local e três amostras por versão. Cada contêiner usou um banco idêntico com 25 conteúdos sintéticos. O tempo de inicialização vai de `docker run` ao primeiro HTTP 200 de `/health`. A memória vem do cgroup. Cada perfil mediu 105 requisições por rota e versão após aquecimento.

| Métrica em rajada | .NET 8 | .NET 10 |
| --- | ---: | ---: |
| Tamanho da imagem Docker | 441,3 MB | 459,6 MB |
| Inicialização, p50 | 25,2 s | 28,7 s |
| Memória após a carga, p50 | 184,7 MiB | 204,8 MiB |
| Pico máximo do cgroup | 194,9 MiB | 209,0 MiB |
| `/health`, p50 / p95 | 1,1 / 93,3 ms | 1,2 / 198,3 ms |
| `/api/conteudos`, p50 / p95 | 94,6 / 402,0 ms | 95,2 / 1.098,5 ms |

| Métrica com intervalo de 175 ms entre requisições | .NET 8 | .NET 10 |
| --- | ---: | ---: |
| Inicialização, p50 | 27,9 s | 31,2 s |
| Memória após a carga, p50 | 195,5 MiB | 210,7 MiB |
| Pico máximo do cgroup | 202,7 MiB | 214,7 MiB |
| `/health`, p50 / p95 | 3,3 / 75,8 ms | 4,1 / 53,6 ms |
| `/api/conteudos`, p50 / p95 | 43,6 / 623,4 ms | 42,4 / 622,4 ms |

A imagem candidata executou a carga local dentro das cotas do Render Free. O p95 de `/api/conteudos` aumentou na rajada e ficou próximo da baseline com tráfego cadenciado. O build do Dockerfile passou com o builder do Docker Engine após falhas no cache do BuildKit local associadas à falta de espaço. A CI remota, o BuildKit hospedado e o cold start do provedor ficam para uma etapa de publicação autorizada. [Cotas do Render Free](https://render.com/docs/blueprint-spec#plan) · [Operação do plano Free](https://render.com/docs/free)
