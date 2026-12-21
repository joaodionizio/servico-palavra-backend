# Fila persistente da recuperação de senha — Entrega 2.3.3

O pedido mantém o contrato de `POST /api/auth/password/forgot`. A Application valida o e-mail, consulta o Identity e solicita persistência do trabalho. O PostgreSQL registra o identificador HMAC do e-mail normalizado, a referência opcional à conta, a impressão HMAC do Security Stamp, a identificação do pedido, os prazos e o estado. O mesmo fluxo de admissão atende endereços existentes, desconhecidos e inativos. Nenhum endereço em texto puro, token ou link é persistido na fila.

## Estados e concorrência

- **Pending** — aguarda aquisição ou retentativa.
- **Processing** — lease de dois minutos, com UUID de posse e identificação do pedido. O marcador de início do despacho distingue aquisição abandonada de chamada possivelmente aceita pelo provedor.
- **Accepted** — a API do provedor confirmou aceitação. A entrega é um evento posterior.
- **DefinitiveFailure** — rejeição definitiva, limite de orçamento ou tentativas esgotadas.
- **Expired** — pedido ultrapassou 15 minutos ou perdeu o vínculo elegível com a conta.
- **Indeterminate** — timeout, falha de transporte/servidor, resposta inválida ou lease abandonado após o marcador durável de despacho.

A chave primária é a identidade pseudonimizada, permitindo uma única solicitação vigente por identidade. Uma solicitação explícita após o cooldown pode substituir a anterior, exceto durante um lease ativo ou quando a fila está cheia. A cota contabilizada no histórico independente continua válida. A atualização condicional por identidade, UUID do pedido e UUID do lease impede que um worker antigo adquira, reserve ou finalize um pedido substituído. O limite de 100 trabalhos ativos e o teto de 10.000 identidades limitam o backlog e o armazenamento.

O processamento revalida conta ativa, e-mail normalizado e Security Stamp. O token Identity de uma hora é gerado na memória próximo ao despacho. A transação curta adquire um lock transacional PostgreSQL compartilhado pelas instâncias, verifica os dados correntes e a cota móvel e grava simultaneamente a reserva e o marcador de despacho. Após o commit, há uma nova verificação da conta e do lease imediatamente antes da chamada HTTPS. A finalização usa o lease como condição de posse. Uma mudança de segurança concorrente entre a última validação e a chamada externa pode tornar o link inválido. O Identity valida o stamp novamente no reset.

O orçamento registra todas as tentativas reservadas, inclusive rejeições e resultados indeterminados. O limite é compartilhado pelos processos com acesso ao mesmo banco, mesmo em caso de troca explícita de provedor. Cada tentativa externa ocupa uma reserva. É possível perder uma tentativa se houver queda após a reserva e antes do envio. Isso evita reenvios automáticos de operações possivelmente aceitas. A entrega exatamente uma vez não é garantida.

Somente uma rejeição explícita por `RateLimited` admite retentativa: até três despachos dentro da janela de 15 minutos, com backoff de 15 e 30 segundos, jitter de até cinco segundos e respeito ao `RetryAfter`. O lease abandonado antes do marcador permite retomada enquanto o pedido estiver vigente. Um lease expirado após o marcador torna o trabalho indeterminado. O timeout externo é limitado a 60 segundos e ao prazo remanescente do trabalho e do lease.

## Retenção e operação no Render Free

O worker recupera trabalhos no startup e quando recebe sinal de um pedido de recuperação no processo. O sinal em memória serve apenas para acordar o worker. A fonte de verdade é o PostgreSQL. Enquanto há trabalho adiado, a próxima consulta é agendada para o prazo relevante. Na fila vazia, o worker espera por um sinal. Falha de banco tem sondagens limitadas, com retorno à espera após três tentativas operacionais. Um processo que não recebeu o sinal pode retomar o trabalho no próximo startup ou pedido de recuperação. O Render suspende instâncias sem tráfego e o Neon Free suspende o compute após cinco minutos de ociosidade. Um pedido pode expirar durante a suspensão antes de ser enviado. O usuário pode solicitar novo link. [Render Free](https://render.com/docs/free) · [Neon Free](https://neon.com/docs/introduction/plans)

A limpeza oportunista no startup e durante atividade remove trabalhos terminais com mais de um dia e reservas com mais de 32 dias. Durante a hibernação não há limpeza, despacho ou retentativa. Os logs registram categorias e estados operacionais sem endereços, credenciais, links, tokens e payloads. A revogação imediata de cookies anteriores ao reset e a revisão do intervalo de revalidação do Security Stamp continuam na Entrega 2.3.4.

## Suspensão na Entrega 2.4

`Email__PasswordReset__Enabled=false` (também o padrão se ausente) impede admissão, redefinição, aquisição e processamento de trabalhos. O worker encerra sem acessar as tabelas da fila. A decisão vale durante a vida do processo. Ao desativar, drene todas as instâncias habilitadas e aguarde a validade de 15 minutos dos trabalhos antes de uma futura ativação. Envios já aceitos pelo provedor podem chegar posteriormente. Preserve reservas, chaves e demais dados.

## Migration e publicação futura

A migration `20261220180739_AddPasswordResetEmailQueue` cria exclusivamente `PasswordResetEmailWork` e `PasswordResetEmailReservations`, com chave primária, índices de aquisição e retenção e restrições de estado, lease, prazos e quantidade de tentativas. Ela pertence ao AppDbContext. O contexto e o conjunto de chaves de Data Protection são independentes.

Antes da publicação autorizada, revisar o SQL Up/Down, confirmar backup da base e certificado Data Protection, definir a chave HMAC e as cotas, planejar a indisponibilidade de recuperação durante integração e verificar o espaço disponível no Neon. O bootstrap existente aplica todas as migrations no PostgreSQL, inclusive com recuperação desabilitada. A Entrega 2.5 deve autorizar a aplicação da migration aditiva junto ao backend; adiar exigiria alterar o bootstrap ou publicar um artefato diferente. A API antiga pode coexistir com as tabelas aditivas. O frontend continua usando os mesmos endpoints e link. O SQLite serve para testes ou desenvolvimento com schema novo. O fluxo legado de `EnsureCreated` não atualiza arquivos SQLite preexistentes, que devem ser preservados antes de preparar um banco local compatível.

Para rollback, interromper os workers antes de reverter o aplicativo e desabilitar o despacho de recuperação na versão anterior por configuração do provedor. A reversão de código pode conservar as tabelas e o histórico de reservas. Se o Down for realmente necessário, preservar a evidência de trabalhos e reservas em backup protegido, descartar os pendentes e indeterminados e orientar novo pedido. Reconciliar as cotas com o Mailjet antes de reativar o envio, pois o Down remove os contadores locais. A versão antiga com fila em memória não aplica o orçamento persistente. Nunca reativar o envio nessa versão sem uma decisão operacional explícita.

## Impacto estimado

- Admissão: uma consulta Identity e cerca de seis operações SQL curtas, incluindo o lock, atualização, verificação de existência/capacidade e inserção quando necessária.
- Despacho: cerca de dez a quinze operações SQL por pedido elegível, com índices nas janelas e aquisição. A chamada de e-mail não ocupa transação ou conexão aberta pelo worker.
- CPU e memória: HMAC-SHA256 e um trabalho por worker, sem armazenamento de payloads e sem polling quando a fila está vazia. Estimativa de alguns MiB de armazenamento no teto de 10.000 identidades e até aproximadamente 6.000 reservas de 32 dias, incluindo índices. O consumo real depende do volume e de manutenção do PostgreSQL.
- Neon: uma ativação isolada com compute a 0,25 CU e janela ociosa de cinco minutos equivale a aproximadamente 0,021 CU-h. Atividade agrupada reaproveita a mesma janela. As cotas de e-mail limitam despachos, enquanto pedidos de recuperação também consomem consultas. Medir CU-h e latência durante o piloto.
- Custo adicional previsto de R$ 0, sujeito aos limites dos planos Free existentes. Sem novos serviços ou recursos provisionados.
