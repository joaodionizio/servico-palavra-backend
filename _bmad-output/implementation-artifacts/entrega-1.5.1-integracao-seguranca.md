# Entrega 1.5.1 — Integração das correções de segurança

Branch local `integration/security-hardening`, da `main` `e34f8099c543539ff76cb235cddb454bd84ff376`. O merge `36cc84f36ef5b8e06df6cdbc1764233db1c54554` preserva os históricos das PRs #1 e #3 e integra com o frontend `5b6f3dd7d1bcfe3b04e6a1d709ede09582094be8`.

## Contrato e aceitação

- Atualizações e publicação serializam alterações do mesmo conteúdo. Materiais omitidos preservam a coleção. Uma lista vazia limpa a coleção e uma lista preenchida a substitui atomicamente. Falhas preservam conteúdo e materiais anteriores. A mudança não exige migração de schema.
- A autorização administrativa permanece no ASP.NET Core. Escritas exigem CSRF em transporte verificável quando o cookie exige HTTPS. Partições anônimas usam a identidade autenticada do proxy ou o endereço de transporte quando permitido. O backend valida HMAC, validade, nonce, método e alvo. Em `required`, as quatro escritas anônimas de autenticação sem declaração válida recebem `403`. A proteção contra replay e os limites usam estado por processo.
- Build Release sem avisos ou erros. A suíte completa aprovou 137 testes, quatro unitários e 133 de integração, sem skips. Os 12 casos exclusivos de PostgreSQL rodaram em PostgreSQL 18.6 descartável e cobriram concorrência, bloqueios, falhas e preservação do estado.
- O teste integrado em loopback passou usando Chromium, Next.js, ASP.NET Core e PostgreSQL. Confirmou contas independentes, `403` de usuário comum em rota administrativa, cookies `HttpOnly` e `Secure`, CSRF, `required`, `429` com `Retry-After`, logout, retorno a rota protegida e uma única tentativa de login após cold start simulado.

## Auditoria

Foram revisados 178 commits alcançáveis por três branches e quatro refs de PR, configurações, documentação, workflows e a listagem de artefatos. A consulta não retornou artefatos ou releases. Gitleaks apontou quatro ocorrências de senhas sintéticas em fixtures de teste. A revisão de histórico e configuração não identificou credenciais expostas, chaves HMAC, strings de conexão com credenciais reais ou dados de usuários reais nas referências acessíveis.

O NuGet apontou duas dependências transitivas via ASP.NET Core Data Protection. `System.Security.Cryptography.Xml 8.0.2` tem 12 advisories altos e `8.0.5` cobre as correções listadas na linha 8. `System.Security.Cryptography.Pkcs 8.0.1` tem um advisory alto e um moderado, corrigidos em `8.0.2`. O projeto usa Data Protection e persistência de chaves no PostgreSQL. A revisão não encontrou endpoints que recebem XML ou PKCS para processamento direto. A atualização deve ser validada antes de publicar, cobrindo leitura das chaves existentes e continuidade das sessões. [Exemplo Xml](https://github.com/advisories/GHSA-7hqp-7c5m-4vq6) · [Pkcs alto](https://github.com/advisories/GHSA-846f-f764-76mx) · [Pkcs moderado](https://github.com/advisories/GHSA-2fmv-rv2c-59x7)

## Condições para publicação

1. Confirmar ausência de cobranças e configurar o segredo HMAC por ambiente no armazenamento de segredos do servidor.
2. Subir o backend em `optional`, habilitar a assinatura no frontend e validar a compatibilidade com consumidores existentes.
3. Validar `required` em ambiente hospedado, incluindo chamadas HTTP, partições a partir de duas redes reais, CSRF, cookies e reativação após inatividade. Confirmar a topologia hospedada, pois cotas e nonces ficam em memória por processo.
4. Executar rollback na ordem inversa de ativação. Voltar a `optional`, desabilitar ou reverter o frontend e então reverter o backend se necessário. Atualização de dependências, publicação e validação externa dependem de etapa autorizada.
