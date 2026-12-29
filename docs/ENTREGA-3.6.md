# Entrega 3.6 — Contratos e transferência de dados

Story compartilhada: `entrega-3.6-contratos-transferencia-dados`.

## Contratos

Dois GETs autenticados e sem armazenamento em cache:

- `/api/planos-biblicos/me/ativo/cronograma`: envelope usual com `plano` e `dias`, usando os mesmos DTOs públicos dos endpoints anteriores.
- `/api/planos-biblicos/me/ativo/resumo`: `plano`, `totalDias`, `diasConcluidos`, `sequencia`, `proximaLeitura` e `primeirosDias` (até sete). Sem plano ativo, o campo `data` do envelope é nulo.

A consulta usa o identificador do usuário autenticado em todas as projeções. Os GETs novos leem plano e progresso no mesmo snapshot: PostgreSQL usa uma transação de leitura com isolamento repeatable read; SQLite usa serializable. A contagem e a próxima leitura consideram as conclusões fora dos sete dias exibidos.

O middleware gzip negocia somente os GETs de dias e cronograma. Os corpos não incluem tokens e não refletem parâmetros da requisição. O framework mantém a resposta sem compressão quando o cliente não negocia gzip. Os demais endpoints mantêm seus contratos e sua política de compressão.

## Integração e reversão

Publicar o backend antes do frontend permite que o cliente novo use os contratos novos imediatamente. Se o frontend chegar primeiro, um 404 de rota desconhecida aciona os GETs antigos. Respostas 401, 403, 429 e 503 continuam seguindo o tratamento existente. Clientes antigos continuam usando os endpoints antigos. A reversão do backend mantém o cliente novo funcional pelo caminho de compatibilidade; a reversão do frontend não exige mudança no banco.

## Aceitação

- Comparar o OpenAPI existente e confirmar que somente as duas rotas foram adicionadas.
- Confirmar isolamento por usuário, ausência de plano, totais, próxima leitura após os sete primeiros dias, cache proibido e negociação gzip.
- Medir HTTP e SQL com dados sintéticos em PostgreSQL descartável; registrar custos das consultas adicionais.
- Preservar autenticação, CSRF, limites, calendário voluntário e recuperação desabilitada em produção.

O relatório quantitativo e os scripts de coleta do navegador ficam no frontend, em `docs/ENTREGA-3.6.md` e `docs/evidencias/entrega-3.6/`. O coletor HTTP e SQL está em `tools/benchmark/entrega-36-contratos.py`.
