# Entrega 2.2.3 — Continuidade e proteção da alteração do Plano Bíblico

## Contrato e critérios de aceite

1. `POST /api/planos-biblicos/alterar` aceita `planoAtivoId` opcional e verifica o ID esperado após o bloqueio por usuário. Com outro plano ativo, responde `409` sem criar um sucessor. Solicitações sem ID seguem aceitas.
2. Continuar agrega conclusões do plano ativo e de seus antecessores até o último início ou reinício. Filtra a sequência pastoral por ocorrência persistida (`Ordem` e `BaseBiblicaId`), começando na primeira lacuna e pulando ocorrências equivalentes já concluídas. A duração agrupa apenas os trechos restantes. Conclusões originais ficam nos planos de origem.
3. Desmarcar no plano ativo retira aquela conclusão da continuidade, inclusive quando um sucessor legado repetiu a mesma ocorrência. Reiniciar passa a considerar um novo ciclo. Com a sequência pastoral esgotada, continuar retorna `422` sem substituir o ativo.
4. Planos substituídos continuam acessíveis pelo histórico e por seus dias. Concluir e desmarcar em plano não ativo retornam `409`. Consultas existentes mantêm o isolamento entre contas.
5. Validar cenários de continuidade, dados históricos e rollback. O PostgreSQL descartável verifica dois pedidos concorrentes com o mesmo ID. O frontend envia o ID, atualiza o plano em `409` e oferece consulta histórica somente leitura.

## Identidade e limites

A ocorrência pastoral une o ID do capítulo à sua ordem na sequência. O mesmo capítulo pode aparecer em várias ordens previstas, e mudar a duração muda o agrupamento dos dias. O sucessor mantém a ordem original dos trechos selecionados, inclusive quando há saltos. Pares divergentes em versões antigas da sequência são tratados como pendentes quando não há equivalência exata. Salmos paralelos podem ser deduplicados quando existe o número explícito em `SalmoNumero`, que passa a ser gravado na geração. Planos antigos podem carregar o salmo só no texto. O texto e o número do dia não são usados para inferir equivalência nesses casos. O fim da sequência pastoral continua determinando o `422`. A posição histórica exposta pela API segue como projeção do progresso do plano ativo.

## Ordem de integração

Publicar primeiro o backend com o campo opcional e validar pedidos antigos e protegidos. Depois publicar o frontend que envia o ID. Para reversão das duas versões, voltar primeiro ao frontend anterior. Schema, regras de data civil e política de reajuste existentes são suficientes para esta etapa.

## Verificação local

Estado da story no backend: em revisão.

- `bash tools/verify.sh` passou com build Release sem avisos, 4 testes unitários e 139 de integração aprovados.
- A etapa PostgreSQL 18.6 descartável passou com 38 testes, incluindo 15 do Plano Bíblico. Os 27 exclusivos de PostgreSQL somados ao gate padrão resultam em 170 testes distintos aprovados.
- Dois pedidos concorrentes com o mesmo ID produziram um sucessor e um `409`. O teste com clientes antigos omite o campo no JSON. A injeção de falha após gravar a substituição comprovou a reversão do plano e a preservação do progresso.
- Os casos de continuidade cobrem leituras em ordem, a primeira lacuna anterior à maior conclusão, mudança de duração, encadeamento, desmarcação inclusive em um sucessor legado, reinício, sequência esgotada e histórico somente leitura.
