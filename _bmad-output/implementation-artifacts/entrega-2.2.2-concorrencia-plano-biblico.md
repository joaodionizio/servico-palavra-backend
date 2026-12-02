# Entrega 2.2.2 — Concorrência e idempotência do Plano Bíblico

## Objetivo e aceite

1. Serializar, por usuário, criação, alteração, progresso, posição e reparos atuais disparados pelo plano e pelo dashboard. Depois de obter o bloqueio, ler e gravar dentro da mesma transação.
2. Com duas criações simultâneas, preservar um único plano ativo e o erro `400` já usado para usuário com plano ativo. O bloqueio de um usuário deve permitir que outro usuário prossiga em PostgreSQL.
3. Repetir concluir ou desmarcar deve retornar o estado solicitado no formato HTTP atual. O reenvio conserva histórico, calendário, posição e timestamp de conclusão, inclusive no dia civil seguinte.
4. Falha após gravação intermediária e cancelamento antes do commit devem reverter toda a transação. Testar as corridas com conexões independentes e observar o bloqueio no PostgreSQL.
5. Preservar o caminho comum do dashboard e o contrato do frontend da Entrega 2.2.1. Validação pelo gate normal, etapa PostgreSQL descartável e regressão do frontend.

## Estratégia e limites

O stash `23feb9d` forneceu o bloqueio da linha de `Usuarios` e o retorno sem gravação para alterações repetidas de progresso. No PostgreSQL, `FOR NO KEY UPDATE` serializa os fluxos do Plano Bíblico sobre o mesmo usuário e permite o bloqueio de chave usado por verificações de FK. A transação usa o padrão `READ COMMITTED` do Npgsql. O SQLite usa a serialização da transação de escrita do provider. O caminho comum do dashboard consulta sem bloqueio. Ao detectar atraso, reavalia o estado antes do reparo dentro da transação bloqueada. [Bloqueios do PostgreSQL](https://www.postgresql.org/docs/18/explicit-locking.html#LOCKING-ROWS) · [Isolamento padrão do Npgsql](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/NpgsqlTransaction.cs#L59-L97)

A garantia vale entre escritores que usam este protocolo e partem de dados consistentes. Uma versão antiga gravando em paralelo, SQL externo ou duplicidades preexistentes ficam fora da garantia. A publicação deverá evitar sobreposição de escritores antigos e novos. Uma restrição de unicidade no banco exigiria migração e tratamento de registros conflitantes.

## Decisão pendente sobre `POST /api/planos-biblicos/alterar`

O contrato atual permite duas alterações intencionais idênticas. Serializar os pedidos mantém um ativo, mas um reenvio tardio pode criar outro sucessor para esse novo plano ativo.

Proposta para aprovação: acrescentar o campo opcional `planoAtivoId` ao pedido. Clientes atualizados enviariam o ID que exibiam ao iniciar a troca. Sob o bloqueio, a API devolveria `409` se esse ID já tivesse sido substituído, e o cliente recarregaria o ativo. Um segundo pedido intencional usaria o novo ID. Clientes antigos seguiriam com o contrato atual. Publicar primeiro o backend compatível e depois o cliente que envia o ID. A proposta impede duplicação por reenvio nesses clientes e usa o modelo existente.

## Integração com o reajuste voluntário

A simulação futura permanece somente leitura. A confirmação deve usar a transação por usuário e, após obter o bloqueio, revalidar plano ativo, dia civil, calendário e progresso antes de persistir. Uma simulação obsoleta precisa de nova confirmação. A Entrega 2.2.2 preserva as regras atuais de reajuste e continua a usar o contrato HTTP publicado.

## Verificação local

Estado da story: em revisão.

- `bash tools/verify.sh` passou com build Release sem avisos, 4 testes unitários e 135 de integração aprovados. Os 25 casos exclusivos de PostgreSQL foram executados separadamente.
- A etapa PostgreSQL em contêiner 18.6 descartável aprovou 36 testes, dos quais 13 são novos para o Plano Bíblico. Os 13 passaram novamente em um segundo contêiner. A combinação dos gates aprovou 164 testes distintos no backend.
- As corridas usam requisições concorrentes e conexões PostgreSQL independentes. A primeira transação pausa antes do commit e `pg_blocking_pids` comprova a espera da segunda. Os casos cobrem criação, substituição, conclusão, desmarcação, reparo de dias e dashboard, isolamento entre usuários e repetição após mudança do dia civil.
- A injeção de falha após gravar progresso e depois de gravar o calendário, além do cancelamento antes do commit, demonstrou rollback de progresso, posição e calendário. Os cenários concorrentes passaram sem deadlocks ou respostas `500`.
- `npm run verify` passou no commit-base do frontend com typecheck, lint, build e 141 E2E. O lint emitiu os três avisos de `<img>` já registrados na Entrega 2.2.1.
- A CI do backend inclui os testes do plano na etapa relacional já existente. O frontend pode permanecer no commit aprovado da Entrega 2.2.1.
