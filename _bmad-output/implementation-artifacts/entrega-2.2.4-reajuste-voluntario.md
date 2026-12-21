# Entrega 2.2.4 — Reajuste voluntário do Plano Bíblico

Estado no backend: em revisão.

## Escopo e critérios de aceite

- Plano ativo, detalhes, dias e dashboard exibem as datas persistidas. Concluir ou desmarcar atualiza somente progresso e posição bíblica.
- Situação e simulação distinguem atraso de nulidade, duplicidade, colisão com o histórico e divergência na previsão de término. A proposta usa o dia civil do backend e a ordem pastoral. Veja o [contrato HTTP e os exemplos](../../docs/API.md#reajuste-voluntário-do-calendário--entrega-224).
- A confirmação carrega o estado sob o bloqueio transacional por usuário. A mesma transação verifica a proposta, altera somente pendências e atualiza a previsão de término. O estado final já gravado permite responder a um reenvio compatível sem novas gravações. Tokens incompatíveis exigem nova simulação.
- O resumo e a simulação usam um snapshot lido por uma única instrução. A confirmação usa o armazenamento de chaves de Data Protection já configurado e o próprio estado persistido do plano. O dia civil e o estado compatível limitam a validade do token. Caso não haja pendências, uma previsão divergente permanece como diagnóstico para manutenção.
- A decisão de manter, recusar ou fechar é do futuro cliente e dispensa gravação de calendário. A entrega utiliza o schema, as dependências e as configurações de infraestrutura existentes.

## Implementação

- API e DTOs em `PlanosBiblicosController` e `PlanoBiblicoCalendarDtos`.
- Cálculo, validação e confirmação em `PlanoBiblicoCalendarService` com a transação existente.
- Leitura do estado em `PlanoBiblicoRepository` e proteção do token na infraestrutura de calendário.
- Retirada das chamadas automáticas em `PlanoBiblicoService` e `DashboardService`. A projeção do dashboard usa as datas persistidas.
- A regressão cobre o contrato HTTP, datas civis e dados inconsistentes, cinco dias de atraso, histórico fora de ordem, concorrência e rollback.

## Dependência e ordem de integração

Trabalho local baseado no backend `d20003a2a26b388629c3477032859b88edcc7ea0` e no frontend `541a61066105508435a96b9c47e662b75b3467b1`. O frontend permanece na etapa anterior. Ele precisa consumir os endpoints desta story e oferecer a ação de reajuste com confirmação explícita.

Integre e valide os dois lados em ambiente isolado antes da publicação. Publique o backend desta entrega apenas junto com um frontend que ofereça o reajuste voluntário. A janela de corte e o rollback devem manter as versões compatíveis entre si. O backend anterior pode voltar a reajustar atrasos automaticamente após uma reversão de código.

## Verificação local

- Baseline com auditoria NuGet e build Release aprovados. Com PostgreSQL habilitado, passaram 4 testes unitários e 166 de integração.
- `bash tools/verify.sh` da entrega passou com auditoria NuGet, build Release sem avisos e 181 testes aprovados (4 unitários e 177 de integração, sem saltos).
- PostgreSQL 18.6 descartável, acessível apenas em loopback. As corridas observaram a espera no bloqueio do PostgreSQL. Duas confirmações produziram o mesmo resultado com uma única gravação. As duas ordens de confirmação e conclusão preservaram as datas e o progresso aplicáveis. Uma falha injetada após a gravação e antes do commit reverteu o plano e os dias e permitiu repetir o mesmo token.
- As consultas com cinco dias de atraso, incluindo a simulação, preservaram datas, previsão e registros de progresso sem acionar gravação. O dashboard executou quatro consultas sem plano e cinco com plano, inclusive com atraso. O endpoint de confirmação foi testado com sessão, CSRF, isolamento entre contas e limite por usuário.
