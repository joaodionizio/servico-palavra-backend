# Segurança da recuperação e das sessões

## Garantias

O Identity gera e valida tokens protegidos por Data Protection com finalidade de redefinição, identificador da conta, Security Stamp e validade de uma hora. A troca usa a política de senha existente e altera o stamp e o hash na mesma atualização. O controle de concorrência do Identity impede que duas atualizações do mesmo estado sejam confirmadas. A redefinição não cria sessão.

A transação da redefinição também expira trabalhos pendentes e em processamento da conta. A admissão revalida o stamp sob o mesmo bloqueio transacional usado na fila. Um trabalho já entregue ao transporte pode chegar depois da troca, mas seu token perde a validade. A revalidação no despacho também descarta trabalhos cujo estado da conta mudou.

Cada requisição autenticada consulta o usuário no banco e compara o Security Stamp nativo. Contas inativas também são rejeitadas. O comportamento periódico do Identity para atualização de claims e a renovação deslizante permanecem ativos. Cookies existentes com stamp válido continuam compatíveis enquanto as chaves de Data Protection e o nome da aplicação forem preservados.

Uma operação iniciada antes do commit pode terminar depois dele. Um login ou uma renovação que dispute com a troca pode emitir um cookie com stamp antigo. Esse cookie é recusado na próxima requisição iniciada após o commit. A garantia depende de todas as instâncias executarem esta versão e consultarem o mesmo banco.

## Elegibilidade e enumeração

As respostas de solicitação para endereços válidos têm o mesmo corpo e status, com cache desabilitado e sem Server-Timing nas rotas de senha. Endereços inválidos continuam sujeitos à validação de entrada. Não há atraso artificial. O controle HMAC, os limites persistentes da fila e o rate limiting continuam ativos.

A regra existente permite recuperação de contas ativas, inclusive administrativas, não confirmadas e temporariamente bloqueadas. Contas inativas não recebem envio. Exigir confirmação de e-mail ou proibir recuperação administrativa ou de contas bloqueadas exige decisão de produto. A redefinição não remove o bloqueio de login.

A latência observável ainda varia com banco, cache, carga e rede. Os testes comparam distribuições e respostas sem exigir igualdade temporal. Proxies externos podem acrescentar seus próprios cabeçalhos.

## Links e dados

O servidor usa somente a origem HTTPS configurada em `Email:PasswordReset:FrontendBaseUrl` ou `FRONTEND_BASE_URL`, com host terminado em `.vercel.app`, porta padrão e sem caminho, credenciais, query ou fragmento. Os novos links levam os parâmetros no fragmento. O frontend aceita também o formato antigo e remove os parâmetros da URL atual. O POST mantém o contrato JSON existente. Abrir o link não valida nem consome o token.

A primeira requisição de um link antigo com query chega ao servidor do frontend com esses parâmetros. Infraestrutura e histórico anterior podem tê-los registrado. A página usa no-referrer e no-store. Novos fragmentos não fazem parte da requisição HTTP. O token permanece apenas na memória do formulário até sua saída. Recarregar a página limpa o formulário e exige abrir o link novamente.

## Publicação e rollback

Publicar primeiro o frontend compatível com ambos os formatos e depois o backend. Manter o certificado, a senha do certificado, as chaves persistidas e o nome de aplicação de Data Protection. A entrega não altera schema nem exige migration.

Em rollback, reverter primeiro o backend. O frontend novo continua aceitando links antigos. Para reverter o frontend, aguardar ao menos uma hora após a última emissão de fragmentos e considerar atrasos de entrega. Durante uma atualização parcial, instâncias antigas ainda podem aceitar sessões até sua validação periódica. A revogação imediata em toda a frota exige concluir a atualização.

## Verificação e desempenho

O gate executa regressões de Identity, fila, autorização, CSRF, HMAC e calendário. PostgreSQL descartável cobre concorrência com conexões independentes, rollback, admissão concorrente, login e renovação durante a troca, além de persistência de Data Protection após reinício.

A medição local compara o validador periódico anterior com o atual em PostgreSQL descartável, com 20 requisições por rota e versão após aquecimento. O contador registra comandos de leitura assíncronos do processo de teste. CPU é o tempo do processo durante as 20 chamadas e inclui trabalho do teste. Valores em milissegundos.

| Rota | SQL antes/depois | p50 antes/depois | p95 antes/depois | CPU antes/depois |
| --- | --- | --- | --- | --- |
| Auth me | 2 / 2 | 1,71 / 1,80 | 2,80 / 4,06 | 41 / 48 |
| Dashboard | 4 / 5 | 4,68 / 6,34 | 6,79 / 11,51 | 86 / 148 |
| Conteúdos | 2 / 3 | 2,42 / 2,98 | 4,67 / 5,22 | 61 / 79 |
| Plano Bíblico | 1 / 2 | 1,67 / 1,98 | 3,01 / 2,90 | 42 / 51 |

A validação acrescenta normalmente uma leitura por requisição autenticada. Em Auth me a consulta ao usuário é reaproveitada. A atualização periódica de claims pode fazer outra consulta. Não houve contratação ou cobrança local. O impacto financeiro em Neon e a latência em rede dependem do tráfego e precisam de observação após publicação autorizada.

Na medição local de recuperação com 20 amostras por grupo, p50/p95 foram 0,86/1,02 para conta ativa, 0,83/0,96 para inexistente, 0,86/1,86 para inativa, 0,86/1,02 para bloqueada e 0,85/1,32 para administrativa. São valores de teste com SQLite e servidor em memória, sem garantia de indistinguibilidade em produção.

Referências oficiais disponíveis na [documentação do Identity 10](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/identity-configuration?view=aspnetcore-10.0) e na [OWASP Forgot Password Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Forgot_Password_Cheat_Sheet.html).
