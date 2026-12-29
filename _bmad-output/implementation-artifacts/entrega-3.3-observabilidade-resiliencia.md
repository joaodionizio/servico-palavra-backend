# Entrega 3.3 — Observabilidade geral e resiliência

Status: review. Story compartilhada `ENTREGA-3.3`. Escopo aprovado para execução local em 23/12/2026. Baselines backend `a004659c840a5605f098cbf10db95fc8fb809886` e frontend `9322abdf4f688c53020edcd94727a1c6d3231309`.

## Critérios de aceitação

1. Correlacionar proxy, API e SQL por identificador gerado pelo proxy, com validação de transporte e rotas normalizadas. Preservar os eventos de autenticação existentes, sem dados pessoais ou segredos.
2. Medir latência, tráfego, erros e saturação com limites de volume. Segmentar bootstrap, abertura de conexão e comandos, sem registrar SQL ou parâmetros.
3. Medir chamadas do cliente e proxy e falhas de carregamento/renderização com eventos locais sanitizados. Respeitar cancelamentos, sessão e contratos existentes.
4. Limitar prazos e tentativas de operações seguras, respeitar Retry-After e evitar repetição de escritas. Manter distinção entre manutenção, autorização e indisponibilidade.
5. Validar em PostgreSQL descartável, com testes integrais e ensaios comparáveis. Registrar limitações, custos, orçamento e guia operacional no relatório compartilhado.

Backend disponibiliza correlação e agregados em logs privados. Frontend gera e encaminha IDs no proxy, mantém compatibilidade com API anterior. Integrar backend antes do frontend, mantendo contratos HTTP e rollback independente. Sem migrations novas, publicação, serviços externos ou mudanças visuais. R$ 0.

## Execução final

Backend: Release compilado sem erros ou avisos. PostgreSQL 18.7 descartável, 334 testes aprovados (4 unitários e 330 de integração), sem skips. Os novos testes verificam correlação não falsificável, template de rota sem GUID/query, métricas agregadas de conexão/SQL, timeout GET 504, orçamento de log e saturação. Nenhuma migration. Frontend: typecheck, lint, build e 206 E2E aprovados, mais E2E de recuperação desabilitada aprovado. Há três warnings existentes de imagens. Três regressões E2E do primeiro ensaio de timeout foram corrigidas preservando a coordenação de headers da 3.2; o gate integral final passou.

Proxy TLS sintético: antes/depois n=50 cada, p50 0,92/0,85 ms, p95 1,47/1,39 ms, máximo 1,72/1,95 ms. 50 HMAC válidos em cada grupo. O ensaio final validou troca de correlação W3C recebido, remoção de baggage, falha de rede 503 e timeout 504 após 90.003 ms. Sem escrita ao backend real.

A comparação API/PG iniciou três grupos baseline, cada rota n=30, e registrou auth p50 entre 2,40 e 3,35 ms, dashboard 4,56–6,81 ms e conteúdo 2,54–6,43 ms; p95 por grupo, respectivamente, 3,83–5,13 ms, 5,24–15,72 ms e 3,97–11,63 ms. O máximo observado foi 44,72 ms. O baseline contou 660 chamadas SQL por grupo de 90 leituras. Foram 3 grupos, 270 respostas HTTP 200. O runtime saiu antes de produzir amostras comparáveis instrumentadas. O mesmo comportamento apareceu ao iniciar a mesma DLL baseline em tentativas posteriores, com saída de processo 131 no runtime de container e aborto nativo sinal 6 sem evento estruturado. Portanto o custo medido da instrumentação backend e a recuperação da interrupção PostgreSQL neste ensaio permanecem inconclusivos. A evidência dos 334 testes em PG permanece válida.

Tamanhos brutos dos bundles totais precisam usar a medição final em `ENTREGA-3.3-evidencias/bundles.jsonl`. Esse número agrega chunks de rotas diferentes e não representa bytes transferidos na primeira página. O middleware de desempenho do navegador registra TTFB, LCP, CLS por janela e duração máxima observada de evento em console local, sem endpoint de ingestão. Logo não há amostra de usuários reais ou série de RUM.

## Conclusão

GO para revisão da Entrega 3.3. NO-GO para iniciar 3.4 até revisar a falha do runtime do laboratório, obter p50/p95 e SQL instrumentados comparáveis e aprovar os critérios de observabilidade. Não houve acesso à produção ou mudança externa. Recuperação segue suspensa. Todos os commits desta entrega estão apenas nas branches locais.

## Complemento de investigação 3.3.6

O bloqueio de benchmark foi classificado. Baseline e instrumentada abortam `-6` quando executadas nativamente no macOS ARM64: `X509CertificateLoader` lança `PlatformNotSupportedException` ao usar `EphemeralKeySet` não suportado nessa plataforma. No Linux .NET 10.0.16 ambas as imagens alcançaram readiness sob cgroup real de 2 CPU/768 MiB. O código 131 histórico não foi reproduzido e não há `docker inspect`/logs preservados; o harness da 3.3 iniciava a API no host e o PostgreSQL em Docker, portanto não se pode afirmar que foi saída de um container da API.

Runner Linux com validação de arquitetura e cgroup em `tools/benchmark/`; cópias e evidências agregadas compartilhadas em `ENTREGA-3.3-evidencias/`. Comparações completas: ARM64 n=12 e AMD64 n=6, 30 requisições por rota/repetição, 3 rotas, PostgreSQL 18.7 sintético. Todos os reads medidos retornaram 200 e as contagens foram idênticas: 4 comandos por auth, 12 por dashboard e 6 por conteúdo. Nenhuma consulta adicional por instrumentação. O limite de RAM não foi atingido; p95/max AMD64 têm jitter de emulação.

Gate final: build Release `--no-restore`, 0 warnings/errors; PostgreSQL 18.7 descartável, 4 unitários +330 integração, zero skips. `tools/verify.sh` permaneceu sem saída no restore forçado por mais de 2m30s; build/teste foram concluídos usando assets restaurados localmente. Nenhuma fonte da aplicação, schema, frontend ou infraestrutura foi alterada. Parecer final: NO-GO temporário para executar a Entrega 3.4, que continua não iniciada. O socket Docker local desapareceu após a tentativa ampliada AMD64 n=12 esgotar espaço; a limpeza desse ensaio não pôde ser verificada. Restaurar Docker e conferir/remover containers/rede `sp33-*` antes do próximo gate PostgreSQL.
