# Entrega 2.3.2.1 — Transporte transacional Mailjet

Status: review

## Objetivo e escopo

Implementar o Mailjet Send API v3.1 como opção prioritária para recuperação de senha, a partir da baseline aprovada `eb98fd8623351fcc3fcc9eb77f1c59a127b5c6ae`.

- Reutilizar o sender, o contrato de aceitação/falha e a mensagem da Entrega 2.3.2.
- Enviar HTML e texto no mesmo pedido HTTPS com rastreamento explicitamente desabilitado.
- Validar configuração, limites, erros por mensagem, timeout e cancelamento. Manter logs sanitizados.
- Manter SMTP e Brevo selecionáveis explicitamente. Uma tentativa utiliza somente o provedor selecionado.
- Executar testes HTTP simulados e o gate completo com PostgreSQL descartável.
- Documentar a configuração do piloto, limitações e requisitos para a Entrega 2.3.3.

O contrato público de recuperação e o formato do link são preservados. A integração independe de mudanças no frontend. Fila persistente, migrations, criação de conta, envios reais e publicação estão fora do escopo.

## Aceitação

Os casos automatizados devem cobrir os tipos de resposta e de falha, o conteúdo, os controles de rastreamento, a ausência de dados sensíveis nos logs e as regressões do fluxo público. A validação efetiva de remetente, entrega e rastreamento depende do futuro piloto autorizado.

## Implementação e evidências

- `MailjetPasswordResetEmailSender.cs` usa Basic Auth por HTTPS, os dois formatos da mensagem e as opções de rastreamento desabilitadas por mensagem. Valida configuração e confirmação individual de aceitação, com leitura de resposta limitada.
- `DependencyInjection.cs` registra somente o provedor escolhido com redirecionamento e logs HTTP desabilitados.
- `MailjetPasswordResetEmailTests.cs` inclui 50 casos simulados de payload, configuração, seleção, erros, limites, timeout, cancelamento, resultado indeterminado e logs. Foram mantidos os testes do Brevo e do contrato público de recuperação.
- `.env.example` e `docs/DEPLOY.md` documentam as configurações de servidor, o piloto, as cotas do Free e os requisitos persistentes da Entrega 2.3.3.

O gate `bash tools/verify.sh` inicialmente bloqueou no NuGet Audit por CVE-2026-136581 e CVE-2026-133289 da baseline. O proprietário autorizou a correção separada para .NET 10.0.16 e SDK 10.0.405, registrada no commit `59637ddc19b27e10422692505de5db720264a47d`. A baseline corrigida passou em 222 testes e no build Docker linux/amd64, seguida de 272 testes (4 unitários e 268 de integração) com Mailjet, em PostgreSQL descartável. Ambos os builds Release tiveram zero avisos e erros, sem redução da auditoria.

O provedor pode aceitar mensagens e colocá-las em fila, inclusive após a cota diária. O status 429 sinaliza limitação da API, e o controle local persistente de volume fica para a Entrega 2.3.3. A inspeção da mensagem original recebida por destinatários externos permanece pendente. Nenhum envio externo foi efetuado.

O build Docker linux/amd64 do candidato Mailjet também foi aprovado.
