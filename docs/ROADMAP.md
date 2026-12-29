# Roadmap técnico — Serviço da Palavra

## V14 publicada · 4.10.6 e 4.11

A [homologação](V14.md) descreve o comportamento em produção. O [changelog](../CHANGELOG.md) identifica a versão. Os registros de preparação abaixo descrevem a situação em cada revisão histórica.

| Entrega | Resultado |
|---|---|
| 1 e 2 | Segurança, integridade e plano preservados. Recuperação de senha mantida fora da produção. |
| 3 | Contratos, medições e carregamento integrados com a etapa visual. |
| 4.10.5 | Domínio publicado com autenticação própria da aplicação e contingência preservada. |
| 4.10.6 | Sessões de teste renovadas, navegação autenticada e leitura anônima verificadas. Cobertura física parcial. |
| 4.11 | Versões de código identificadas pela tag v14. Revisão de histórico e evidências consolidada nos dois repositórios. |

### Acompanhamento posterior à V14

- Recolher medições comparáveis de campo, manter a meta de LCP frio inferior a 2 s e verificar as rotas pendentes.
- Registrar iPhone 15 Plus e Galaxy A55 reais, leitores de tela, ampliação, rotação e teclado. Validar a próxima manutenção com perfis válidos desde antes do corte.
- Comprovar a rotina diária, a retenção por 30 dias e o tempo de restauração completo com os meios autorizados.
- Manter recuperação de senha sob autorização específica. Concorrência de edição entre administradores depende de decisão de contrato.

## Histórico até a candidata V14

## Etapa 4 — `etapa-4-redesign-experiencia`

O frontend conduz o redesign. O backend preserva contratos, regras de negócio e observabilidade. O planejamento não prevê mudanças de schema, infraestrutura ou API. Qualquer necessidade de alteração exige story compartilhada, análise de compatibilidade e aprovação própria.

| Entrega | Dependência e aceite |
|---|---|
| 4.1 — Auditoria e protótipos | Inventário de jornadas e aprovação da direção visual pelo proprietário. |
| 4.2 — Design System | Depende de 4.1; componentes e tokens documentados nos dois temas. |
| 4.3 — Autenticação | Depende de 4.2; preservar sessão, CSRF, revogação e recuperação desabilitada. |
| 4.4 — Dashboard e navegação | Depende de 4.2; preservar isolamento, carregamento progressivo e navegação por intenção. |
| 4.5 — Plano, cronograma e histórico | Depende de 4.2; preservar datas civis, continuidade e contratos de resumo e cronograma. |
| 4.6 — Formações, conteúdos e favoritos | Depende de 4.2; preservar filtros, autorização e operações existentes. |
| 4.7 — Perfil e administração | Depende de 4.2; preservar validação, autorização administrativa e semântica de materiais. |
| 4.8 — Refinamento | Após as jornadas; revisar acessibilidade, temas e responsividade. |
| 4.9 — Validação integrada | Após 4.8; comparar jornadas com a baseline 3.8 e validar segurança e desempenho em ambiente isolado. |
| 4.10 — Publicação controlada | Após 4.9 e aprovação final; preparar versões, compatibilidade e reversão independente. |

## Integração e reversão

O backend compatível pode ser integrado primeiro; o frontend mantém contingência para rotas novas ausentes. Respostas 401, 403, 429 e 503 permanecem visíveis. A reversão do frontend deve usar uma versão que preserve a proteção de escritas com CSRF. Nenhuma migration está prevista na proposta.

Riscos a acompanhar: cold start dos provedores gratuitos, variação de latência do dashboard, navegação móvel em redes limitadas e transferência integral do cronograma. A recuperação de senha permanece desabilitada. Não há acesso à produção autorizado nesta fase.


## Consolidação pré-publicação da V14

Story compartilhada `etapa-4-redesign-experiencia`. O aceite técnico exige preservar cookies HttpOnly, CSRF, isolamento, datas civis, histórico e autorização administrativa. A meta laboratorial é LCP inferior a 2 s por rota e dispositivo. A medição separa cache frio e quente, API sintética e API real local. O desempenho hospedado continua sem homologação.

O frontend mantém a verificação de sessão antes de abrir dados protegidos. A 404 usa destino interno fixo em `/app` e o mesmo controle de acesso. As fontes locais menores mantêm as variantes completas para os demais caracteres. O backend 3.8 permanece compatível com os dois frontends. Não há mudança de endpoint, payload ou schema. A ordem prevista, após autorização, é backend compatível seguido do frontend. A reversão de cada lado é independente e deve manter CSRF e os ativos das versões ainda em uso.

A API pode comprimir o calendário em gzip. O fetch do servidor Next decodifica o corpo e a camada HTTP do framework remove os cabeçalhos de tamanho e codificação. Verificar a compressão no último salto antes de atribuir ao navegador os bytes medidos na API. Preservar o JSON completo e `no-store`.

O build otimizado mantém a recuperação de senha desabilitada. Os cenários que exigem os formulários ativos pertencem ao ambiente isolado de desenvolvimento. A integração local usa uma base nova descartável, manutenção aberta apenas na fixture e nenhuma credencial existente. Relatório e inventário ficam em `output/fechamento/` na raiz compartilhada.

### Consolidação arquitetural da V14

Na story compartilhada `etapa-4-redesign-experiencia`, os documentos protegidos podem iniciar somente o GET de sessão pelo proxy local do mesmo domínio antes da hidratação. A interface continua a exigir validação e o backend aplica a autorização. A criação e a substituição do plano dependem da transação e do bloqueio existentes. O repositório grava a raiz pelo EF e os filhos em conjuntos parametrizados, com SQL específico para PostgreSQL e SQLite. Ao alterar o mapeamento dos filhos, conferir as listas explícitas de colunas nas duas rotinas.

O aceite inclui uma leitura de sessão por entrada normal, integridade de 425 dias e 1.215 vínculos na base de referência, rollback no último vínculo inválido e continuidade do histórico. Não há mudança pública nem migração. Após autorização, a ordem prevista continua backend e depois frontend, com reversão independente para cada artefato anterior. Evidências locais em `output/arquitetura-v14/` na raiz compartilhada. A execução hospedada da 4.10 exige autorização própria.
