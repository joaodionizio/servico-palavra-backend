# Entrega 3.2 — Continuidade de sessão e integração local

Status: review. Story compartilhada `ENTREGA-3.2` com o frontend. Escopo aprovado em 23/12/2026. Referência funcional backend `316216f2eceb82eab1aa9cbf7d447b571a636994`, frontend `daa44dd3fb3dc0ef337aa7c9fd99b45750fe3b85`. Branch local `integration/entrega-3.2` nos dois repositórios.

## Critérios de aceitação

1. Integrar os commits candidatos preservando ambos os pais, mains, reservas, stashes e schema aditivo existente. Recuperação desabilitada na composição do aplicativo, inclusive se a flag for true. Exercício de recuperação apenas em fixtures simulados explicitamente habilitados.
2. Preservar API, cookies, supervisor de sessão, stamp imediato, CSRF, autorização, HMAC, manutenção, cotas e semântica do calendário. Nenhuma migration nova, alteração SQL ou publicação.
3. Instrumentar autenticação com eventos de causa, status, duração e ID de correlação validado. Não registrar credencial, cookie, token, usuário, IP, texto de exceção ou URL sensível.
4. O frontend trata 401 atual como sessão inválida, 403 como recusa, falhas transitórias como estado recuperável sem acesso protegido, retry/cancelamento ordenados; contrato REST e códigos continuam compatíveis. Se o proxy novo falar com a API anterior, a falta de telemetria adicional não impede requests. Se API nova falar com frontend anterior, mantém respostas existentes.
5. Gates completos de regressão em PostgreSQL descartável e fixtures sintéticos, teste de compatibilidade das sessões entre versões e de revogação, medição comparável do overhead. Sem escrita de produção e sem deploy automático.

Ordem: merge local de reserva + candidata e testes, correção frontend, instrumentação backend/proxy e validação integrada. Revisar antes de qualquer publicação futura. Rollback por SHA e schema aditivo mantido. Parecer final condicionado aos gates completos; causa histórica da Entrega 2 permanece indeterminada.

## 3.2.1

A árvore candidata preservada, inclusive controles da fila e no-store. Registro de opções da recuperação bloqueado por padrão; fixtures isolados explicitam a permissão. Build Release/auditoria NuGet e 327 testes (4 unitários + 323 integração) com PG 18.7 aprovados, sem skips. Estado dos provedores e estratégia de publicação documentados no relatório compartilhado. A próxima subetapa afeta o frontend sem mudanças de contrato.

## 3.2.3

Instrumentação estruturada sem serviço externo. Middleware registra evento 3201 (revalidação) com causa, ID de correlação, status e duração. Challenge e recusa usam evento 3202; validação do stamp marca revogação imediata, resultado já cacheado do handler Identity permite classificar expiração ou falha de unprotect. A causa detalhada fica somente em logs, não nos corpos de resposta. HMAC missing/invalid é registrado sem declaração, nonce, IP ou chave. IDs de correlação de transportes verificados são aceitos apenas como GUID, demais recebem ID aleatório. Gate de Release, audit e 331 testes (4 unitários + 327 integração) em PG 18.7 descartável aprovados. Casos estruturados de 200, falta de sessão, ticket expirado, unprotect rejeitado, stamp revogado, recusa de role, HMAC ausente/inválido, manutenção e 429 aprovados. Benchmark comparativo e continuidade de versão no gate 3.2.4.

## 3.2.4

Gate local final 331/331, audit NuGet e Release aprovados. Dois ensaios de continuidade com DLLs exatas, PostgreSQL 18.7 descartável, runtime Linux/amd64 .NET 10.0.16 e PFX sintético confirmaram cookie integração → reserva; reserva e integração → nova API → restart com chaveiro; ambos 401 após mudança de stamp, segunda conta 200. Schema 7, chaveiro e fila vazia preservados; calendário/histórico iguais. Antes/depois n=50 por perfil, 2 SQL por GET, p50 estável e p95 +~1,4 ms em laboratório. Sem conclusão sobre a causa histórica nem autorização de publicação. Revisão local BMAD concluída. Status review até aprovação.
