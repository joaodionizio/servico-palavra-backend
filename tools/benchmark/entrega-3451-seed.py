import subprocess,json,hashlib
from pathlib import Path
lab="sp3451-lab-20261224"
label=subprocess.check_output(["docker","inspect","--format",
    '{{ index .Config.Labels "servico-palavra.task" }}',lab+"-pg"],text=True).strip()
if label != "entrega-3.4.5.1":
 raise RuntimeError("PostgreSQL fora do laboratório da Entrega 3.4.5.1.")
def sql(s,vars=()):
 cmd=["docker","exec","-i",lab+"-pg","psql","-X","-qAt","-v","ON_ERROR_STOP=1","-U","sp3451lab","-d","sp3451lab"]
 for k,v in vars: cmd+=["-v",f"{k}={v}"]
 r=subprocess.run(cmd,input=s,text=True,capture_output=True)
 if r.returncode: raise RuntimeError(r.stderr[-1000:])
 return r.stdout.strip()
if sql('SELECT count(*) FROM "Conteudos"') != "0":
 raise RuntimeError("A carga sintética exige um laboratório vazio.")
me=sql('SELECT "Id" FROM "Usuarios" WHERE "Email"=\'sp3451-admin@example.invalid\'')
ids=[str(__import__('uuid').UUID(hashlib.md5(f"sp3451-user-{i}".encode()).hexdigest())) for i in (2,3)]
sql("""INSERT INTO "Usuarios" SELECT (jsonb_populate_record(NULL::"Usuarios",to_jsonb(u) ||
 jsonb_build_object('Id', v.id::text, 'Email',v.email,'NormalizedEmail',upper(v.email),
 'UserName',v.email,'NormalizedUserName',upper(v.email),'SecurityStamp',v.id::text,
 'ConcurrencyStamp',v.id::text))).* FROM "Usuarios" u
 CROSS JOIN (VALUES ('%s'::uuid,'sp3451-2@example.invalid'),('%s'::uuid,'sp3451-3@example.invalid')) v(id,email)
 WHERE u."Id"='%s';""" % (*ids,me))
seed=(Path(__file__).resolve().parent / "planos-343-seed.sql").read_text().replace("generate_series(1, 40)","generate_series(1, 8)")
sql(seed,zip(("me","me2","me3"),[me,*ids]))
seed=(Path(__file__).resolve().parent / "conteudos-344-seed.sql").read_text().replace('TRUNCATE "Conteudos" CASCADE;','').replace("sp344-admin@example.invalid","sp3451-admin@example.invalid").replace(":size","30000")
sql(seed)
sql((Path(__file__).resolve().parent / "entrega-3451-users.sql").read_text())
print("Massa sintética carregada:",sql('SELECT count(*) FROM "Conteudos"'),"conteúdos;",sql('SELECT count(*) FROM "PlanosBiblicosDias"'),"dias.")
