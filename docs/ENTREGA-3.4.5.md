# Entrega 3.4.5 — Conexões, índices e consumo

## Parecer

**NO-GO para iniciar automaticamente a 3.4.6.** O diagnóstico local está concluído. Recomendo revisar o custo do dashboard sob concorrência e decidir sobre os índices propostos antes de avançar. O HTTP 500 sem causa comprovada da 3.4.4 continua sem explicação; a falha provocada nesta entrega tem causa conhecida e não explica o incidente anterior.

Nenhuma alteração de produto, migration, schema persistente ou configuração de produção foi incorporada. Os índices foram criados e removidos exclusivamente no PostgreSQL descartável. A revisão desta entrega permanece local e sem commit.

## Baseline e escopo

- Backend 3.4.4: `def57504d7a5c7d0bf9e73f3d1385762291070b9`, em `feat/entrega-3.4.4-conteudos-paginacao`.
- Pai: `5287a524ea41ea423e5e8b64655fce88cbcdab93`, ancestral confirmado.
- Backend atual: `feat/entrega-3.4.5-conexoes-indices-consumo`, criada no commit acima.
- Frontend: `d5d927f592b2f26868ca718dffc4a8f20736429e`. A main do backend permaneceu em `99c7a2d8325c168098d3fc4df430c041e35fcd33`. Branches anteriores e stashes preservados.

Antes do commit 3.4.4, revisei o diff completo e os 23 arquivos incluídos, conferi padrões de credenciais e arquivos temporários e executei `git diff --check`. Comparei os hashes dos documentos dos PDBs Release com os arquivos locais: 639 referências conferidas, zero divergências. Cinco referências repetidas ao arquivo gerado pelo gerador de expressões regulares não estavam materializadas em disco. Os resultados da suíte anterior (4 unitários e 333 de integração), build e benchmarks foram preservados no commit. A suíte completa não foi repetida para esse commit.

Story: `ENTREGA-3.4.5`. Critérios: inventariar índices, analisar planos em banco descartável, medir pool e recursos sob carga controlada, comparar alternativas sem alterar contratos ou segurança e preservar evidências. O contrato HTTP e o frontend permanecem iguais. As propostas de índices dependem de autorização posterior; nenhuma integração de schema foi realizada. A reversão de uma futura criação exige remover apenas os índices novos, após revisão da carga e das dependências.

## Laboratório e método

PostgreSQL 18.6 ARM64, banco em tmpfs de 1 GiB, 1 CPU e 1 GiB de memória. API .NET 10 ARM64 em contêiner com 0,1 CPU e 512 MiB, sem swap. Runtime `10.0.16`. A imagem foi obtida para este ensaio e removida ao final. BuildKit já tinha política de coleta com reserva de 3 GiB; não foi alterado.

A API aplicou as migrations existentes somente no banco descartável. A massa contém 30.525 conteúdos, históricos, planos de um a três anos, progresso e favoritos. Para a carga, foram usados 12 usuários sintéticos independentes; onze receberam uma cópia do plano ativo de três anos. Os usuários adicionais não receberam todos os favoritos e históricos do usuário principal. O ensaio não representa a distribuição real de dados ou de tráfego.

Alternamos baseline 1, índices 1, baseline 2 e índices 2. Cada grupo teve 12 requisições ou oito com intervalo de 175 ms, após aquecimento. Houve 600 requisições medidas por variante, todas HTTP 200. A primeira tentativa com uma única sessão compartilhada atingiu 429; ela está preservada separadamente e foi excluída da comparação. O rate limiting não foi alterado.

O hook de diagnóstico exclusivo do laboratório observou eventos EF e contadores do runtime. A API usou o mesmo código nas variantes. CPU e memória vieram do cgroup; alocações, GC e ThreadPool vieram do processo. Os contadores RX/TX do contêiner incluem HTTP, PostgreSQL e a coleta de métricas. Os tempos EF cobrem execução até a criação do reader e abertura lógica, sem incluir toda a leitura dos resultados. Os PIDs físicos são a união de duas fotografias de `pg_stat_activity`; incluem sessões ociosas e não contam exatamente as novas conexões ou as usadas no grupo. Os totais de `pg_stat_statements` incluem duas consultas de monitoramento por grupo. A instrumentação, o host Docker e as rodadas curtas influenciam os tempos.

[Resumo completo de latência, vazão, recursos e erros](evidencias/entrega-3.4.5/benchmark-resumo.md) · [Baseline](evidencias/entrega-3.4.5/bench-baseline-1.jsonl) · [Índices](evidencias/entrega-3.4.5/bench-indices-1.jsonl)

## Conexões e resiliência

O código usa `UseNpgsql(connectionString)` sem configurar retentativas ou limites de pool no produto. O provedor usa pooling por padrão. Os valores efetivos de produção dependem da configuração externa, que não foi consultada. Os defaults verificados no Npgsql 10.0.4 foram mínimo 0, máximo 100, ociosidade 300 s, vida máxima 3.600 s, timeout de abertura 15 s e de comando 30 s. O reset permanece habilitado.

No ensaio direto com máximo de duas conexões, 20 aberturas sequenciais usaram um único PID físico. O reset restaurou `application_name`. Oito operações concorrentes com espera SQL de 80 ms usaram dois PIDs e tiveram espera p50 de 171 ms e máxima de 264 ms. O cancelamento de abertura ocorreu em 152 ms; o timeout configurado de 1 s ocorreu em 1.000 ms. O cancelamento de comando foi detectado e a conexão voltou a responder. Uma conexão encerrada pelo servidor falhou e uma nova conexão recuperou a operação.

O proxy de protocolo local contou cinco conexões físicas, 29 `DISCARD ALL`, 70 mensagens `ReadyForQuery`, 31 mensagens simples `Query` e 36 sequências `Parse/Bind/Execute/Sync`. Foram 11.052 bytes enviados e 26.849 recebidos. O ensaio inclui abertura de controle e falhas. Mensagens, comandos SQL, aberturas lógicas e viagens de rede são grandezas diferentes. Uma mensagem de reset pode seguir junto ao comando; `ReadyForQuery` mede ciclos do protocolo e não o número exato de RTTs TCP. O proxy usou TCP local sem TLS para decodificar apenas os tipos de mensagem; nenhuma configuração de TLS ou reset do produto mudou.

Na API, o dashboard abriu cinco conexões lógicas e executou cinco comandos EF por requisição autenticada; conteúdos usou três, e plano ativo, histórico, atrasos e simulação usaram dois. A validação de sessão responde em cada requisição. No teste de isolamento, consultar dias de outro usuário retornou lista vazia e o detalhe retornou 404. Alterar o security stamp sintético invalidou a sessão imediatamente com 401. Após terminar 12 conexões da API no PostgreSQL, uma requisição retornou 500 e a seguinte retornou 200. Não houve repetição automática dessa requisição na sondagem. Não recomendamos introduzir retries gerais: podem multiplicar carga e repetir operações de escrita.

O reinício local sob a cota levou cerca de 32,9 s incluindo o comando de reinício e readiness. A primeira leitura autenticada levou 4.501 ms e a seguinte 633 ms, ambas 200 com o mesmo cookie. Esse ensaio não reproduz a infraestrutura do Render ou Neon.

A documentação do [Npgsql sobre reset](https://www.npgsql.org/doc/performance.html) descreve o envio do reset junto ao próximo comando. Os [parâmetros oficiais](https://www.npgsql.org/doc/connection-string-parameters.html) descrevem o pool e os timeouts. O [Neon](https://neon.com/docs/connect/connection-pooling) usa PgBouncer no endpoint com pooling: conexões do cliente não correspondem a sessões dedicadas do servidor. Para a API persistente, o [driver TCP com pool](https://neon.com/docs/connect/choose-connection) é adequado; operações que exigem sessão contínua e migrations devem avaliar o endpoint direto. Estado de sessão e prepared statements exigem verificar a compatibilidade específica do pooler. Não houve conexão com Neon neste ensaio.

No Free, o [Render](https://render.com/docs/faq) informa suspensão após 15 minutos sem tráfego e retorno em cerca de um minuto. O [Neon Free](https://neon.com/docs/introduction/scale-to-zero) suspende o compute após cinco minutos de inatividade; a [reativação](https://neon.com/docs/connect/connection-latency) costuma adicionar centenas de milissegundos, além da rede. A primeira conexão pode falhar ou ser lenta. Não foram medidos latência entre provedores, TLS remoto ou suspensão real. Não proponho keepalive para impedir a suspensão, aumento de pool ou mudança de timeout sem medição real autorizada.

[Evidência do pool e protocolo](evidencias/entrega-3.4.5/pool-wire.jsonl) · [Falha e recuperação](evidencias/entrega-3.4.5/falha-recuperacao.jsonl) · [Reinício](evidencias/entrega-3.4.5/reinicio.jsonl) · [Autorização](evidencias/entrega-3.4.5/autorizacao.jsonl)

## Inventário e planos

O snapshot das migrations define 31 índices secundários. O banco migrado apresentou os 31 e 23 índices de chave primária, sem nomes ausentes ou extras na reconciliação. O inventário inclui índices únicos, colunas, definições SQL e tamanhos. A comparação por nome não substitui a revisão das definições; as definições físicas estão registradas no arquivo. A tabela de chaves de proteção de dados é criada pelo inicializador próprio.

[Inventário reconciliado](evidencias/entrega-3.4.5/inventario-reconciliado.json) · [Planos baseline](evidencias/entrega-3.4.5/planos-baseline.jsonl) · [Planos com índices](evidencias/entrega-3.4.5/planos-indices.jsonl)

- **Autenticação e revogação:** a validação procura `Usuarios.Id` e compara o security stamp e `Ativo`. O planejador escolheu varredura sequencial na pequena tabela sintética de usuários. A chave primária já cobre a busca por ID. Um índice no stamp não atende a esse predicado. Os índices de nome e e-mail normalizados permanecem necessários para login.
- **Plano ativo e histórico:** o FK `UsuarioId` já é indexado. Os índices experimentais por usuário, estado e por usuário, criação não justificaram custo adicional nesta massa. A busca por plano e o isolamento por usuário permanecem no SQL.
- **Dias e progresso:** existem índices nos FKs e índice único em `(UsuarioId, PlanoBiblicoDiaId)`. O composto experimental para ordenar dias pode ajudar, mas acrescentou 3,82 MiB e não resolveu o custo dominante do dashboard. A consulta de atrasos e simulação retorna os dias necessários e mantém a lógica voluntária.
- **Dashboard:** o SQL ainda contém `ROW_NUMBER` e `WindowAgg`. No plano baseline, a janela percorreu uma entrada de 9.923 dias e o comando tocou 2.662 blocos em cache; com o conjunto de índices, 2.643 blocos e 5,79 → 5,70 ms em uma execução. A janela continua sendo um risco em bases maiores. A consulta de formações recentes ganhou com o índice parcial de publicação. Favoritos e progresso também usam índices experimentais de ordenação, com benefício pequeno neste cenário.
- **Conteúdos:** contagem e paginação executam comandos separados. Sem índice de ordenação, a listagem percorre a tabela e ordena; páginas profundas mantêm o custo de `OFFSET`. O índice parcial reduz o custo da página inicial. A busca usa `LIKE` em título, resumo e descrição. Termos amplos ou muito curtos ainda podem exigir varredura.
- **Favoritos e formações:** a chave única por usuário e conteúdo atende à identificação. O índice de favoritos por data ajudou o pequeno resumo ordenado do dashboard, mas a listagem completa de favoritos não melhorou de forma consistente. Não há evidência para remover índices de FK: os índices compostos existentes começam por outras colunas. Não identifiquei duplicatas de definição que justifiquem remoção.

## Propostas que exigem autorização

Os números de planos abaixo são medianas de três execuções por grupo, em cache aquecido. Cada grupo foi criado isoladamente e removido. O teste de escrita atualizou 100 títulos em transação revertida, três vezes; mede tempo e WAL imediato e não todo o trabalho posterior de manutenção de GIN. Os resultados dependem da massa e da distribuição dos dados.

### 1. Ordenação da listagem pública

```sql
CREATE INDEX CONCURRENTLY ix_conteudos_publicados_ordem
ON "Conteudos" ("Ordem", (COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo", "Id")
WHERE "Publicado";
```

Página pública: 11,35 → 0,13 ms; índice de 1.671.168 bytes. Atualização de 100 títulos: 2,60 → 2,65 ms; WAL 198.221 → 209.008 bytes. A contagem e filtros seletivos podem escolher outros planos. A criação concorrente usa espaço e I/O e pode deixar índice inválido após falha. Validar `indisvalid` e acompanhar bloqueios. Reversão: `DROP INDEX CONCURRENTLY ix_conteudos_publicados_ordem;`.

O B-tree usa recursos nativos do PostgreSQL disponíveis no Neon Free; o espaço e o custo de criação devem ser conferidos no ambiente alvo.

### 2. Formações recentes do dashboard

```sql
CREATE INDEX CONCURRENTLY ix_conteudos_publicados_recentes
ON "Conteudos" ((COALESCE("PublicadoEm", "CriadoEm")) DESC, "Titulo")
WHERE "Publicado";
```

Consulta de formações recentes: 11,09 → 0,08 ms; 1.015.808 bytes. Atualização de 100 títulos: 2,60 → 2,08 ms e WAL 198.221 → 205.686 bytes. A diferença de tempo de escrita está dentro da variação local; o índice adiciona manutenção. Reversão: `DROP INDEX CONCURRENTLY ix_conteudos_publicados_recentes;`. O índice não resolve a janela de leituras do dashboard.

O B-tree é compatível com PostgreSQL no Neon Free. O risco operacional é a criação concorrente e o espaço adicional; validar o plano e o estado do índice antes de concluir a mudança.

### 3. Busca por trechos: alternativa condicionada ao perfil de escrita

```sql
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE INDEX CONCURRENTLY ix_conteudos_titulo_trgm ON "Conteudos" USING gin ("Titulo" gin_trgm_ops);
CREATE INDEX CONCURRENTLY ix_conteudos_resumo_trgm ON "Conteudos" USING gin ("Resumo" gin_trgm_ops);
CREATE INDEX CONCURRENTLY ix_conteudos_descricao_trgm ON "Conteudos" USING gin ("Descricao" gin_trgm_ops);
```

O conjunto atende aos três ramos do OR sem mudar `LIKE`. Busca rara: página 32,43 → 2,71 ms; contagem 32,75 → 1,92 ms. Espaço por índice: título 1.171.456 bytes, resumo 966.656 bytes, descrição 1.196.032 bytes. A massa repetitiva comprime bem; descrições reais podem ocupar muito mais. A escrita conjunta passou de 2,60 para 43,44 ms, e o WAL de 198.221 para 326.848 bytes. O custo individual de cada GIN não foi isolado. Há custo de manutenção e limpeza da lista pendente. Recomendo avaliar o conjunto apenas se a frequência de buscas seletivas justificar o custo.

O [Neon documenta pg_trgm](https://neon.com/docs/extensions/pg_trgm), e o [PostgreSQL](https://www.postgresql.org/docs/18/pgtrgm.html) documenta o suporte a LIKE e as limitações de padrões sem trigramas. O Free tem limite de armazenamento: medir com dados representativos antes de criar. A compatibilidade foi avaliada pela documentação, sem ensaio no serviço. Reversão: remover cada um dos três índices com `DROP INDEX CONCURRENTLY`; remover a extensão apenas se tiver sido criada para esta mudança e não houver dependentes. Não usar busca por similaridade ou busca textual por tokens para substituir a semântica atual.

Para todas as propostas, executar cada operação concorrente fora de transação, em janela aprovada, verificar espaço e estado do índice e planejar recuperação de criação interrompida. A [documentação de CREATE INDEX](https://www.postgresql.org/docs/18/sql-createindex.html) descreve as restrições. Nenhum SQL desta seção foi aplicado fora do laboratório.

## Comparação e riscos

A comparação da API usou o conjunto experimental completo. Medianas das duas rodadas:

| Carga | p95 ms baseline → índices | req/s baseline → índices |
|---|---:|---:|
| Dashboard, 12 trabalhadores | 339,5 → 846,6 | 53,7 → 21,6 |
| Conteúdos, 12 trabalhadores | 288,8 → 150,2 | 43,0 → 107,3 |
| Busca rara, 12 trabalhadores | 1.276,2 → 138,7 | 9,4 → 86,0 |
| Busca ampla, 4 trabalhadores | 211,4 → 249,5 | 23,4 → 22,8 |
| Simulação, 4 trabalhadores | 202,9 → 353,4 | 35,4 → 35,2 |

O conjunto não deve ser aplicado integralmente: a regressão do dashboard varia entre rodadas e a comparação conjunta não atribui a causa a um índice específico. A memória máxima observada no cgroup foi 148,9 MiB na baseline e 150,3 MiB com índices. O pico amostrado de threads após grupos foi sete; a fila observada chegou a um item. Esses pontos não excluem picos entre amostras. Houve coleta de gerações 0, 1 e 2; os totais e alocações constam no resumo. Não há evidência para alterar GC, ThreadPool ou limites de concorrência.

A auditoria NuGet da solução com dependências transitivas não informou vulnerabilidades nas fontes consultadas. O laboratório usa o Npgsql já compilado no backend e o framework instalado. A auditoria depende da disponibilidade e atualização das fontes. Como não houve mudança de produto, a suíte completa do backend não foi repetida. Foram executadas as sondagens de pool, autorização, falha, reinício, planos, escritas e cargas descritas.

## Armazenamento e limpeza

O primeiro `storage-guard check --need-gb 3` registrou 53,66 GB livres. Antes da limpeza, a medição física registrou 52,8384 GB; logo após, 53,248 GB. A medição final registrou 52,8384 GB. A reserva de 20 GB e a meta de 50 GB foram preservadas. O volume pode variar por snapshots e outros processos. Foram removidos somente os dois contêineres rotulados da tarefa, sua rede, a imagem de runtime recém obtida e os arquivos temporários identificados. Nenhum volume persistente foi removido. Custo adicional: R$ 0.

## Reprodução

Os scripts estão em `tools/benchmark/entrega-345-*`. Antes de compilar ou executar, aplique a política de armazenamento e confirme o orçamento. Prepare o build Release do backend e os projetos `entrega-345-pool` e `entrega-345-metrics`. A imagem ARM64 `mcr.microsoft.com/dotnet/aspnet:10.0.16` e `postgres:18` devem estar disponíveis localmente.

1. Execute `entrega-345-lab.py` e `entrega-345-seed.py` para criar e carregar o laboratório identificado.
2. Execute `entrega-345-hook.py` para ativar a instrumentação. Capture a baseline com `entrega-345-diagnostico.py --mode diagnose` e o inventário com `entrega-345-inventario.py`.
3. Use `entrega-345-indices.py --action plans`, `writes`, `create` e `drop` somente no laboratório. O modo plans lê o diagnóstico salvo nesta entrega. Os argumentos `--group` permitem os grupos isolados.
4. Execute `entrega-345-diagnostico.py --mode bench --variant baseline` e repita com o conjunto experimental e `--variant indices`. O resumo lê os arquivos de duas rodadas de cada variante. Os modos `failure`, `restart` e `auth` provocam falhas e revogação somente no laboratório; execute-os após as cargas.
5. Execute `entrega-345-pool-wire.py` para a sondagem Npgsql e `entrega-345-limpar.py` para remover o laboratório. Os scripts usam `python3` e guardam credenciais sintéticas temporárias em arquivo privado local. Não publique esse arquivo.

A Entrega 3.4.6 permanece sem execução. Nenhum push, merge, deploy ou acesso à produção foi realizado.
