# Entrega 2.2.1 — Data civil do Plano Bíblico

## Contrato e aceite

1. Em `POST /api/planos-biblicos`, `dataInicio` é opcional. Sem data, a API usa o dia civil de `Calendar:TimeZone` (padrão `America/Sao_Paulo`). Uma data explícita válida em `YYYY-MM-DD` continua sendo usada.
2. A criação, a substituição, a conclusão, a desmarcação e as consultas que realinham usam um único instante por operação de calendário. As datas civis vêm do fuso configurado e `ConcluidoEm` continua em UTC.
3. O frontend envia nome e duração e apresenta a data civil retornada em `dataInicio`. Os fluxos de calendário já publicados continuam disponíveis.
4. Validar fronteiras UTC e civil, fuso alternativo, passagem de meia-noite durante a operação, sucessor, contrato HTTP e regressão. Executar `bash tools/verify.sh` e `npm run verify` em ambiente isolado.

## Ordem de integração

Publicar primeiro o backend, que aceita a omissão do campo e a data explícita de clientes existentes. Validar os dois pedidos antes de publicar o frontend que omite `dataInicio`. Para reverter as duas mudanças, retornar primeiro ao frontend que envia a data. A entrega usa o schema e a infraestrutura atuais.

O [planejamento do reajuste voluntário](plano-biblico-reajuste-voluntario.md) define as próximas subetapas.

## Verificação local

- Estado da story no backend: em revisão.
- DTO de criação, relógio, serviços do plano e do dashboard e gerador compartilham a captura da data civil e do instante UTC. A documentação da API registra o campo opcional.
- `bash tools/verify.sh` passou com build Release sem avisos, 4 testes unitários e 135 de integração aprovados. Os 12 testes exclusivos de PostgreSQL foram executados na etapa relacional separada.
- A etapa relacional do workflow passou com 23 testes de transação de conteúdo no PostgreSQL 18.6 descartável. Ao todo, foram 151 testes distintos aprovados.
- O planejamento do reajuste voluntário cobre consultas, confirmação, concorrência e interface das próximas etapas.
