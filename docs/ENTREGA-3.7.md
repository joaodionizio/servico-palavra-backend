# Entrega 3.7 — Cold start e infraestrutura gratuita

Story compartilhada `entrega-3.7-cold-start-infraestrutura`. Revisão local em 24/12/2026. As alterações permanecem sem commit nas branches `feat/entrega-3.7-cold-start-infraestrutura` dos dois repositórios.

## Encerramento da 3.6

| Repositório | Baseline revisada | Commit local autorizado |
|---|---|---|
| Backend | `7390d2a64b51155fa4fcee5f64a816590061b86f` | `33dd0a7df4691470415b4c70e3b0c24da1bf4d3b` |
| Frontend | `5dc2f53891b7a740c52c3965dbbfe0e6e7a30923` | `3b98e4d0cf22e74e6794c308b5dbbf97eb5e2e8d` |

A revisão integral incluiu os arquivos novos, o fallback de 404, o comportamento de 401/403/429/503, os GETs autenticados e a negociação gzip. Foi acrescentado `no-store` à rota legada de dias e uma asserção correspondente. A compressão fica limitada aos calendários, sem tokens ou parâmetros refletidos no corpo. As evidências anteriores foram preservadas. Gitleaks não encontrou credenciais nos diffs locais. Os commits foram feitos sobre as branches de 3.6. As branches main e os stashes foram preservados.

## Inicialização

1. O processo Linux carrega o executável .NET, inicializa o runtime e entra em Main. O ensaio mede o tempo externo até o health e os marcos dentro de Main. A parcela anterior a Main inclui criação e agendamento do contêiner e sondagem HTTP. O runtime isolado não foi cronometrado.
2. A configuração lê arquivos e variáveis, registra serviços, Identity, antiforgery, autorização, limites, observabilidade e políticas de manutenção. O host e o pipeline são construídos antes do início do servidor.
3. O contexto EF materializa o modelo na primeira utilização. A primeira abertura PostgreSQL, a verificação do histórico e a execução das migrations existentes pertencem à etapa de schema. O laboratório prepara previamente o schema e o histórico em banco vazio, sem aplicar migrations. A inicialização normal mantém as verificações e a aplicação de migrations que já existiam.
4. O seed valida/cria os papéis e o administrador inicial conforme a configuração. O host inicializa Data Protection persistido em PostgreSQL antes de aceitar tráfego. O serviço de telemetria inicia com o host. O worker de recuperação retorna sem trabalho quando a recuperação está desabilitada.
5. O health torna-se acessível após a inicialização do host. O endpoint atual verifica a vida do processo, sem consulta contínua ao banco. No ensaio de interrupção, a autenticação devolveu 503 e voltou a 200 após a reconexão. O health não representa prontidão contínua do banco. Alterar essa semântica pode provocar reinícios durante falhas ou manutenção e requer avaliação operacional própria.
6. A primeira autenticação verifica CSRF, credenciais e sessão. A primeira leitura do dashboard inclui o custo de aquecimento das consultas e do processo. No frontend, três processos Next de produção foram iniciados localmente até responder a /login. O p50 foi 241,0 ms, p95/máximo 274,8 ms. Isso não mede a inicialização de uma função Vercel.

Migrations, seed necessário, chaves de proteção e configuração de segurança permanecem antes da aceitação de tráfego. Telemetria e trabalho assíncrono não essencial são iniciados pelo host conforme o comportamento existente. Adiar inicializações obrigatórias poderia expor o sistema prematuramente. Não foi identificado trabalho obrigatório que pudesse ser adiado com segurança neste escopo.

## Medições

[Resumo completo por fase, CPU, memória, SQL e transferência](evidencias/entrega-3.7/resumo.md), [baseline](evidencias/entrega-3.7/baseline.json), [candidato final](evidencias/entrega-3.7/candidate.json), [experimento de seed](evidencias/entrega-3.7/seed-experiment.json) e [integração](evidencias/entrega-3.7/integracao-browser.json).

Os valores abaixo são p50, com três rodadas por cenário. O p95 coincide com o máximo nessas rodadas. Os ensaios usam Linux ARM64 em Docker local, PostgreSQL descartável e uma API publicada em Release autocontida. A limitação de 0,1 CPU e 512 MiB é aplicada à API. O banco aquecido e o reinício do PostgreSQL são processos locais. Não há emulação da hibernação, rede, provisionamento, cache ou escalonamento reais dos provedores.

| Métrica | Baseline 3.6 | Candidato final |
|---|---:|---:|
| API fria, banco aquecido, health | 889,3 ms | 1.028,0 ms |
| Login com API aquecida após boot | 113,7 ms | 121,2 ms |
| Dashboard inicial / subsequente | 62,7 / 6,3 ms | 64,1 / 6,6 ms |
| Health com 0,1 CPU e 512 MiB | 27.656,0 ms | 28.630,5 ms |
| Login com limite | 5.298,9 ms | 6.103,7 ms |
| Dashboard inicial / subsequente com limite | 3.104,3 / 403,3 ms | 2.991,0 / 409,6 ms |
| Health com atraso TCP de 15 ms por sentido | 2.104,4 ms | 2.204,5 ms |

A inicialização não melhorou de forma consistente. O pico de memória da API limitada no candidato ficou entre aproximadamente 158,6 e 166,9 MiB, com CPU acumulada de aproximadamente 3,8 a 4,0 s até a coleta. A fase EF/modelo teve p50 de 287,1 ms sem limite e 10.216,0 ms com limite. Schema após a construção explícita do modelo teve p50 de 157,6 ms e 5.792,0 ms, respectivamente. Conexão é parte do tempo de schema ou seed. Seed teve p50 de 128,6 ms e 5.400,2 ms. Data Protection teve p50 de 17,2 ms e 703,6 ms. O tempo acumulado de Main até o host iniciado foi 728,0 ms e 26.598,2 ms. O restante inclui montagem do pipeline e início dos serviços hospedados. Esses valores acumulados não devem ser somados às fases.

O reinício local de PostgreSQL levou 248,9 ms no candidato e o boot subsequente da API 1.015,6 ms. Na interrupção com API aquecida, a consulta de sessão recebeu 503 e a nova leitura após o banco voltar recebeu 200. Uma única rodada não caracteriza distribuição de recuperação.

## Otimização e decisões

Foi reduzido o número de consultas do resumo do Plano Bíblico ao projetar as contagens junto dos sete primeiros dias. A consulta de próxima leitura além dos sete dias permanece quando necessária. O teste de regressão confirma uma consulta para o caso com próxima leitura na primeira página. Os contratos e o isolamento por usuário foram preservados.

Com 15 ms de atraso por bloco e sentido, o resumo anterior teve p50/p95 de 331,8/373,5 ms em sequência e 314,5/332,1 ms com concorrência 4. O candidato teve 288,5/311,0 ms e 272,2/286,0 ms. O total de comandos caiu de 132 para 108 em 12 leituras. A rota legada de duas chamadas teve p50 de 250,8 e 250,2 ms no candidato e transferiu 66.701 bytes por leitura. O resumo transferiu 1.884 bytes. A economia de bytes já existia na 3.6. A redução de consultas melhora o resumo em relação à própria baseline, com a rota legada ainda mais rápida nesse cenário de atraso.

A tentativa de agrupar a consulta de papéis no seed não produziu ganho consistente na inicialização limitada. Foi retirada e o seed anterior foi preservado. A instrumentação de fases é optativa por `STARTUP_DIAGNOSTICS=true`, sem registrar strings de conexão ou dados de usuários. O Npgsql mantém seu pool de conexões padrão. As medições não justificaram alterar timeouts, pool, validações ou a ordem de inicialização. Nenhum serviço foi mantido ativo por chamadas periódicas.

## Autenticação e experiência

A assinatura HMAC é gerada para cada requisição pelo proxy confiável e vincula método e destino. A validade de 120 s e a tolerância futura de 5 s permanecem. O despertar anterior à emissão não consome a validade. Um encaminhamento que aguarde além da validade pode ser rejeitado e precisa de uma nova requisição assinada. Nenhuma assinatura foi ampliada.

A interface existente informa conexão após 5 s e demora após 30 s. A preparação de CSRF pode repetir uma leitura transitória dentro do limite existente. O cliente passou a invalidar o token e exigir nova ação após HTTP 400 de CSRF inválido. Escritas deixam de ser reenviadas automaticamente nessa condição. O ensaio Chromium observou dois 503 de CSRF, recuperação manual após a API voltar, dois POSTs de login bem-sucedidos, um POST de logout e redirecionamento após revogação por alteração do security stamp. O login com espera e recuperação levou 4.379 ms. O dashboard recarregado levou 98 ms. O cenário inclui a espera artificial de 3 s e não representa tempo hospedado.

## Referência histórica

A Entrega 1.5.4 registrou 32,806 s para CSRF, 5,099 s para login e 37,906 s no conjunto, com bootstrap de 13,4 s e Main até porta de 16,8 s. A janela da 1.5.5 registrou login frio de 37,1 s e pico de 187,7 MiB. A 3.1 registrou bootstrap hospedado em dez entradas, p50 14.027,5 ms e p95/máximo 16.033,6 ms, mínimo 12.834,8 ms. A amostra pública de 22,47 s e a ativa de 0,37 s pertencem a outro contexto. As fontes são os registros compartilhados `ENTREGA-1.5.5-runbook.md` e `ENTREGA-3.1-diagnostico.md`. Não houve nova sondagem de produção. Esses números não formam uma distribuição comparável ao laboratório.

## Validação

- Backend Release sem erros ou avisos na compilação. 4 testes unitários e 335 de integração aprovados, com PostgreSQL descartável e schema preparado sem migrations pendentes.
- Snapshots EF de AppDbContext e DataProtectionDbContext sem alterações. A ferramenta EF 10.0.9 emitiu aviso de versão anterior ao runtime 10.0.16.
- Frontend com build, typecheck e lint aprovados. Os 208 E2E Chromium e o teste adicional de recuperação desabilitada passaram. O lint manteve três avisos existentes de uso de img. A alteração do cliente impede reenvio automático de escritas após CSRF inválido e conta com regressão E2E.
- Chromium, Next, ASP.NET Core e PostgreSQL integrados localmente. Fluxos de login, logout, revogação e recuperação validados. Os endpoints anteriores e novos, cache, gzip e isolamento estão cobertos pelos testes de segurança.
- Auditorias NuGet e npm sem vulnerabilidades reportadas pelas fontes consultadas. Gitleaks sem achados nos diffs locais. Nenhuma dependência de produto foi adicionada.
- [Matriz de infraestrutura](ENTREGA-3.7-INFRAESTRUTURA.md). Recomenda-se manter a arquitetura e avaliar localização e quotas numa janela futura autorizada.

## Reprodução e integração

Revisar ambos os repositórios e integrar o backend primeiro por conveniência. O frontend pode ser integrado independentemente. Não há mudança de contrato público ou schema nesta story. A reversão do frontend restaura o comportamento anterior de retry de CSRF, que precisa ser considerado na revisão de segurança. A reversão consiste em reverter as alterações locais do repositório afetado, sem migração de dados. A publicação de qualquer lado depende de autorização própria.

O laboratório usa `tools/benchmark/startup-fixture`, `entrega-37-lab.py`, `entrega-37-integracao.py`, `entrega-37-testes.py` e `entrega-37-resumo.py`. Os scripts exigem Docker local, imagens previamente disponíveis, publicação Linux ARM64 e build de Release do frontend. O laboratório rotula os recursos temporários e verifica a propriedade antes de removê-los. A integração utiliza TLS local e credenciais sintéticas temporárias.

## Validação hospedada futura

Em janela explicitamente autorizada, confirmar regiões efetivas, elegibilidade dos planos, cotas e bloqueios de cobrança. Coletar marcos de inicialização e latência de autenticação com correlação redigida, sem sondagens artificiais periódicas. Comparar acessos naturais frios e quentes, com amostra e janela declaradas. Verificar 503, 429, sessão, CSRF e manutenção com contas e ambiente aprovados. Medir RTT entre API e banco e validar o efeito de eventual aproximação regional antes de propor migração. Definir rollback, backup e responsáveis antes de qualquer mudança de infraestrutura. Nenhuma dessas ações hospedadas foi executada.

## Parecer

**NO-GO para iniciar automaticamente a Entrega 3.8.** A segurança e a compatibilidade locais passaram, e o resumo passou a exigir menos consultas. A meta de reduzir o primeiro acesso ainda não demonstrou melhora na inicialização com CPU limitada. A variabilidade de três rodadas e a ausência de dados hospedados atuais impedem afirmar redução de cold start. Recomenda-se revisão do candidato e decisão explícita sobre uma janela de validação hospedada ou aceitação do risco residual. A 3.8 não foi iniciada.

## Armazenamento

O storage-guard registrou 46,28 GB disponíveis na verificação inicial com previsão de pico adicional de 4 GB e reserva de 20 GB. O BuildKit apresentou política efetiva com reserva de 3 GiB. Foram reutilizadas imagens ARM64 existentes, com Gitleaks AMD64 executado apenas durante a auditoria.

Antes da limpeza seletiva havia 45,4656 GB disponíveis e depois 45,8752 GB. A variação observada foi de +0,4096 GB. Os arquivos [antes da limpeza](evidencias/entrega-3.7/armazenamento-antes-limpeza.json) e [depois](evidencias/entrega-3.7/armazenamento-depois.json) preservam as medições do volume. Snapshots e outros processos podem alterar a leitura. A meta de 50 GB permanece pendente, com a reserva operacional preservada.

Foram removidos os diretórios temporários exclusivos da 3.7, as publicações locais descartáveis, o cache NuGet e os navegadores baixados para o ensaio, além de bin/obj da nova fixture. Os contêineres, redes e volumes do laboratório foram removidos após verificação de propriedade. O cache compartilhado, os demais projetos, as dependências existentes e os stashes foram preservados. Não houve limpeza global.

## Preparação para repetir os ensaios

A partir da raiz do backend, compilar a fixture com `dotnet build tools/benchmark/startup-fixture/StartupFixture.csproj -c Release`. Publicar a API com `dotnet publish src/ServicoPalavra.Api -c Release -r linux-arm64 --self-contained true -o /private/tmp/sp37-final`. Preparar o build de produção do frontend com recuperação de senha desabilitada. As imagens locais `postgres:18` e `python:3.12-alpine` são reutilizadas sem pull. O ensaio de navegador requer Chromium do Playwright instalado e a variável `PLAYWRIGHT_BROWSERS_PATH` apontando para sua instalação.

O laboratório recebe `--publish` e `--output`. O script de integração recebe os mesmos argumentos. O script de testes usa o schema descartável preparado pela fixture. O resumo é regenerado com `python3 tools/benchmark/entrega-37-resumo.py`. Antes de repetir builds ou benchmarks, consultar o storage-guard compartilhado e a política de armazenamento do projeto.

Para repetir a baseline, publicar o SHA de backend indicado no encerramento da 3.6 em checkout isolado e passar a publicação ao laboratório da 3.7. O experimento de seed está preservado nas amostras para comparação. Os tempos variam conforme a máquina, o Docker e a carga concorrente.

A validação adicional do cliente exigiu reconstruir o frontend e repetir a integração. Na última limpeza, o volume passou de 44,2368 GB para 45,0560 GB livres, com variação observada de +0,8192 GB. A medição final ficou abaixo dos 46,28 GB iniciais e da meta de 50 GB. As medições desse ciclo estão em [antes](evidencias/entrega-3.7/armazenamento-antes-limpeza-final.json) e [depois](evidencias/entrega-3.7/armazenamento-depois-final.json). A variação total do volume também depende de outros processos e snapshots.
