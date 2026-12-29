# Entrega 3.4.5 — Conexões, índices e consumo

Story: `ENTREGA-3.4.5`. Status: revisão técnica.

Baseline do backend: `def57504d7a5c7d0bf9e73f3d1385762291070b9`.
Frontend: `d5d927f592b2f26868ca718dffc4a8f20736429e`.

## Critérios de aceitação

1. Medir aberturas, reutilização, resets, saturação, cancelamento e recuperação do pool em ambiente descartável.
2. Reconciliar os índices das migrations e examinar os planos e custos de escrita das alternativas.
3. Medir latência, vazão, erros, CPU, memória, GC, ThreadPool e transferência sob 0,1 CPU e 512 MiB.
4. Preservar contratos, autenticação, isolamento, calendário e configurações de produção.
5. Registrar as propostas e riscos; manter mudanças de schema sujeitas a autorização posterior.

## Integração e dependências

A entrega depende da baseline 3.4.4. Não exige alteração do frontend. A revisão dos resultados precede qualquer proposta de migration. A criação e a reversão dos índices exigem autorização própria e verificação de capacidade. A 3.4.6 permanece sem execução.

O [relatório técnico](../../docs/ENTREGA-3.4.5.md) registra as evidências e o parecer NO-GO para avanço automático.
