# Entrega 2.5.1.1 — Barreira e baseline de rollback

Story comum `integration/entrega-2.5.1.1` e `rollback/entrega-2.5.1.1`, partindo respectivamente da 2.4 e 2.2.6 aprovadas. Objetivo exclusivamente resolver os bloqueios de publicação.

Contrato: `Maintenance__Mode=closed|restricted|open`, resposta 503 marcada e Retry-After, health GET/HEAD preservado, configuração inválida fecha. Restrito exige HMAC comprovado, IP configurado, sessão existente de UUID designado e papel Admin atual; recuperação continua indisponível. O processo em shutdown fecha admissão e registra drenagem agregada. A mudança de estado exige redeploy. Sem tabelas adicionais. O candidato mantém 2.4, o intermediário bloqueia permanentemente recovery em produção e conserva calendário da 2.2.6 e schema aditivo.

Ordem, dependências, comandos, aceites, recuperação e evidência completa em [Runbook 2.5](../../docs/ENTREGA_2_5_RUNBOOK.md). Gates backend candidato 325 e intermediário 195, incluindo PG 18.6, todos aprovados, além do NuGet e Docker linux/amd64. Frontend candidato 189 e intermediário 169 E2E, além de auditorias/typecheck/lint/build. Integração real local comprovada, CI remota e validações hospedadas aguardam autorizações.
