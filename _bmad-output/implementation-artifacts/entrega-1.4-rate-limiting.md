# Entrega 1.4 — Rate limiting e proxies confiáveis

PR backend #3, base de comparação `77e764ba565c8a4c25925fabb59808e88bd22e95`.

## Políticas efetivas

Cada janela dura um minuto, com rejeição imediata quando acaba a cota. As rotas de cada política compartilham o mesmo contador por chave. O limitador global também é aplicado quando a requisição chega ao middleware.

| Endpoints | Política pretendida | No SHA anterior | Com a correção | Chave | Cota da política |
|---|---|---|---|---|---:|
| `POST /api/auth/{login,register,password/forgot,password/reset}` | `auth` | `general` | `auth` | IP efetivo | 5 |
| `POST /api/planos-biblicos` e `POST /api/planos-biblicos/alterar` | `sensitive` | `general` | `sensitive` | Usuário autenticado ou IP efetivo | 20 |
| `GET /` e `GET /health` | `general` | `general` | `general` | Usuário autenticado ou IP efetivo | 120 |
| `GET /api/auth/csrf`, `GET/PUT /api/auth/me` e `POST /api/auth/logout` | `general` | `general` | `general` | Usuário autenticado ou IP efetivo | 120 |
| Categorias e conteúdos públicos, leituras e escritas administrativas em `/api/admin/{categorias,conteudos}` e subrotas | `general` | `general` | `general` | Usuário autenticado ou IP efetivo | 120 |
| Dashboard, favoritos, progresso de conteúdo e demais rotas de planos bíblicos | `general` | `general` | `general` | Usuário autenticado ou IP efetivo | 120 |
| Requisições que chegam ao limitador, inclusive caminhos sem endpoint | Global | Global | Global | Usuário autenticado ou IP efetivo | 180 |

Nenhuma rota atual declara `DisableRateLimiting`. A convenção final aplica `general` às ações sem política ou dispensa explícita. Autenticação precede o rate limiting, que precede autorização, CSRF e execução da ação. Redirecionamentos HTTPS, Swagger em desenvolvimento e preflight tratado pelo CORS podem terminar antes do limitador. O `429` preserva o corpo vazio e inclui `Retry-After` em segundos quando a janela fornece a estimativa. [ASP.NET Core — Rate limiting](https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit?view=aspnetcore-8.0)

## Identificação do cliente

Configure `ForwardedHeaders__KnownProxies__0` para um IP confirmado ou `ForwardedHeaders__KnownNetworks__0` para um CIDR específico confirmado. Use índices subsequentes para entradas adicionais. Na ausência de entradas, o encaminhamento fica desabilitado, inclusive com `RENDER=true`. Com uma lista válida, `X-Forwarded-For` e `X-Forwarded-Proto` só são considerados quando o par da conexão está na lista. `ForwardLimit=1` processa o elemento mais à direita. Um endereço ausente mantém o fallback compartilhado `ip:unknown`. `RemoteIpAddress` efetivo é normalizado para IPv4 quando chega como IPv4-mapped IPv6. O identificador autenticado do Identity vem do cookie de sessão validado. Identificador ausente ou vazio usa IP. [ASP.NET Core — Proxy reverso](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-8.0), [Render — Variáveis padrão](https://render.com/docs/environment-variables#render)

O Render documenta terminação TLS no balanceador, envio por HTTP à aplicação e uso de `X-Forwarded-For`. A documentação consultada não identifica os pares imediatos ou garante a ordem e higienização da cadeia neste percurso. A Vercel documenta o IP do navegador no header entregue à função. O Route Handler em `servico-palavra/apps/web/src/app/api/backend/[...path]/route.ts` copia esse header no `fetch`, sem autenticar a procedência para o backend. O HTTP de saída é uma nova conexão e o endereço efetivo pode representar o egresso da Vercel ou um proxy do Render. As requisições anônimas podem compartilhar a mesma cota e a restauração de HTTPS depende da configuração validada. [Render — Web Services](https://render.com/docs/web-services), [Render — Client IP](https://render.com/articles/how-render-handles-ddos-attacks#reading-the-true-client-ip), [Vercel — Request Headers](https://vercel.com/docs/headers/request-headers)

O aceite operacional depende de um ambiente Vercel → Render isolado que confirme o par do Kestrel, a ordem e o esquema da requisição e a separação real de clientes. Caso a cadeia não preserve uma origem verificável, a menor mudança proposta para revisão é o Route Handler retirar cabeçalhos de identidade do cliente vindos do navegador e emitir uma declaração autenticada do IP fornecido pela Vercel, com validade curta e chave compartilhada exclusiva entre os servidores. O backend validaria a declaração antes de usá-la. Cookies, CSRF, caminhos e corpos permanecem no contrato existente. A mudança exige revisão cross-repo antes de implementação e validação conjunta antes de habilitar o uso da declaração.

## Limites e operação

- `auth` controla login, cadastro e recuperação por IP. Cinco tentativas podem ser compartilhadas por pessoas atrás do mesmo NAT. O Identity mantém o lockout existente de cinco falhas de senha por conta por 15 minutos. O login mantém a resposta genérica para falha e bloqueio. Cadastro e recuperação preservam suas respostas e não incrementam o contador de falha de login. A combinação limita abuso repetido de uma origem. Tentativas distribuídas ainda conseguem atingir o mesmo lockout de uma conta.
- `sensitive` mantém a cota das duas mutações de plano. As rotas administrativas continuam protegidas por `Admin`, CSRF nas escritas e `general`. Leituras do dashboard, navegação, emissão de CSRF e logout usam `general`. A emissão de CSRF consome as cotas `general` e global. Retentativas de autenticação consomem a cota se chegarem à aplicação. Um cold start pode acrescentar latência antes da primeira tentativa chegar. As quatro cotas foram mantidas.
- Os contadores vivem no processo e são reiniciados com ele, inclusive em reinícios e cold starts do Render. Instâncias diferentes têm orçamentos separados. A proteção por IP tem alcance limitado contra ataques distribuídos. [Render — Serviços gratuitos](https://render.com/docs/free#spinning-down-on-idle)

## Validação

`RateLimitingTests` executa requisições na aplicação real via TestServer, com SQLite temporário, SMTP substituído e cotas baixas configuradas apenas no ambiente `Testing`. O gate existente em `.github/workflows/verify.yml` executa toda a solução com `tools/verify.sh`.

| Execução local | Resultado |
|---|---|
| Baseline `main` em `e34f809` | 74 aprovados (4 unitários e 70 de integração) |
| Cotas padrão no SHA anterior, com SQLite isolado em `Staging` | Primeiro `429` na 121ª requisição tanto no login quanto na criação de plano. `GET /` também rejeitou na 121ª. |
| Mesma sondagem na implementação corrigida | Login rejeitou na 6ª, criação de plano na 21ª e `GET /` na 121ª. |
| Cotas pequenas no SHA anterior, com apenas a leitura dessas cotas acrescentada à cópia temporária | 16 dos 20 casos HTTP falharam. |
| `bash tools/verify.sh` na implementação corrigida | Restore com cache local, build Release sem avisos e 100 testes aprovados (4 unitários e 96 de integração, incluindo os 20 casos HTTP). |
| Composição descartável com a PR #1 em `6154aad` | 123 testes aprovados. A execução direta de `ContentTransactionTests` aprovou 23 testes, incluindo 12 que exigem PostgreSQL 18.6. |

O código e os testes estão na branch local da Entrega 1.4. O commit complementar está condicionado à confirmação da origem do cliente na cadeia hospedada em ambiente isolado.
