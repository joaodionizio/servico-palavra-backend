import subprocess, tempfile, os, secrets, json, time, urllib.request
from pathlib import Path
def run(*args, input=None):
 r=subprocess.run(args,input=input,text=True,capture_output=True)
 if r.returncode: raise RuntimeError(f"{args[0]} {args[1]} failed: {r.stderr[-500:]}")
 return r.stdout.strip()
lab="sp345-lab-20261224"
private=Path("/private/tmp/sp345-private.json")
if private.exists():
 raise RuntimeError("O arquivo privado do laboratório já existe.")
for kind,name in [("container",lab+"-pg"),("container",lab+"-api"),("network",lab)]:
 r=subprocess.run(["docker",kind,"inspect",name],capture_output=True)
 if r.returncode==0: raise RuntimeError("Name already exists: "+name)
run("docker","network","create","--label","servico-palavra.task=entrega-3.4.5",lab)
run("docker","run","--pull=never","-d","--name",lab+"-pg","--label","servico-palavra.task=entrega-3.4.5","--network",lab,"--network-alias","db","--tmpfs","/var/lib/postgresql:rw,size=1073741824","--memory","1024m","--cpus","1","-p","127.0.0.1::5432","-e","POSTGRES_DB=sp345lab","-e","POSTGRES_USER=sp345lab","-e","POSTGRES_HOST_AUTH_METHOD=trust","postgres:18","-c","shared_preload_libraries=pg_stat_statements","-c","pg_stat_statements.track=all","-c","track_io_timing=on")
for _ in range(120):
 try: run("docker","exec",lab+"-pg","pg_isready","-U","sp345lab","-d","sp345lab"); break
 except RuntimeError: time.sleep(.5)
else: raise RuntimeError("Postgres readiness")
run("docker","exec",lab+"-pg","psql","-U","sp345lab","-d","sp345lab","-c","CREATE EXTENSION pg_stat_statements")
key=secrets.token_hex(32); password="A9!"+secrets.token_hex(20)
env={"ASPNETCORE_ENVIRONMENT":"Development","ASPNETCORE_URLS":"http://+:8080","DATABASE_PROVIDER":"postgresql","Maintenance__Mode":"open","RENDER":"true","ConnectionStrings__DefaultConnection":"Host=db;Database=sp345lab;Username=sp345lab;SSL Mode=Disable;Application Name=sp345-api","TrustedClientIdentity__Mode":"required","TRUSTED_CLIENT_IDENTITY_KEY":key,"Email__PasswordReset__Enabled":"false","Email__PasswordReset__Queue__HmacKey":secrets.token_hex(32),"INITIAL_ADMIN_EMAIL":"sp345-admin@example.invalid","INITIAL_ADMIN_PASSWORD":password,"INITIAL_ADMIN_NAME":"Synthetic administrator","Observability__SlowRequestThresholdMs":"1"}
with tempfile.NamedTemporaryFile(mode="w",dir="/private/tmp",delete=False) as f:
 for k,v in env.items(): f.write(k+"="+v+"\n")
 fname=f.name
try:
 run("docker","run","--pull=never","--platform","linux/arm64","-d","--name",lab+"-api","--label","servico-palavra.task=entrega-3.4.5","--network",lab,"--cpus","0.1","--memory","512m","--memory-swap","512m","--mount","type=bind,source="+str(Path(__file__).resolve().parents[2]/"src/ServicoPalavra.Api/bin/Release/net10.0")+",target=/app,readonly","--env-file",fname,"-p","127.0.0.1::8080","--entrypoint","dotnet","mcr.microsoft.com/dotnet/aspnet:10.0.16","/app/ServicoPalavra.Api.dll")
finally: os.unlink(fname)
apiport=int(run("docker","port",lab+"-api","8080/tcp").rsplit(":",1)[1])
pgport=int(run("docker","port",lab+"-pg","5432/tcp").rsplit(":",1)[1])
for _ in range(240):
 try:
  with urllib.request.urlopen(f"http://127.0.0.1:{apiport}/health",timeout=2) as r:
   if r.status==200: break
 except Exception: time.sleep(.5)
else: raise RuntimeError("API readiness failed")
with os.fdopen(os.open(private, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w") as f:
 json.dump(dict(key=key,password=password,apiport=apiport,pgport=pgport,lab=lab), f)
print("Laboratório ARM64 pronto; PostgreSQL e API isolados.")
