# Resumo das medições da 3.4.5.1

## Dashboard sustentado

Medianas das quatro rodadas de 60 requisições, 12 simultâneas. Cada célula de latência representa a mediana dos percentis de cada rodada.

| Grupo | Consulta | p50 ms | p95 ms | req/s | p95 por rodada ms | CPU API ms | CPU PG ms | Alocação MiB/req | Abertura lógica ms/req |
|---|---|---:|---:|---:|---|---:|---:|---:|---:|
| baseline | api | 188,0 | 389,3 | 52,7 | 599 / 198 / 482 / 297 | 131,9 | 1015,7 | 0,3 | 0,0 |
| baseline | separate | 185,9 | 294,8 | 57,5 | 251 / 286 / 304 / 303 | 125,2 | 932,3 | 0,3 | 0,0 |
| both | api | 103,4 | 352,9 | 62,4 | 300 / 406 / 504 / 196 | 117,3 | 280,2 | 0,3 | 0,2 |
| contents | api | 192,0 | 202,5 | 63,7 | 403 / 192 / 201 / 204 | 109,8 | 963,6 | 0,3 | 0,0 |
| dashboard | api | 102,7 | 205,0 | 71,8 | 404 / 205 / 205 / 192 | 97,5 | 223,5 | 0,3 | 0,0 |
| trgm | api | 148,4 | 300,1 | 53,3 | 494 / 194 / 398 / 202 | 128,9 | 1011,9 | 0,3 | 0,0 |

## Rotas públicas

Medianas de quatro rodadas com 12 requisições e concorrência 4. A busca ampla usa página profunda.

| Grupo | Rota | p50 ms | p95 ms | req/s |
|---|---|---:|---:|---:|
| baseline | broad | 186,3 | 197,5 | 22,1 |
| baseline | contents | 77,5 | 107,2 | 50,8 |
| baseline | rare | 288,2 | 301,7 | 15,1 |
| contents | broad | 164,4 | 192,0 | 25,7 |
| contents | contents | 54,9 | 147,5 | 72,4 |
| contents | rare | 194,9 | 207,0 | 23,6 |
| trgm | broad | 142,1 | 191,5 | 26,5 |
| trgm | contents | 89,1 | 107,8 | 48,4 |
| trgm | rare | 45,7 | 146,1 | 75,2 |

## Escrita e WAL

Atualização de 100 títulos em transação revertida. A primeira repetição pode incluir imagens completas de páginas no WAL.

| Grupo | Mediana ms | WAL mediano bytes |
|---|---:|---:|
| baseline | 2,7 | 198221 |
| contents | 2,0 | 208357 |
| dashboard | 2,3 | 206968 |
| trgm | 10,5 | 325740 |
| both | 3,7 | 216254 |
| trgm_titulo | 5,1 | 240939 |
| trgm_resumo | 1,9 | 232056 |
| trgm_descricao | 7,3 | 250946 |

## Tamanho dos índices

| Índice | Bytes |
|---|---:|
| contents_order | 1671168 |
| dashboard_contents | 1015808 |
| trgm_titulo | 1171456 |
| trgm_resumo | 966656 |
| trgm_descricao | 1196032 |

## Planos

Medianas de duas execuções EXPLAIN ANALYZE com buffers. Os parâmetros foram reconstruídos a partir das consultas normalizadas.

| Grupo | Listagem ms | Busca rara página ms | Busca rara contagem ms | Recentes ms | Janela ms |
|---|---:|---:|---:|---:|---:|
| baseline | 11,4 | 31,3 | 32,0 | 12,8 | 5,6 |
| contents | 0,2 | 4,9 | 34,6 | 11,7 | 5,5 |
| dashboard | 12,5 | 34,2 | 33,0 | 0,1 | 5,2 |
| trgm | 18,0 | 1,5 | 1,3 | 16,8 | 7,7 |
| both | 0,2 | 7,3 | 47,4 | 0,2 | 9,3 |

## Recursos do dashboard sustentado

Medianas por rodada. RX e TX incluem HTTP, PostgreSQL e observação. Memória em MiB, tráfego em KiB. Os contadores de abertura lógica incluem abertura e espera pelo pool.

| Grupo | Consulta | Memória API | Pico API | Memória PG | RX API | TX API | Comandos EF/req | PIDs observados | CPU limitada API ms |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| baseline | api | 134,3 | 142,4 | 600,6 | 387,1 | 516,3 | 5,0 | 24,5 | 1346,7 |
| baseline | separate | 119,8 | 128,1 | 605,4 | 408,0 | 488,2 | 6,0 | 24,5 | 1190,7 |
| both | api | 134,8 | 142,4 | 597,7 | 391,9 | 516,8 | 5,0 | 24,5 | 1256,0 |
| contents | api | 133,9 | 142,2 | 603,8 | 390,0 | 515,2 | 5,0 | 24,5 | 755,9 |
| dashboard | api | 133,8 | 142,2 | 605,4 | 387,1 | 514,8 | 5,0 | 24,5 | 1657,9 |
| trgm | api | 135,3 | 142,3 | 586,9 | 379,8 | 516,6 | 5,0 | 24,5 | 755,0 |

## Concorrência da carga curta

Medianas das quatro rodadas de 12 requisições. O perfil é a largura máxima de cada lote.

| Grupo | Consulta | Concorrência | p50 ms | p95 ms | req/s |
|---|---|---:|---:|---:|---:|
| baseline | api | 1 | 18,3 | 80,2 | 27,3 |
| baseline | api | 4 | 83,7 | 149,0 | 51,0 |
| baseline | api | 12 | 93,0 | 193,2 | 61,2 |
| baseline | separate | 1 | 32,8 | 86,4 | 24,2 |
| baseline | separate | 4 | 89,8 | 152,9 | 37,7 |
| baseline | separate | 12 | 166,6 | 192,1 | 63,9 |
| both | api | 1 | 6,5 | 92,4 | 41,4 |
| both | api | 4 | 91,3 | 100,8 | 56,8 |
| both | api | 12 | 141,9 | 248,9 | 49,6 |
| contents | api | 1 | 16,2 | 71,0 | 36,2 |
| contents | api | 4 | 105,8 | 149,2 | 33,5 |
| contents | api | 12 | 182,3 | 281,0 | 46,4 |
| dashboard | api | 1 | 94,5 | 246,7 | 10,0 |
| dashboard | api | 4 | 54,0 | 146,5 | 69,8 |
| dashboard | api | 12 | 12,4 | 59,6 | 378,6 |
| trgm | api | 1 | 17,0 | 87,5 | 28,2 |
| trgm | api | 4 | 134,6 | 194,3 | 34,8 |
| trgm | api | 12 | 163,1 | 212,6 | 56,2 |
