# Revisão complementar da Entrega 3.7

A revisão considera o backend `33dd0a7df4691470415b4c70e3b0c24da1bf4d3b` e o frontend `3b98e4d0cf22e74e6794c308b5dbbf97eb5e2e8d` como baselines anteriores. A story permanece `entrega-3.7-cold-start-infraestrutura`.

## Revisão do código

A instrumentação adicional lê dois tempos do cronômetro na inicialização e consulta a configuração uma vez no interceptor singleton. A emissão de eventos novos e a leitura explícita de `db.Model` dependem de `STARTUP_DIAGNOSTICS=true`. Com a opção desligada, o interceptor preserva apenas a telemetria já existente e uma condição simples na abertura de conexão. Os logs preexistentes de bootstrap continuam ativos. A configuração de diagnóstico não modifica as políticas de autenticação ou de readiness.

A projeção do resumo restringe todas as consultas ao usuário e plano, mantém a transação de leitura existente e calcula totais junto dos primeiros sete dias. A busca da próxima leitura fora da primeira página permanece. A suíte cobre ausência de plano, isolamento, contagens e próxima leitura após sete dias. O teste de regressão confirma uma consulta no caminho com próxima leitura na primeira página. A rota legada segue disponível.

No cliente, o 400 de CSRF inválido invalida o token e retorna erro com orientação de nova tentativa. Não há reenvio automático da escrita. O teste Chromium verifica um POST por ação, nova obtenção do token e preservação das opções na tentativa manual. A preparação de CSRF conserva a repetição limitada de GET. O proxy continua sem repetir mutações.

## Comparação intercalada

[Quatro pares](evidencias/entrega-3.7/intercalado.json) alternaram a ordem das versões no mesmo PostgreSQL descartável. Baseline é a 3.6 e candidata é a 3.7. O diagnóstico adicional esteve desligado em ambas. O limite foi aplicado apenas à API. Os tempos abaixo são medianas em ms.

| Cenário | Métrica | Baseline | Candidata |
|---|---|---:|---:|
| Sem limite | Health após iniciar contêiner | 1.069,7 | 1.086,8 |
| Sem limite | Login após readiness | 126,2 | 120,2 |
| Sem limite | Dashboard inicial | 66,6 | 64,2 |
| Sem limite | Dashboard subsequente | 6,6 | 6,5 |
| 0,1 CPU e 512 MiB | Health após iniciar contêiner | 28.494,2 | 27.142,4 |
| 0,1 CPU e 512 MiB | Login após readiness | 6.048,0 | 5.850,2 |
| 0,1 CPU e 512 MiB | Dashboard inicial | 3.796,6 | 3.550,1 |
| 0,1 CPU e 512 MiB | Dashboard subsequente | 394,0 | 396,8 |

O login foi mais rápido em três dos quatro pares sem limite e em quatro dos quatro com limite. A regressão anterior não se repetiu. As medianas de CPU acumulada com limite foram 3,91 e 3,71 s, e os picos de memória medianos foram 158,7 e 159,9 MiB. A amostra pequena e a variação de agendamento impedem atribuir ganho de cold start ao código. O ensaio anterior com latência TCP continua demonstrando redução das consultas do resumo em comparação à versão 3.6.

## Modelos compilados e bootstrap

Foi gerado um protótipo exclusivamente em cópia temporária com EF Core 10.0.16 e ferramenta 10.0.9. A geração produziu 24 arquivos para AppDbContext e quatro para DataProtectionDbContext. A aplicação usa Identity no primeiro contexto e chaves persistentes no segundo. O protótipo selecionou modelos PostgreSQL por `UseModel` e preservou a seleção dinâmica para SQLite. Os arquivos gerados somaram aproximadamente 3.310 linhas.

Em [dois pares temporários](evidencias/entrega-3.7/modelos-compilados-prova.json), a mediana de readiness com limite foi 20.020,5 ms sem modelo compilado e 21.205,7 ms com ele. Sem limite, foi 1.026,2 e 1.023,3 ms. O protótipo iniciou com o schema local preparado. Esses ensaios não comprovam equivalência de migrations futuras, de todos os provedores ou de todos os caminhos de Identity e Data Protection.

A [documentação da Microsoft](https://learn.microsoft.com/en-us/ef/core/performance/advanced-performance-topics#compiled-models) descreve a regeneração após alterações do modelo e limitações de suporte. A manutenção exigiria geração e verificação de compatibilidade por provedor, testes de migrations e revisão de código gerado. O custo e o risco não se justificam pelo benefício observado. O protótipo foi descartado e nenhum modelo compilado foi incorporado.

O bootstrap mantém verificações de migrations, seed e armazenamento de chaves necessários antes do tráfego. O experimento anterior de agrupamento de papéis não mostrou benefício consistente. Não foi identificada outra operação comprovadamente redundante cuja remoção preserve os requisitos.

## Decisão

**GO para encerrar a 3.7 localmente.** Manter as alterações revisadas e registrar os limites dos ensaios. A hibernação real de Render, Neon e Vercel não foi medida novamente. O custo e a latência de regiões hospedadas permanecem dependentes de validação futura autorizada. O relatório original da 3.7 preserva os resultados e as limitações.
