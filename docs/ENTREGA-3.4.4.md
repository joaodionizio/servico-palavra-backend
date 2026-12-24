# Entrega 3.4.4 — Conteúdos e paginação

## Resultado local

**Parecer GO para avaliação da Entrega 3.4.5**, sujeito à aprovação técnica desta entrega. A candidata reduziu a transferência PostgreSQL nas listagens e preservou os contratos verificados. A Entrega 3.4.5 permanece sem execução.

O backend está na branch `feat/entrega-3.4.4-conteudos-paginacao`, criada a partir de `5287a524ea41ea423e5e8b64655fce88cbcdab93`. As alterações da 3.4.4 permanecem disponíveis para revisão, sem commit. O frontend permanece em `d5d927f592b2f26868ca718dffc4a8f20736429e`.

## Encerramento da 3.4.3

O commit local aprovado ficou em `5287a524ea41ea423e5e8b64655fce88cbcdab93`, com mensagem `perf(planos): project calendar reads and preserve benchmark evidence`. Seu pai é `6bb91b23094455b8343b60143fb524ab8c500098`. O relatório e as evidências finais foram incluídos no repositório em [ENTREGA-3.4.3.md](ENTREGA-3.4.3.md).

Antes do commit, revisei o diff completo, os arquivos novos e padrões de credenciais. Os hashes de 126 documentos dos PDBs Release foram comparados aos arquivos locais, sem divergências. A suíte da 3.4.3 não foi repetida para criar o commit. A branch anterior, as referências de main e os stashes foram preservados.

## Diagnóstico da listagem

A listagem pública e a administrativa executavam a contagem e a página separadamente. Com sessão autenticada, a sondagem confirmou três comandos EF e três aberturas lógicas por requisição. O PostgreSQL registrou três comandos de negócio e sessão e três `DISCARD ALL` no ensaio. A consulta por slug autenticado usou quatro comandos, incluindo consultas de favorito e progresso. A consulta por ID usou dois. Não houve N+1 na listagem.

A consulta da página carregava entidades completas de conteúdo, categoria e criador. O SQL da baseline selecionava inclusive campos do criador e a descrição longa, sem uso no resumo. O acesso por descrição continua necessário quando a busca filtra esse campo. Os filtros de texto e a ordenação ainda exigem varredura e ordenação em bases maiores. As páginas profundas mantêm o custo de `OFFSET`.

## Alterações realizadas

As consultas de página passaram a projetar os campos dos resumos públicos e administrativos. O criador deixou de ser carregado na listagem. A categoria continua disponível nos resumos e os filtros mantêm suas regras de visibilidade. A contagem permanece separada da página. A ordenação recebeu o identificador como último desempate, preservando os critérios anteriores.

A paginação continua por deslocamento. Não foram adicionados cache compartilhado, índice persistente ou migration. Os fluxos de detalhes, escritas e autorização permaneceram intactos.

## Método de medição

As versões Release foram executadas no macOS ARM64 com PostgreSQL 18.6 em contêiner ARM64 descartável. Foram usadas bases de 100, 3.000 e 30.000 conteúdos sintéticos, com categorias ativas e inativas, registros publicados e privados e descrições longas. As rodadas alternaram a ordem das versões, com quatro repetições por base.

O ensaio incluiu páginas iniciais e profundas, busca ampla e seletiva, categoria, tipo, consulta por slug e ID e rotas administrativas. As cargas públicas incluíram execução sequencial, concorrência de 4 e 12 trabalhadores, duas ondas de até 24 requisições e tráfego com intervalo de 175 ms. Foram medidas 8.160 requisições na comparação principal, todas com HTTP 200.

O proxy local contou bytes do protocolo PostgreSQL nas duas direções, sem TLS e sem registrar seu conteúdo. Os tempos SQL vieram de `pg_stat_statements`. O evento 3301 registrou comandos EF e aberturas lógicas em sondagens separadas. CPU e RSS foram medidos no processo da API. A [tabela completa](evidencias/entrega-3.4.4/benchmark-resumo.md) inclui máximos, desvio, vazão, erros e tráfego. Os [dados brutos](evidencias/entrega-3.4.4/benchmark.jsonl) preservam cada rodada.

### Comparação representativa

Valores são medianas das rodadas, na ordem baseline e candidata. O tráfego recebido é medido por requisição.

| Base e carga | p50 ms | p95 ms | PostgreSQL recebido B | req/s |
|---|---:|---:|---:|---:|
| 100, primeira página sequencial | 4,32 → 3,30 | 11,04 → 10,14 | 56.156 → 7.392 | 174,7 → 236,4 |
| 3.000, primeira página sequencial | 6,31 → 5,22 | 16,80 → 14,98 | 56.324 → 7.560 | 126,7 → 159,2 |
| 30.000, primeira página sequencial | 16,32 → 15,25 | 24,10 → 25,95 | 56.399 → 7.635 | 55,4 → 58,7 |
| 30.000, página profunda sequencial | 39,47 → 33,93 | 42,38 → 36,39 | 56.300 → 7.536 | 25,3 → 29,3 |
| 30.000, primeira página em rajada | 60,58 → 49,65 | 75,26 → 62,43 | 56.513 → 7.749 | 315,1 → 391,8 |
| 30.000, página profunda em rajada | 223,85 → 119,73 | 254,07 → 135,99 | 56.302 → 7.538 | 95,8 → 172,6 |
| 30.000, busca seletiva sequencial | 62,22 → 62,07 | 64,29 → 65,42 | 56.256 → 7.617 | 16,0 → 16,0 |

Na página profunda em rajada de 30.000 itens, a CPU da API por grupo de 48 requisições passou de 0,30 para 0,17 s. O RSS final passou de 280 para 269 MiB. Os corpos HTTP permaneceram equivalentes nas comparações. A redução do tráfego PostgreSQL na primeira página grande foi de cerca de 86,5%.

### Reavaliação da rajada da 3.1

O ensaio adicional usou 25 conteúdos, Linux ARM64 nativo, 0,1 CPU e 512 MiB por contêiner da API. Foram feitas duas rodadas com ordem alternada. Cada perfil utilizou 105 requisições públicas, com até 24 trabalhadores na rajada e intervalo de 175 ms no tráfego cadenciado. O intervalo entre perfis respeitou a janela do limitador.

| Perfil | p50 ms | p95 ms | Maior latência ms | req/s |
|---|---:|---:|---:|---:|
| Rajada | 1.498,36 → 1.246,46 | 2.143,25 → 2.082,91 | 2.401,12 → 2.278,64 | 12,99 → 14,25 |
| Cadenciado | 16,78 → 13,79 | 205,94 → 178,74 | 587,90 → 312,40 | 4,31 → 4,47 |

As métricas são medianas das duas rodadas, exceto o maior valor de latência. As 840 respostas foram HTTP 200. O p95 da rajada continua elevado sob a cota de CPU. O ganho de p95 foi pequeno neste cenário. A 3.1 usou AMD64 emulado e outra configuração de carga, o que limita a comparação direta com seus números. [Dados da rajada](evidencias/entrega-3.4.4/rajadas-cota-3.1.jsonl).

Uma tentativa inicial da comparação principal apresentou HTTP 500 durante a rajada através do proxy. Ajustei o backlog e o envio TCP do proxy e repeti a comparação completa. A causa exata daquele erro não foi comprovada. O ensaio histórico com AMD64 e uma tentativa assinada com HTTP 403 foram descartados. A medição final usou a rota pública anônima em ARM64.

### Planos e limitações

O [EXPLAIN corrigido](evidencias/entrega-3.4.4/explain-corrigido.jsonl) foi executado somente no PostgreSQL descartável. Para a página profunda de 30.000 itens, a consulta de página passou de 35,47 para 33,87 ms em uma execução. A baseline usou junção, ordenação e acesso ao criador. A candidata manteve a ordenação e a junção da categoria. A contagem continuou usando varredura sequencial. Na busca seletiva, a varredura permaneceu e o custo ficou próximo de 30 ms por consulta de contagem no plano individual.

Os planos de busca do arquivo principal foram substituídos para análise pelo arquivo corrigido. A primeira coleta usou valores sem os curingas de `LIKE`. As métricas de latência e tráfego do benchmark principal utilizaram as requisições HTTP reais e permanecem válidas.

Houve pioras pontuais no p95 da primeira página grande e da busca seletiva. A otimização não elimina o custo de busca textual e de páginas profundas. As medições locais são curtas, com caches aquecidos e sem a latência de rede de produção. O CPU e o RSS representam a API, com resolução limitada do `ps`. O proxy e o protocolo local também influenciam o tempo observado.

## Equivalência e segurança

As respostas foram comparadas entre versões em cada base e rota. O teste de paginação em PostgreSQL verificou 80 itens públicos empatados em quatro páginas, sem repetição e com ordem estável. A rota privada retornou 404 e a administrativa retornou 401 sem autenticação. O teste de regressão verifica projeção sem tracking, ausência de carregamento do criador e filtros de categoria e publicação. A suíte existente cobre autenticação, revogação, CSRF, HMAC e rate limiting.

A ordenação dos empates anteriores não era definida. O identificador fixa essa ordem em uma base estável. Inserções e exclusões concorrentes ainda podem deslocar páginas por causa da estratégia de deslocamento existente.

## Validação e recursos

O build Release passou sem avisos ou erros. O teste direcionado passou. A suíte completa aprovou 4 testes unitários e 333 de integração, sem testes ignorados. Os testes que exigem PostgreSQL foram habilitados no banco descartável. A auditoria NuGet foi concluída sem avisos após repetir o restore com acesso ao cache normal. [Build](evidencias/entrega-3.4.4/build-release.txt) · [Teste direcionado](evidencias/entrega-3.4.4/testes-direcionados.txt) · [Suíte completa](evidencias/entrega-3.4.4/testes-completos.txt) · [Auditoria](evidencias/entrega-3.4.4/restore-auditoria.txt).

Os controles de armazenamento usaram a reserva de 20 GB. A [medição inicial](evidencias/entrega-3.4.4/storage-before.json) registrou 54,89 GB disponíveis. A configuração Docker manteve a meta BuildKit de 3 GB, confirmada por `docker buildx inspect`. O PostgreSQL utilizou armazenamento temporário em memória.

A [medição após a limpeza](evidencias/entrega-3.4.4/storage-after.json) registrou 53,4175 GB disponíveis. A variação observada foi de −1,4689 GB e a menor leitura de controle foi 53,25 GB. O volume físico também reflete atividade de outros processos e do Docker Desktop.

O contêiner PostgreSQL, os contêineres da API, a rede temporária, as publicações Release e os arquivos temporários da tarefa foram removidos. O runtime público ARM64 .NET 10.0.16 foi baixado para evitar emulação e removido após o ensaio. A imagem PostgreSQL existente foi preservada. Nenhum volume persistente de outro projeto foi removido.

## Reprodução

Os scripts estão em `tools/benchmark/`. O ensaio principal exige duas publicações Release e um banco PostgreSQL descartável e vazio chamado `sp344bench`, com usuário `sp344lab` e `pg_stat_statements` habilitado. A opção `--pg-port` recebe a porta de loopback. O script cria dados sintéticos e compara as duas APIs.

```sh
python3 tools/benchmark/conteudos-344.py --before /tmp/base --after /tmp/candidata --pg-port PORTA > resultado.jsonl
python3 tools/benchmark/conteudos-344-resumo.py resultado.jsonl
```

O ensaio de rajadas exige um contêiner PostgreSQL identificado com o rótulo da tarefa e a imagem local do runtime informado. O script cria e remove sua própria rede e seu banco de teste. O ambiente deve ser descartável. O comando usa `--postgres-container` para identificar o contêiner.

## Encerramento

O parecer local é GO para avaliação da 3.4.5. Permanecem o custo de varredura de busca, o custo de páginas profundas e a latência elevada na rajada limitada a 0,1 CPU. A 3.4.4 permanece sem commit para revisão. A 3.4.5 não foi iniciada.

As referências de main, branches anteriores e stashes foram preservadas. Não houve push, merge, deploy, acesso à produção ou contratação. O custo adicional foi de R$ 0.
