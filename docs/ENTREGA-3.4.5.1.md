# Entrega 3.4.5.1 — Investigação complementar

## Parecer

**NO-GO para iniciar a 3.4.6 neste momento.** A investigação local foi concluída e a correção de indisponibilidade está disponível para revisão. O parecer aguarda revisão deliberada dessa alteração de produto e a validação de integração prevista na governança. Nenhum índice experimental foi incorporado ao produto. A 3.4.6 permanece sem execução.

## Encerramento da 3.4.5 e baseline

O commit documental local autorizado é `d63e620c23a90e9c7d1b80dd1223196a541fbdf2`, com a mensagem `docs(perf): record delivery 3.4.5 PostgreSQL diagnostics`. Seu pai é `def57504d7a5c7d0bf9e73f3d1385762291070b9`. A ancestralidade foi confirmada com `git merge-base --is-ancestor`. A revisão do diff incluiu 58 arquivos, distribuídos em 42 documentos e evidências, 14 ferramentas e dois arquivos de gestão. O diff não contém arquivos de produto ou testes. O diff preparado passou por `git diff --check` e pela verificação de segredos com Gitleaks sem ocorrências.

A branch local `feat/entrega-3.4.5.1-investigacao-complementar` foi criada nesse commit. A `main` do backend permaneceu em `99c7a2d8325c168098d3fc4df430c041e35fcd33`. O frontend permaneceu em `d5d927f592b2f26868ca718dffc4a8f20736429e`. As branches anteriores e os stashes dos dois repositórios foram preservados. As referências remotas locais foram inspecionadas. Não houve push, merge, deploy ou consulta à produção.

## Escopo e integração

A story `ENTREGA-3.4.5.1` cobre índices experimentais isolados, consulta do dashboard e resiliência PostgreSQL. Os critérios são comparar variantes com massa idêntica, verificar respostas e custos, reproduzir falhas controladas, preservar a validação de sessão e registrar decisões e limitações.

A alteração de produto está restrita ao tratamento de indisponibilidade no backend. Falhas PostgreSQL reconhecidas recebem HTTP 503, inclusive durante validação de identidade. A autorização continua dependente da confirmação do usuário e do security stamp. Uma falha temporária não revoga nem renova o ticket. A revogação confirmada continua retornando 401. Erros permanentes e o SQLSTATE 08007, que indica resultado de transação desconhecido, permanecem no tratamento geral. Não foram adicionadas retentativas, alteração de CSRF, HMAC, rate limiting ou transações.

O frontend existente já trata 503 na revalidação como indisponibilidade e mantém a sessão em estado de carregamento até nova confirmação. O código e o contrato de sucesso permanecem compatíveis. A integração proposta começa pela revisão do backend e pela verificação de CI quando houver autorização para publicar. O frontend não requer mudança para receber o novo estado de falha. A reversão consiste em reverter a alteração coesa do backend após avaliação do impacto sobre os códigos HTTP.

## Laboratório e método

O PostgreSQL 18.6 ARM64 foi executado em contêiner descartável com volume rotulado, 1 CPU e 1 GiB de memória. As APIs .NET 10 ARM64 usaram 0,1 CPU e 512 MiB cada. O volume era necessário para testar reinicialização e foi removido ao final. As migrations existentes foram aplicadas pelo bootstrap somente nos bancos descartáveis.

A massa manteve 30.525 conteúdos e 67.525 dias de planos, com 12 usuários usados na carga. Os onze usuários adicionais receberam planos ativos clonados. A distribuição de favoritos e progresso de conteúdo permaneceu concentrada no usuário principal, conforme a massa anterior. Foram comparados os B-trees de listagem e de recentes, os três GIN em conjunto e os dois B-trees juntos. O par de B-trees atende a ordenações distintas e os planos individuais anteriores indicavam ganhos nessas duas consultas. Cada GIN também teve tamanho, escrita e plano de busca medidos isoladamente.

A carga curta usou quatro rodadas de 12 requisições com concorrência 1, 4 e 12 para o dashboard. As rotas públicas foram medidas com concorrência 4. A carga sustentada usou quatro rodadas de 60 requisições por variante, com 12 trabalhadores. A ordem foi invertida e rotacionada entre rodadas. Houve aquecimento antes de cada grupo e intervalo de renovação do limitador entre os dois blocos sustentados. As 1.296 requisições da carga curta e as 1.440 da sustentada retornaram 200. As respostas dos dashboards foram comparadas para os 12 usuários e coincidiram.

As métricas incluem p50, p95, vazão, CPU de cgroup, memória, alocações do processo, GC, ThreadPool, comandos EF, aberturas lógicas, PIDs e bytes RX/TX. Os planos usam EXPLAIN ANALYZE com buffers e parâmetros reconstruídos das consultas normalizadas. A escrita atualizou 100 títulos em transação revertida, com WAL medido em três repetições. Imagens completas de páginas podem elevar a primeira medição.

[Resumo reproduzível](evidencias/entrega-3.4.5.1/resumo.md) · [Carga curta](evidencias/entrega-3.4.5.1/benchmark.jsonl) · [Carga sustentada](evidencias/entrega-3.4.5.1/dashboard-sustained.jsonl) · [Planos baseline](evidencias/entrega-3.4.5.1/plans-baseline-1.jsonl) · [Planos com ambos os B-trees](evidencias/entrega-3.4.5.1/plans-both-1.jsonl)

## Decisões sobre índices

| Proposta | Decisão | Evidência e condição |
|---|---|---|
| B-tree da listagem pública | Recomendada sob condições | Plano da página de 11,4 para 0,2 ms e tamanho de 1.671.168 bytes. O p95 HTTP da carga curta variou de 107,2 para 147,5 ms, com maior vazão mediana. Validar frequência e latência sob carga representativa antes de propor aplicação. |
| B-tree de recentes do dashboard | Recomendada sob condições | Plano de recentes de 12,8 para 0,1 ms e tamanho de 1.015.808 bytes. O p95 sustentado passou de 389,3 para 205,0 ms. Confirmar o ganho em ambiente representativo e medir manutenção das escritas. |
| GIN de título | Recomendada sob condições | 1.171.456 bytes. A busca com OR depende dos três GIN para o plano seletivo observado. Avaliar somente no conjunto e com frequência suficiente de buscas seletivas. |
| GIN de resumo | Recomendada sob condições | 966.656 bytes. A condição é a mesma do conjunto de busca. O índice isolado não resolve os demais ramos do OR. |
| GIN de descrição | Recomendada sob condições | 1.196.032 bytes na massa repetitiva. Medir tamanho com descrições representativas e custo de escrita antes de decidir pelo conjunto. |
| Combinação dos dois B-trees | Evidência insuficiente | Os ganhos SQL individuais atendem a consultas diferentes. O p95 sustentado de 352,9 ms com ambos teve ampla variação. Aplicar cada índice apenas se sua própria carga justificar. |

A busca rara com os três GIN passou de 31,3 para 1,5 ms na página e de 32,0 para 1,3 ms na contagem. O p95 HTTP da carga curta passou de 301,7 para 146,1 ms. A busca ampla teve custo SQL maior em alguns planos e não apresentou ganho HTTP consistente. O conjunto elevou a escrita de 2,7 para 10,5 ms e o WAL mediano de 198.221 para 325.740 bytes. Os GIN isolados também foram medidos. Os resultados detalhados estão no resumo e nos arquivos `writes-*`, `index-*` e `plans-trgm_*`.

### Propostas de migration e reversão

Os comandos abaixo são propostas para revisão posterior. Nenhum foi incluído em migration de produto. Cada `CREATE INDEX CONCURRENTLY` e `DROP INDEX CONCURRENTLY` deve executar fora de transação, com autorização própria. Verificar espaço, permissões, dependências e validade em `pg_index` antes de concluir a operação. Uma criação interrompida pode deixar índice inválido, que deve ser identificado e removido antes de nova tentativa.

B-tree da listagem

```sql
CREATE INDEX CONCURRENTLY ix_conteudos_publicados_ordem
ON "Conteudos" ("Ordem", (COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo", "Id")
WHERE "Publicado";
-- Reversão
DROP INDEX CONCURRENTLY IF EXISTS ix_conteudos_publicados_ordem;
```

B-tree de recentes

```sql
CREATE INDEX CONCURRENTLY ix_conteudos_publicados_recentes
ON "Conteudos" ((COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo")
WHERE "Publicado";
-- Reversão
DROP INDEX CONCURRENTLY IF EXISTS ix_conteudos_publicados_recentes;
```

Conjunto GIN condicionado ao perfil de busca

```sql
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE INDEX CONCURRENTLY ix_conteudos_titulo_trgm ON "Conteudos" USING gin ("Titulo" gin_trgm_ops);
CREATE INDEX CONCURRENTLY ix_conteudos_resumo_trgm ON "Conteudos" USING gin ("Resumo" gin_trgm_ops);
CREATE INDEX CONCURRENTLY ix_conteudos_descricao_trgm ON "Conteudos" USING gin ("Descricao" gin_trgm_ops);
-- Reversão
DROP INDEX CONCURRENTLY IF EXISTS ix_conteudos_titulo_trgm;
DROP INDEX CONCURRENTLY IF EXISTS ix_conteudos_resumo_trgm;
DROP INDEX CONCURRENTLY IF EXISTS ix_conteudos_descricao_trgm;
```

A extensão só deve ser removida se tiver sido criada para essa mudança e não houver dependentes. Cada índice pode ser revertido individualmente. Nenhuma operação foi executada fora do laboratório.

## Dashboard

A consulta consolidada da 3.4.2 projeta a próxima leitura junto ao resumo. O PostgreSQL usou WindowAgg e Incremental Sort para selecionar a primeira leitura por plano. No plano baseline, 365 dias do plano alimentaram a junção e 162 linhas chegaram à ordenação incremental. A varredura de ProgressosLeitura retornou 9.923 linhas em dois ramos e removeu 32.737 por filtro em cada varredura observada. O plano estimou 524 linhas na janela. Esses números descrevem a massa sintética e ajudam a explicar o trabalho SQL observado.

O índice de recentes eliminou a varredura de aproximadamente 24.500 conteúdos publicados para obter cinco resultados. A janela permaneceu nos planos das variantes. A consulta anterior separada removeu a janela e acrescentou uma consulta por requisição. As respostas foram equivalentes nos 12 usuários. A carga sustentada apresentou p95 mediano de 389,3 ms na consolidada e 294,8 ms na separada. A separada venceu em duas das quatro rodadas pareadas e executou seis comandos EF por requisição, contra cinco na consolidada. As alocações agregadas ficaram próximas de 0,3 MiB por requisição em ambas.

**Classificação da regressão de 339,5 para 846,6 ms da 3.4.5** — a causa específica permanece indeterminada. O conjunto integral anterior não foi repetido. Os grupos individuais e o par de B-trees não demonstraram uma regressão consistente dessa magnitude. A variação entre rodadas foi ampla. A API apresentou limitação de CPU sob carga e o PostgreSQL consumiu cerca de 1.016 ms de CPU por rodada baseline e 224 ms com o índice de recentes. As aberturas lógicas foram geralmente curtas na carga normal. Esses dados sustentam a redução de trabalho SQL pelo índice de recentes e a influência de saturação e variabilidade, sem estabelecer a causa do resultado anterior.

A materialização atual usa projeções limitadas para listas recentes e um resumo. Os contadores de alocação são do processo inteiro e incluem instrumentação. Não foi executado perfilador por objeto. A espera pelo pool está incluída no tempo de abertura lógica e foi isolada adicionalmente no ensaio de saturação. A consulta separada não demonstrou superioridade consistente e de baixo risco. A otimização da 3.4.2 foi preservada.

## Resiliência PostgreSQL

**HTTP 500 da 3.4.4** — causa indeterminada. A rajada de 105 acessos públicos, com 24 trabalhadores, 25 conteúdos e proxy TCP para PostgreSQL, retornou 105 respostas 200 com backlog 5 e outras 105 com backlog 128 e TCP_NODELAY. A primeira configuração aproximou o proxy histórico. O incidente original não foi reproduzido e não recebeu atribuição causal. A investigação desse evento foi encerrada após os ensaios.

**HTTP 500 da 3.4.5** — falha provocada por encerramento de conexões PostgreSQL. O ensaio baseline voltou a produzir 500 após terminar 12 conexões. Os testes seguintes confirmaram 500 para cancelamento SQL, saturação e timeout, e indisponibilidade durante parada do servidor. A causa das falhas provocadas é conhecida e permanece distinta do incidente anterior.

A alteração em revisão converte falhas PostgreSQL transitórias reconhecidas em 503. O teste posterior verificou

| Ensaio | Resposta observada | Recuperação |
|---|---|---|
| Encerramento de conexões | 503 | 200 com o mesmo cookie |
| Cancelamento de consulta bloqueada | 503 | 200 após liberar o lock |
| Pool com duas conexões ocupadas | 503 em cerca de 1 s na terceira abertura | As duas requisições retidas retornaram 200 |
| Timeout de comando | 503 em cerca de 3 s | 200 após liberar o lock |
| Pausa temporária do servidor | Timeout no cliente após 1 s | 200 após retomada |
| Parada e reinício do PostgreSQL | 503 durante a parada | 200 após reinício |
| Revogação de security stamp | 401 | A sessão revogada não foi autorizada |

A tentativa intermediária [registrada separadamente](evidencias/entrega-3.4.5.1/resilience-after-attempt.jsonl) parou ao aquecer um pool com conexão antiga após reinício. Uma nova leitura recuperou o pool. O ensaio final separou espera pelo pool e timeout de comando. As sondagens de recuperação pertencem ao laboratório e não acrescentam retry ao produto. O bootstrap de uma API com timeout curto falhou em uma tentativa e foi reiniciado no laboratório. O script de preparação da API agora atualiza as portas e limita a uma tentativa de reinício.

[Antes](evidencias/entrega-3.4.5.1/resilience-before.jsonl) · [Depois](evidencias/entrega-3.4.5.1/resilience-after.jsonl) · [Rajada histórica aproximada](evidencias/entrega-3.4.5.1/original-344.jsonl)

## Validação e limitações

O teste direcionado `DatabaseAvailabilityTests` passou. Ele verifica resposta 503, ausência de exclusão do cookie, recuperação do mesmo ticket, bloqueio de acesso durante falha e manutenção de 500 para erro permanente. A suíte completa com PostgreSQL descartável obrigatório passou com 4 testes unitários e 334 de integração, sem falhas ou ignorados. O build Release foi executado pela suíte.

[Resumo da suíte](evidencias/entrega-3.4.5.1/suite-summary.txt) · [Verificação de segredos](evidencias/entrega-3.4.5.1/secret-scan.txt)

As medições são locais, sob cota de CPU e com dados sintéticos. Os tempos de abertura incluem espera pelo pool e abertura física. As fotografias de PIDs incluem conexões ociosas. O tráfego inclui HTTP, PostgreSQL e coleta de métricas. A memória máxima é o pico do contêiner desde sua criação. Os parâmetros reconstruídos dos planos podem diferir de uma execução preparada real. A instrumentação afeta os tempos e não mede alocações por objeto. A distribuição dos dados e a latência de produção não foram consultadas.

## Armazenamento e reprodução

O `storage-guard` foi executado antes dos builds, da criação do laboratório e das cargas. A meta foi 50 GB livres e a reserva operacional foi 20 GB. A política efetiva do BuildKit manteve reserva de 3 GiB para coleta. Foram usadas imagens ARM64 locais e a imagem pública do runtime .NET. Não houve contratação de serviços. A medição inicial registrou 51,6096 GB livres, a anterior à limpeza registrou 50,7904 GB e a final registrou 51,2000 GB. A variação inclui outros processos e snapshots. Foram removidos os contêineres, a rede e o volume rotulados da tarefa, os diretórios temporários identificados e a imagem de runtime obtida para o ensaio. O custo adicional foi R$ 0.

Os scripts `tools/benchmark/entrega-3451-*` documentam a preparação, carga, planos, falhas e limpeza. A preparação requer o histórico Git dos commits indicados e o utilitário de armazenamento compartilhado. Execute a preparação, crie o laboratório com `entrega-3451-lab.py create`, carregue a massa com `entrega-3451-seed.py` e execute `entrega-3451-bench.py` com quatro rodadas, com e sem `--sustained`. Os scripts de índices recebem `--action`, `--group` e `--variant`. A captura separada usa `entrega-3451-captura.py` e `--diagnostics`. O ensaio histórico usa `entrega-3451-incidente.py`.

Após compilar a correção, execute `entrega-3451-aplicar-lab.py` e `entrega-3451-resiliencia.py`. A opção `--combined` reproduz a primeira sondagem conjunta. A suíte usa `entrega-3451-testes.sh`. O resumo é gerado por `entrega-3451-resumo.py`. Finalize com `entrega-3451-limpar.sh` e registre as medições de armazenamento. A configuração privada temporária contém somente credenciais sintéticas e deve permanecer fora do Git.

Nenhum commit da 3.4.5.1 foi criado. A alteração de produto, testes, scripts e evidências permanecem locais para revisão. A publicação, o merge, a migration e o início da 3.4.6 exigem autorização própria.
