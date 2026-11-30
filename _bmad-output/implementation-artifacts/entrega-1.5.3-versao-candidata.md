# Entrega 1.5.3 — Versão candidata

Os dois repositórios usam `integration/security-hardening` com PRs em draft para `main`. A aceitação da candidata exige CI verde nos SHAs publicados, sem acionar produção. A implantação e a ativação de `required` dependem de validação hospedada isolada e autorização separada.

## Correções e critérios

- [PR #1](https://github.com/joaodionizio/servico-palavra-backend/pull/1) (`6154aad`) e [PR #3](https://github.com/joaodionizio/servico-palavra-backend/pull/3) (`2fbe4d7`) integradas em `36cc84f`. Preservam a atomicidade dos materiais de apoio, os limites nomeados por identidade e o CSRF em transporte verificável.
- `6fb2198` corrigiu as dependências de criptografia. A baseline `7ee62f008136` usa .NET 10 LTS, SDK 10.0.404, ASP.NET Core/EF 10.0.15 e Npgsql 10.0.4. O NuGet audita dependências diretas e transitivas da aplicação, ferramentas de build e testes. O restore falha em qualquer advisory ou erro da fonte de auditoria.
- A validação anterior executou 4 testes unitários e 135 de integração, incluindo 12 exclusivos do PostgreSQL 18.6 descartável. A CI conserva a suíte padrão, exige PostgreSQL nos testes de transação e verifica o Dockerfile em Linux amd64. O Gitleaks verifica os commits da PR com saída redigida.
- O contrato OpenAPI comparado em laboratório é idêntico. Os dois modelos PostgreSQL correspondem aos snapshots. O novo snapshot de Data Protection descreve a tabela existente. O ensaio de atualização, reinício e rollback manteve as chaves criptografadas e a continuidade de cookies, CSRF e reset de senha. [Evidências](entrega-1.5.2.1-dotnet-10.md)

## Checklist operacional

- [ ] Confirmar custo adicional zero e cotas nos planos Render Free e Vercel Hobby, incluindo a duração efetiva da função no frontend.
- [ ] Preservar PostgreSQL, histórico EF, nome da aplicação, certificado e tabela de chaves de Data Protection. Conferir o backup e a disponibilidade da imagem anterior. Qualquer migração de produção requer autorização própria.
- [ ] Configurar `TRUSTED_CLIENT_IDENTITY_KEY` com 32 bytes aleatórios em hexadecimal, exclusivos por ambiente e iguais nos dois servidores correspondentes. Guardar a chave nas variáveis de servidor.
- [ ] Em implantação autorizada, atualizar backend em `TrustedClientIdentity__Mode=optional` e habilitar depois a assinatura no frontend via HTTPS. Confirmar consumidores diretos antes de promover a configuração.
- [ ] Validar o modo `required` em hospedagem isolada com duas redes reais, incluindo independência de cotas, `429`, `Retry-After`, rejeição de autenticação direta, sessão, cookies e CSRF. Nonces e cotas são mantidos por processo.
- [ ] Medir cold start do .NET 10 no Render, memória e latência com tráfego em rajada e cadenciado. Registrar p50 e p95.
- [ ] Para reversão coordenada, voltar o backend a `optional`, desativar a assinatura ou reverter o frontend e só então reverter a imagem do backend, se necessário. Conferir sessões, dados e chaves após a reversão. O .NET 8 fica reservado ao retorno emergencial pela compatibilidade demonstrada em laboratório.

## Entrega 3 — Investigação de latência

Em ensaio local em rajada sob 0,1 CPU e 512 MB, o p95 de `/api/conteudos` subiu de 402,0 para 1.098,5 ms. Com intervalo de 175 ms entre requisições, o p95 passou de 623,4 para 622,4 ms. Reproduzir em ambiente hospedado autorizado antes de atribuir causa ou definir otimizações. [Metodologia e medições](entrega-1.5.2.1-dotnet-10.md)
