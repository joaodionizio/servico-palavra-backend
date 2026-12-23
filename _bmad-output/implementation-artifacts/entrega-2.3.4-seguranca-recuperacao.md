# Entrega 2.3.4 — Segurança dos tokens e revogação de sessões

Status: review

## Objetivo e contrato

- Validar o Security Stamp no armazenamento em cada requisição autenticada, preservando a renovação normal do cookie.
- Redefinir com Identity e invalidar trabalhos pendentes na mesma transação. Preservar a política de senha e os contratos JSON.
- Enviar novos links com userId e token no fragmento. O formulário aceita links antigos por query e limpa a URL imediatamente.
- Integrar primeiro o frontend compatível com ambos os formatos, depois o backend. O rollback do backend mantém o frontend compatível. Para reverter o frontend, reverter primeiro a emissão de fragmentos e aguardar a validade dos links emitidos.

## Plano e aceitação

- Cobrir concorrência e revogação com PostgreSQL descartável e cookies reais de teste.
- Verificar fila, tokens, respostas uniformes, cabeçalhos e medições locais.
- Executar os gates completos dos dois repositórios e registrar resultados.
- Consultar Microsoft Identity 10 e OWASP Forgot Password. Preservar Data Protection e controles existentes.

## Verificação

- `bash tools/verify.sh` aprovado com 310 testes, 4 unitários e 306 de integração, sem falhas ou casos ignorados. Build Release sem avisos.
- PostgreSQL 18.6 descartável, HTTP simulado, concorrência determinística e medições locais documentadas.

Detalhes e ordem de publicação em [Segurança da recuperação](../../docs/PASSWORD_RECOVERY_SECURITY.md).
