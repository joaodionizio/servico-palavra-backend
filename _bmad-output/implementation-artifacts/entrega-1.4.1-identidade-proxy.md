# Entrega 1.4.1 — Identidade do cliente entre Vercel e Render

Continuação da Entrega 1.4, na PR backend #3. O frontend parte de `1c423f7` na branch `fix/security-trusted-proxy-identity`. Desenvolvimento e testes usaram bancos isolados.

## Diagnóstico e contrato

A Vercel documenta que sua borda define `X-Forwarded-For` para a função. O proxy Next.js usa apenas esse valor, com IP único e literal, e somente com fonte `vercel` e `VERCEL=1`. As alternativas fornecidas pelo navegador e a declaração interna são removidas antes do encaminhamento. O Render termina o TLS na borda e entrega HTTP ao serviço. Sua documentação não garante a cadeia necessária para transportar a identidade do navegador até o Kestrel. Os metadados do serviço confirmaram plano Free, uma instância e monitoramento por `/health`. A conexão da Vercel retornou `403` ao consultar os metadados do projeto. A duração efetiva da função e as variáveis expostas continuam pendentes de verificação. [Vercel — Cabeçalhos](https://vercel.com/docs/headers/request-headers) · [Vercel — Variáveis de sistema](https://vercel.com/docs/environment-variables/system-environment-variables) · [Render — Serviços web](https://render.com/docs/web-services)

Em `X-ServicoPalavra-Client-Identity`, o proxy envia versão, época Unix, nonce, IP e HMAC-SHA256. A assinatura cobre a versão e os campos de identidade, o método e o destino HTTP bruto com caminho e query. O proxy só assina para um destino HTTPS e usa `redirect: manual`. O backend compara a assinatura em tempo constante, rejeita assinaturas duplicadas ou antigas e remove o cabeçalho antes da ação. A janela é de 120 segundos, com 5 segundos de tolerância no futuro. A comparação de IP para rate limiting usa a representação do .NET, incluindo normalização de IPv4 mapeado em IPv6. O identificador de sessão validado pelo Identity continua sendo a chave das políticas por usuário.

O nonce é reservado atomicamente por processo e fica na memória até expirar. O limite é de 32.768 entradas vivas. Atingido esse limite, novas declarações são rejeitadas até liberar espaço. A proteção cobre reutilização e concorrência na mesma instância. Se uma declaração for capturada, reinícios ou réplicas permitem reutilização até o vencimento. Chaves por ambiente, TLS, janela curta e exclusão do cabeçalho dos logs fazem parte desse modelo. O corpo permanece protegido pelo TLS e pelos controles existentes, e fica fora da assinatura. A verificação acrescenta HMAC, validação de campos e acesso à memória, sem chamadas de rede ou SQL.

## Acesso direto

Em `required`, login, cadastro, pedido de recuperação e redefinição de senha exigem declaração válida. Ausência ou erro retorna `403` antes de autenticação, CSRF e execução da ação. Health check, leituras públicas e outras rotas continuam com os controles existentes. A ausência de declaração nas rotas permitidas usa o IP de transporte anterior a qualquer encaminhamento, ou a partição compartilhada `ip:unknown` se ele faltar. Um cabeçalho de IP não seleciona a partição direta. A declaração válida também restaura o esquema HTTPS para o ASP.NET Core. Quando a verificação está ativa no Render, o redirecionamento público de HTTP é feito pela borda do provedor. A documentação do projeto menciona Swagger e consumidores diretos de desenvolvimento, cobertos pelo modo padrão. Nenhum outro consumidor necessário das quatro escritas foi identificado nos arquivos consultados. Confirme o inventário antes do aceite operacional. [Render — Health checks](https://render.com/docs/health-checks)

Na Entrega 1.4.2, uma chamada direta ao Render sem declaração recebeu `500` ao emitir ou exigir CSRF. O Render termina TLS na borda e a aplicação recebe HTTP quando não dispõe de um encaminhamento confiável. Se a política do cookie exige `Secure`, a emissão e a validação de antiforgery agora respondem `403` quando o HTTPS não pôde ser verificado. HTTPS local, encaminhamento de proxies explicitamente confiáveis e declarações válidas continuam aptos a emitir e validar tokens. [Render — Conexões públicas](https://render.com/docs/web-services#connecting-from-the-public-internet)

## Configuração

| Local | Configuração |
|---|---|
| Backend | `TrustedClientIdentity__Mode=disabled` (padrão), `optional` ou `required` |
| Backend e frontend | `TRUSTED_CLIENT_IDENTITY_KEY` com 32 bytes aleatórios codificados em 64 dígitos hexadecimais, iguais entre servidores e diferentes por ambiente |
| Frontend na Vercel | `TRUSTED_CLIENT_IDENTITY_SOURCE=vercel`, `VERCEL=1` fornecido pela plataforma e `API_BACKEND_URL` com HTTPS |

Em `optional`, o backend valida declarações presentes, e chamadas diretas sem declaração mantêm a compatibilidade para a transição. Em `disabled`, permanece o comportamento da Entrega 1.4. Armazene a chave entre os segredos dos servidores, fora das variáveis `NEXT_PUBLIC_*`, dos logs, das URLs e dos relatórios.

## Evidências locais

- Backend da PR #3 com a correção, 111 testes aprovados. A PR #1 isolada aprovou 97. A composição aprovou 134, incluindo a suíte de transações com PostgreSQL 18.6 descartável.
- Frontend da branch dedicada, 73 E2E aprovados. Com o proxy aplicado separadamente às PRs #1 e #2, foram aprovados 98 e 114 E2E, respectivamente. A composição temporária aprovou 139 E2E. O gate `npm audit --omit=dev --audit-level=high` passou e reportou uma dependência com severidade moderada.
- O cenário integrado em loopback executou Chromium, Next.js e ASP.NET Core com a cadeia TLS simulada, tanto nas branches da entrega quanto na composição. Confirmou cookies `HttpOnly` e `Secure`, CSRF, login e logout, `403` direto em autenticação, `429` na terceira tentativa de uma partição de teste, independência de IPv4 e IPv6, passagem de `Retry-After` e ausência da chave e da senha de teste nos logs.
- Os testes do backend confirmaram assinatura inválida, expiração, vinculação ao método, caminho e query e rejeição atômica de replay. Um relógio controlado aceitou uma declaração de 60 segundos e rejeitou uma de 121 segundos. A integração também atravessou uma espera simulada de 750 ms antes do backend receber o login.
- `Server-Timing` em 50 amostras locais de `/health` por cenário indicou mediana de 0,5 ms com declaração e 0,1 ms direto, com p95 de 0,7 ms e 0,3 ms. A amostra mede o processamento no backend local e inclui o restante do pipeline.

## Validação hospedada proposta

1. Após autorização específica, confirme saldo de uso gratuito e desative qualquer possibilidade de cobrança adicional para o ambiente. Use um Preview Vercel isolado, um Web Service Render Free separado e um banco descartável separado do Neon de produção. Use dados e contas sintéticas e limite o acesso ao Preview conforme os recursos gratuitos disponíveis. [Vercel — Hobby](https://vercel.com/docs/plans/hobby) · [Render — Free](https://render.com/docs/free)
2. Configure uma chave exclusiva nesse ambiente. Suba primeiro o backend em `optional`, com `/health` e sem IPs de proxies presumidos. Aponte o Preview para o backend isolado via HTTPS, habilite a assinatura no Next.js e confirme a exposição de `VERCEL=1` e o tempo efetivo da função. O Render documenta cerca de um minuto para reativar uma instância ociosa. No plano Hobby, confirme se Fluid Compute está ativo e se a duração configurada cobre a reativação. [Vercel — Duração](https://vercel.com/docs/functions/configuring-functions/duration) · [Render — Inicialização após inatividade](https://render.com/docs/free#spinning-down-on-idle)
3. Use duas redes distintas e contas de teste. Para cada rede, confirme a origem observada pela Vercel e a independência das cotas por meio de `429` e `Retry-After`. Teste cabeçalhos fornecidos pelo cliente, sessão, cookies, CSRF, cold start e preservação de caminho e query pela infraestrutura. Use evidência de tráfego e logs privados do ambiente, sem endpoint público de diagnóstico e sem registrar declarações ou chaves.
4. Confira consumidores diretos. Habilite `required` somente no ambiente isolado e confirme `403` nas quatro escritas sem declaração, `200` em `/health` e funcionamento dos consumidores legítimos. Confirme o fluxo normal após o período ocioso do Render, inclusive o limite de espera de CSRF do frontend na composição com a PR #2.
5. Para reverter, retorne o backend a `optional` antes de desativar a assinatura do frontend. Se necessário, volte ambos aos SHAs anteriores. Remova Preview, serviço, banco descartável e segredos e confira o encerramento dos recursos temporários. A validação hospedada requer nova autorização.
