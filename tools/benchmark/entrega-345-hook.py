import subprocess,json,tempfile,os,time,urllib.request
from pathlib import Path
p=json.loads(Path('/private/tmp/sp345-private.json').read_text()); lab=p['lab']; api=lab+'-api'
root=Path(__file__).resolve().parents[2]
def run(*a):
 r=subprocess.run(a,capture_output=True,text=True)
 if r.returncode: raise RuntimeError(f"{a[0]} {a[1]} failed: {r.stderr[-400:]}")
 return r.stdout.strip()
assert run('docker','inspect','--format','{{ index .Config.Labels "servico-palavra.task" }}',api)=='entrega-3.4.5'
run('docker','rm','-f',api)
env={"ASPNETCORE_ENVIRONMENT":"Development","ASPNETCORE_URLS":"http://+:8080","DATABASE_PROVIDER":"postgresql","Maintenance__Mode":"open","RENDER":"true","ConnectionStrings__DefaultConnection":"Host=db;Database=sp345lab;Username=sp345lab;SSL Mode=Disable;Application Name=sp345-api","TrustedClientIdentity__Mode":"required","TRUSTED_CLIENT_IDENTITY_KEY":p['key'],"Email__PasswordReset__Enabled":"false","Email__PasswordReset__Queue__HmacKey":os.urandom(32).hex(),"INITIAL_ADMIN_EMAIL":"sp345-admin@example.invalid","INITIAL_ADMIN_PASSWORD":p['password'],"INITIAL_ADMIN_NAME":"Synthetic administrator","Observability__SlowRequestThresholdMs":"1","DOTNET_STARTUP_HOOKS":"/metrics/Metrics.dll"}
with tempfile.NamedTemporaryFile(mode='w',dir='/private/tmp',delete=False) as f:
 for k,v in env.items(): f.write(k+'='+v+'\n')
 fname=f.name
try:
 run('docker','run','--pull=never','--platform','linux/arm64','-d','--name',api,'--label','servico-palavra.task=entrega-3.4.5','--network',lab,'--cpus','0.1','--memory','512m','--memory-swap','512m','--mount',f'type=bind,source={root}/src/ServicoPalavra.Api/bin/Release/net10.0,target=/app,readonly','--mount',f'type=bind,source={root}/tools/benchmark/entrega-345-metrics/bin/Release/net10.0,target=/metrics,readonly','--env-file',fname,'-p','127.0.0.1::8080','-p','127.0.0.1::9099','--entrypoint','dotnet','mcr.microsoft.com/dotnet/aspnet:10.0.16','/app/ServicoPalavra.Api.dll')
finally: os.unlink(fname)
p['apiport']=int(run('docker','port',api,'8080/tcp').rsplit(':',1)[1])
p['metricsport']=int(run('docker','port',api,'9099/tcp').rsplit(':',1)[1])
for _ in range(240):
 try:
  with urllib.request.urlopen(f"http://127.0.0.1:{p['apiport']}/health",timeout=2) as r:
   if r.status==200: break
 except Exception: time.sleep(.5)
else: raise RuntimeError("API readiness failed")
Path('/private/tmp/sp345-private.json').write_text(json.dumps(p))
print('API instrumentada no laboratório.')
