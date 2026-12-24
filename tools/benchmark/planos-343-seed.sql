-- Executar somente no banco descartável sp343bench. Os três usuários são criados pela API.
CREATE TEMP TABLE lab_users (id uuid, years integer);
INSERT INTO lab_users VALUES (:'me'::uuid, 1), (:'me2'::uuid, 2), (:'me3'::uuid, 3);

-- Usuários de fundo têm credenciais sintéticas copiadas da conta de laboratório.
INSERT INTO "Usuarios"
SELECT (jsonb_populate_record(NULL::"Usuarios", to_jsonb(u) || jsonb_build_object(
    'Id', md5('sp343-user-' || i)::uuid,
    'Nome', 'Synthetic background ' || i,
    'Email', 'sp343-bg-' || i || '@example.invalid',
    'NormalizedEmail', 'SP343-BG-' || i || '@EXAMPLE.INVALID',
    'UserName', 'sp343-bg-' || i || '@example.invalid',
    'NormalizedUserName', 'SP343-BG-' || i || '@EXAMPLE.INVALID',
    'SecurityStamp', md5('sp343-stamp-' || i),
    'ConcurrencyStamp', md5('sp343-concurrency-' || i)))).*
FROM "Usuarios" u CROSS JOIN generate_series(1, 40) i WHERE u."Id" = :'me'::uuid;
INSERT INTO lab_users SELECT md5('sp343-user-' || i)::uuid, 1 FROM generate_series(1, 40) i;

INSERT INTO "BaseBiblica" ("Id","Ordem","Livro","Capitulo","Grupo","Testamento","QuantidadeVersiculos","PesoLeitura","Ativo","CriadoEm")
SELECT md5('sp343-base-' || i)::uuid, i, 'Livro sintético ' || i, 1, 'Grupo', 'NT', 20, 20, true, now()
FROM generate_series(1, 1334) i;

CREATE TEMP TABLE lab_plans AS
SELECT u.id AS user_id, n, md5('sp343-plan-' || u.id || '-' || n)::uuid AS id,
       CASE WHEN u.id IN (:'me'::uuid, :'me2'::uuid, :'me3'::uuid) THEN
           CASE WHEN n = 25 THEN u.years * 365 ELSE (1 + n % 3) * 365 END
           ELSE 365 END AS days,
       CASE WHEN u.id IN (:'me'::uuid, :'me2'::uuid, :'me3'::uuid) THEN n = 25 ELSE n = 3 END AS active
FROM lab_users u CROSS JOIN generate_series(1, 25) n
WHERE n <= 3 OR u.id IN (:'me'::uuid, :'me2'::uuid, :'me3'::uuid);

INSERT INTO "PlanosBiblicosUsuario"
("Id","UsuarioId","Nome","DuracaoDias","DuracaoMeses","DuracaoAnos","DataInicio","DataFimPrevista",
 "Ativo","Status","ModoCriacao","OrdemInicio","PlanoOrigemId","CriadoEm")
SELECT p.id, p.user_id, 'Plano sintético ' || p.n, p.days, 0, p.days / 365,
       CASE WHEN p.active THEN CURRENT_DATE - 180 ELSE CURRENT_DATE - (26 - p.n) * 1100 END,
       CASE WHEN p.active THEN CURRENT_DATE - 180 + p.days - 1 ELSE CURRENT_DATE - (26 - p.n) * 1100 + p.days - 1 END,
       p.active, CASE WHEN p.active THEN 1 ELSE 5 END, CASE WHEN p.n = 1 THEN 1 ELSE 2 END, 1,
       CASE WHEN p.n = 1 THEN NULL ELSE md5('sp343-plan-' || p.user_id || '-' || (p.n - 1))::uuid END,
       now() - (26 - p.n) * interval '1100 days'
FROM lab_plans p ORDER BY p.user_id, p.n;

INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","SalmoNumero","CriadoEm")
SELECT md5(p.id || '-day-' || d)::uuid, p.id, d, 1 + (d-1)/30,
       CASE WHEN p.active THEN CURRENT_DATE - 181 + d ELSE CURRENT_DATE - (26-p.n)*1100 + d - 1 END,
       'Leitura sintética ' || d, CASE WHEN d <= 150 THEN d END, now()
FROM lab_plans p CROSS JOIN LATERAL generate_series(1, p.days) d;

INSERT INTO "PlanosBiblicosDiasCapitulos" ("Id","PlanoBiblicoDiaId","BaseBiblicaId","Ordem","CriadoEm")
SELECT md5(p.id || '-chapter-' || d || '-' || c)::uuid, md5(p.id || '-day-' || d)::uuid,
       md5('sp343-base-' || (1 + ((d*2+c-3) % 1334)))::uuid, d*2+c-2, now()
FROM lab_plans p CROSS JOIN LATERAL generate_series(1, p.days) d CROSS JOIN generate_series(1, 2) c;

-- Conclusões fora de ordem e desmarcações explícitas em todos os ciclos.
INSERT INTO "ProgressosLeitura" ("Id","UsuarioId","PlanoBiblicoDiaId","Concluido","ConcluidoEm","CriadoEm","AtualizadoEm")
SELECT md5(p.id || '-progress-' || d)::uuid, p.user_id, md5(p.id || '-day-' || d)::uuid,
       d % 5 IN (0,1,2) AND d % 13 <> 0,
       CASE WHEN d % 5 IN (0,1,2) AND d % 13 <> 0 THEN now() END, now(), now()
FROM lab_plans p CROSS JOIN LATERAL generate_series(1, p.days) d
WHERE d % 5 IN (0,1,2) OR d % 13 = 0;

-- O dashboard também recebe conteúdo e progresso representativos.
INSERT INTO "Conteudos" ("Id","Titulo","Slug","Tipo","Origem","Url","CriadoPorUsuarioId","Publicado","Destaque","PublicadoEm","CriadoEm")
SELECT md5('sp343-content-' || i)::uuid, 'Formação sintética ' || i, 'sp343-content-' || i,
       1, 1, 'https://example.invalid/' || i, :'me'::uuid, i <= 500, false,
       now() - i * interval '1 minute', now()
FROM generate_series(1, 525) i;
INSERT INTO "Favoritos" ("Id","UsuarioId","ConteudoId","CriadoEm")
SELECT md5('sp343-favorite-' || u.id || '-' || i)::uuid, u.id, md5('sp343-content-' || i)::uuid,
       now() - i * interval '1 second'
FROM lab_users u CROSS JOIN generate_series(1, 100) i;
INSERT INTO "ProgressosConteudo" ("Id","UsuarioId","ConteudoId","Status","Percentual","CriadoEm","UltimoAcessoEm")
SELECT md5('sp343-content-progress-' || u.id || '-' || i)::uuid, u.id, md5('sp343-content-' || i)::uuid,
       CASE WHEN i <= 50 THEN 3 ELSE 2 END, 50, now(), now() - i * interval '1 second'
FROM lab_users u CROSS JOIN generate_series(1, 100) i;
ANALYZE;
