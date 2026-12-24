-- Executar exclusivamente no banco descartável sp344bench.
-- O usuário administrador é criado pela API antes da carga.
TRUNCATE "Conteudos" CASCADE;
INSERT INTO "CategoriasConteudo" ("Id","Nome","Slug","Ordem","Ativo","CriadoEm")
SELECT md5('sp344-category-' || i)::uuid, 'Categoria ' || i, 'cat-' || i, i, i <> 5, now()
FROM generate_series(1, 5) i
ON CONFLICT ("Id") DO NOTHING;

INSERT INTO "Conteudos"
("Id","Titulo","Slug","Descricao","Resumo","Tipo","Origem","Url","UrlThumbnail",
 "DuracaoMinutos","CategoriaConteudoId","CriadoPorUsuarioId","Publicado","Destaque",
 "Ordem","PublicadoEm","CriadoEm")
SELECT md5('sp344-content-' || i)::uuid, 'Formacao ' || lpad(i::text, 6, '0'),
       'sp344-item-' || lpad(i::text, 6, '0'),
       CASE WHEN i % 101 = 0 THEN 'Raro ' ELSE 'Descricao ' END || repeat('texto de estudo ', 85),
       'Resumo ' || i, 1 + i % 5, 1 + i % 4,
       'https://example.invalid/conteudo/' || i, 'https://example.invalid/imagem/' || i,
       10 + i % 50,
       CASE WHEN i % 10 = 0 THEN NULL ELSE md5('sp344-category-' || (1 + i % 5))::uuid END,
       (SELECT "Id" FROM "Usuarios" WHERE "Email" = 'sp344-admin@example.invalid'),
       i % 5 <> 0, i % 7 = 0, i % 30,
       CASE WHEN i % 5 <> 0 THEN timestamp '2024-01-01' + i * interval '1 second' END,
       timestamp '2024-01-01' + i * interval '1 second'
FROM generate_series(1, :size) i;
ANALYZE "Conteudos";
ANALYZE "CategoriasConteudo";
ANALYZE "Usuarios";
