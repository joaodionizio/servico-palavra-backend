# Entrega 3.4 — Otimização do backend e PostgreSQL

Status: review. Story `ENTREGA-3.4`. Execução exclusivamente local, com baseline backend `1a4c033f8cecbba17a98cb266289fd1f38ab3c14` e frontend `d5d927f592b2f26868ca718dffc4a8f20736429e`.

## Escopo e aceitação

1. Mapear comandos EF, autenticação, comandos de negócio, resets e conexões nas rotas prioritárias com PostgreSQL descartável.
2. Medir uma candidata incremental do dashboard contra a baseline, mantendo contrato, revogação imediata e reset Npgsql.
3. Verificar equivalência funcional, isolamento por usuário, latência, SQL, CPU, memória e transferência. Preservar a instrumentação 3.3.
4. Executar build Release e suíte de testes com PostgreSQL local. Respeitar margem de 8 GiB e custo zero.
5. Registrar limitações e parecer para 3.4.3. As etapas 3.4.3 a 3.4.6 permanecem fora do escopo.

## Contrato e dependências

Nenhuma alteração HTTP ou visual. O frontend continua compatível com ambas as versões e permanece na baseline. A recuperação de senha continua desabilitada. Não há migrations, cache externo ou mudanças de infraestrutura. A integração e reversão do backend são independentes do frontend. Não há publicação autorizada.

## Diagnóstico 3.4.1

O runner `tools/benchmark/backend-34.py` utiliza imagens locais, PostgreSQL temporário, dados sintéticos e eventos 3301. A baseline mede 2 comandos EF em auth, 6 no dashboard com plano ativo e 3 em conteúdos. O dashboard sem plano utiliza 5. Cada abertura lógica observada correspondeu a um DISCARD ALL no PostgreSQL neste ensaio. A autenticação por requisição permanece ativa.

A consulta de resumo já agrega contagens de favoritos, conteúdo concluído e plano. As três listas limitam a cinco itens. A próxima leitura era uma consulta adicional quando havia plano ativo. Conteúdos conta e pagina resultados, com includes de categoria e criador. Calendário e histórico mantêm seus fluxos existentes. A sondagem de uma requisição por rota observou 2 comandos em plano ativo, histórico, dias, atrasos e posição. A contagem inclui a validação de sessão.

Evidências agregadas e metodologia constam no relatório compartilhado da Entrega 3.4. A otimização candidata é validada na seção seguinte.
