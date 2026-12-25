# Roadmap técnico — Serviço da Palavra

## Estado local

| Etapa | Situação |
|---|---|
| 1 — Segurança e integridade | Preservar autenticação, autorização, CSRF, isolamento e limites. |
| 2 — Plano bíblico adaptativo e recuperação | Plano preservado; recuperação de senha desabilitada. |
| 3 — Desempenho, observabilidade, contratos e arquitetura | Encerrada tecnicamente após revisão da 3.8. Publicação pendente. |
| 4 — Responsividade, acessibilidade e experiência visual | Proposta para aprovação do proprietário; implementação pendente. |

O [relatório 3.8](ENTREGA-3.8.md) reúne evidências, limitações e riscos. A proposta detalhada está no frontend, em `servico-palavra/docs/ETAPA-4-PLANEJAMENTO.md`. A publicação das Etapas 3 e 4 será conjunta, após aprovação final explícita.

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
