# Serviço da Palavra — Backend

> API REST em C# e ASP.NET Core para uma plataforma de formação bíblica, espiritual e pastoral, com usuários reais e versão V14 em produção.

[**Frontend Next.js**](https://github.com/joaodionizio/servico-palavra-frontend) · [**Release v14**](https://github.com/joaodionizio/servico-palavra-backend/releases/tag/v14) · [CI](https://github.com/joaodionizio/servico-palavra-backend/actions)

A aplicação atende usuários reais; o endereço de produção não é divulgado nesta documentação de portfólio.

## Visão do projeto

O backend concentra autenticação, autorização, administração de conteúdos e o domínio de leitura bíblica, incluindo a geração e o reajuste de planos individuais sem descartar históricos concluídos. A implantação separa a aplicação web, a API e o banco relacional.

```mermaid
flowchart LR
    U["Navegador"] --> W["Next.js · Vercel"]
    W -->|"HTTPS · proxy de mesma origem"| A["ASP.NET Core · Render"]
    A --> APP["Application"]
    APP --> D["Domain"]
    A --> INF["Infrastructure · EF Core / Identity"]
    INF --> DB[("PostgreSQL · Neon")]
```

## Engenharia em destaque

| Desafio | Solução implementada |
|---|---|
| Organizar regras de negócio | Arquitetura em camadas com Domain independente, Application para casos de uso e Infrastructure para persistência. |
| Proteger usuários reais | ASP.NET Core Identity, cookies HttpOnly, antiforgery, autorização por perfil e titularidade, rate limiting e identificação assinada no ingresso. |
| Preservar progresso | Calendário adaptativo recalcula leituras pendentes e preserva histórico; geração usa uma sequência pastoral e catálogo bíblico. |
| Evoluir contratos | Resumo e cronograma agregados, com compatibilidade entre versões do cliente e da API. |
| Publicar com segurança | CI com PostgreSQL descartável, build Docker linux/amd64, verificação de segredos e ensaio de backup e rollback. |

## Resultados da V14

| Evidência | Resultado registrado |
|---|---|
| Testes | 4 unitários + 337 integrações no passe completo com PostgreSQL |
| Resumo do plano | 66.701 → 1.884 bytes (redução de aproximadamente 97,2%); 2 → 1 requisição |
| Latência do resumo (p95 local) | 18,2 → 29,5 ms; o ganho de transferência coexistiu com aumento de latência |
| Ensaio de restauração | 32 tabelas, 7 migrations, 54 índices e 22 chaves estrangeiras conferidos |
| CI | Build Release, testes, auditoria NuGet, Docker linux/amd64 e Gitleaks |

Os números de transferência e latência vêm do benchmark local da [Entrega 3.8](docs/ENTREGA-3.8.md); não representam uma garantia de desempenho em produção. O [relatório de homologação da V14](docs/V14.md) registra as provas, metodologia e limitações, incluindo a validação em produção restrita a leituras e testes sem persistência de dados de negócio.

## Contrato publicado

| Recurso | Operação do cliente | Garantia esperada |
|---|---|---|
| Identidade | Consultar a sessão em `/api/auth/me` | Sem sessão válida, responder 401. Validar titular, estado ativo e autorização a cada operação. |
| Conteúdos | Listar formações, categorias e materiais | Alterações administrativas exigem o papel correspondente. Distinguir materiais omitidos, lista vazia e substituição. |
| Leitura | Consultar resumo, cronograma e histórico | Limitar o plano ao titular e preservar o histórico nos reajustes. |
| Segurança | Obter CSRF antes das mutações | Assinar identidade no proxy, exigir antiforgery e limitar requisições. Recuperação desativada. |

O Render usa publicação manual. A janela V14 introduziu `operator-network` para permitir login controlado sob proteção integral da Vercel. A produção normal usa `open` com assinatura obrigatória nas rotas da política de autenticação. Consulte [o procedimento](docs/V14.md) antes de mudar o modo.

## Funcionalidades

- Cadastro, login, logout e atualização do perfil.
- Gestão e publicação de conteúdos e categorias.
- Favoritos e progresso individual de conteúdos.
- Dashboard com informações do usuário.
- Geração de planos bíblicos com sequência pastoral, distribuição da carga de leitura e continuidade do progresso.
- Administração com permissões por perfil: `Usuario`, `Admin` e `Coordenador`.

## Decisões de engenharia

| Decisão | Aplicação no projeto |
| --- | --- |
| Arquitetura em camadas | Controllers na API, casos de uso na Application, entidades na Domain e persistência na Infrastructure. |
| Sessão com Identity e cookies HttpOnly | Autenticação sem retornar token de sessão no corpo da resposta. Escritas exigem token CSRF. |
| Autorização no backend | Permissões administrativas verificadas na API; identificação do usuário obtida da sessão. |
| EF Core com dois providers | SQLite para desenvolvimento/testes e PostgreSQL para produção. |
| Plano bíblico baseado em catálogo | Capítulos cadastrados e sequência pastoral orientam a geração; testes verificam ordem, duração e continuidade. |
| Mídia por URLs externas | A API armazena metadados e referências, evitando hospedar arquivos de áudio e vídeo nesta fase. |

Consulte os detalhes e limites em [Arquitetura](docs/ARCHITECTURE.md), [Plano bíblico](docs/BIBLE_PLAN.md) e [Estratégia de mídia](docs/MEDIA_STRATEGY.md).

## Stack

- **Backend:** C#, .NET 10 LTS, ASP.NET Core.
- **Persistência:** Entity Framework Core 10, PostgreSQL e SQLite.
- **Autenticação:** ASP.NET Core Identity, cookies HttpOnly e antiforgery.
- **API e operação:** Swagger/OpenAPI em desenvolvimento, middleware global de exceções, CORS, rate limiting e endpoint de health check.
- **Empacotamento:** Dockerfile.

## Organização da solução

| Projeto | Responsabilidade |
| --- | --- |
| [ServicoPalavra.Api](src/ServicoPalavra.Api) | Controllers, configuração HTTP, autenticação/autorização e middleware. |
| [ServicoPalavra.Application](src/ServicoPalavra.Application) | Contratos, DTOs e serviços com os fluxos de negócio. |
| [ServicoPalavra.Domain](src/ServicoPalavra.Domain) | Entidades e enums, sem referência aos demais projetos. |
| [ServicoPalavra.Infrastructure](src/ServicoPalavra.Infrastructure) | EF Core, repositórios, Identity, importação e seed. |
| [Testes unitários](tests/ServicoPalavra.UnitTests) | Validações e consistência dos dados de entrada. |
| [Testes de integração](tests/ServicoPalavra.IntegrationTests) | API, segurança, persistência, importação e geração de planos. |

## Executar localmente

Pré-requisitos: **SDK .NET 10.0.405** (veja `global.json`) e Git. Execute os comandos a partir da raiz do repositório.

```bash
git clone https://github.com/joaodionizio/servico-palavra-backend.git
cd servico-palavra-backend
dotnet restore ServicoPalavra.sln
dotnet build ServicoPalavra.sln
dotnet dev-certs https --trust
```

Inicie com o perfil HTTPS:

```bash
dotnet run --project src/ServicoPalavra.Api/ServicoPalavra.Api.csproj --launch-profile https
```

- Swagger: https://127.0.0.1:5051/swagger
- Health check: https://127.0.0.1:5051/health
- O provider padrão é SQLite. Fora do ambiente `Testing`, SQLite usa `EnsureCreated`; PostgreSQL usa migrations no startup.
- O certificado de desenvolvimento pode exigir autorização do sistema e configuração adicional em Linux.

### Administrador local (opcional)

O seed cria as roles. Um administrador só é criado quando as três configurações abaixo estão preenchidas. Em Bash, forneça-as por variáveis de ambiente:

```bash
export INITIAL_ADMIN_EMAIL="admin@servicopalavra.local"
export INITIAL_ADMIN_NAME="Admin Local"
read -r -s -p "Senha do administrador local: " INITIAL_ADMIN_PASSWORD
printf '\n'
export INITIAL_ADMIN_PASSWORD
dotnet run --project src/ServicoPalavra.Api/ServicoPalavra.Api.csproj --launch-profile https
```

Para outros shells, configure as mesmas três variáveis de ambiente antes de iniciar a API.

Após encerrar a API, remova as variáveis da sessão com `unset INITIAL_ADMIN_EMAIL INITIAL_ADMIN_NAME INITIAL_ADMIN_PASSWORD`. Se o e-mail já existir, o seed não altera o usuário.

A inicialização atual carrega JSON, variáveis de ambiente e argumentos; não carrega `user-secrets` nem arquivos `.env` automaticamente.

### Fluxo de autenticação

1. Obtenha um token com `GET /api/auth/csrf` e preserve os cookies.
2. Envie o token no header `X-CSRF-TOKEN` nas operações de escrita, inclusive login, cadastro e logout.
3. Após autenticar, preserve o cookie de sessão nas requisições seguintes.

Consulte [API](docs/API.md) e [Segurança](docs/SECURITY.md) para os contratos e configurações.

## Testes automatizados

```bash
bash tools/verify.sh
```

O script restaura a solução com auditoria NuGet direta e transitiva, compila em Release e executa os testes. Os testes do modelo EF Core comparam os dois snapshots PostgreSQL sem abrir uma conexão.

Exemplos de comportamentos verificados na suíte:

- [Segurança](tests/ServicoPalavra.IntegrationTests/SecurityTests.cs): login, bloqueio por tentativas inválidas, CSRF e restrição de operações administrativas.
- [Geração de planos](tests/ServicoPalavra.IntegrationTests/BiblePlanGenerationTests.cs): ordem pastoral, duração, capítulos existentes e continuidade/reinício.
- [URLs externas](tests/ServicoPalavra.UnitTests/ExternalUrlValidatorTests.cs): rejeição de esquemas inadequados e validação de origem.

## Banco de dados e migrations

Para PostgreSQL, configure por variáveis de ambiente:

```bash
export DATABASE_PROVIDER=postgresql
export ConnectionStrings__DefaultConnection="<connection string do seu ambiente>"
```

Para criar uma migration, com a ferramenta `dotnet-ef` da linha 10.0.x instalada:

```bash
dotnet ef migrations add NomeDaMigration \
  --project src/ServicoPalavra.Infrastructure \
  --startup-project src/ServicoPalavra.Infrastructure \
  --output-dir Persistence/Migrations
```

Para aplicar:

```bash
dotnet ef database update \
  --project src/ServicoPalavra.Infrastructure \
  --startup-project src/ServicoPalavra.Infrastructure
```

A factory design-time permite usar Infrastructure como startup sem inicializar a API. Não versione connection strings reais. Mais detalhes em [Banco de dados](docs/DATABASE.md).

A base bíblica não é importada no startup normal. O modo de importação e seus requisitos estão em [Deploy](docs/DEPLOY.md) e [Exemplos](docs/examples/README.md).

## Deploy

O repositório possui [Dockerfile](Dockerfile) e instruções para Render com PostgreSQL/Neon.

Configure `ASPNETCORE_ENVIRONMENT`, `DATABASE_PROVIDER`, `ConnectionStrings__DefaultConnection` e `ALLOWED_ORIGINS` no provedor. As variáveis de administrador são destinadas ao bootstrap controlado. A API aceita `PORT`, `ASPNETCORE_URLS` ou `urls`.

Consulte [Deploy](docs/DEPLOY.md) para configuração, importação e validação operacional.

## Documentação

| Guia | Conteúdo |
| --- | --- |
| [Arquitetura](docs/ARCHITECTURE.md) | Camadas, dependências e fronteiras dos módulos. |
| [API](docs/API.md) | Endpoints e contratos. |
| [Segurança](docs/SECURITY.md) | Sessão, CSRF, autorização e configurações. |
| [Plano bíblico](docs/BIBLE_PLAN.md) | Sequência pastoral e regras de geração. |
| [Banco de dados](docs/DATABASE.md) | Providers e migrations. |
| [Deploy](docs/DEPLOY.md) | Configuração operacional e importação. |
| [Contrato de conteúdo](docs/CONTENT_CONTRACT.md) | Campos e regras dos conteúdos formativos. |
| [Mídia](docs/MEDIA_STRATEGY.md) | Metadados e URLs externas. |

