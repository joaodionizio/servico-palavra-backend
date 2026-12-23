# Entrega 2.3.5 — Interface e experiência de recuperação

Status: review

## Plano e aceite

- Reutilizar o layout de autenticação e a política de senha vigente.
- Transferir o e-mail do login apenas em memória e oferecer confirmação genérica com intervalo de cinco minutos.
- Melhorar validação, foco, visibilidade independente e tratamento de falhas sem reenvio automático.
- Preservar links antigos e novos, segurança e contratos JSON.
- Validar com gates completos, Playwright e PostgreSQL descartável com Mailjet simulado.
- Registrar capturas, evidências de enumeração e publicação coordenada. Não criar migrations.

## Verificação

- `bash tools/verify.sh` aprovado com 311 testes, 4 unitários e 307 de integração, sem falhas ou casos ignorados.
- PostgreSQL 18.6 descartável e Mailjet HTTP simulado no fluxo completo. Nenhum envio real.

Evidências e publicação coordenada em [Experiência de recuperação](../../docs/PASSWORD_RECOVERY_EXPERIENCE.md).
