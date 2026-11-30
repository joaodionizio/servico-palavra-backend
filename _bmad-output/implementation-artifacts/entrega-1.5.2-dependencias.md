# Entrega 1.5.2 — Dependências criptográficas do backend

Branch local `integration/security-hardening`. Baseline `36cc84f36ef5b8e06df6cdbc1764233db1c54554`. O patch está em `6fb2198`. O patch frontend associado está em `ec41aee`.

## Contrato e ordem de integração

A mudança conserva o esquema do banco, o discriminador de Data Protection, as chaves existentes e os contratos de cookies, CSRF e recuperação de senha. Uma futura publicação pode começar pelo backend. Para a ativação hospedada da identidade assinada, mantenha a ordem `optional` → frontend assinado → validação → `required`. O rollback dos pacotes foi testado com o mesmo banco, certificado e chaves.

## Resolução auditada

A cadeia original era `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore 8.0.11` → `Microsoft.AspNetCore.DataProtection 8.0.11` → `System.Security.Cryptography.Xml 8.0.2` → `System.Security.Cryptography.Pkcs 8.0.1`. A referência de Xml 8.0.5 em Infrastructure resolve Pkcs 8.0.2 pela dependência oficial para `net8.0` e preserva as versões de Data Protection e Entity Framework. [Xml 8.0.5](https://www.nuget.org/packages/System.Security.Cryptography.Xml/8.0.5)

- Xml 8.0.2 → 8.0.5 corrige os 12 advisories altos enumerados na baseline NuGet. `GHSA-23rf-6693-g89p`, `GHSA-37gx-xxp4-5rgx`, `GHSA-6588-8gv4-xfgh`, `GHSA-7hqp-7c5m-4vq6`, `GHSA-8q5v-6pqq-x66h`, `GHSA-c399-9853-6jmj`, `GHSA-cvvh-rhrc-wg4q`, `GHSA-g8r8-53c2-pm3f`, `GHSA-mmjf-rqrv-855v`, `GHSA-r955-8q5j-3h83`, `GHSA-vrv5-2jg9-4mmr` e `GHSA-w3x6-4m5h-cxqf`. [Advisory Microsoft](https://github.com/advisories/GHSA-7hqp-7c5m-4vq6)
- Pkcs 8.0.1 → 8.0.2 corrige as duas entradas da baseline, uma alta e uma moderada. [GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx) · [GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7)

A auditoria das dependências diretas e transitivas de toda a solução retornou zero advisories. O `dotnet publish -c Release` local e o publish extraído da imagem Docker contêm as duas DLLs corrigidas e os respectivos pacotes no `.deps.json`.

O Dockerfile resolveu `sdk:8.0` em 8.0.428 e `aspnet:8.0` em 8.0.34 no build Linux ARM64 local. O trace do host confirmou que as duas DLLs resolvidas na execução vieram do framework compartilhado 8.0.34, com `FileVersion 8.0.3226.50405`, a mesma versão de arquivo das DLLs do publish. A Microsoft encerrou o suporte à linha .NET 8 em 10/11/2026. O Dockerfile e a versão principal foram preservados. [Releases .NET 8](https://github.com/dotnet/core/blob/main/release-notes/8.0/README.md)

## Evidências

- Restore com auditoria transitiva, build Release e `tools/verify.sh` com PostgreSQL 18.6 descartável. Passaram 4 testes unitários e 133 de integração, sem skips, tanto no macOS quanto em Linux com o SDK 8.0.428 do Dockerfile e um PostgreSQL descartável novo.
- Integração Chromium → Next.js → ASP.NET Core com TLS em loopback e PostgreSQL confirmou autenticação, autorização, CSRF, HMAC em `required`, rate limiting e cold start simulado.
- O teste de continuidade usou publish anterior em Linux 8.0.27, novo Docker Release em 8.0.34, reinício da versão nova e rollback ao publish anterior. Um certificado sintético protegeu o conjunto de chaves persistido no PostgreSQL. A mesma origem HTTPS e o mesmo banco foram usados em todas as etapas.
- A versão nova aceitou cookie de sessão e CSRF pré-existentes e consumiu o token de recuperação emitido pela anterior. A sessão permaneceu válida após reinício. No rollback, a versão anterior aceitou cookie, CSRF e token de recuperação emitidos pela versão nova. O perfil autenticado, o HTTP 400 sem CSRF e o login após redefinir a senha foram verificados. A quantidade e o hash do conjunto de chaves criptografadas permaneceram iguais.
- A primeira tentativa nativa encontrou a limitação do macOS com `EphemeralKeySet`. A prova final em Linux preservou a configuração normal de proteção por certificado.

## Prevenção e publicação

A CI pode executar `dotnet restore -p:NuGetAuditMode=all` com `NU1901` a `NU1904` tratados como erro e guardar a saída de auditoria direta e transitiva. Secret scanning e Gitleaks podem ser avaliados em runner padrão gratuito do GitHub para os repositórios públicos. Nenhum gate ou serviço foi habilitado nesta etapa. [Secret scanning](https://docs.github.com/en/code-security/concepts/secret-security/secret-scanning) · [Gitleaks](https://github.com/gitleaks/gitleaks)

Faltam CI remota para os SHAs locais, a decisão sobre o runtime .NET 8 fora de suporte e a validação hospedada de `required` e de duas redes reais. O rollback comprovado é de compatibilidade e voltaria a introduzir as versões afetadas.
