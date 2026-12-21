# Entrega 2.2.6 — Consistência final do Plano Bíblico

## Escopo e critérios de aceite

As bases são o backend `994b01c38a55c397ab58924207c6e4694e447278` e o frontend `0d05b4e6bf70c2eb5e143cbc843dd6b537046084`. A revisão incide nas projeções, leituras, calendário, posição, histórico, continuidade e oferta voluntária do Plano Bíblico.

- Dashboard e plano ativo incluem a data civil da API e a contagem de dias pendentes com data anterior a ela. O frontend candidato usa esse sinal para pular consultas redundantes. A simulação volta a confirmar situação, diagnósticos e disponibilidade antes de exibir a oferta. O sinal é aditivo no [contrato HTTP](../../docs/API.md#projeções-do-plano--entrega-226).
- Dashboard e plano mostram a primeira pendência por dia da sequência. Um plano com todas as leituras concluídas não tem próxima leitura. Detalhes, cronograma completo e histórico consultam datas persistidas. Alterações de progresso preservam calendário e previsão. O reajuste confirmado preserva o início e as conclusões.
- A posição indica a maior ordem de capítulo concluída no plano ativo. O backend calcula a projeção a partir do progresso para lidar inclusive com linhas legadas desatualizadas. A substituição zera a projeção materializada na mesma transação. A continuidade segue usando a primeira lacuna do ciclo e as conclusões dos antecessores, sem copiar progresso para o sucessor.

## Continuidade e integridade

- **Salmos legados.** A regressão reproduz um plano com `SalmoNumero` nulo e “Salmos 1” só no texto. Ao continuar, os capítulos concluídos são aproveitados e o salmo pode aparecer novamente no sucessor. A conclusão e sua data permanecem no histórico. O campo estruturado é a evidência usada para deduplicar. Uma recuperação adicional exigiria proveniência verificável dos registros e decisão funcional específica. A frequência em produção fica indeterminada, pois a validação usou apenas dados descartáveis.
- **Posição e continuidade.** Concluir fora de ordem pode avançar a maior ordem exibida no endpoint mesmo com lacunas. Ao desmarcar a leitura mais avançada, a projeção cai para a maior conclusão restante. Num sucessor vazio, a posição ativa é zero, embora a próxima leitura já possa começar adiante por causa dos antecessores. O frontend usa o calendário ativo para apresentar a leitura. Um futuro cursor público de continuidade precisaria de um contrato próprio.
- **Diagnósticos.** Datas nulas, datas pendentes repetidas, colisões com dias concluídos e divergência de previsão são relatadas separadamente. Dois dias pendentes atrasados na mesma data contam como dois atrasos e uma data duplicada. Data nula ou concluída não conta como atraso. A simulação pode corrigir pendências com confirmação. Uma previsão divergente sem pendências fica disponível como diagnóstico, e qualquer correção exclusiva de metadados fica para procedimento aprovado. Datas concluídas permanecem preservadas.

## Resultado técnico e integração

As mudanças de persistência ficam no fluxo transacional e nas projeções. O schema, o HMAC e as dependências são os existentes. O frontend 2.2.6 aceita a ausência do sinal leve quando a API voluntária da 2.2.4 está disponível. O primeiro corte público deve colocar frontend e backend compatíveis em serviço na mesma janela. [Proposta de publicação e recuperação](publicacao-coordenada-2.2.1-a-2.2.6.md)

## Verificação local

Estado da story: em revisão.

- Restore com auditoria NuGet e build Release aprovados. A suíte final do backend passou com 185 testes, 4 unitários e 181 de integração, sem saltos nem falhas.
- PostgreSQL 18.6 descartável, publicado somente em loopback. A regressão usou o bloqueio real para as duas ordens da corrida entre confirmação e conclusão. Também verificou rollback, isolamento, posição, histórico e nova proposta após conflito.
- O interceptor do dashboard mediu 4 consultas sem plano e 5 com plano, inclusive em dia, com atraso e concluído. Os sinais do dashboard e do plano ativo concordam com a contagem do endpoint de diagnóstico.
- O par candidato passou na validação integrada em Chromium, com frontend, proxy same-origin, TLS e PostgreSQL descartável. As operações que não confirmam reajuste preservaram as datas. A verificação separada do HMAC em `required` confirmou autenticação, cookies, CSRF e limites nas rotas previstas.
