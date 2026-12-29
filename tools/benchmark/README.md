# Benchmark local da API em Linux

O runner executa baseline e revisão instrumentada em containers Linux com o mesmo runtime, PostgreSQL, arquitetura, dataset e limites cgroup. Ele recusa imagens com arquitetura incompatível. Nenhum endpoint externo é chamado; os dados e certificados são sintéticos.

Requer Python 3.10+, Docker local, `openssl` e imagens locais do runner/runtime e PostgreSQL 18.7. A API recebe 2 CPU/768 MiB, tráfego sequencial, 30 requests por rota por repetição. O runner imprime agregados JSONL sem corpos HTTP, SQL ou segredos. Os cgroups v2 fornecem CPU e memória. O banco é interrompido/reiniciado uma vez para validar fail-closed e recuperação da sessão sintética.

Exemplo (crie as imagens das versões autorizadas antes):

```bash
python3 tools/benchmark/backend-container.py \
  --before sp33-api:baseline-arm64 --after sp33-api:instrumented-arm64 \
  --platform linux/arm64 --db-image sp33-pg:arm64 --repetitions 12
```

Os resultados usados na Entrega 3.3.6 estão na pasta compartilhada `ENTREGA-3.3-evidencias/` do workspace. Consulte o relatório consolidado para metodologia, números, variabilidade e limitações.

## Entrega 3.4

`backend-34.py` compara duas imagens locais da API com dados sintéticos equivalentes em PostgreSQL tmpfs. Requer Docker, Python 3 e OpenSSL. As imagens devem estar disponíveis na mesma arquitetura. A API recebe 2 CPU e 768 MiB, e o banco recebe 1 CPU e 768 MiB, com tmpfs de 512 MiB. O runner verifica a margem livre de 8 GiB antes de cada grupo e remove somente seus containers e sua rede.

```bash
python3 tools/benchmark/backend-34.py \\
  --before sp34-api:baseline-arm64 --after sp34-api:candidate-arm64 \\
  --platform linux/arm64 --db-image sp33-pg:arm64 --repetitions 5 --explain
```

A ordem das versões alterna entre repetições, reduzindo o efeito de variação temporal. Cada repetição usa um usuário sintético equivalente para respeitar o rate limiting. São 30 leituras sequenciais por rota e repetição. `--diagnostics-only --repetitions 1` executa a sondagem de comandos e conexões sem a série de latência. `--explain` executa EXPLAIN ANALYZE do resumo em banco descartável com parâmetros sintéticos representativos. As estatísticas PostgreSQL distinguem DISCARD ALL de outros comandos. Os eventos 3301 de diagnóstico usam uma execução separada com limiar reduzido. CPU e memória são valores do cgroup da API, incluindo o processo auxiliar de coleta. As aberturas EF são lógicas e podem reutilizar conexões físicas do pool.

O tráfego da interface do PostgreSQL inclui bytes de protocolo e resets. A comparação usa timestamps distintos para favoritos, cuja ordenação atual não define desempate para datas iguais.
