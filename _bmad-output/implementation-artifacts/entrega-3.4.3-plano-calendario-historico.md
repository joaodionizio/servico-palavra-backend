# Entrega 3.4.3 — Plano bíblico, calendário e histórico

Status: review. Story `ENTREGA-3.4.3`. Baseline backend `6bb91b23094455b8343b60143fb524ab8c500098`; frontend `d5d927f592b2f26868ca718dffc4a8f20736429e`.

## Aceitação

1. Medir plano ativo, histórico, detalhes, dias, atrasos, simulação, posição e dashboard em PostgreSQL descartável, com dados sintéticos de diferentes durações e históricos.
2. Otimizar somente caminhos sustentados pelo diagnóstico, preservando calendário persistido, datas civis, histórico, isolamento, continuidade, confirmação voluntária e idempotência.
3. Comparar respostas, comandos, conexões, SQL, latência, CPU, memória e transferência. Executar regressão e suíte completa, respeitando a reserva de 20 GB.
4. Manter contratos HTTP, autenticação, revogação, HMAC, CSRF, limites de requisição e instrumentação. Não alterar schema, frontend ou recuperação de senha.

## Implementação e integração

O calendário de leitura utiliza uma projeção com os campos necessários ao cálculo e à assinatura, filtrada pelo plano e pelo usuário. A confirmação mantém a leitura com bloqueio e a transação existentes. A representação usada na assinatura mantém a ordem e os nomes dos campos anteriores.

Não há dependência de uma nova versão do frontend. As versões do backend podem coexistir: a simulação de cada versão pode ser confirmada pela outra. A reversão consiste em voltar à versão anterior do backend, sem migração de dados. A integração e a publicação aguardam autorização.

O [relatório da entrega](../../docs/ENTREGA-3.4.3.md) reúne resultados, limites e parecer. Os scripts locais estão em `tools/benchmark/planos-343.py` e `tools/benchmark/planos-343-seed.sql`.
