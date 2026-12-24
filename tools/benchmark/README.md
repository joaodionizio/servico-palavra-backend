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
