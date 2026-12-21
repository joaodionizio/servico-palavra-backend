# Proposta de publicação coordenada — Plano Bíblico 2.2.1 a 2.2.6

Proposta para revisão. Os artefatos desta etapa passaram por validação local. A preparação de referências remotas, CI publicada, janela e ações nos provedores dependem de autorização posterior.

## Compatibilidade

| Frontend | Backend | Comportamento esperado |
| --- | --- | --- |
| Hoje publicado | Hoje publicado | Par de referência. O cliente não oferece ação manual. |
| Hoje publicado | 2.2.4 a 2.2.6 | O cliente não apresenta reajuste voluntário, apesar de os endpoints existirem. Limitar a coexistência à janela protegida. |
| 2.2.6 | Anterior à 2.2.4 | O cliente pode encontrar rotas ausentes. O servidor legado ainda pode reajustar em consultas e alterações de progresso. Bloquear essa combinação durante o corte. |
| 2.2.5 ou 2.2.6 | 2.2.4 ou 2.2.6 | Pares com o fluxo voluntário. O sinal leve da 2.2.6 é aditivo e o frontend novo aceita a ausência do campo com a consulta de situação já existente. |

A 2.2.1 ajusta a origem da data civil. A 2.2.2 serializa as escritas por usuário com bloqueio de linha no PostgreSQL. A 2.2.3 encadeia a continuidade pastoral e admite o ID esperado em pedidos de substituição. As demais entregas coordenam o opt-in, os diagnósticos, a interface e a consistência final. O bloqueio protege operações apenas quando todos os escritores o respeitam. Uma API antiga sem o bloqueio pode gravar em paralelo. Uma API anterior à 2.2.4 que já adote o bloqueio ainda pode movimentar datas automaticamente.

## Corte proposto

1. Em ambiente isolado, associe cada SHA de frontend e backend ao artefato correspondente. Valide o par candidato e o par de recuperação voluntário da 2.2.5 com 2.2.4. Registre também o par em serviço e a receita de reconstrução com a configuração vigente. Confira CI, ordem de autodeploy, capacidade de recuperar os artefatos no plano vigente e o procedimento de backup já aprovado. [Promoção na Vercel](https://vercel.com/docs/deployments/promoting-a-deployment)
2. Combine uma janela curta com suspensão temporária do Plano Bíblico nos caminhos de entrada existentes. A barreira deve cobrir o dashboard, o plano ativo, detalhes e dias quando o servidor antigo pode gravar nessas consultas, além de criação, substituição e progresso. Inclua o acesso autenticado direto à origem onde for possível. Drene pedidos em andamento antes de encaminhar tráfego ao novo escritor. O recurso de deploy sem downtime no Render é disponibilidade por serviço, e o corte aqui envolve dois provedores e clientes que podem continuar abertos. [Ciclo de deploy no Render](https://render.com/docs/deploys)
3. Valide o alcance da barreira antes da janela. O modo HMAC `required` exige assinatura nas rotas com política `auth`. Com assinatura presente, as demais rotas também validam a asserção. A política atual, sozinha, não bloqueia todos os acessos diretos ao calendário. Se o ambiente atual não conseguir fechar esses caminhos e drenar o escritor antigo a custo zero, mantenha o corte pendente. Submeta separadamente uma barreira temporária de manutenção para aprovação. Confirme preservação de sessões, dos cookies first-party, host do proxy, CSRF, banco, chaveiro Data Protection, certificado e `ApplicationName`. Mantenha o HMAC em `required`, o mesmo pareamento de segredos e HTTPS entre o proxy e a origem.
4. Sob a barreira, coloque o backend candidato em serviço e aguarde a troca do tráfego e a drenagem das instâncias antigas. Promova o frontend candidato e valide o par pela origem Vercel em janela controlada. Use uma sessão anterior ao corte e uma sessão nova. Confira leitura, CSRF, status do plano, `409` esperado, payload de simulação, escrita voluntária, histórico e previsões antes de reabrir. Preserve o mesmo domínio e oriente atualizar abas antigas ao reabrir a área. Uma aba antiga pode continuar sem o botão até recarregar.
5. Após reabrir, acompanhe os sinais existentes de `401`, `403`, `404`, `409`, `429`, erros de proxy e duração do dashboard. Observe tanto requisições de uma sessão já existente quanto a sequência completa de uma sessão nova. Evite registrar tokens, cabeçalhos assinados, cookies ou dados de leitura. Ajuste de quotas, infraestrutura e restauração de dados exigem decisão própria.

## Recuperação

Feche novamente os fluxos do Plano Bíblico, drene operações e restaure primeiro um par validado que preserve a confirmação voluntária. O backend 2.2.4 com frontend 2.2.5 é a referência. Verifique a disponibilidade de reconstrução dentro do custo atual caso os artefatos não estejam elegíveis para rollback imediato.

O rollback de código mantém progresso, calendário e histórico já gravados. Retornar ao servidor legado reativa a redistribuição automática nos seus fluxos. Só reabra aquele par com decisão explícita sobre essa regressão funcional. Como regra de recuperação, evite restaurar um backup para corrigir um defeito de interface ou código, pois isso pode descartar progresso legítimo. Restauração de dados fica reservada a incidente de dados autorizado, com validação prévia e recorte de registros afetados.

Na Vercel, confira a configuração incorporada ao artefato restaurado e a elegibilidade do rollback no plano vigente. No Render, confirme o artefato, a configuração efetiva e o estado do autodeploy após a reversão. Se um par seguro não puder ser preparado com os recursos já disponíveis, adie a janela. **Custo incremental da proposta: R$ 0.** [Rollback na Vercel](https://vercel.com/docs/instant-rollback) · [Rollback no Render](https://render.com/docs/rollbacks)
