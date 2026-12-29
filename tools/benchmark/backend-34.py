#!/usr/bin/env python3
"""Sondagem local da Entrega 3.4 em Linux e PostgreSQL descartável.

Requer Docker, openssl e imagens locais. Não grava SQL, cookies ou segredos.
Consulte README.md para execução e limites da medição.
"""
import shutil
import argparse
import base64
import hashlib
import hmac
import http.client
import json
import math
import socket
import re
import secrets
import statistics
import subprocess
import tempfile
import time
import uuid
from http.cookies import SimpleCookie
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument("--before", required=True, help="local baseline image")
parser.add_argument("--after", required=True, help="local instrumented image")
parser.add_argument("--platform", default="linux/amd64")
parser.add_argument("--repetitions", type=int, default=3)
parser.add_argument("--db-image", default="postgres:18.7")
parser.add_argument('--explain', action='store_true', help='Executa EXPLAIN ANALYZE apenas no banco descartável')
parser.add_argument('--diagnostics-only', action='store_true', help='Executa somente a sondagem das rotas')
args = parser.parse_args()
expected_arch = args.platform.split("/", 1)[1]
for image in (args.before, args.after, args.db_image):
    result = subprocess.run(["docker", "image", "inspect", "--format", "{{.Os}}|{{.Architecture}}", image],
                            capture_output=True, text=True)
    if result.returncode:
        raise SystemExit("A required local benchmark image is missing.")
    operating_system, architecture = result.stdout.strip().split("|", 1)
    if operating_system != "linux" or architecture != expected_arch:
        raise SystemExit(f"Benchmark image platform mismatch: expected linux/{expected_arch}.")
suffix = uuid.uuid4().hex[:10]
database = "sp34-db-" + suffix
network = "sp34-net-" + suffix
key, queue_key, db_password = (secrets.token_hex(n) for n in (32, 32, 20))
password = "A9!" + secrets.token_hex(20)
admin_email = "synthetic-admin@example.invalid"
api_container = None

def ensure_storage():
    if shutil.disk_usage('/').free < 8 * 1024**3:
        raise RuntimeError('Operational storage margin below 8 GiB.')


def run(*parts, input=None):
    # Output may contain local synthetic SQL or container metadata. Keep in memory.
    result = subprocess.run(parts, text=True, input=input, capture_output=True)
    if result.returncode:
        raise RuntimeError(f'Local command failed: {parts[0]} {parts[1]} (exit {result.returncode}).')
    return result.stdout


def stop_api():
    global api_container
    if api_container:
        subprocess.run(["docker", "rm", "-f", api_container], capture_output=True)
    api_container = None


def sql(query):
    return run('docker', 'exec', '-i', database, 'psql', '-X', '-qAt', '-v', 'ON_ERROR_STOP=1', '-U', 'lab', '-d', 'lab', input=query).strip()


def emit(data):
    print(json.dumps(data, ensure_ascii=False), flush=True)


class Client:
    def __init__(self, port, ip='192.0.2.8', cookies=None):
        self.port, self.ip = port, ip
        self.cookies = SimpleCookie() if cookies is None else cookies
        self.csrf = None

    def request(self, path, method='GET', body=None, signed=True, invalid=False):
        correlation = str(uuid.uuid4())
        self.last_correlation = correlation
        fields = ['v1', str(int(time.time())), uuid.uuid4().hex, self.ip]
        signature = hmac.new(bytes.fromhex(key), '\n'.join(fields + [method, path]).encode(), hashlib.sha256).hexdigest()
        if invalid:
            signature = '0' * 64
        headers = {'X-Correlation-ID': correlation, 'Accept': 'application/json',
                   'traceparent': '00-' + correlation.replace('-', '') + '-' + uuid.uuid4().hex[:16] + '-01'}
        if signed:
            headers['X-ServicoPalavra-Client-Identity'] = '|'.join(fields + [signature])
        if self.cookies:
            headers['Cookie'] = '; '.join(f'{name}={value.value}' for name, value in self.cookies.items())
        if self.csrf:
            headers['X-CSRF-TOKEN'] = self.csrf
        if body is not None:
            headers['Content-Type'] = 'application/json'
        connection = http.client.HTTPConnection('127.0.0.1', self.port, timeout=120)
        start = time.perf_counter()
        try:
            connection.request(method, path, body=json.dumps(body) if body is not None else None, headers=headers)
            response = connection.getresponse()
            payload = response.read()
            elapsed = (time.perf_counter() - start) * 1000
            for name, value in response.getheaders():
                if name.lower() == 'set-cookie':
                    self.cookies.load(value)
            timing = re.search(r'app;dur=([\d.,]+)', response.getheader('Server-Timing', ''))
            return response.status, payload, elapsed, float(timing[1].replace(',', '.')) if timing else None, response.getheader('X-Correlation-ID') == correlation
        finally:
            connection.close()

    def ok(self, path, method='GET', body=None):
        result = self.request(path, method, body)
        if result[0] != 200:
            raise RuntimeError(f'Expected 200, got {result[0]} ({method}).')
        return json.loads(result[1])['data']

    def prepare_csrf(self):
        self.csrf = self.ok('/api/auth/csrf')['token']

    def register(self, address):
        self.prepare_csrf()
        user = self.ok('/api/auth/register', 'POST', {'nome': 'Synthetic member', 'email': address, 'senha': password})['usuario']
        return uuid.UUID(user['id'])

    def login(self, address):
        self.prepare_csrf()
        self.ok('/api/auth/login', 'POST', {'email': address, 'senha': password})


def launch(image, pfx, pfx_password, diagnostic=False):
    global api_container
    ensure_storage()
    start = time.perf_counter()
    listener = socket.socket()
    listener.bind(("127.0.0.1", 0))
    port = listener.getsockname()[1]
    listener.close()
    api_container = "sp34-api-" + suffix + "-" + uuid.uuid4().hex[:5]
    environment = {
        "ASPNETCORE_ENVIRONMENT": "Production", "ASPNETCORE_URLS": "http://+:8080",
        "RENDER": "true", "DATABASE_PROVIDER": "postgresql",
        "ConnectionStrings__DefaultConnection": f"Host={database};Port=5432;Database=lab;Username=lab;Password={db_password};SSL Mode=Disable;Timeout=5;Command Timeout=5",
        "Maintenance__Mode": "open", "TrustedClientIdentity__Mode": "required",
        "TRUSTED_CLIENT_IDENTITY_KEY": key, "Email__PasswordReset__Enabled": "false",
        "Email__PasswordReset__Queue__HmacKey": queue_key,
        "DATA_PROTECTION_CERTIFICATE_BASE64": pfx, "DATA_PROTECTION_CERTIFICATE_PASSWORD": pfx_password,
        "INITIAL_ADMIN_EMAIL": admin_email, "INITIAL_ADMIN_PASSWORD": password, "INITIAL_ADMIN_NAME": "Synthetic admin"
    }
    if diagnostic:
        environment["Observability__SlowRequestThresholdMs"] = "1"
    command = ["docker", "run", "-d", "--name", api_container, "--platform", args.platform,
               "--cpus=2", "--memory=768m", "--network", network, "-p", "127.0.0.1::8080"]
    for name, value in environment.items():
        command.extend(["-e", name + "=" + value])
    command.append(image)
    run(*command)
    port_text = run("docker", "port", api_container, "8080/tcp").strip().splitlines()[0]
    port = int(port_text.rsplit(":", 1)[1])
    client = Client(port)
    until = start + 120
    while time.perf_counter() < until:
        state = run("docker", "inspect", "-f", "{{.State.Running}}|{{.State.ExitCode}}|{{.State.OOMKilled}}|{{.State.Error}}", api_container).strip()
        running, exit_code, oom, error = state.split("|", 3)
        if running != "true":
            logs = container_logs().decode(errors="replace")[-4000:]
            raise RuntimeError(f"API container exited before readiness: exit={exit_code}; oom={oom}; error={error}; logs={logs}")
        try:
            if client.request("/health", signed=False)[0] == 200:
                return port, round((time.perf_counter() - start)*1000, 2)
        except (OSError, http.client.HTTPException):
            pass
        time.sleep(.25)
    raise RuntimeError("API container did not reach readiness within 120 seconds.")


def metrics(samples):
    values = sorted(samples)
    return {'p50': round(statistics.median(values), 2), 'p95': round(values[math.ceil(len(values)*.95)-1], 2), 'max': round(values[-1], 2)}


def seed_plans(user):
    active, historical = uuid.uuid4(), uuid.uuid4()
    sql(f'''
INSERT INTO "PlanosBiblicosUsuario" ("Id","UsuarioId","Nome","DuracaoDias","DuracaoMeses","DuracaoAnos","DataInicio","DataFimPrevista","Ativo","Status","ModoCriacao","OrdemInicio","CriadoEm")
VALUES ('{historical}','{user}','Histórico sintético',3,1,0,CURRENT_DATE-12,CURRENT_DATE-10,false,5,1,1,now()-interval '12 days'),
       ('{active}','{user}','Plano sintético',5,1,0,CURRENT_DATE-3,CURRENT_DATE+1,true,1,1,1,now());
INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
SELECT gen_random_uuid(),'{historical}',i,1,CURRENT_DATE-13+i,'Historical synthetic '||i,now() FROM generate_series(1,3) i;
INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
SELECT gen_random_uuid(),'{active}',i,1,CURRENT_DATE-4+i,'Synthetic '||i,now() FROM generate_series(1,5) i;
INSERT INTO "ProgressosLeitura" ("Id","UsuarioId","PlanoBiblicoDiaId","Concluido","ConcluidoEm","CriadoEm")
SELECT gen_random_uuid(),'{user}',"Id",true,now(),now() FROM "PlanosBiblicosDias" WHERE "DiaNumero"=1 AND "PlanoBiblicoUsuarioId" IN ('{active}','{historical}');
''')
    return active, historical


def read_state(client, active, historical):
    paths = ['/api/dashboard/me', '/api/planos-biblicos/me/ativo', '/api/planos-biblicos/me/historico',
             f'/api/planos-biblicos/{active}/dias', f'/api/planos-biblicos/{active}/calendario/atrasos', f'/api/planos-biblicos/{historical}/dias']
    return [client.ok(path) for path in paths]


def resources():
    output = run("docker", "exec", api_container, "/bin/sh", "-c",
                 "cat /sys/fs/cgroup/cpu.stat; printf 'memory.current '; cat /sys/fs/cgroup/memory.current; printf 'memory.peak '; cat /sys/fs/cgroup/memory.peak")
    values = {}
    for line in output.splitlines():
        fields = line.split()
        if len(fields) == 2:
            values[fields[0]] = int(fields[1])
    return values["usage_usec"] / 1_000_000, values["memory.current"], values["memory.peak"]


def database_network():
    output = run("docker", "exec", database, "cat",
                 "/sys/class/net/eth0/statistics/tx_bytes", "/sys/class/net/eth0/statistics/rx_bytes")
    return tuple(int(value) for value in output.split())


def container_logs():
    if not api_container:
        return b""
    result = subprocess.run(["docker", "logs", api_container], capture_output=True)
    return result.stdout + result.stderr

def seed_content(user, active):
    sql(f'''
INSERT INTO "Conteudos" ("Id","Titulo","Slug","Tipo","Origem","Url","CriadoPorUsuarioId","Publicado","Destaque","PublicadoEm","CriadoEm")
SELECT gen_random_uuid(),'Formação '||i,'formacao-lab-'||i,1,1,'https://example.invalid/'||i,'{user}',i<=500,false,now()-i*interval '1 minute',now()
FROM generate_series(1,525) i;
INSERT INTO "Favoritos" ("Id","UsuarioId","ConteudoId","CriadoEm")
SELECT gen_random_uuid(),'{user}',"Id",now()-substring("Slug" from '[0-9]+$')::int*interval '1 second'
FROM "Conteudos" WHERE "Slug" LIKE 'formacao-lab-%' AND substring("Slug" from '[0-9]+$')::int<=100;
INSERT INTO "ProgressosConteudo" ("Id","UsuarioId","ConteudoId","Status","Percentual","CriadoEm","UltimoAcessoEm")
SELECT gen_random_uuid(),'{user}',"Id",CASE WHEN substring("Slug" from '[0-9]+$')::int<=50 THEN 3 ELSE 2 END,50,now(),now()
FROM "Conteudos" WHERE "Slug" LIKE 'formacao-lab-%' AND substring("Slug" from '[0-9]+$')::int<=100;
INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
SELECT gen_random_uuid(),'{active}',i,1+(i-1)/30,CURRENT_DATE+i-4,'Synthetic '||i,now() FROM generate_series(6,365) i;
INSERT INTO "ProgressosLeitura" ("Id","UsuarioId","PlanoBiblicoDiaId","Concluido","ConcluidoEm","CriadoEm")
SELECT gen_random_uuid(),'{user}',"Id",true,now(),now() FROM "PlanosBiblicosDias"
WHERE "PlanoBiblicoUsuarioId"='{active}' AND "DiaNumero" BETWEEN 2 AND 90;
ANALYZE;
''')


def sql_stats():
    rows = sql("""SELECT CASE WHEN query = 'DISCARD ALL' THEN 'reset' ELSE 'command' END,
        sum(calls), round(sum(total_exec_time)::numeric,3)
        FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
        AND query NOT ILIKE '%pg_stat_statements%' GROUP BY 1 ORDER BY 1""")
    return {kind: {'calls': int(calls), 'ms': float(ms)} for kind, calls, ms in
            (line.split('|') for line in rows.splitlines())}


def explain_overview(version, user):
    encoded = sql("""SELECT replace(encode(convert_to(query,'UTF8'),'base64'),chr(10),'')
        FROM pg_stat_statements WHERE query LIKE 'SELECT%'
        AND query LIKE '%"PlanosBiblicosUsuario"%' AND query LIKE '%"ProgressosLeitura"%'
        AND query LIKE '%"Favoritos"%' AND query NOT ILIKE '%pg_stat_statements%'
        ORDER BY length(query) DESC LIMIT 1""")
    if not encoded:
        raise RuntimeError('Overview statement unavailable for EXPLAIN.')
    statement = base64.b64decode(encoded).decode()
    types = json.loads(sql('PREPARE sp34_plan AS '+statement+
        "; SELECT coalesce(json_agg(t::text ORDER BY ord),'[]') FROM pg_prepared_statements,"
        " LATERAL unnest(parameter_types) WITH ORDINALITY AS p(t,ord) WHERE name='sp34_plan';"))
    values = []
    completed = {int(x) for x in re.findall(r'p1\."Status" = \$(\d+)', statement)}
    for index, kind in enumerate(types, 1):
        if kind == 'uuid':
            values.append("'"+str(user)+"'::uuid")
        elif kind == 'date':
            values.append('CURRENT_DATE')
        elif kind == 'boolean':
            values.append('true')
        elif kind == 'text':
            values.append("'1'::text")
        elif kind in ('integer', 'bigint', 'smallint', 'numeric'):
            values.append('3' if index in completed else '1')
        else:
            raise RuntimeError('Unsupported EXPLAIN parameter type: '+kind)
    plan = json.loads(sql('PREPARE sp34_plan AS '+statement+
        '; EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) EXECUTE sp34_plan('+','.join(values)+');'))[0]
    nodes = []
    def walk(node):
        nodes.append({'type': node['Node Type'], 'relation': node.get('Relation Name'),
                      'index': node.get('Index Name'), 'rows': node.get('Actual Rows'),
                      'loops': node.get('Actual Loops')})
        for child in node.get('Plans', []):
            walk(child)
    walk(plan['Plan'])
    emit({'stage': 'explain_overview', 'version': version, 'parameter_types': types,
          'planning_ms': plan['Planning Time'], 'execution_ms': plan['Execution Time'],
          'shared_hit_blocks': plan['Plan'].get('Shared Hit Blocks', 0),
          'shared_read_blocks': plan['Plan'].get('Shared Read Blocks', 0), 'nodes': nodes,
          'parameter_note': 'UUID do usuário sintético, data corrente, inteiros 1, status de conclusão 3 e booleanos true'})


def measure_route(version, repeat, client, label, path):
    ensure_storage()
    for _ in range(3):
        assert client.request(path)[0] == 200
    sql("SELECT pg_stat_statements_reset();")
    db_tx0, db_rx0 = database_network()
    cpu0, mem0, peak0 = resources()
    start = time.perf_counter()
    samples = [client.request(path) for _ in range(30)]
    elapsed = time.perf_counter() - start
    cpu1, mem1, peak1 = resources()
    db_tx1, db_rx1 = database_network()
    assert all(r[0] == 200 for r in samples)
    emit({'stage': 'measure', 'version': version, 'repeat': repeat, 'route': label, 'n': len(samples),
          'http_ms': metrics([r[2] for r in samples]), 'app_ms': metrics([r[3] for r in samples if r[3] is not None]),
          'response_bytes_mean': round(statistics.mean(len(r[1]) for r in samples)),
          'database_tx_bytes': db_tx1-db_tx0, 'database_rx_bytes': db_rx1-db_rx0,
          'pg': sql_stats(), 'api_cpu_seconds': round(cpu1-cpu0, 4),
          'api_cpu_percent_one_core': round((cpu1-cpu0)/elapsed*100, 2),
          'api_memory_before_bytes': mem0, 'api_memory_after_bytes': mem1,
          'api_memory_peak_lifetime_bytes': max(peak0, peak1), 'wall_seconds': round(elapsed, 3)})
    if args.explain and label == 'dashboard' and repeat == 1:
        explain_overview(version, first_user)


try:
    ensure_storage()
    with tempfile.TemporaryDirectory(prefix="sp34-cert-") as private:
        work = Path(private)
        pfx_password = secrets.token_hex(16)
        run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
            "-subj", "/CN=sp34-local", "-keyout", str(work/"key.pem"), "-out", str(work/"cert.pem"))
        run("openssl", "pkcs12", "-export", "-out", str(work/"key.pfx"), "-inkey", str(work/"key.pem"),
            "-in", str(work/"cert.pem"), "-passout", "pass:" + pfx_password)
        pfx = base64.b64encode((work / "key.pfx").read_bytes()).decode()
        run("docker", "network", "create", network)
        run("docker", "run", "-d", "--pull", "never", "--platform", args.platform, "--name", database,
            "--network", network, "--tmpfs", "/var/lib/postgresql:rw,size=512m",
            "--memory=768m", "--cpus=1", "-e", "POSTGRES_DB=lab", "-e", "POSTGRES_USER=lab",
            "-e", "POSTGRES_PASSWORD="+db_password, args.db_image,
            "-c", "shared_preload_libraries=pg_stat_statements", "-c", "pg_stat_statements.track=all")
        for _ in range(120):
            if subprocess.run(["docker", "exec", database, "pg_isready", "-h", "127.0.0.1", "-q"], capture_output=True).returncode == 0:
                break
            time.sleep(.25)
        else:
            raise RuntimeError("Disposable PostgreSQL did not start.")
        sql("CREATE EXTENSION pg_stat_statements;")
        port, cold = launch(args.before, pfx, pfx_password)
        paths = {'auth': '/api/auth/me', 'dashboard': '/api/dashboard/me',
                 'content': '/api/conteudos?page=1&pageSize=12'}
        members = []
        for index in range(args.repetitions):
            client = Client(port, f"192.0.2.{30+index}")
            user = client.register(f"synthetic-34-{index}@example.invalid")
            active, historical = seed_plans(user)
            if index == 0:
                seed_content(user, active)
                first_user = user
            else:
                sql(f'''
INSERT INTO "Favoritos" ("Id","UsuarioId","ConteudoId","CriadoEm")
SELECT gen_random_uuid(),'{user}',"ConteudoId","CriadoEm" FROM "Favoritos" WHERE "UsuarioId"='{first_user}';
INSERT INTO "ProgressosConteudo" ("Id","UsuarioId","ConteudoId","Status","Percentual","CriadoEm","UltimoAcessoEm")
SELECT gen_random_uuid(),'{user}',"ConteudoId","Status","Percentual","CriadoEm","UltimoAcessoEm" FROM "ProgressosConteudo" WHERE "UsuarioId"='{first_user}';
INSERT INTO "PlanosBiblicosDias" ("Id","PlanoBiblicoUsuarioId","DiaNumero","MesNumero","DataPrevista","LeiturasTexto","CriadoEm")
SELECT gen_random_uuid(),'{active}',i,1+(i-1)/30,CURRENT_DATE+i-4,'Synthetic '||i,now() FROM generate_series(6,365) i;
INSERT INTO "ProgressosLeitura" ("Id","UsuarioId","PlanoBiblicoDiaId","Concluido","ConcluidoEm","CriadoEm")
SELECT gen_random_uuid(),'{user}',"Id",true,now(),now() FROM "PlanosBiblicosDias"
WHERE "PlanoBiblicoUsuarioId"='{active}' AND "DiaNumero" BETWEEN 2 AND 90;
''')
            members.append((client, active, historical))
        no_plan = Client(port, "192.0.2.90")
        no_plan.register("synthetic-34-no-plan@example.invalid")
        references = [({label: client.ok(path) for label, path in paths.items()},
                       read_state(client, active, historical)) for client, active, historical in members]
        emit({'stage': 'before_readiness', 'ms': cold, 'dataset': '525 contents, 100 favorites and progress per member, 365 active days, 90 completed'})
        stop_api()
        for repeat, (client, active, historical) in enumerate(members):
            order = [('before', args.before), ('after', args.after)]
            if repeat % 2:
                order.reverse()
            for version, image in order:
                port, cold = launch(image, pfx, pfx_password)
                client.port = port
                assert ({label: client.ok(path) for label, path in paths.items()},
                        read_state(client, active, historical)) == references[repeat], 'Response or history changed'
                emit({'stage': 'readiness', 'version': version, 'repeat': repeat+1,
                      'ms': cold, 'functional_parity': True})
                if not args.diagnostics_only:
                    for label, path in paths.items():
                        measure_route(version, repeat+1, client, label, path)
                stop_api()
        for version, image in [('before', args.before), ('after', args.after)]:
            port, _ = launch(image, pfx, pfx_password, diagnostic=True)
            client = members[0][0]
            client.port = port
            no_plan.port = port
            _, active, historical = members[0]
            diagnostic_paths = dict(paths)
            diagnostic_paths.update({
                'dashboard_no_plan': '/api/dashboard/me',
                'plan_active': '/api/planos-biblicos/me/ativo',
                'plan_history': '/api/planos-biblicos/me/historico',
                'plan_by_id': f'/api/planos-biblicos/{active}',
                'plan_days': f'/api/planos-biblicos/{active}/dias',
                'plan_historical_days': f'/api/planos-biblicos/{historical}/dias',
                'calendar_delays': f'/api/planos-biblicos/{active}/calendario/atrasos',
                'calendar_simulation': f'/api/planos-biblicos/{active}/calendario/simulacao',
                'reading_position': '/api/planos-biblicos/progresso/posicao-atual',
            })
            for label, path in diagnostic_paths.items():
                ensure_storage()
                sql("SELECT pg_stat_statements_reset();")
                target = no_plan if label == 'dashboard_no_plan' else client
                result = target.request(path)
                assert result[0] == 200, f'{label}: HTTP {result[0]}'
                correlation = target.last_correlation
                time.sleep(.15)
                events = []
                for line in container_logs().splitlines():
                    try:
                        entry = json.loads(line)
                        if entry.get('EventId') == 3301 and entry.get('State', {}).get('CorrelationId') == correlation:
                            events.append(entry['State'])
                    except (ValueError, AttributeError):
                        pass
                if len(events) != 1:
                    raise RuntimeError('Diagnostic event unavailable for '+label)
                event = events[0]
                emit({'stage': 'diagnostic', 'version': version, 'route': label,
                      'ef_commands': event['SqlCommands'], 'logical_connection_opens': event['ConnectionOpens'],
                      'ef_sql_ms': event['SqlMs'], 'connection_ms': event['ConnectionMs'],
                      'response_bytes': len(result[1]), 'pg': sql_stats()})
            stop_api()
finally:
    stop_api()
    subprocess.run(["docker", "rm", "-f", database], capture_output=True)
    subprocess.run(["docker", "network", "rm", network], capture_output=True)
