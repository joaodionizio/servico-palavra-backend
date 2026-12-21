# Plano Bíblico — Reajuste voluntário por atraso

Planejamento posterior à Entrega 2.2.1. A entrega atual corrige a data civil e preserva os fluxos publicados. As próximas subetapas abaixo são propostas para implementação.

## Onde o calendário é gravado hoje

| Operação | Comportamento atual | Tratamento proposto |
| --- | --- | --- |
| `GET /api/planos-biblicos/ativo`, `/me/ativo`, `/{id}` e `/{id}/dias` | Chamam `RealignForReadAsync`. Uma pendência anterior a hoje, nula, duplicada ou em colisão com histórico pode redistribuir as pendências. Uma previsão final divergente também pode ser gravada. | Retornar datas persistidas e sinal de atraso. Retirar gravações de calendário das consultas quando o fluxo voluntário estiver disponível. |
| `GET /api/dashboard/me` | A projeção sinaliza uma pendência atrasada ou sem previsão. O serviço realinha e pode ler o resumo novamente. | Usar o sinal de atraso como informação para o frontend. O caminho de leitura não executa o realinhamento. |
| `POST /api/planos-biblicos/dias/{diaId}/concluir` e `/desmarcar` | Gravam progresso e posição. Hoje, concluir redistribui os pendentes a partir de amanhã e desmarcar, a partir de hoje. | Separar a gravação do progresso da redistribuição. Uma conclusão ou desmarcação comum mantém as datas do plano e a disponibilidade das leituras vencidas. |
| `POST /api/planos-biblicos` e `/alterar` | Geram a agenda inicial de um plano novo ou sucessor. | Preservar a geração e a política de data civil da Entrega 2.2.1. |

O histórico e a consulta da posição bíblica já são somente leitura. Considerar atrasado um dia de leitura do plano ativo cujo progresso está pendente e cuja `DataPrevista` é anterior ao dia civil da API. Contar dias de leitura, mesmo quando datas se repetem. Uma previsão nula ou um dia de hoje não entra na contagem. A ausência de login não é critério.

## Inconsistências técnicas

Datas pendentes nulas, duplicadas, em colisão com datas concluídas e divergências em `DataFimPrevista` são diagnósticos técnicos. Devem ser detectados separadamente do atraso. É possível reconciliar um término derivado sem mudar dias agendados, por correção explícita e testada. Uma correção que muda datas de leitura deve usar o fluxo voluntário ou um procedimento de manutenção aprovado. Consultas e simulações devem preservar o estado persistido. A projeção de leitura deve manter as pendências vencidas acessíveis mesmo quando existe uma leitura prevista para hoje.

## Contrato de API proposto

As rotas usam a sessão existente, restringem o plano ativo ao titular e aplicam CSRF às escritas. Datas de calendário são `YYYY-MM-DD`. A API captura o dia civil no fuso configurado. O resumo e a simulação usam `Cache-Control: no-store`.

| Operação | Contrato |
| --- | --- |
| `GET /api/planos-biblicos/{id}/calendario/atrasos` | Retorna `planoId`, `hoje`, `diasEmAtraso`, `dataFimPrevista` e `podeSimular`. Dashboard e plano podem incluir o mesmo resumo, sem uma chamada extra no caminho comum. |
| `GET /api/planos-biblicos/{id}/calendario/simulacao` | Retorna o resumo, `dataFimEstimada`, `temAlteracoes` e `tokenSimulacao` quando houver alteração. Executa projeções sem tracking e calcula as datas em memória, sem `SaveChanges`. Ação manual usa a mesma simulação. Com pendências, mostra o efeito mesmo com zero atrasos. Com agenda idêntica ou nenhuma pendência, informa que não há ajuste a aplicar. |
| `POST /api/planos-biblicos/{id}/calendario/reajustes` | Recebe `tokenSimulacao` após a segunda confirmação. Dentro da transação, verifica titular, plano ativo, dia civil, situação do progresso e versão do calendário. Aplica as datas simuladas e o término de forma atômica. Retorna `planoId`, `dataFimPrevista` e `diasReajustados`. Uma simulação desatualizada retorna `409`. A interface recarrega a proposta e pede nova confirmação. |

A previsão original no diálogo é o término persistido imediatamente antes da simulação. O modelo atual guarda uma única previsão por plano, portanto não permite recuperar o término de lançamento após reajustes históricos. A simulação ordena os pendentes por `DiaNumero`, atribui datas a partir de `hoje`, pula previsões históricas ocupadas e calcula a maior data efetiva como término. Preserva `DataInicio`, datas concluídas, `ConcluidoEm`, conteúdo e posição. Confirmação e simulação compartilham o cálculo. Ao confirmar, a interface atualiza o plano, os dias, a leitura e o resumo relevantes. Manter o calendário, fechar, cancelar e usar Esc não enviam nenhuma escrita de calendário ou progresso.

## Concorrência e idempotência

- Usar a mesma transação e o mesmo bloqueio por usuário nas alterações do plano, nas operações de progresso e na confirmação. Recarregar o estado sob o bloqueio para que a simulação não sobrescreva uma conclusão ocorrida depois da proposta. Verificar também substituição de plano e virada do dia civil.
- Usar no token opaco, protegido pelo Data Protection existente, uma impressão determinística do estado inicial e do estado esperado após aplicar a simulação. Vincular ao usuário, ao plano e ao dia civil. Incluir nas impressões o término, as datas, o estado de conclusão e seu instante, inclusive para os dias que permanecem históricos. Aferir os mesmos campos na confirmação, com ordem e representação estáveis.
- Uma repetição com o mesmo token e estado final esperado, dentro da validade, responde com sucesso sem nova gravação. Se o estado atual divergir dos dois estados previstos, retornar `409`. Comprovar rollback e corridas em PostgreSQL descartável.

## Frequência da oferta e persistência

- Registrar a oferta quando o primeiro diálogo abre, por conta e sessão do aplicativo. Um marcador de sessão próprio do navegador, compartilhado entre abas, evita ofertas no dashboard e no plano durante a mesma sessão. Coordenar a leitura e a gravação entre abas com Web Locks e limpar o marcador no logout. Se o navegador não permitir armazenar e coordenar o marcador, suprimir a oferta automática e preservar a ação manual. [Especificação Web Locks](https://www.w3.org/TR/web-locks/)
- Guardar a decisão explícita em `localStorage` por conta e dia civil da API. Salvar `manter` ao confirmar a segunda etapa. Salvar `reajustar` após sucesso da API. O marcador diário vale também após novo login no mesmo navegador. Fechar ou cancelar consome só a oferta da sessão.
- Essa abordagem usa o armazenamento do navegador. Dispositivos, perfis ou navegadores diferentes, limpeza dos dados e restauração de sessão pelo navegador limitam a sincronização. As chaves e seus valores não precisam de dados de leitura nem de credenciais. Uma regra diária sincronizada entre dispositivos exigiria persistência no servidor.

## Interface e próximas subetapas

1. **Backend de leitura e simulação.** Extrair o cálculo de datas para uso comum, adicionar resumo e simulação com consultas sem gravação. Testar atraso real, nulidade, empate, colisão e previsão final. Validar que a simulação preserva todas as linhas e o caminho normal do dashboard mantém o orçamento atual de consultas.
2. **Confirmação e mudança de comportamento.** Adicionar confirmação transacional, detecção de simulação desatualizada e proteção de repetição. Coordenar a retirada de reajustes automáticos com a disponibilidade da ação manual. Testar GET, conclusão e desmarcação com atraso para provar que o calendário continua disponível sem ser deslocado. Testar progresso intercalado, duas confirmações, falha no commit e virada do dia em PostgreSQL efêmero.
3. **Interface do fluxo voluntário.** Criar um diálogo acessível compartilhado pelo dashboard e pelo Plano Bíblico, com `Button`, `StatusNotice` e o padrão de foco de `MonthlySchedule` (`useFocusTrap`). Mostrar dias atrasados, previsão original, previsão estimada e preservação das leituras concluídas. Oferecer **Reajustar meu calendário** e **Manter calendário original**, cada opção com seu segundo diálogo de confirmação. Adicionar a ação manual permanente à página do plano. Validar foco inicial e retorno, teclado, Esc, contraste, viewport móvel, cancelamento, oferta por sessão e supressão diária após decisão.
4. **Integração reversível.** Disponibilizar primeiro a API compatível e depois o frontend consumidor. Ativar a retirada das gravações automáticas junto à disponibilidade da ação voluntária. Em reversão, desativar o fluxo voluntário no frontend antes de retirar os endpoints do backend. Nenhuma subetapa depende de serviço pago.
