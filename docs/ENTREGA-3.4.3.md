# Entrega 3.4.3 — Plano bíblico, calendário e histórico

**Parecer local: GO para avaliação da Entrega 3.4.4.** A otimização do calendário apresentou ganho nas rotas de atrasos e simulação. A suíte completa passou e as respostas comparadas foram equivalentes. A Entrega 3.4.4 recebeu autorização de execução.

## Baseline e escopo

- Backend: `6bb91b23094455b8343b60143fb524ab8c500098`; branch de trabalho `feat/entrega-3.4.3-plano-calendario-historico`.
- Frontend: `d5d927f592b2f26868ca718dffc4a8f20736429e`, sem alterações.
- A branch anterior da 3.4, as referências de `main` e os stashes foram preservados. Os resultados locais foram aprovados para commit na Entrega 3.4.4. O commit desta entrega preserva a implementação e suas evidências.
- Sem push, merge, deploy, acesso à produção, contratação, mudança de schema, migration nova ou índice persistente. Custo adicional: R$ 0.

## Diagnóstico e implementação

O calendário de leitura materializava entidades de plano, dias e progresso com resolução de identidade sem tracking. Em planos longos, a quantidade de objetos e a transformação em memória elevavam o custo de atrasos e simulação. A consulta já usava uma instrução com junções e ordenação; o custo não estava na quantidade de comandos.

Foi adicionada uma projeção escalar dos campos usados pelo calendário, com filtro por usuário e plano. A consulta continua única, preserva a ordenação e lê o progresso no mesmo snapshot. O cálculo e a assinatura usam esse estado compacto. A confirmação continua usando entidades com tracking, transação e bloqueio existentes; o estado para assinatura mantém os mesmos campos e a mesma ordem. O teste de regressão compara a projeção com a leitura anterior e verifica isolamento e ausência de tracking.

Plano ativo, histórico, detalhes, dias e posição já usavam consultas específicas. A medição não justificou reescrever esses caminhos nesta subetapa. A resposta de dias continua proporcional ao número de dias: cerca de 199 KB em três anos. A consulta do dashboard da 3.4.2 foi apenas reavaliada; a janela e a ordenação continuam com custo em bases maiores.

## Comparação

O ensaio utilizou duas versões da API Release, PostgreSQL 18.7 descartável em loopback e execução ARM64 nativa no macOS. O daemon Docker não estava disponível; não foi possível medir em Linux ARM64. A massa contém 43 usuários, 195 planos, 98.550 dias, 197.100 vínculos de capítulos e 62.295 registros de progresso. Os três usuários medidos têm 24 planos históricos cada e um ativo de 365, 730 ou 1.095 dias. Há conclusões fora de ordem e desmarcações. O dashboard recebeu também 525 conteúdos e 100 favoritos e progressos de conteúdo por usuário.

Foram feitas quatro rodadas com a ordem das versões alternada, dez requisições por rota e duas requisições de aquecimento por grupo. São 1.920 requisições medidas, além de verificações e diagnósticos. A equivalência foi conferida em cada rota e rodada; o token aleatório de simulação foi excluído da comparação textual. A confirmação de tokens entre versões foi verificada nos dois sentidos, incluindo repetição idempotente.

### Rotas de calendário

| Cenário | Rota | p50 ms | p95 ms | SQL ms / 10 requisições | CPU API s / 10 | RSS API MiB |
|---|---|---:|---:|---:|---:|---:|
| 1 ano | Atrasos | 10,25 → 3,64 | 18,43 → 4,92 | 15,4 → 11,0 | 0,12 → 0,03 | 231 → 218 |
| 1 ano | Simulação | 12,49 → 5,36 | 17,34 → 6,58 | 14,9 → 12,7 | 0,14 → 0,05 | 252 → 228 |
| 2 anos | Atrasos | 20,67 → 6,47 | 27,86 → 11,44 | 21,6 → 15,4 | 0,24 → 0,07 | 277 → 264 |
| 2 anos | Simulação | 24,24 → 7,41 | 25,08 → 19,49 | 22,3 → 15,1 | 0,26 → 0,13 | 281 → 279 |
| 3 anos | Atrasos | 34,95 → 7,90 | 36,27 → 9,13 | 26,8 → 18,4 | 0,43 → 0,10 | 329 → 280 |
| 3 anos | Simulação | 50,80 → 8,78 | 54,75 → 10,70 | 30,9 → 18,3 | 0,52 → 0,10 | 379 → 286 |

Valores são medianas das quatro rodadas, baseline → candidata. A tabela de todas as rotas inclui tamanho HTTP e faixa de p95: [comparação completa](evidencias/entrega-3.4.3/benchmark-resumo.md). Dados brutos: [benchmark](evidencias/entrega-3.4.3/benchmark-arm64.jsonl).

### Comandos e planos SQL

| Rotas | Comandos EF | Aberturas lógicas | Comandos PostgreSQL de negócio e sessão | Resets PostgreSQL |
|---|---:|---:|---:|---:|
| Plano ativo, histórico, detalhes, dias, atrasos, simulação e posição | 2 → 2 | 2 → 2 | 2 → 2 | 2 → 2 |
| Dashboard com plano | 5 → 5 | 5 → 5 | 5 → 5 | 5 → 5 |

As contagens incluem a validação de sessão. O reset observado foi `DISCARD ALL`. O evento 3301 permaneceu disponível. O ganho do calendário ocorreu sem reduzir a contagem de comandos. A redução de CPU da API é consistente com menor materialização; não foi feito perfil de alocações para atribuir todo o ganho a uma única causa.

No `EXPLAIN (ANALYZE, BUFFERS)` de atrasos com três anos, ambas as versões usaram ordenação e junções com acesso por índices, com 305 blocos encontrados em memória; execução de 4,824 → 4,083 ms. No dashboard, `WindowAgg` e ordenação incremental permaneceram, com 4.903 blocos encontrados em memória e execução de 13,540 → 9,698 ms. São execuções individuais em banco descartável; a diferença do dashboard não representa alteração de código. O p95 HTTP do dashboard de três anos passou de 12,29 para 15,38 ms e o SQL de 41,0 para 42,0 ms por dez requisições. A janela continua sendo um ponto de atenção em escala maior.

### Regressões e limites

Não houve divergência funcional nas respostas verificadas. Foram observadas pioras de latência em rotas sem alteração, incluindo dias de três anos (p50 6,66 → 8,36 ms; p95 8,94 → 11,22 ms) e histórico de três anos (p95 2,65 → 3,47 ms). A variabilidade é alta: com dez amostras, o p95 por rodada corresponde ao maior valor. Não há evidência suficiente para atribuir essas diferenças à mudança do calendário. Os bytes HTTP foram equivalentes nas rotas medidas.

O ensaio é sequencial, local, com dados e cache aquecidos; não mede concorrência de usuários, rede de produção ou cold start. CPU e RSS correspondem ao processo da API, com resolução limitada do `ps`; o tempo SQL vem de `pg_stat_statements` e exclui materialização e transferência. RSS reflete também o histórico do processo. Os planos foram examinados em uma execução representativa por versão. As durações históricas e o volume sintético não representam todos os padrões possíveis.

## Validação

- Build Release: aprovado, zero avisos e erros. [Log](evidencias/entrega-3.4.3/build-release.log).
- Regressão direcionada: 7 aprovados. [Log](evidencias/entrega-3.4.3/testes-direcionados.log).
- Suíte completa: 4 unitários e 332 de integração aprovados, zero ignorados. [Log](evidencias/entrega-3.4.3/testes-completos.log).
- Auditoria NuGet solicitada no restore com `NuGetAudit=true`, modo `all` e nível `low`; restore concluído sem avisos de auditoria. [Log](evidencias/entrega-3.4.3/restore-auditoria.log). O restore normal foi refeito antes da remoção do cache temporário.
- Revisão do diff e `git diff --check` concluídos. A instrumentação, autenticação, revogação, HMAC, CSRF, rate limiting e recuperação de senha desabilitada foram preservados.

## Armazenamento e limpeza

O guard exigiu reserva de 20 GB decimais e aprovou os controles antes dos builds e ensaios. Disponível antes: **61,0304 GB**; menor valor observado nos controles: **54,89 GB**; após limpeza: **55,7056 GB**. Variação final: **−5,3248 GB**. As medições são pontuais e incluem variações do volume por outros processos e snapshots; não atribuem toda a diferença à tarefa. [Antes](evidencias/entrega-3.4.3/storage-before.json) e [depois](evidencias/entrega-3.4.3/storage-after.json).

O PostgreSQL descartável foi encerrado. Foram removidos os diretórios próprios `sp343-pgtool`, `sp343-pgdata`, `sp343-pgsocket`, `sp343-npm-cache`, `sp343-nuget`, `sp343-nuget-http`, `sp343-base`, `sp343-candidate`, `sp343-home`, a porta e os logs temporários. O cache NuGet normal foi mantido após o restore. Nenhum volume persistente ou recurso de outro projeto foi removido.

A configuração local do Docker indicava meta de coleta BuildKit de 3 GB. Como o daemon estava indisponível, `docker buildx inspect` não confirmou a política efetiva; a configuração não foi alterada.

## Reprodução e integração

Os scripts `tools/benchmark/planos-343.py`, `planos-343-seed.sql` e `planos-343-resumo.py` ficam no backend. O runner requer duas publicações Release, `psql` e um banco **descartável e vazio** chamado `sp343bench`, com `pg_stat_statements` habilitado e carregado no servidor. Use `--seed` para criar a massa; cada execução exige banco novo. O runner conecta somente a `127.0.0.1` e cria usuários sintéticos. Nunca aponte para um banco com dados reais.

Exemplo após preparar o servidor descartável e as duas publicações:

```sh
python3 tools/benchmark/planos-343.py --before /tmp/base --after /tmp/candidata --pg-port PORTA --psql CAMINHO_PSQL --seed --repetitions 4 --samples 10 > resultado.jsonl
python3 tools/benchmark/planos-343-resumo.py resultado.jsonl
```

O frontend permanece compatível com as duas versões. A reversão do backend dispensa alteração de dados. A integração e a publicação aguardam autorização explícita.

## Verificação antes do commit

Os hashes dos documentos de código presentes nos PDBs Release usados na validação foram comparados aos arquivos locais. Foram conferidos 126 documentos, sem divergências. [Resultado](evidencias/entrega-3.4.3/verificacao-pdb.log). Os arquivos de documentação foram organizados para preservar as evidências no repositório.
