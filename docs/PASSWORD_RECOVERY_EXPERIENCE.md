# Entrega 2.3.5 — Evidências da recuperação

## Segurança e enumeração

A Entrega 2.3.4 mediu 20 solicitações por grupo em SQLite e servidor de teste local. Os valores abaixo são p50 e p95 em milissegundos.

| Grupo | p50 | p95 |
| --- | ---: | ---: |
| Conta ativa | 0,86 | 1,02 |
| Inexistente | 0,83 | 0,96 |
| Inativa | 0,86 | 1,86 |
| Bloqueada | 0,86 | 1,02 |
| Administrativa | 0,85 | 1,32 |

O teste também compara status e corpo, verifica no-store e no-referrer e exige ausência de Server-Timing nas rotas de senha. A evidência é limitada ao ambiente local e não demonstra ausência de canais de tempo em produção. Banco, carga, filas, cache, rede e cabeçalhos de proxies podem alterar as distribuições.

A regra vigente permite recuperação de contas ativas, inclusive administrativas, não confirmadas e temporariamente bloqueadas. Contas inativas não recebem envio. A redefinição não remove bloqueios de login. A fila mantém limites persistentes e a validação do Security Stamp.

## E-mail e integração

Os textos HTML e simples mantêm a identidade Serviço da Palavra — Sentinelas da Manhã, a validade de uma hora e a orientação para ignorar solicitações desconhecidas. A mensagem não inclui imagens remotas ou links promocionais. O teste integrado usa PostgreSQL descartável e o adaptador Mailjet com HTTP simulado, verificando rastreamento desativado no payload, link, redefinição e revogação. A mensagem efetivamente recebida e sua entregabilidade dependem de um piloto futuro autorizado.

## Desempenho para a Entrega 3

A medição local da Entrega 2.3.4 registrou no dashboard quatro para cinco leituras SQL por requisição e p95 de 6,79 para 11,51 ms, em 20 amostras por versão. A validação imediata do Security Stamp é responsável pela leitura adicional. Investigar o impacto sob carga e em rede na Entrega 3, preservando a revogação imediata. Os resultados locais não estimam cobrança do Neon.

## Publicação coordenada

Publicar primeiro o frontend compatível com links antigos e fragmentos e depois o backend. O contrato JSON e o calendário permanecem compatíveis. Preservar o certificado e as chaves de Data Protection. Para rollback, reverter primeiro o backend e manter o frontend compatível durante a validade dos últimos fragmentos emitidos. Aguardar ao menos uma hora após a última emissão e considerar atrasos de entrega antes de reverter o frontend. Não há migration nesta entrega.
