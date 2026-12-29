# API

> [Estado publicado da V14 e operação](V14.md) · 4.10.6 e 4.11. As condições de pré-publicação documentam a janela anterior. Para o estado atual, consulte a referência vinculada.

Resposta padrao:

```json
{
  "success": true,
  "data": {},
  "message": null,
  "errors": null
}
```

## Health

- `GET /health`

## Auth

- `GET /api/auth/csrf`
- `POST /api/auth/register`
- `POST /api/auth/login`
- `POST /api/auth/password/forgot`
- `POST /api/auth/password/reset`
- `POST /api/auth/logout`
- `GET /api/auth/me`
- `PUT /api/auth/me`

Auth usa cookie HttpOnly. A API nao retorna JWT/token no login. Para `POST`, `PUT`, `PATCH` e `DELETE`, envie `X-CSRF-TOKEN` obtido em `GET /api/auth/csrf`.

Recuperacao de senha (Entrega 2.4):

`Email__PasswordReset__Enabled` exige habilitacao explicita (padrao `false`) e configuracao valida da fila. Com a recuperacao desabilitada, ambos os POSTs retornam `503` com mensagem uniforme, respeitando CSRF e rate limiting. Nenhum pedido entra na fila e nenhum token e consumido.

```json
POST /api/auth/password/forgot
{
  "email": "pessoa@example.com"
}
```

A resposta publica e generica para contas existentes e inexistentes, evitando enumeracao de usuarios. Para uma conta valida e ativa, a API persiste um pedido. O worker gera o token temporario do ASP.NET Core Identity proximo ao despacho.

```json
POST /api/auth/password/reset
{
  "userId": "00000000-0000-0000-0000-000000000000",
  "token": "token-url-safe",
  "novaSenha": "NovaSenhaSegura123"
}
```

O token de redefinicao usa o provider de protecao de dados do Identity e expira em 1 hora. O token e URL-safe e nao deve ser salvo em storage do frontend nem registrado em logs.

Atualizacao de perfil autenticado:

```json
{
  "nome": "Joao Luis",
  "email": "novo@email.com"
}
```

Somente `nome` e `email` podem ser atualizados nesta fase. Roles e tipo de acesso nao sao aceitos neste contrato. Alteracao de senha autenticada continua fora deste endpoint.

## Categorias

- `GET /api/categorias`
- `GET /api/admin/categorias` Admin
- `GET /api/admin/categorias/{id}` Admin
- `POST /api/admin/categorias` Admin
- `PUT /api/admin/categorias/{id}` Admin
- `PATCH /api/admin/categorias/{id}/status` Admin
- `DELETE /api/admin/categorias/{id}` Admin

`GET /api/categorias` retorna apenas categorias ativas. Os endpoints admin retornam categorias ativas e inativas. Categorias em uso por conteudos nao podem ser excluidas fisicamente; desative a categoria ou remova os vinculos antes de excluir.

## Conteudos

- `GET /api/conteudos`
- `GET /api/conteudos/{id}`
- `GET /api/conteudos/{slug}`
- `POST /api/admin/conteudos` Admin
- `PUT /api/admin/conteudos/{id}` Admin
- `DELETE /api/admin/conteudos/{id}` Admin
- `PATCH /api/admin/conteudos/{id}/publicacao` Admin
- `PATCH /api/admin/conteudos/{id}/publicar` Admin
- `PATCH /api/admin/conteudos/{id}/despublicar` Admin

Conteudos de video/audio/material nao enviam arquivo binario para a API nesta fase. O cadastro usa metadados e `url` externa, por exemplo YouTube ou Google Drive, conforme `origem`. Materiais de apoio tambem usam links externos `http/https`; nao ha upload. A estrategia completa esta em `MEDIA_STRATEGY.md`.

O contrato detalhado de listagem, detalhe e enums de conteudos/formacoes esta em `CONTENT_CONTRACT.md`.

## Favoritos

- `GET /api/favoritos`
- `POST /api/conteudos/{id}/favoritar`
- `DELETE /api/conteudos/{id}/favoritar`
- `POST /api/favoritos/{conteudoId}`
- `DELETE /api/favoritos/{conteudoId}`

## Progresso

- `POST /api/conteudos/{id}/concluir`
- `POST /api/progresso/conteudos/{conteudoId}/concluir`
- `DELETE /api/progresso/conteudos/{conteudoId}/concluir`

## Plano Biblico

- `GET /api/planos-biblicos/ativo`
- `GET /api/planos-biblicos/me/ativo`
- `GET /api/planos-biblicos/me/historico`
- `POST /api/planos-biblicos`
- `POST /api/planos-biblicos/alterar`
- `GET /api/planos-biblicos/{id}`
- `GET /api/planos-biblicos/{id}/dias`
- `GET /api/planos-biblicos/progresso/posicao-atual`
- `POST /api/planos-biblicos/dias/{diaId}/concluir`
- `POST /api/planos-biblicos/dias/{diaId}/desmarcar`
- `GET /api/planos-biblicos/{id}/calendario/atrasos`
- `GET /api/planos-biblicos/{id}/calendario/simulacao`
- `POST /api/planos-biblicos/{id}/calendario/reajustes`

Criacao de plano:

```json
{
  "nome": "Plano Pastoral",
  "duracaoAnos": 1,
  "duracaoMeses": 0,
  "dataInicio": "2026-06-11"
}
```

`dataInicio` é opcional. Quando omitida ou nula, a API usa o dia civil de `Calendar:TimeZone` (padrão `America/Sao_Paulo`). Uma data explícita válida em `YYYY-MM-DD` continua sendo usada. A resposta devolve a data efetiva em `dataInicio`.

Alteracao de plano:

```json
{
  "duracaoAnos": 0,
  "duracaoMeses": 6,
  "modo": "ContinuarDeOndeParei",
  "planoAtivoId": "a355a1a7-1412-49b3-89b0-cec559a17655"
}
```

`planoAtivoId` é opcional. Quando informado, deve corresponder ao plano ativo do usuário. Se o plano ativo mudou, a API responde `409` sem criar outro sucessor. O cliente deve recarregar o ativo antes de oferecer uma nova alteração.

O histórico e os dias dos planos substituídos estão disponíveis para consulta. Concluir ou desmarcar em plano não ativo responde `409`. Continuar com a sequência pastoral esgotada responde `422` e preserva o plano ativo.

Detalhes de BaseBiblica, sequencia pastoral, importacao e peso de leitura estao em `BIBLE_PLAN.md`.

### Projeções do plano — Entrega 2.2.6

`GET /api/planos-biblicos/ativo` e `GET /api/planos-biblicos/me/ativo` incluem `calendarioAtrasos` no plano ativo. `GET /api/dashboard/me` inclui o mesmo objeto em `planoBiblicoAtivo`. O objeto é aditivo e usa a mesma regra civil do endpoint de situação.

```json
{
  "calendarioAtrasos": {
    "hoje": "2026-12-03",
    "diasEmAtraso": 5
  }
}
```

A lista de dias é a fonte de datas e de conclusões por leitura. A previsão de término vem de `dataFimPrevista`. No dashboard, o campo já existente `leituraHoje` representa a primeira pendência por número de dia na sequência pastoral. Retorna `null` quando o plano inteiro está concluído ou sem dias. Uma leitura concluída agendada para hoje deixa de ocultar a primeira pendência. O cliente que precisa de diagnósticos, previsão simulada ou token consulta as rotas de calendário.

`GET /api/planos-biblicos/progresso/posicao-atual` segue retornando a maior ordem pastoral de um capítulo concluído **no plano ativo**, com o ID do capítulo. Com um sucessor recém-criado, sem conclusões próprias, responde com ordem `0` e ID `null`. A leitura calcula o valor a partir do progresso ativo e funciona com projeções persistidas antigas. A operação de continuar segue buscando a primeira lacuna do ciclo, inclusive quando alguém conclui e desmarca dias fora de ordem.

### Reajuste voluntário do calendário — Entrega 2.2.4

As três rotas exigem sessão autenticada e são restritas ao plano ativo do titular. O cliente pode obter o ID com `GET /api/planos-biblicos/me/ativo`. As respostas de sucesso usam `Cache-Control: no-store`. As datas usam `YYYY-MM-DD` no fuso civil do backend, configurado por `Calendar:TimeZone` (padrão `America/Sao_Paulo`).

**Consultar a situação**

```http
GET /api/planos-biblicos/a355a1a7-1412-49b3-89b0-cec559a17655/calendario/atrasos
Cookie: __Host-ServicoPalavra=<cookie-de-sessao>
```

```json
{
  "success": true,
  "data": {
    "planoId": "a355a1a7-1412-49b3-89b0-cec559a17655",
    "hoje": "2026-12-31",
    "diasEmAtraso": 5,
    "leiturasPendentes": 30,
    "dataFimPrevista": "2027-01-24",
    "podeSimular": true,
    "diagnostico": {
      "pendenciasSemData": 0,
      "datasPendentesDuplicadas": 0,
      "datasEmColisaoComHistorico": 0,
      "previsaoFimDivergente": false
    }
  },
  "message": null,
  "errors": null
}
```

`diasEmAtraso` conta cada dia de leitura pendente com previsão anterior a `hoje`, mesmo quando duas leituras têm a mesma data. A contagem de `leiturasPendentes` inclui as leituras sem previsão. `podeSimular` indica que há efeito a confirmar, inclusive se a única alteração for na previsão final ou se a ação manual partir de zero atrasos. Qualquer titular de plano ativo pode consultar a simulação.

`pendenciasSemData` conta dias, enquanto `datasPendentesDuplicadas` e `datasEmColisaoComHistorico` contam datas distintas. `previsaoFimDivergente` compara a previsão persistida à maior data do calendário atual, usando o início quando nenhuma leitura tem previsão. Diagnósticos reportam a condição existente sem alterar os registros.

**Simular**

```http
GET /api/planos-biblicos/a355a1a7-1412-49b3-89b0-cec559a17655/calendario/simulacao
Cookie: __Host-ServicoPalavra=<cookie-de-sessao>
```

```json
{
  "success": true,
  "data": {
    "situacao": {
      "planoId": "a355a1a7-1412-49b3-89b0-cec559a17655",
      "hoje": "2026-12-31",
      "diasEmAtraso": 5,
      "leiturasPendentes": 30,
      "dataFimPrevista": "2027-01-24",
      "podeSimular": true,
      "diagnostico": {
        "pendenciasSemData": 0,
        "datasPendentesDuplicadas": 0,
        "datasEmColisaoComHistorico": 0,
        "previsaoFimDivergente": false
      }
    },
    "dataFimEstimada": "2027-01-29",
    "tokenSimulacao": "<token-opaco-da-api>",
    "temAlteracoes": true
  },
  "message": null,
  "errors": null
}
```

A API lê o plano, os dias e o progresso em uma só instrução de banco, sem rastrear ou alterar essas entidades. A simulação distribui as pendências por `DiaNumero` a partir de `hoje` e pula as datas ocupadas por dias concluídos desse plano. `dataFimEstimada` é a maior data entre o histórico concluído e as novas datas. Simulações do mesmo estado e dia geram a mesma proposta. O token é opaco e sua representação pode variar entre respostas equivalentes.

Quando a agenda já coincide com a proposta ou o plano não tem pendências, a resposta traz `temAlteracoes: false`, `tokenSimulacao: null` e a previsão atual. Uma divergência de previsão em plano sem pendências fica disponível no diagnóstico para manutenção.

**Confirmar**

Envie o token recebido somente após a confirmação do usuário. O token é obrigatório, tem até 2.048 caracteres e é válido até a próxima meia-noite civil, enquanto a proposta permanecer compatível com o plano e o progresso.

```http
POST /api/planos-biblicos/a355a1a7-1412-49b3-89b0-cec559a17655/calendario/reajustes
Content-Type: application/json
Cookie: __Host-ServicoPalavra=<cookie-de-sessao>; __Host-ServicoPalavra-Csrf=<cookie-csrf>
X-CSRF-TOKEN: <token-obtido-em-GET-/api/auth/csrf>

{"tokenSimulacao":"<token-opaco-da-api>"}
```

```json
{
  "success": true,
  "data": {
    "planoId": "a355a1a7-1412-49b3-89b0-cec559a17655",
    "dataFimPrevista": "2027-01-29",
    "diasReajustados": 30
  },
  "message": null,
  "errors": null
}
```

`diasReajustados` conta dias com datas alteradas. Pode ser zero quando só a previsão final mudou. A confirmação compartilha o bloqueio transacional por usuário com criação, substituição, conclusão e desmarcação. Redistribui somente as pendências e grava o término na mesma transação. O início, a sequência pastoral, os dias concluídos, os registros de progresso e a posição bíblica são preservados.

O token usa o Data Protection existente e vincula titular, plano, dia civil e impressões do estado inicial e do resultado proposto. Se o mesmo resultado já estiver gravado e o plano, o progresso e o dia ainda corresponderem ao token, o reenvio devolve o mesmo `200` sem nova gravação. Uma confirmação que perdeu validade devolve `409`. O cliente deve buscar nova simulação e solicitar outra confirmação.

```json
{
  "success": false,
  "message": null,
  "errors": [
    "A simulacao do calendario esta desatualizada. Simule novamente antes de confirmar."
  ]
}
```

| HTTP | Quando ocorre |
| --- | --- |
| `200` | Consulta, simulação ou confirmação bem-sucedida, inclusive o reenvio compatível. |
| `400` | Corpo ausente ou inválido na confirmação, ou validação CSRF recusada. A validação do corpo usa o formato padrão de erro do ASP.NET Core. |
| `401` | Sessão ausente ou inválida. |
| `404` | Plano inexistente ou de outra conta. Nas consultas de calendário, inclui um plano próprio que deixou de estar ativo. |
| `409` | Na confirmação, plano próprio inativo, token inválido ou incompatível com a conta, a rota, a data civil, o calendário ou o progresso. |
| `415` | A confirmação recebeu um tipo de conteúdo incompatível com JSON. |
| `429` | Limite global ou da rota excedido. As consultas usam a política `general` e a confirmação usa `sensitive`. Respeite `Retry-After` quando presente. |

**Clientes antigos e publicação**

As rotas e os formatos anteriores continuam disponíveis. Consultar o plano ou o dashboard e concluir ou desmarcar uma leitura agora preservam as datas e a previsão persistidas. A lista de dias continua incluindo as pendências vencidas e o dashboard apresenta a primeira pendência na sequência. Criação e substituição continuam gerando seus próprios calendários. Manter, recusar ou fechar uma oferta é uma decisão do cliente e não chama a escrita de reajuste.

O frontend anterior não oferece o novo reajuste. Valide as versões em conjunto e libere o backend desta entrega somente quando o frontend que disponibiliza a ação voluntária puder entrar em serviço junto com ele. Planeje uma janela de corte que evite servir clientes antigos com o backend novo ou misturar instâncias que ainda façam reajustes automáticos com o fluxo voluntário. Para reverter, retire o fluxo voluntário junto com a restauração do par compatível anterior. O rollback de código preserva datas já confirmadas. Uma versão anterior pode voltar a mover pendências automaticamente nas próximas operações.

## Dashboard

- `GET /api/dashboard/me`

## Biblioteca

Biblioteca foi removida da V2 inicial. Nesta fase, o backend nao possui endpoints, entidades, tabelas ou servicos especificos de Biblioteca.

Conteudos/Formacoes continuam sendo o nucleo do produto e seguem expostos pelos endpoints de `Conteudos`, com categorias, favoritos, progresso, dashboard, admin de conteudos e plano biblico.

## Trilhas

Trilhas foram removidas da V2 inicial. A plataforma nesta fase trabalha com conteudos/formacoes individuais, categorias, favoritos, progresso de conteudo, dashboard, admin de conteudos e plano biblico.

As tabelas historicas `TrilhasFormacao` e `TrilhasConteudos` podem existir em bancos criados por migrations antigas, mas nao ha endpoints ou codigo ativo para trilhas nesta fase.
