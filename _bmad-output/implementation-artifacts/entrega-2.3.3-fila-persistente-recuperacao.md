# Entrega 2.3.3 — Fila persistente de recuperação de senha

Status: review

## Objetivo e aceitação

Partir do commit aprovado `630cf6c7c5b26de453d8228ec1899f5695c25375`, com a correção de segurança `59637dd`. Persistir pedidos e reservas de cota no PostgreSQL existente, com cooldown HMAC, lease recuperável, retentativa segura e prazo de 15 minutos. Gerar o token Identity no despacho e preservar a validade de uma hora.

- Persistência e concorrência: posse exclusiva, recuperação antes e após o marcador de envio, reserva atômica e finalização condicionada ao lease.
- Segurança e operação: respostas genéricas, chave HMAC exclusiva, revalidação da conta, contadores móveis UTC, capacidade e retenção limitadas, logs sanitizados e espera orientada a sinais.
- Validação: testes determinísticos, API e adaptadores simulados, PostgreSQL descartável, migration Up/Down e preservação de dados históricos e chaves.
- Integração: o contrato público e o formato do link permanecem os mesmos. Configuração e migration aditiva no backend antecedem futura ativação. O frontend não precisa de alteração nesta entrega.

## Implementação

Arquitetura, configurações, estados, regras de cota, custos estimados, riscos e rollback estão em [Fila persistente de recuperação](../../docs/PASSWORD_RECOVERY_QUEUE.md) e [Deploy](../../docs/DEPLOY.md).

As alterações incluem a Application (admissão), Infrastructure (fila, worker, processor, opções e sinal), mapeamento e migration EF, testes de persistência e concorrência, adaptação dos testes existentes de transporte e seleção das regressões PostgreSQL no workflow de CI.

A migration `20261220180739_AddPasswordResetEmailQueue` é aditiva. A revisão do SQL Up e Down confirmou que as únicas tabelas afetadas são a fila e as reservas, além da entrada correspondente no histórico de migrations.

## Verificação

- `bash tools/verify.sh` aprovado com auditoria NuGet integral, build Release sem avisos nem erros e 290 testes (4 unitários, 286 de integração), sem falhas nem casos ignorados.
- PostgreSQL 18.6 descartável em loopback: concorrência, orçamento, rollback da reserva, recuperação e fencing de leases, migration e reversão. A preservação do histórico, usuário, plano e chave persistida de Data Protection foi verificada na reversão, inclusive pela decifragem de valor protegido antes da atualização.
- HTTP Mailjet simulado com PostgreSQL: a reserva e o marcador estão confirmados na base e a conexão do worker está fechada durante a chamada. Os testes de logs também inspecionam os dados reais dos payloads de teste.
- Build Docker linux/amd64 aprovado localmente.
- A primeira execução identificou falhas do fixture isolado de chave de Data Protection. O fixture foi corrigido para inicializar o contexto de chaves e a suíte completa foi repetida.

Revogação imediata de sessões e formato de link em fragmento ficam para a etapa posterior. O teste real de recebimento e ausência de rastreamento também depende do piloto autorizado. Nenhuma publicação ou alteração em banco de produção foi efetuada.
