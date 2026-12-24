# Entrega 3.4.6 — Validação consolidada da Etapa 3.4

## Parecer

**GO local para a Entrega 3.5**, sujeito à revisão e integração deliberada dos commits. A 3.5 não foi iniciada. A validação ocorreu em ambientes locais descartáveis e não autoriza publicação, deploy ou aplicação de índices.

## Versões e decisões

A comparação usa o backend `1a4c033f8cecbba17a98cb266289fd1f38ab3c14` e o frontend `d5d927f592b2f26868ca718dffc4a8f20736429e` como baseline. O frontend permaneceu nesse mesmo commit. As branches locais dos dois repositórios são `integration/entrega-3.4.6`.

O backend incorpora os commits `c43ee30` de diagnóstico, `6bb91b2` da consulta consolidada do dashboard, `5287a52` da projeção do calendário, `def5750` da projeção e paginação de conteúdos, `d63e620` da documentação 3.4.5, `9381e43` do tratamento PostgreSQL e `aadc26d` da documentação 3.4.5.1. A ancestralidade de `d63e620c23a90e9c7d1b80dd1223196a541fbdf2` foi confirmada. O relatório presente acompanha o commit documental da 3.4.6.

A consulta consolidada do dashboard permanece. A projeção dos campos necessários ao calendário reduz a materialização de entidades nas leituras de atrasos e simulação. As confirmações continuam usando as transações e os bloqueios existentes. A listagem de conteúdos projeta os resumos, evita carregar o criador e usa o identificador como desempate da ordenação. A paginação por deslocamento e a contagem permanecem.

| Proposta | Decisão |
|---|---|
| B-tree da ordenação da listagem pública | Candidata prioritária sob condições, mediante validação de frequência, latência e custo de escrita em carga representativa. |
| B-tree de recentes do dashboard | Candidata prioritária sob condições, mediante validação sustentada de latência e custo de manutenção. |
| GIN com pg_trgm | Adiada até haver evidência representativa de necessidade. O custo de escrita e WAL foi observado na 3.4.5.1. |
| Aplicação de índices experimentais ao produto | NO-GO. Nenhum índice experimental, migration ou mudança de schema foi incorporado. |

Os planos, tamanhos e custos de escrita das variantes isoladas estão no [relatório 3.4.5.1](ENTREGA-3.4.5.1.md) e nas [evidências](evidencias/entrega-3.4.5.1/resumo.md). O HTTP 500 original da 3.4.4 permanece encerrado como incidente não reproduzido e de causa indeterminada. O HTTP 500 reproduzido após interromper o PostgreSQL foi confirmado separadamente como falha de tratamento da indisponibilidade.

## Método e resultados

Duas APIs Release foram executadas no host ARM64 contra o mesmo PostgreSQL 18 descartável em Docker ARM64. A massa continha 30.525 conteúdos, 68.255 dias de planos e 42.892 registros de progresso. Doze usuários sintéticos representaram planos ativos de um a três anos e histórico. A massa inclui conteúdos privados e publicados, descrições longas e buscas amplas e seletivas.

O ensaio aqueceu as rotas e alternou a ordem das versões em quatro rodadas, com concorrência 1, 4 e 12. Cada grupo teve 12 requisições. As 3.456 requisições medidas retornaram 200. Os corpos das 11 rotas de leitura coincidiram para os 12 usuários após retirar o token variável da simulação. Os testes de confirmação e repetição idempotente retornaram 200 nas duas versões, em planos sintéticos equivalentes de um ano.

A tabela mostra a mediana dos percentis e da vazão das quatro rodadas com concorrência 12. Os nomes correspondem às operações do [ensaio completo](evidencias/entrega-3.4.6/comparacao.jsonl). A [tabela CSV](evidencias/entrega-3.4.6/resumo-medicoes.csv) inclui as três concorrências, faixa de p95, CPU, memória, SQL, aberturas, alocações e transferência.

| Operação | p50 ms | p95 ms | req/s | Rodadas com p95 menor |
|---|---:|---:|---:|---:|
| login | 69.7 → 62.9 | 73.8 → 75.7 | 160.1 → 156.5 | 2/4 |
| me | 3.7 → 3.7 | 4.4 → 4.2 | 2296.7 → 2341.2 | 2/4 |
| dashboard | 25.8 → 25.8 | 30.4 → 30.7 | 382.3 → 379.1 | 1/4 |
| active | 5.5 → 4.6 | 6.3 → 6.0 | 1671.2 → 1657.7 | 2/4 |
| history | 3.9 → 3.8 | 4.4 → 4.2 | 2202.2 → 2267.4 | 2/4 |
| days | 6.6 → 6.7 | 8.6 → 8.4 | 1222.5 → 1272.9 | 1/4 |
| delays | 14.7 → 8.3 | 20.0 → 10.6 | 576.4 → 1021.9 | 4/4 |
| simulation | 11.2 → 8.2 | 18.8 → 10.9 | 610.8 → 986.4 | 4/4 |
| position | 5.6 → 6.4 | 6.6 → 7.3 | 1592.4 → 1455.7 | 2/4 |
| contents | 34.6 → 32.8 | 38.8 → 39.3 | 297.3 → 294.0 | 3/4 |
| filter | 100.6 → 104.9 | 127.7 → 125.8 | 93.8 → 94.5 | 2/4 |
| deep_page | 145.1 → 66.8 | 160.5 → 84.9 | 74.2 → 139.0 | 4/4 |

As setas representam baseline e final. A última coluna conta rodadas em que o p95 final foi menor. Cada p95 de rodada usa 12 amostras e se aproxima do máximo observado, portanto diferenças pequenas têm alta incerteza.

Os ganhos mais consistentes nessa carga foram atrasos, simulação e página profunda. A página profunda reduziu p95 de 160,5 para 84,9 ms e tráfego PostgreSQL de cerca de 57.150 para 7.890 bytes enviados pelo banco por requisição. A listagem inicial reduziu esse tráfego de cerca de 57.309 para 8.049 bytes, com p95 próximo da baseline. A consulta de atrasos reduziu p95 de 20,0 para 10,6 ms e o envio do banco de aproximadamente 168.863 para 64.954 bytes por requisição. A simulação reduziu p95 de 18,8 para 10,9 ms. A posição atual apresentou piora pontual de p95 de 6,6 para 7,3 ms em duas das quatro rodadas, sem ganho demonstrado.

O dashboard passou de seis para cinco comandos EF por requisição, com p95 de 30,4 para 30,7 ms sob concorrência 12. A redução de comandos foi observada, enquanto o ganho de latência nessa massa permanece inconclusivo. O ensaio anterior com índices experimentais teve condições e limites de CPU diferentes. Seus resultados não são somados aos percentuais desta comparação.

A confirmação isolada levou 59,8 ms na baseline e 87,4 ms na final, com repetição em 5,1 e 6,1 ms respectivamente. Uma amostra por versão é insuficiente para concluir diferença de desempenho de escrita. A confirmação foi idempotente em ambos os casos.

O hook de diagnóstico mediu CPU do processo, RSS, alocações, comandos e aberturas EF. O PostgreSQL forneceu tempo de execução, linhas, blocos e WAL por `pg_stat_statements`. O cgroup do contêiner forneceu CPU, memória e bytes de rede. Os bytes HTTP representam corpos, sem cabeçalhos. A captura de conexões físicas é uma amostra antes e depois de cada bloco. A [amostra SQL](evidencias/entrega-3.4.6/sql-consultas.jsonl) contém até cinco instruções normalizadas por rota e versão na primeira rodada sequencial.

A baseline e a final compartilharam CPU e banco locais. As medições incluem o custo da instrumentação, do cliente HTTP e das conexões locais. A memória RSS é observada ao fim do bloco e sofre influência do histórico do processo. O ensaio não representa limites de recursos, rede ou carga de produção. Ganhos de cenários distintos não foram somados.

## Resiliência e segurança

A revisão integral dos quatro arquivos da correção confirmou a classificação restrita de falhas PostgreSQL por SQLSTATE e exceções transitórias do Npgsql. Cancelamento pelo cliente recebe tratamento próprio. SQLSTATE 08007 mantém o erro geral 500 porque o resultado da transação pode ser desconhecido. Erros inesperados continuam no tratamento geral. A resposta 503 usa mensagem genérica e não expõe credenciais ou detalhes internos. Nenhuma escrita recebe reenvio automático.

A validação da identidade continua dependente do usuário e do security stamp. Durante indisponibilidade, a autorização fica bloqueada e o cookie permanece. Após recuperação, o mesmo cookie volta a funcionar. A revogação confirmada retorna 401. O proxy existente mantém sua política de leitura limitada e não repete escritas.

Na comparação direta, interromper o banco retornou 500 para `auth/me` e dashboard na baseline e 503 na final. Ambas recuperaram `auth/me` após reiniciar o banco. A [validação integrada](evidencias/entrega-3.4.6/integrada.jsonl) usou Chromium, o proxy Next.js real e um encaminhador local que assina a identidade para o backend. Login, navegação, dashboard, plano, 365 dias, atrasos e simulação retornaram 200. Durante a interrupção, leitura e escrita retornaram 503, não houve redirecionamento ao login e o hash do calendário e progresso permaneceu igual. O cookie foi preservado e a revogação posterior retornou 401. HMAC inválido retornou 403 e o proxy descartou a identidade fornecida pelo cliente. Recuperação de senha desabilitada retornou 503.

## Compatibilidade e validações

- Backend Release com PostgreSQL obrigatório, quatro testes unitários e 334 de integração aprovados, sem ignorados.
- Frontend com typecheck, lint e build aprovados. Foram aprovados 206 E2E Chromium em desenvolvimento e um E2E específico com recuperação desabilitada. A tentativa inicial com build de produção foi descartada porque a configuração de produção desabilita a recuperação de senha por definição.
- Auditorias npm e NuGet sem vulnerabilidades reportadas pelas fontes consultadas. Gitleaks não encontrou segredos no diff histórico da baseline até a versão aprovada. O diff documental final também passa por verificação antes do commit.
- OpenAPI estrutural sem diferenças em paths, componentes e segurança. [Baseline](evidencias/entrega-3.4.6/openapi-baseline.json), [final](evidencias/entrega-3.4.6/openapi-final.json) e [diff](evidencias/entrega-3.4.6/openapi-diff.json).
- EF Core informou ausência de alterações pendentes no modelo e snapshot. A ferramenta 10.0.9 emitiu aviso de versão anterior ao runtime 10.0.16.
- Builds Docker Linux ARM64 e AMD64 executados em sequência. Ambas as imagens passaram no health check HTTP 200 contra o PostgreSQL descartável. AMD64 foi executado por emulação local. [Registro de validações](evidencias/entrega-3.4.6/validacoes.json).

## Recursos e armazenamento

A política BuildKit apresentou reserva de 3 GiB. O pico observado durante os builds foi de 46,28 GB livres, acima da reserva operacional de 20 GB. Após a remoção das imagens, contêiner e volume rotulados da tarefa, diretórios temporários e 45 registros privados do cache dos builds identificados por ID, o storage-guard registrou 52,0192 GB livres. A meta de 50 GB foi recuperada. A medição reflete o volume físico e pode variar com snapshots e outros processos. Nenhum cache compartilhado foi removido. [Antes](evidencias/entrega-3.4.6/storage-before.json) e [depois](evidencias/entrega-3.4.6/storage-after.json).

## Riscos e backlog

| Prioridade | Item |
|---|---|
| P1 | Monitorar 503, recuperação e erros de resultado de transação desconhecido. Manter reconciliação explícita para escritas ambíguas. |
| P2 | Reavaliar dashboard sob CPU limitada e carga sustentada representativa. A consulta consolidada permanece. |
| P2 | Validar os dois B-tree individualmente com distribuição realista e custos de escrita antes de qualquer proposta de migration e reversão. |
| P2 | Avaliar paginação profunda e busca textual com volumes representativos. GIN permanece adiado. |
| P3 | Alinhar a versão da ferramenta EF com o runtime em manutenção autorizada. |

Não houve push, merge em main, deploy, acesso à produção, migration de produto ou contratação. Custo adicional de R$ 0.

## Reprodução local

Os scripts estão em `tools/benchmark/entrega-346-*`. Prepare as dependências existentes e os builds Release em ambiente local. O laboratório requer Docker ARM64, PostgreSQL 18, .NET 10 e Chromium Playwright. O script do laboratório usa somente recursos rotulados e segredos sintéticos temporários.

1. Verifique a reserva com `storage-guard.py check --need-gb N` antes de builds e cargas.
2. Compile o backend Release, o projeto `entrega-346-metrics/Metrics.csproj` e o Next.js com `NEXT_PUBLIC_API_URL=/api/backend` e recuperação desabilitada.
3. Inicie `python3 tools/benchmark/entrega-346-lab.py start` e execute `entrega-346-lab.py seed`. Execute `entrega-346-integrada.cjs` com o módulo Playwright disponível no NODE_PATH.
4. Extraia a baseline com `git archive` em diretório temporário, compile-a em Release e informe o diretório a `entrega-346-comparar.py --baseline DIRETORIO`. Redirecione a saída para `comparacao.jsonl` e execute `entrega-346-resumo.py`.
5. Encerre o laboratório com `entrega-346-lab.py clean`. Para os E2E, use a configuração `entrega-346-playwright.cjs` com `SP346_WEB_ROOT` apontando ao checkout frontend e repita com `TEST_PASSWORD_RECOVERY_DISABLED=true` para o teste específico.

Os scripts de comparação interrompem deliberadamente o PostgreSQL descartável e confirmam reajustes sintéticos. Não devem ser apontados para bancos externos.
