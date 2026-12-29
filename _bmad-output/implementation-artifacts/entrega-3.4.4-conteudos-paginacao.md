# Entrega 3.4.4 — Conteúdos e paginação

Status em revisão. Story `ENTREGA-3.4.4`. A baseline do backend é `5287a524ea41ea423e5e8b64655fce88cbcdab93`. O frontend permanece em `d5d927f592b2f26868ca718dffc4a8f20736429e`.

## Critérios de aceitação

1. Comparar listagens públicas e administrativas em bases de 100, 3.000 e 30.000 conteúdos com filtros, páginas iniciais e profundas.
2. Medir latência, variabilidade, vazão, erros, comandos, conexões, CPU, memória e tráfego com cargas sequenciais e concorrentes. Reavaliar a rajada da 3.1.
3. Preservar respostas, filtros, visibilidade e metadados. Garantir ordenação estável quando os campos anteriores empatarem.
4. Preservar autenticação, autorização administrativa, revogação, HMAC, CSRF, limites e observabilidade. Validar com a suíte completa e PostgreSQL descartável.
5. Manter a paginação por deslocamento, o schema e o frontend. Respeitar a reserva de armazenamento e remover os recursos descartáveis da tarefa.

## Implementação e integração

As listagens projetam os campos dos resumos. A contagem e a página permanecem consultas separadas. A ordenação existente recebe o identificador como último desempate. A consulta de detalhes e as escritas conservam seus fluxos.

O contrato HTTP permanece compatível com o frontend atual. A reversão consiste em retornar à versão anterior do backend, sem alteração de dados. A publicação depende de autorização própria.

O relatório e as evidências são registrados em `docs/ENTREGA-3.4.4.md` e `docs/evidencias/entrega-3.4.4/`. Os scripts de medição ficam em `tools/benchmark/`.
