# Entrega 3.8 — Integração e regressão final da Etapa 3

Story compartilhada `entrega-3.8-integracao-regressao-final`. Revisão local em 24/12/2026, com medições registradas em UTC em 25/12. O parecer inicial foi **GO técnico para encerramento formal local da Etapa 3**. A revisão final dos arquivos e referências foi concluída; a Etapa 3 está encerrada tecnicamente no ambiente local. O encerramento não autoriza integração em `main` ou publicação.

## Referências e escopo

| Estado | Backend | Frontend |
|---|---|---|
| Início da Etapa 3 | `316216f2eceb82eab1aa9cbf7d447b571a636994` | `daa44dd3fb3dc0ef337aa7c9fd99b45750fe3b85` |
| Baseline da revisão 3.7 | `33dd0a7df4691470415b4c70e3b0c24da1bf4d3b` | `3b98e4d0cf22e74e6794c308b5dbbf97eb5e2e8d` |
| Final aprovado da 3.7 e HEAD da 3.8 | `81877dc8eaf87a9d4678f9d15f209a13b3a8fe54` | `33867d2eb75374122c71091a19967133a7e7e28d` |

As branches locais `integration/entrega-3.8` partem dos SHAs finais. O trabalho da 3.8 contém coletores, evidências e documentação para revisão, ainda sem commit. As branches `main` e os stashes foram preservados.

A revisão complementar da 3.7 está em [revisão](ENTREGA-3.7-REVISAO.md). A instrumentação adicional permanece optativa, o resumo do plano preserva escopo e snapshot, e a escrita com CSRF inválido exige nova ação do usuário. Os quatro pares intercalados com diagnóstico desligado não repetiram a regressão de login. O protótipo temporário de modelos compilados não demonstrou benefício suficiente e foi descartado. Não houve redução comprovada da hibernação hospedada.

## Consolidação das entregas

- A 3.1 registrou a baseline e as limitações da observação hospedada. As referências históricas permanecem no diagnóstico compartilhado `ENTREGA-3.1-diagnostico.md`.
- A 3.2 reconciliou sessão e respostas concorrentes, conservando a revogação e bloqueando o acesso enquanto a validação é indeterminada.
- A 3.3 ampliou a observabilidade e a recuperação de falhas transitórias. A indisponibilidade do banco mantém a sessão sem conceder acesso antes da validação.
- A 3.4 reduziu trabalho em consultas de dashboard, plano, calendário e conteúdos, e investigou índices e resiliência com PostgreSQL. Os resultados de carga e as decisões sobre índices estão em [3.4.6](ENTREGA-3.4.6.md).
- A 3.5 avaliou navegação, renderização e antecipação de recursos do frontend. A antecipação por intenção preserva o tratamento dos dados pessoais.
- A 3.6 adicionou resumo e cronograma com fallback para os contratos anteriores e reduziu a transferência da tela do plano.
- A 3.7 refinou a consulta do resumo, mediu a inicialização e tornou explícita a nova tentativa após CSRF inválido. A [revisão complementar](ENTREGA-3.7-REVISAO.md) registra os ensaios finais.

## Método da comparação inicial e final

Dois ciclos intercalados, na ordem inicial/final e final/inicial, usam a mesma base PostgreSQL descartável. A massa contém um plano ativo de 365 dias com 31 conclusões, um plano histórico de 30 dias, 24 conteúdos e seis favoritos. A API é Linux ARM64 autocontida, com diagnóstico adicional desligado. O esquema local foi preparado para os dois binários e o histórico de migrations já estava preenchido. A inicialização verificou o histórico sem aplicar alterações de schema.

Cada jornada HTTP tem seis repetições por ciclo e versão. A tabela reúne 12 amostras por versão. O p95 é o percentil de posto mais próximo e inclui a primeira chamada da jornada em cada ciclo. Os bytes são corpos HTTP sem compressão. Os comandos por jornada vêm de `pg_stat_statements` e incluem validação da sessão e outras consultas do processo no intervalo. As contagens são médias dos dois ciclos. O plano inicial usa duas chamadas e o final usa o resumo. O cronograma final usa uma chamada e continua transferindo todos os dias.

[Dados brutos HTTP](evidencias/entrega-3.8/comparacao-inicial-final.json). Os tempos são locais e sensíveis a aquecimento e escalonamento. A massa é pequena e a carga é sequencial.

| Jornada | Inicial p50 / p95 ms | Final p50 / p95 ms | Bytes inicial → final | HTTP inicial → final | SQL por jornada inicial → final |
|---|---:|---:|---:|---:|---:|
| Dashboard | 6.5 / 49.9 | 8.0 / 51.8 | 3740 → 3740 | 1 → 1 | 12 → 10 |
| Plano | 5.5 / 18.2 | 6.2 / 29.5 | 66701 → 1884 | 2 → 1 | 8 → 9 |
| Cronograma | 5.6 / 9.1 | 4.1 / 14.6 | 66701 → 66666 | 2 → 1 | 8 → 7 |
| Histórico | 3.6 / 13.5 | 2.2 / 11.5 | 636 → 636 | 1 → 1 | 4 → 4 |
| Atrasos | 8.0 / 51.7 | 3.6 / 22.0 | 343 → 343 | 1 → 1 | 4 → 4 |
| Simulação | 11.5 / 19.4 | 4.2 / 9.4 | 431 → 431 | 1 → 1 | 4 → 4 |
| Conteúdos | 5.0 / 35.0 | 3.0 / 23.6 | 4865 → 4865 | 1 → 1 | 6 → 6 |
| Detalhe | 3.9 / 39.0 | 3.5 / 40.8 | 1912 → 1912 | 1 → 1 | 8 → 8 |
| Favoritos | 3.5 / 30.2 | 3.0 / 42.6 | 9084 → 9084 | 1 → 1 | 4 → 4 |
| Formações | 5.4 / 19.4 | 5.5 / 14.4 | 5451 → 5451 | 2 → 2 | 10 → 10 |
| Sessão | 3.5 / 8.1 | 2.5 / 9.8 | 187 → 187 | 1 → 1 | 4 → 4 |

O resumo elimina grande parte da transferência na tela do plano. Nesta massa, a próxima leitura fica depois dos sete primeiros dias e exige consulta adicional. Por isso a contagem SQL do resumo final chega a nove por jornada, contra oito nas duas rotas antigas. A 3.7 reduziu uma consulta frente ao resumo da 3.6, conforme o [ensaio com atraso TCP](ENTREGA-3.7.md). A consulta consolidada do dashboard reduziu a contagem observada de 12 para 10, com p50 local maior nesta amostra. Os ganhos de operações distintas não são somados.

O readiness mediano dos dois ciclos foi 994 ms no início e 1.110 ms no final. O login após readiness foi 143 e 122 ms. A CPU acumulada ao fim do conjunto foi de aproximadamente 2,43 e 2,12 s, e o pico de memória foi de 202,2 e 190,2 MiB. A CPU e a memória incluem toda a sequência de jornadas. Duas inicializações por versão não permitem atribuir diferenças ao código. Para a condição de 0,1 CPU e 512 MiB, consultar os [quatro pares da 3.7](evidencias/entrega-3.7/intercalado.json).

## Navegação em Chromium

[Resultados](evidencias/entrega-3.8/navegacao-browser.json) de builds Next de produção, com a API correspondente e o mesmo banco sintético. Dois ciclos intercalados, viewport desktop 1440×900 e mobile 390×844. Cada amostra abre contexto autenticado, visita as páginas na mesma ordem e registra tempo até o seletor de conteúdo. A navegação de dashboard para formações usa o link real. A mediana de duas amostras por versão é descritiva. O coletor também registra transferência, LCP e CLS. Cache do navegador, prefetch e ordem de visita influenciam esses valores.

| Jornada | Desktop inicial → final, ms | Mobile inicial → final, ms |
|---|---:|---:|
| Dashboard | 210 → 213 | 91 → 60 |
| Plano | 101 → 103 | 90 → 50 |
| Cronograma | 98 → 109 | 111 → 86 |
| Histórico | 77 → 49 | 57 → 53 |
| Formações | 100 → 103 | 110 → 113 |
| Detalhe | 169 → 192 | 119 → 67 |
| Favoritos | 46 → 40 | 60 → 30 |
| Dashboard para formações | 34 → 44 | 383 → 644 |

As páginas medidas não apresentaram overflow horizontal nos dois viewports. A navegação por link de dashboard para formações foi mais lenta na candidata nesta amostra, sobretudo no mobile. A variação e o número de amostras impedem concluir regressão sustentada. Os E2E também exercitam larguras menores. Para critérios de acessibilidade e visual, preservar a revisão humana e testes específicos na próxima etapa.

## Segurança, continuidade e compatibilidade

- A suíte PostgreSQL aprovou isolamento de planos, progresso, favoritos e dashboard, autorização administrativa, validação de CSRF, políticas de rate limiting, assinatura HMAC e proteção contra replay. Os testes de identidade confiável cobrem assinatura alterada, origem direta e tolerância temporal.
- A integração real [Chromium, Next, ASP.NET Core e PostgreSQL](evidencias/entrega-3.8/integracao-browser.json) observou dois 503 na preparação de CSRF, recuperação manual e redirecionamento após revogação. Foram dois POSTs de login em duas ações e um POST de logout. A espera artificial de três segundos compõe o tempo de login.
- Os testes de indisponibilidade e os ensaios anteriores de interrupção PostgreSQL verificam 503, reconexão e manutenção da sessão enquanto a validação está indisponível. Uma sessão revogada continua recebendo 401. O health atual indica vida do processo e não consulta continuamente o banco.
- A suíte de concorrência cobre operações repetidas e simultâneas do plano, proteção transacional e materiais omitidos, vazios ou substituídos. Escritas com resultado desconhecido exigem reconciliação explícita antes de nova tentativa. A proteção de chaves persistidas permanece no PostgreSQL.
- O [OpenAPI](evidencias/entrega-3.8/contratos-amd64.json) manteve os 39 caminhos iniciais e os 17 schemas. Foram adicionados os dois GETs de resumo e cronograma, totalizando 41 caminhos. O OpenAPI da 3.6 e o final são iguais em caminhos e schemas. O frontend novo mantém fallback para 404 de rota ausente e propaga 401, 403, 429 e 503. Os clientes antigos continuam usando as rotas legadas.
- A recuperação de senha permanece desabilitada na configuração de produção local validada. O E2E específico verifica login e bloqueio de acesso direto aos formulários. Nenhum envio de e-mail externo foi realizado.
- A publicação Linux AMD64 autocontida iniciou em emulação local e respondeu 200 em sessão, dashboard e resumo. O teste comprova compatibilidade funcional básica do artefato ELF x86-64, sem inferência de desempenho nativo AMD64.

## Gate de qualidade

[Registro de validações](evidencias/entrega-3.8/validacoes.json) e [equivalência da publicação](evidencias/entrega-3.8/equivalencia-publicacao.json).

| Verificação | Resultado |
|---|---|
| Backend Release e PostgreSQL | 4 testes unitários e 335 de integração aprovados, nenhum ignorado |
| Frontend | Typecheck, lint e build de produção aprovados, com três avisos existentes de `img` |
| Chromium E2E | 208 aprovados e um teste adicional de recuperação desabilitada aprovado |
| Integração real | Login, indisponibilidade, recuperação manual, logout e revogação aprovados |
| npm e NuGet | Nenhuma vulnerabilidade reportada pelas fontes consultadas |
| Gitleaks | Nenhum achado nos diffs e arquivos novos dos dois repositórios, com redação integral |
| EF Core | Ambos os snapshots sem alterações pendentes, ferramenta 10.0.9 e runtime 10.0.16 |
| Publicação AMD64 | Inicialização e três leituras autenticadas aprovadas em emulação |

O artefato ARM64 usado nos ensaios da candidata foi comparado com uma nova publicação do HEAD aprovado. Dos 360 arquivos, apenas quatro DLLs e quatro PDBs próprios diferiram em bytes. A comparação de IL, regiões de exceção, metadados normalizados e recursos das quatro assemblies foi igual. As diferenças incluem a revisão Git em `AssemblyInformationalVersion`, os GUIDs derivados e o Source Link dos PDBs. O verificador está em `tools/benchmark/pe-equivalence`.

## Decisões de infraestrutura e índices

Manter a combinação gratuita atual, com confirmação futura de elegibilidade, regiões, limites e controles de cobrança. A [matriz da 3.7](ENTREGA-3.7-INFRAESTRUTURA.md) registra as alternativas examinadas. A hibernação efetiva de Vercel, Render e Neon depende dos provedores e não foi medida nesta entrega. O limite local de CPU é uma aproximação de recursos.

A listagem pública e os recentes do dashboard permanecem candidatos condicionais a índices B-tree. A busca textual com GIN permanece adiada pelo custo de escrita, WAL e espaço observado. Os experimentos e as propostas estão em [3.4.5.1](ENTREGA-3.4.5.1.md) e [3.4.6](ENTREGA-3.4.6.md). Nenhum índice experimental ou migration foi incorporado. Cada eventual índice exige avaliação individual com distribuição representativa, custo de manutenção, espaço e reversão autorizada.

## Riscos residuais e resultados inconclusivos

| Prioridade | Risco e encaminhamento |
|---|---|
| P1 | Cold start hospedado e cotas desconhecidos na janela real. Medir despertar completo e disponibilidade antes de qualquer mudança de infraestrutura. |
| P1 | Resultado ambíguo de escrita durante falha de rede. Manter ação manual e reconciliação de estado, com monitoramento de 503 e revogações. |
| P1 | Identidade do proxy depende da configuração confiável em cada salto. Validar assinatura, origem, limites e rejeição de acesso direto na topologia hospedada antes de publicação autorizada. |
| P2 | Readiness local e navegação por link tiveram amostras finais mais lentas em alguns cenários. Repetir em carga representativa antes de atribuir causa. |
| P2 | Calendário completo ainda transfere o ano inteiro e o resumo pode consultar a próxima leitura fora da primeira página. Medir planos maiores e RTT antes de alterar o contrato. |
| P2 | Paginação profunda e busca dependem da distribuição real. Avaliar os B-trees separadamente e manter GIN adiado. |
| P3 | Alinhar ferramenta EF ao runtime em manutenção autorizada e acompanhar os três avisos de imagens no redesign. |

Os resultados de latência HTTP, CPU, memória e navegação são locais. O ensaio limitado da 3.7 e os benchmarks intermediários têm condições próprias. O resultado de modelos compilados foi inconclusivo quanto a benefício e não justifica manutenção adicional. Não há extrapolação de ganhos para produção.

## Regressões observadas e compensações

O p50 de dashboard, plano e algumas navegações aumentou nesta amostra local. O resumo do plano reduziu bytes e chamadas HTTP, com uma consulta SQL adicional quando a próxima leitura está fora dos primeiros sete dias. No ensaio da 3.7 com atraso TCP, a rota legada de duas chamadas ainda foi mais rápida que o resumo final, com transferência substancialmente maior. A decisão privilegia o payload da tela inicial e preserva o contrato de contingência.

A regressão de login observada na primeira rodada da 3.7 não se repetiu nos quatro pares intercalados. O ensaio de modelo compilado apresentou readiness limitado maior e permanece sem benefício demonstrado. A regressão histórica de carga do dashboard na 3.4.5 teve causa indeterminada, conforme a investigação da [3.4.5.1](ENTREGA-3.4.5.1.md). O comportamento sob carga sustentada e redes reais segue pendente de validação autorizada.

## Plano de validação hospedada futura

1. Após autorização própria, confirmar regiões efetivas, elegibilidade gratuita, cotas, política de cobrança, persistência de chaves e confiança do proxy.
2. Em janela autorizada, coletar tempos de despertar e requisições quentes de login, sessão, dashboard e plano, incluindo p50, p95, máximos e erros. Separar tempo do navegador, proxy, API e banco.
3. Verificar 401, 403, 429, CSRF, revogação e recuperação com contas de teste autorizadas. Conferir a origem assinada em cada salto sem registrar credenciais.
4. Observar CPU, memória, conexões, comandos SQL, transferência e limites de serviço. Avaliar índices apenas com evidência específica e plano de rollback.
5. Integrar o backend antes do frontend por conveniência. A ordem inversa mantém o fallback. Reverter cada aplicação separadamente preserva os contratos existentes. Nenhuma mudança de schema é necessária para a 3.8.

## Armazenamento

O guard registrou [45,056 GB no início](evidencias/entrega-3.8/armazenamento-inicial.json), [43,867 GB antes da limpeza](evidencias/entrega-3.8/armazenamento-antes-limpeza.json) e [45,056 GB depois](evidencias/entrega-3.8/armazenamento-depois-limpeza.json). A [medição final](evidencias/entrega-3.8/armazenamento-final.json) registrou 44,646 GB, com variação de -0,410 GB frente ao início. A reserva de 20 GB foi preservada. A meta de 50 GB permanece pendente. A variação observada após a limpeza foi de 1,189 GB e inclui atividade concorrente do sistema e comportamento do volume.

Foram removidos o laboratório temporário da tarefa, a publicação AMD64 local e caches regeneráveis de compilação Next. O laboratório removeu seus contêineres, rede e volume rotulados. A política efetiva do BuildKit informa reserva de 3 GiB. O inventário Docker indicou 4,919 GB de imagens potencialmente recuperáveis, 2,213 GB de volumes e 223,4 MB de cache recuperável. A propriedade desses recursos não foi comprovada e eles foram preservados. Nenhuma limpeza global foi executada.

## Reprodução local

Prepare os builds históricos e finais em diretórios temporários com os SHAs acima e SDK .NET 10.0.405. Reutilize dependências locais e verifique o guard antes de builds. Compile `tools/benchmark/startup-fixture/StartupFixture.csproj` em Release. Os scripts exigem Docker local com as imagens `postgres:18` e `python:3.12-alpine` disponíveis. O teste AMD64 reutiliza a imagem local `servico-palavra:sp2511-rollback`.

`tools/benchmark/entrega-38-comparacao.py` recebe `--initial`, `--final` e `--output`. O coletor de contratos recebe `--initial`, `--baseline`, `--final`, `--amd64` e `--output`. O coletor de navegação recebe os diretórios de API e web por `--initial-api`, `--final-api`, `--initial-web`, `--final-web` e `--output`. Para Chromium, configure `PLAYWRIGHT_BROWSERS_PATH` e use os builds Next de produção com a recuperação desabilitada.

## Revisão de encerramento local

- Os SHAs de referência foram conferidos nos objetos Git e nas branches de integração dos dois repositórios. As referências locais de `main` e dos stashes foram preservadas.
- Para os SHAs inicial, da 3.7 e final de cada repositório, a leitura do objeto de commit e o recálculo do hash produziram o SHA esperado. A ancestralidade entre essas referências foi confirmada.
- Os arquivos novos foram revisados quanto a escopo, tamanho e conteúdo. A busca complementar por padrões de credenciais e caminhos pessoais não encontrou ocorrências. O Gitleaks anterior está registrado em `validacoes.json`; a revisão não repetiu a suíte ou os benchmarks.
- A publicação das Etapas 3 e 4 permanece conjunta e depende de aprovação final. Nenhuma ação foi executada em produção.
- Na revisão de encerramento, o guard indicou 44,65 GB disponíveis antes da edição e 45,466 GB na medição final de 25/12/2026 às 01:05 UTC. A reserva de 20 GB foi preservada; não foram iniciados builds ou ambientes.

### Riscos residuais aceitos para acompanhamento

| Risco | Encaminhamento |
|---|---|
| Cold start dos provedores gratuitos | Medir despertar e disponibilidade hospedados em janela autorizada. |
| Variações de latência do dashboard | Comparar sob carga representativa e separar tempos de API, SQL e navegador. |
| Navegação mobile sob redes limitadas | Medir jornadas com rede limitada e cache frio e quente na Etapa 4. |
| Transferência integral do cronograma | Preservar contrato; avaliar paginação somente com evidência e aprovação própria. |
| Recuperação de senha desabilitada | Manter bloqueio até decisão específica; não enviar e-mails externos. |

## Preparação da Entrega 4

As recomendações e os critérios de revisão visual estão no documento correspondente do frontend. Preservar os artefatos de design existentes em `_bmad-output/implementation-artifacts`. O redesign permanece fora desta entrega.

Nenhum push, merge em `main`, deploy, migration de produto, acesso à produção ou contratação foi realizado. O custo adicional foi R$ 0.
