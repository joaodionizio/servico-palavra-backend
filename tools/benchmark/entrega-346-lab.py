#!/usr/bin/env python3
"""Laboratório local descartável para validação integrada e benchmarks da 3.4.6."""
import http.client
import json
import os
from pathlib import Path
import secrets
import signal
import socket
import ssl
import subprocess
import sys
import time

ROOT=Path(__file__).resolve().parents[2]
FRONT=ROOT.parent/"servico-palavra-frontend/servico-palavra/apps/web"
HOME=Path("/private/tmp/sp346-lab")
PG="sp346-lab-postgres"
VOLUME="sp346-lab-volume"
LABEL="entrega-3.4.6-local"
CONFIG=HOME/"private.json"
def run(*args,input=None):
    r=subprocess.run(args,input=input,text=True,capture_output=True)
    if r.returncode: raise RuntimeError(f"{args[0]} {args[1]} falhou ({r.returncode})")
    return r.stdout.strip()
def exists(kind,name):
    return subprocess.run(["docker",kind,"inspect",name],capture_output=True).returncode==0
def owned(kind,name):
    template='{{ index .Config.Labels "servico-palavra.task" }}' if kind=="container" else '{{ index .Labels "servico-palavra.task" }}'
    return run("docker",kind,"inspect","--format",template,name)==LABEL
def sql(statement):
    assert owned("container",PG)
    return run("docker","exec","-i",PG,"psql","-X","-qAt","-v","ON_ERROR_STOP=1","-U","sp346lab","-d","sp346lab",input=statement)
def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1",0))
        return s.getsockname()[1]
def wait_http(port,path,seconds=180,tls=True):
    end=time.monotonic()+seconds
    while time.monotonic()<end:
        try:
            c=(http.client.HTTPSConnection("127.0.0.1",port,timeout=3,context=ssl.create_default_context(cafile=str(HOME/"tls-cert.pem")))
               if tls else http.client.HTTPConnection("127.0.0.1",port,timeout=3))
            c.request("GET",path); r=c.getresponse(); r.read(); c.close()
            if r.status==200:return
        except (OSError,http.client.HTTPException): pass
        time.sleep(.5)
    raise RuntimeError("Serviço local indisponível.")
def pg_ready():
    for _ in range(180):
        if subprocess.run(["docker","exec",PG,"pg_isready","-U","sp346lab","-d","sp346lab"],capture_output=True).returncode==0:return
        time.sleep(.5)
    raise RuntimeError("PostgreSQL local indisponível.")
def save(c):
    fd=os.open(CONFIG,os.O_WRONLY|os.O_CREAT|os.O_TRUNC,0o600)
    with os.fdopen(fd,"w") as f: json.dump(c,f)
def start():
    if HOME.exists() or exists("container",PG) or exists("volume",VOLUME):
        raise RuntimeError("Recursos locais já existem.")
    HOME.mkdir(mode=0o700)
    run("openssl","req","-x509","-newkey","rsa:2048","-nodes","-keyout",str(HOME/"tls-key.pem"),
        "-out",str(HOME/"tls-cert.pem"),"-days","1","-subj","/CN=localhost",
        "-addext","subjectAltName=IP:127.0.0.1,DNS:localhost")
    (HOME/"tls-key.pem").chmod(0o600)
    run("docker","volume","create","--label","servico-palavra.task="+LABEL,VOLUME)
    pg_host_port=free_port()
    run("docker","run","--pull=never","--platform","linux/arm64","-d","--name",PG,
        "--label","servico-palavra.task="+LABEL,"--mount","type=volume,source="+VOLUME+",target=/var/lib/postgresql",
        "-p",f"127.0.0.1:{pg_host_port}:5432","-e","POSTGRES_DB=sp346lab","-e","POSTGRES_USER=sp346lab",
        "-e","POSTGRES_HOST_AUTH_METHOD=trust","postgres:18","-c","shared_preload_libraries=pg_stat_statements")
    pg_ready()
    port=int(run("docker","port",PG,"5432/tcp").rsplit(":",1)[1])
    sql("CREATE EXTENSION pg_stat_statements")
    api,web,gateway=free_port(),free_port(),free_port()
    c={"pg":port,"api":api,"web":web,"gateway":gateway,"email":"sp346-admin@example.invalid","password":"A9!"+secrets.token_hex(20),
       "key":secrets.token_hex(32),"pids":[]}
    save(c)
    env=os.environ.copy()
    env.update({"ASPNETCORE_ENVIRONMENT":"Development","ASPNETCORE_URLS":f"http://127.0.0.1:{api}",
      "DATABASE_PROVIDER":"postgresql","Maintenance__Mode":"open","RENDER":"false",
      "ConnectionStrings__DefaultConnection":f"Host=127.0.0.1;Port={port};Database=sp346lab;Username=sp346lab;SSL Mode=Disable;Application Name=sp346-candidate",
      "TrustedClientIdentity__Mode":"required","TRUSTED_CLIENT_IDENTITY_KEY":c["key"],
      "INITIAL_ADMIN_EMAIL":c["email"],"INITIAL_ADMIN_PASSWORD":c["password"],"INITIAL_ADMIN_NAME":"Synthetic administrator",
      "Email__PasswordReset__Enabled":"false","Email__PasswordReset__Queue__HmacKey":secrets.token_hex(32)})
    with (HOME/"api.log").open("w") as log:
        p=subprocess.Popen(["dotnet",str(ROOT/"src/ServicoPalavra.Api/bin/Release/net10.0/ServicoPalavra.Api.dll")],
          cwd=ROOT/"src/ServicoPalavra.Api",env=env,stdout=log,stderr=subprocess.STDOUT,start_new_session=True)
    c["pids"].append(p.pid);save(c);wait_http(api,"/health",tls=False)
    env=os.environ.copy()
    env.update({"NEXT_PUBLIC_API_URL":"/api/backend","API_BACKEND_URL":f"http://127.0.0.1:{gateway}",
      "NEXT_PUBLIC_PASSWORD_RECOVERY_ENABLED":"false","TRUSTED_CLIENT_IDENTITY_SOURCE":"disabled","NEXT_TELEMETRY_DISABLED":"1",
      "NODE_EXTRA_CA_CERTS":str(HOME/"tls-cert.pem"),"NODE_PATH":str(FRONT/"node_modules"),
      "SP346_HOME":str(HOME),"SP346_FRONT":str(FRONT),"SP346_PORT":str(web),
      "SP346_GATEWAY":str(gateway),"SP346_API":str(api),"SP346_KEY":c["key"]})
    with (HOME/"web.log").open("w") as log:
        p=subprocess.Popen(["node",str(ROOT/"tools/benchmark/entrega-346-https.cjs")],
          cwd=FRONT,env=env,stdout=log,stderr=subprocess.STDOUT,start_new_session=True)
    c["pids"].append(p.pid);save(c);wait_http(web,"/login")
    print("Laboratório integrado pronto.")
def seed():
    existing=sql("""SELECT count(*) FROM "PlanosBiblicosUsuario" WHERE "Id"=md5('sp346-plan')::uuid""")
    if existing=="1":
        if sql("""SELECT count(*) FROM "PlanosBiblicosDias" WHERE "PlanoBiblicoUsuarioId"=md5('sp346-plan')::uuid""")!="365":
            raise RuntimeError("Massa parcial.")
        return
    sql('''INSERT INTO "PlanosBiblicosUsuario"
      ("Id","UsuarioId","Nome","DuracaoDias","DuracaoMeses","DuracaoAnos","DataInicio","DataFimPrevista",
       "Ativo","Status","ModoCriacao","OrdemInicio","CriadoEm")
      SELECT md5('sp346-plan')::uuid,"Id",'Plano sintético',365,0,1,CURRENT_DATE-30,CURRENT_DATE+334,
       true,1,1,1,now() FROM "Usuarios" WHERE "Email"='sp346-admin@example.invalid';
      INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista",
        "LeiturasTexto","CriadoEm")
      SELECT md5('sp346-day-'||d)::uuid,md5('sp346-plan')::uuid,d,1+(d-1)/30,
        CURRENT_DATE-31+d,'Leitura sintética '||d,now() FROM generate_series(1,365) d;
      INSERT INTO "ProgressosLeitura" ("Id","UsuarioId","PlanoBiblicoDiaId","Concluido","ConcluidoEm","CriadoEm","AtualizadoEm")
      SELECT md5('sp346-progress')::uuid,"Id",md5('sp346-day-1')::uuid,true,now(),now(),now()
      FROM "Usuarios" WHERE "Email"='sp346-admin@example.invalid';''')
def snapshot():
    return sql('''SELECT json_build_object('days',(SELECT count(*) FROM "PlanosBiblicosDias"),
      'progress',(SELECT count(*) FROM "ProgressosLeitura"),
      'hash',md5((SELECT string_agg(to_jsonb(d)::text, '' ORDER BY "Id") FROM "PlanosBiblicosDias" d) ||
                 (SELECT string_agg(to_jsonb(p)::text, '' ORDER BY "Id") FROM "ProgressosLeitura" p) ||
                 (SELECT string_agg(to_jsonb(p)::text, '' ORDER BY "Id") FROM "PlanosBiblicosUsuario" p)))''')
def clean():
    if CONFIG.exists():
        c=json.loads(CONFIG.read_text())
        for pid in reversed(c.get("pids",[])):
            check=subprocess.run(["ps","-p",str(pid),"-o","command="],capture_output=True,text=True)
            if check.returncode != 0: continue
            if not any(name in check.stdout for name in ("ServicoPalavra.Api.dll","entrega-346-https.cjs")) or os.getpgid(pid)!=pid:
                raise RuntimeError("PID reutilizado ou processo fora do laboratório.")
            try: os.killpg(pid,signal.SIGTERM)
            except ProcessLookupError: pass
    if exists("container",PG):
        assert owned("container",PG);run("docker","rm","-f",PG)
    if exists("volume",VOLUME):
        assert owned("volume",VOLUME)
        assert not run("docker","ps","-aq","--filter","volume="+VOLUME)
        run("docker","volume","rm",VOLUME)
    if HOME.exists():
        import shutil
        shutil.rmtree(HOME)
    print("Laboratório removido.")
if __name__=="__main__":
    action=sys.argv[1]
    if action=="start": start()
    elif action=="seed": seed()
    elif action=="snapshot": print(snapshot())
    elif action=="stop-db":
        assert owned("container",PG);run("docker","stop","-t","3",PG)
    elif action=="resume-db":
        assert owned("container",PG);run("docker","start",PG);pg_ready()
    elif action=="revoke":
        sql('''UPDATE "Usuarios" SET "SecurityStamp"=gen_random_uuid()::text WHERE "Email"='sp346-admin@example.invalid' ''')
    elif action=="clean": clean()
    else: raise SystemExit("Ação desconhecida.")
