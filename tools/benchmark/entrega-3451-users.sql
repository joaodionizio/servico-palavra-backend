CREATE TEMP TABLE lab_users AS
SELECT i, md5('sp3451-load-user-'||i)::uuid id, md5('sp3451-load-plan-'||i)::uuid plan
FROM generate_series(1,11) i;
INSERT INTO "Usuarios"
SELECT (jsonb_populate_record(NULL::"Usuarios",to_jsonb(u) ||
 jsonb_build_object('Id',l.id::text,'Email','sp3451-load-'||l.i||'@example.invalid',
 'NormalizedEmail',upper('sp3451-load-'||l.i||'@example.invalid'),
 'UserName','sp3451-load-'||l.i||'@example.invalid',
 'NormalizedUserName',upper('sp3451-load-'||l.i||'@example.invalid'),
 'SecurityStamp',l.id::text,'ConcurrencyStamp',l.id::text))).*
FROM "Usuarios" u CROSS JOIN lab_users l WHERE u."Email"='sp3451-admin@example.invalid';
CREATE TEMP TABLE lab_source AS
SELECT p.* FROM "PlanosBiblicosUsuario" p JOIN "Usuarios" u ON u."Id"=p."UsuarioId"
WHERE u."Email"='sp3451-admin@example.invalid' AND p."Ativo";
INSERT INTO "PlanosBiblicosUsuario"
SELECT (jsonb_populate_record(NULL::"PlanosBiblicosUsuario",to_jsonb(p) ||
 jsonb_build_object('Id',l.plan::text,'UsuarioId',l.id::text,'PlanoOrigemId',NULL))).*
FROM lab_source p CROSS JOIN lab_users l;
INSERT INTO "PlanosBiblicosDias"
SELECT (jsonb_populate_record(NULL::"PlanosBiblicosDias",to_jsonb(d) ||
 jsonb_build_object('Id',md5(l.plan::text||d."DiaNumero")::uuid::text,
 'PlanoBiblicoUsuarioId',l.plan::text))).*
FROM "PlanosBiblicosDias" d JOIN lab_source p ON p."Id"=d."PlanoBiblicoUsuarioId" CROSS JOIN lab_users l;
INSERT INTO "ProgressosLeitura"
SELECT (jsonb_populate_record(NULL::"ProgressosLeitura",to_jsonb(g) ||
 jsonb_build_object('Id',md5(l.id::text||d."DiaNumero"||'-progress')::uuid::text,
 'UsuarioId',l.id::text,'PlanoBiblicoDiaId',md5(l.plan::text||d."DiaNumero")::uuid::text))).*
FROM "ProgressosLeitura" g JOIN "PlanosBiblicosDias" d ON d."Id"=g."PlanoBiblicoDiaId"
JOIN lab_source p ON p."Id"=d."PlanoBiblicoUsuarioId" CROSS JOIN lab_users l
WHERE g."UsuarioId"=p."UsuarioId";
ANALYZE;
