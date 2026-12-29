-- psql -X -v ON_ERROR_STOP=1. Apenas após autorização, com função de leitura.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '15s';
SET LOCAL lock_timeout = '2s';
SET LOCAL search_path = pg_catalog, public;
SHOW transaction_read_only;
SHOW server_version;
WITH esperadas(id) AS (VALUES
 ('20260616004919_InitialIdentityBaseline'),
 ('20260616211133_InitialPostgresBaseline'),
 ('20260617154056_AddBaseBiblicaReadingWeights'),
 ('20260618164509_RemoveTrilhasModuleTables'),
 ('20260618213419_MakeConteudoCategoryOptional'),
 ('20261030014000_InitialDataProtectionKeys'),
 ('20261220180739_AddPasswordResetEmailQueue'))
SELECT coalesce(e.id,h."MigrationId") AS migration,
 CASE WHEN e.id IS NULL THEN 'inesperada' WHEN h."MigrationId" IS NULL THEN 'ausente' ELSE 'presente' END AS estado,
 h."ProductVersion"
FROM esperadas e FULL JOIN public."__EFMigrationsHistory" h ON e.id=h."MigrationId" ORDER BY 1;
SELECT count(DISTINCT "NormalizedName") AS papeis_esperados FROM public."AspNetRoles"
WHERE "NormalizedName" IN ('USUARIO','ADMIN','COORDENADOR');
SELECT count(*) AS chaves FROM public."DataProtectionKeys";
SELECT count(*) AS fila FROM public."PasswordResetEmailWork";
SELECT count(*) AS reservas FROM public."PasswordResetEmailReservations";
SELECT c.relname, a.attname, format_type(a.atttypid,a.atttypmod), a.attnotnull,
 a.attidentity,a.attgenerated,pg_get_expr(d.adbin,d.adrelid) AS valor_padrao
FROM pg_class c JOIN pg_attribute a ON a.attrelid=c.oid
LEFT JOIN pg_attrdef d ON d.adrelid=c.oid AND d.adnum=a.attnum
WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p')
AND a.attnum>0 AND NOT a.attisdropped ORDER BY 1,2;
SELECT conrelid::regclass::text AS tabela, conname, convalidated, pg_get_constraintdef(oid)
FROM pg_constraint WHERE connamespace='public'::regnamespace ORDER BY 1,2;
SELECT i.relname, x.indisvalid, x.indisready, pg_get_indexdef(i.oid)
FROM pg_index x JOIN pg_class i ON x.indexrelid=i.oid
WHERE i.relnamespace='public'::regnamespace ORDER BY 1;
ROLLBACK;
