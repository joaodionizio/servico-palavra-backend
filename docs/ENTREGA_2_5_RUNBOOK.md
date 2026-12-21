# Entrega 2.5 — Runbook de publicação coordenada

Preparado na story **Entrega 2.4**. A execução em produção, as alterações de configuração, a migration, a janela, a CI remota, o push e o merge dependem de autorização própria na 2.5. O custo incremental permitido é R$ 0.

## Referências aprovadas e contrato

| Repositório | Main conferida | Baseline 2.3.5 | Calendário 2.2.6 |
| --- | --- | --- | --- |
| Frontend | `bb90806f8ff566e1516b91b40a6729a02492eaee` | `0568f2838c125d743c27e842e4439323804c6c8a` | `0bc2353` |
| Backend | `99c7a2d8325c168098d3fc4df430c041e35fcd33` | `7fba579717b5448071236b3059298c6afb48e047` | `7b36d90` |

Fixar os SHAs finais da story `integration/entrega-2.4` e seus artefatos imutáveis antes da autorização. Confirmar que a CI corresponde aos SHAs e que não houve mudança de configuração ou de dependências após os gates. As entregas 2.2.1–2.2.6 e 2.3.1–2.3.5 estão na ancestralidade dos candidatos. O contrato do calendário continua com diagnose, simulação e confirmação por token. O reajuste depende de consentimento e a gravação concorrente é serializada por usuário no PostgreSQL. A opção de manter tem confirmação local e a ação manual continua disponível.

| Configuração no backend | Configuração incorporada no frontend | Resultado |
| --- | --- | --- |
| `Email__PasswordReset__Enabled=false` | `NEXT_PUBLIC_PASSWORD_RECOVERY_ENABLED=false` | Estado de publicação. Login sem opção de recuperação, acesso direto informa indisponibilidade, ambos os POSTs de senha retornam 503 após os controles de segurança e worker parado. |
| `true`, com fila válida | `true` | Estado reservado à futura ativação autorizada. Contrato 2.3.5, fila, adaptadores e política de senha preservados. |
| `false` | `true` | Interface antiga pode oferecer recuperação, com 503 uniforme na API. Corrigir a configuração e reconstruir o frontend. |
| `true` | `false` | A API aceita chamadas diretas e o worker pode despachar. Combinação proibida durante a suspensão. |

As flags exigem reinício do backend e rebuild do frontend, respectivamente. Em versões antigas sem a flag, bloquear na barreira ambos os POSTs de senha, inclusive na origem da API, e assegurar a ausência de credenciais de envio utilizáveis. Uma versão antiga não deve ser empregada como meio de desativação. Não há necessidade de alterar cookies, chaves ou senhas de usuários.

## GO/NO-GO e pré-requisitos

- Gates locais completos e CI dos commits revisados, incluindo PostgreSQL obrigatório, build da imagem Render, npm audit, NuGet audit e Gitleaks. Corrigir falhas antes de publicar.
- Confirmar os artefatos atuais e candidatos, configuração efetiva de autodeploy, elegibilidade de rollback nos planos atuais e execução possível a custo zero. A recuperação de código deve manter o calendário voluntário e o bloqueio de recuperação efetivo. As baselines antigas podem ter dependências vulneráveis na auditoria atual e exigem avaliação específica antes de qualquer retorno.
- Planejar uma barreira temporária efetiva nos caminhos de leitura e escrita de calendário, incluindo dashboard, detalhes, dias, plano ativo, progresso, criação, substituição, confirmação e acesso direto à origem. Cobrir também as rotas de recuperação na versão antiga. O HMAC `required` protege rotas auth, mas por si só não fecha todas as rotas do calendário. Validar o plano da barreira antes da janela sem novas contratações. Sem barreira verificável, **NO-GO**.
- Verificar a continuidade de domínio do frontend, proxy same-origin, HTTPS entre proxy e origem, chave HMAC e modo `required`, cookies first-party, CSRF, `ApplicationName=ServicoPalavra`, certificado/chave Data Protection, histórico de migrations de ambos os contextos e conexão com a base correta. Preservar os segredos existentes sem copiá-los para logs ou artefatos.
- Backup consistente do PostgreSQL antes da migration, com histórico de migrations, Identity, plano, progresso, conteúdo e dados de Data Protection. Verificar restauração em ambiente descartável, integridade e espaço disponível. Preservar certificado e senha por seu procedimento seguro. O procedimento de backup 1.5.5 continua a referência. Confirmação de backup insuficiente ou rollback indisponível implica **NO-GO**.
- Assegurar que nenhum worker antigo esteja despachando e que não haja envio real. Sem piloto de e-mail nesta etapa. Se qualquer caminho estiver acessível sem a proteção prevista, manter a barreira e corrigir antes de reabrir.

## Migration

`20261220180739_AddPasswordResetEmailQueue` é aditiva e cria somente as tabelas `PasswordResetEmailWork` e `PasswordResetEmailReservations` com índices e restrições. O bootstrap de PostgreSQL usa `MigrateAsync` independentemente da flag. Recomenda-se publicar a migration junto ao candidato backend sob a janela, com autorização explícita de schema. Adiá-la exigiria um bootstrap ou artefato diferente e acrescentaria divergência entre ambientes. A flag falsa impede operações de fila e a migração não cria pedidos. Nenhuma migration nova do calendário é necessária. O contexto de Data Protection é independente.

Antes do corte, conferir a migration anterior `20260618213419_MakeConteudoCategoryOptional`, a fila e o histórico de ambos os contextos. Depois do startup, conferir aplicação única da migration, tabelas/índices, ausência de novos trabalhos/reservas e preservação das entidades históricas. Nunca executar Down ou restaurar backup como parte normal de rollback de código.

## Sequência de publicação

1. Fixar os SHAs, executar os gates e revisar os diffs. Conferir publicação deliberada dos dois artefatos e impedir que autodeploy inverta a ordem. Preparar rollback e backup antes de qualquer merge.
2. Ativar a barreira de manutenção e comprovar bloqueio de acessos diretos e do frontend antigo. Drenar requisições e quaisquer workers antigos. Validar backup e congelar escritores que possam ajustar datas automaticamente.
3. Colocar o backend 2.4 em serviço com recuperação desabilitada; autorizar e verificar a migration aditiva. Aguardar drenagem completa das instâncias antigas. Manter HMAC `required` com o mesmo segredo do proxy e Data Protection estável. Conferir health, logs e estado efetivo das rotas de recuperação (503 com CSRF e assinatura válidos).
4. Publicar o frontend 2.4 com flag falsa e proxy same-origin. Conferir as configurações incorporadas ao artefato. Validar o par por caminho controlado ainda sob a barreira. O frontend antigo contra o backend novo pode ler os dados, mas não oferece o novo reajuste voluntário. O frontend novo contra backend anterior à 2.2.4 pode encontrar rotas inexistentes e reajustes automáticos. Por isso o backend vem primeiro no corte protegido.
5. Em validação isolada equivalente, usar sessão anterior ao corte e nova sessão, login/logout/CSRF/perfil, dashboard, plano, histórico, datas civis, oferta, confirmação de manter, simulação, confirmação de reajuste, idempotência e conflitos 409. Em produção, limitar smoke autorizado a conta de teste própria e operações previamente autorizadas. Não alterar o progresso dos usuários reais. Confirmar ausência do link de recuperação e indisponibilidade dos endpoints com conta de teste.
6. Somente após os critérios GO, liberar o acesso em conjunto e orientar atualização das abas antigas. Acompanhar indicadores existentes, especialmente 401/403/404/409/429/5xx, duração do dashboard, erros de proxy, saúde do banco e qualquer atividade de recuperação. Não registrar informações sensíveis.

## Rollback e compatibilidade

- Fechar a barreira e drenar antes de reverter. Preferir uma correção sobre 2.4 ou um par já validado que conserve o reajuste voluntário e o bloqueio efetivo da recuperação. O par 2.2.6 (`7b36d90`, `0bc2353`) preserva voluntariedade e consistência do calendário, mas antecede a proteção explícita da recuperação e pode conter vulnerabilidades hoje conhecidas. Só considerá-lo após revisão de segurança, com as rotas de recuperação efetivamente bloqueadas e sem credenciais de envio. Não reabrir um candidato inseguro.
- Manter frontend compatível durante a reversão coordenada e validar novamente sessões, CSRF, datas e histórico. A versão anterior à 2.2.4 pode mover datas automaticamente em consultas; manter a área protegida até recuperar uma versão que preserve o consentimento. A combinação nova/legada fica limitada à janela sob barreira.
- Preservar tabelas aditivas, reservas e os dados já gravados. Um rollback de código não requer Down. O Down remove a fila e as reservas de cota, e só cabe em incidente de schema com aprovação específica, backup protegido e validação de perda. Restauração integral pode perder alterações legítimas posteriores ao backup; reservar para incidente de dados autorizado com estratégia de recuperação e reconciliação. Nunca apagar chaveiro ou trocar certificado para resolver problema de sessão.
- Revalidar GO/NO-GO antes de reabrir. Se não houver artefato seguro disponível nos recursos atuais, manter a funcionalidade afetada sob barreira e escalonar a decisão. Reativação de envio permanece independente.

## Pendência independente de recuperação

Preservar SMTP, Brevo e Mailjet e os contratos da 2.3.5. Retomar a escolha somente por autorização própria, com alternativas Gmail API condicionada à elegibilidade e Mailjet com domínio autenticado condicionado à disponibilidade e confiabilidade do domínio. Antes de futura ativação, avaliar elegibilidade e entrega real em piloto autorizado, preservar as cotas, expirar pendências antigas (15 minutos) e considerar links emitidos de uma hora e mensagens aceitas externamente. Habilitar o backend após validação e então reconstruir o frontend com a flag verdadeira. Para desabilitar, bloquear as rotas, desabilitar o backend e drenar instâncias habilitadas, depois garantir a flag falsa em todos os artefatos do frontend. Envios já aceitos externamente não podem ser recolhidos.

## Riscos residuais para a Entrega 3

- Latência e consultas adicionais pela verificação imediata do Security Stamp, medida localmente em 2.3.4. Medir sob carga preservando revogação imediata.
- Cold start de Render/Neon, custo de computação do banco e dispatcher oportunista. O worker suspenso elimina sua atividade nesta publicação. A ativação futura requer medição e observabilidade de cotas e entrega.
- Coexistência temporária de versões, abas antigas, origem direta da API, drenagem dos escritores e barreira real no ambiente hospedado. Confirmar no procedimento 2.5.
- Discrepâncias entre flags do frontend e backend. O backend é a autoridade de admissão; troca de configuração exige reinício/rebuild coordenados. A configuração de produção permanece falsa.
- Vulnerabilidades divulgadas após a baseline. Repetir auditorias imediatamente antes da publicação e antes de selecionar artefato de rollback.
- A verificação local reproduz o proxy e TLS, mas a origem confiável do IP em Vercel e Render, permissões do ambiente, configuração real de backup e comportamento dos planos gratuitos continuam condições operacionais de GO da 2.5.
