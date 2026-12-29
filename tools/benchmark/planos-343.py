#!/usr/bin/env python3
"""Benchmark local da Entrega 3.4.3 com PostgreSQL descartável em loopback."""
import argparse, hashlib, hmac, http.client, json, math, os, re, secrets, socket, statistics, subprocess, tempfile, time, uuid
from http.cookies import SimpleCookie
from pathlib import Path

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


parser = argparse.ArgumentParser()
parser.add_argument('--before', required=True, type=Path)
parser.add_argument('--after', required=True, type=Path)
parser.add_argument('--pg-port', required=True, type=int)
parser.add_argument('--psql', default='/opt/homebrew/opt/libpq/bin/psql')
parser.add_argument('--repetitions', type=int, default=4)
parser.add_argument('--samples', type=int, default=10)
parser.add_argument('--seed', action='store_true', help='Cria a massa no banco vazio sp343bench')
args = parser.parse_args()
if not 1 <= args.repetitions <= 6 or not 1 <= args.samples <= 10:
    raise SystemExit('Use até seis repetições e dez amostras por rota para respeitar o rate limiting.')
key = secrets.token_hex(32)
password = 'A9!' + secrets.token_hex(20)
process = None
log = None
db = f'Host=127.0.0.1;Port={args.pg_port};Database=sp343bench;Username=sp343lab;SSL Mode=Disable'
root = Path(__file__).resolve().parent


def sql(statement, variables=()):
    cmd = [args.psql, '-X', '-qAt', '-v', 'ON_ERROR_STOP=1', '-h', '127.0.0.1',
           '-p', str(args.pg_port), '-U', 'sp343lab', '-d', 'sp343bench']
    for name, value in variables:
        cmd.extend(['-v', f'{name}={value}'])
    result = subprocess.run(cmd, input=statement, text=True, capture_output=True)
    if result.returncode:
        raise RuntimeError('Falha no PostgreSQL descartável: ' + result.stderr[-1200:])
    return result.stdout.strip()


def emit(value):
    print(json.dumps(value, ensure_ascii=False), flush=True)


def free_port():
    with socket.socket() as s:
        s.bind(('127.0.0.1', 0))
        return s.getsockname()[1]


def stop():
    global process, log
    if process is not None:
        process.terminate()
        try:
            process.wait(timeout=15)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
        process = None
    if log is not None:
        log.close()
        log = None


def launch(directory, diagnostic=False):
    global process, log
    port = free_port()
    env = {k: os.environ[k] for k in ('PATH', 'DOTNET_ROOT', 'LANG', 'TMPDIR') if k in os.environ}
    isolated_home = Path('/private/tmp/sp343-home')
    isolated_home.mkdir(exist_ok=True)
    env.update({'HOME': str(isolated_home), 'DOTNET_CLI_TELEMETRY_OPTOUT': '1'})
    env.update({'ASPNETCORE_ENVIRONMENT': 'Development', 'ASPNETCORE_URLS': f'http://127.0.0.1:{port}',
                'DATABASE_PROVIDER': 'postgresql', 'ConnectionStrings__DefaultConnection': db,
                'Maintenance__Mode': 'open', 'RENDER': 'true',
                'TrustedClientIdentity__Mode': 'required', 'TRUSTED_CLIENT_IDENTITY_KEY': key,
                'Email__PasswordReset__Enabled': 'false',
                'Email__PasswordReset__Queue__HmacKey': secrets.token_hex(32),
                'Observability__SlowRequestThresholdMs': '1' if diagnostic else '1000'})
    log = tempfile.TemporaryFile(mode='w+b')
    process = subprocess.Popen(['dotnet', str(directory.resolve() / 'ServicoPalavra.Api.dll')],
                               cwd=directory, env=env, stdout=log, stderr=log)
    client = Client(port)
    for _ in range(240):
        if process.poll() is not None:
            raise RuntimeError(f'API encerrou antes da readiness, código {process.returncode}.')
        try:
            if client.request('/health')[0] == 200:
                return port
        except (OSError, http.client.HTTPException):
            pass
        time.sleep(.25)
    raise RuntimeError('Timeout de readiness da API.')


def resource_sample():
    result = subprocess.check_output(['ps', '-p', str(process.pid), '-o', 'time=', '-o', 'rss='], text=True)
    cpu, rss = result.split()
    seconds = 0.0
    for part in cpu.split(':'):
        seconds = seconds * 60 + float(part)
    return seconds, int(rss) * 1024


def pg_stats():
    return json.loads(sql("""
      SELECT coalesce(json_agg(x),'[]') FROM (
        SELECT CASE WHEN query = 'DISCARD ALL' THEN 'reset' ELSE 'command' END AS kind,
               sum(calls)::bigint AS calls, round(sum(total_exec_time)::numeric,3) AS ms
        FROM pg_stat_statements WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
          AND query NOT ILIKE '%pg_stat_statements%' GROUP BY 1) x
    """))


def normalized(payload):
    data = json.loads(payload)
    if isinstance(data, dict) and isinstance(data.get('data'), dict):
        data['data'].pop('tokenSimulacao', None)
    return json.dumps(data, sort_keys=True, ensure_ascii=False)


def paths(plan):
    prefix = '/api/planos-biblicos'
    return {'active': prefix + '/me/ativo', 'history': prefix + '/me/historico',
            'detail': prefix + '/' + plan, 'days': prefix + '/' + plan + '/dias',
            'delays': prefix + '/' + plan + '/calendario/atrasos',
            'simulation': prefix + '/' + plan + '/calendario/simulacao',
            'position': prefix + '/progresso/posicao-atual', 'dashboard': '/api/dashboard/me'}


def plan_id(user):
    return sql("SELECT md5('sp343-plan-' || :'u' || '-25')::uuid", [('u', user)])


def percentile(values, p):
    return sorted(values)[math.ceil(len(values)*p)-1]


def explain(route, version, user, plan):
    marker = '"Favoritos"' if route == 'dashboard' else '"PlanosBiblicosDias"'
    statement = sql(f"""SELECT query FROM pg_stat_statements
        WHERE query LIKE 'SELECT%' AND query LIKE '%{marker}%'
          AND query LIKE '%"ProgressosLeitura"%' AND query NOT ILIKE '%pg_stat_statements%'
        ORDER BY length(query) DESC LIMIT 1""")
    if not statement:
        raise RuntimeError(f'Consulta para EXPLAIN ausente em {route}.')
    types = json.loads(sql('PREPARE sp343 AS '+statement+
        "; SELECT coalesce(json_agg(t::text ORDER BY ord),'[]') FROM pg_prepared_statements,"
        " LATERAL unnest(parameter_types) WITH ORDINALITY AS p(t,ord) WHERE name='sp343';"))
    user_params = {int(n) for n in re.findall(r'"UsuarioId" = \$(\d+)', statement)}
    completed_params = {int(n) for n in re.findall(r'p1\."Status" = \$(\d+)', statement)} if route == 'dashboard' else set()
    values = []
    for index, kind in enumerate(types, 1):
        if kind == 'uuid':
            values.append("'"+(user if index in user_params else plan)+"'::uuid")
        elif kind == 'date':
            values.append('CURRENT_DATE')
        elif kind == 'boolean':
            values.append('true')
        elif kind in ('integer', 'bigint', 'smallint', 'numeric'):
            values.append('3' if index in completed_params else '1')
        elif kind == 'text':
            values.append("'1'::text")
        else:
            raise RuntimeError('Tipo de parâmetro não suportado no EXPLAIN: '+kind)
    result = json.loads(sql('PREPARE sp343 AS '+statement+
        '; EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) EXECUTE sp343('+','.join(values)+');'))[0]
    nodes = []
    def visit(node):
        nodes.append({k: node.get(k) for k in
            ('Node Type', 'Relation Name', 'Index Name', 'Actual Rows', 'Actual Loops') if k in node})
        for child in node.get('Plans', []):
            visit(child)
    visit(result['Plan'])
    emit({'stage': 'explain', 'route': route, 'version': version,
          'planning_ms': result['Planning Time'], 'execution_ms': result['Execution Time'],
          'shared_hit_blocks': result['Plan'].get('Shared Hit Blocks', 0),
          'shared_read_blocks': result['Plan'].get('Shared Read Blocks', 0), 'nodes': nodes,
          'parameters': 'UUID sintéticos, data corrente, status concluído 3 e demais inteiros 1'})


def diagnostic(client, route, path, version, scenario):
    sql('SELECT pg_stat_statements_reset()')
    status, body, *_ = client.request(path)
    if status != 200:
        raise RuntimeError(f'{route}: HTTP {status}')
    correlation = client.last_correlation
    time.sleep(.05)
    log.seek(0)
    events = []
    for line in log.read().splitlines():
        try:
            entry = json.loads(line)
            if entry.get('EventId') == 3301 and entry.get('State', {}).get('CorrelationId') == correlation:
                events.append(entry['State'])
        except (ValueError, AttributeError):
            pass
    if len(events) != 1:
        raise RuntimeError(f'Evento 3301 indisponível em {route}.')
    emit({'stage': 'diagnostic', 'version': version, 'scenario': scenario, 'route': route,
          'ef_commands': events[0]['SqlCommands'], 'logical_opens': events[0]['ConnectionOpens'],
          'ef_sql_ms': events[0]['SqlMs'], 'pg': pg_stats(), 'http_bytes': len(body)})


def measure(client, route, path, version, scenario, repeat):
    for _ in range(2):
        assert client.request(path)[0] == 200
    sql('SELECT pg_stat_statements_reset()')
    cpu0, mem0 = resource_sample()
    samples = [client.request(path) for _ in range(args.samples)]
    cpu1, mem1 = resource_sample()
    if any(s[0] != 200 for s in samples):
        raise RuntimeError(f'{route}: respostas HTTP inesperadas.')
    times = [s[2] for s in samples]
    emit({'stage': 'measure', 'version': version, 'scenario': scenario, 'route': route, 'repeat': repeat,
          'n': len(samples), 'p50_ms': statistics.median(times), 'p95_ms': percentile(times, .95),
          'max_ms': max(times), 'cpu_seconds': round(cpu1-cpu0, 4), 'rss_before': mem0, 'rss_after': mem1,
          'http_bytes_mean': round(statistics.mean(len(s[1]) for s in samples)), 'pg': pg_stats()})


try:
    port = launch(args.before)
    clients, users = [], []
    for i in range(3):
        c = Client(port, f'192.0.2.{70+i}')
        users.append(str(c.register(f'sp343-{i}@example.invalid')))
        clients.append(c)
    if args.seed:
        sql((root/'planos-343-seed.sql').read_text(), list(zip(('me','me2','me3'), users)))
    plans = [plan_id(u) for u in users]
    scenarios = ['annual', 'two_years', 'three_years']
    references = []
    for client, plan in zip(clients, plans):
        refs = {}
        for route, path in paths(plan).items():
            status, body, *_ = client.request(path)
            if status != 200:
                raise RuntimeError(f'Referência {route}: HTTP {status}')
            refs[route] = normalized(body)
        references.append(refs)
    stop()
    for repeat in range(1, args.repetitions+1):
        order = [('before', args.before), ('after', args.after)]
        if repeat % 2 == 0:
            order.reverse()
        for version, directory in order:
            port = launch(directory)
            for client, plan, scenario, refs in zip(clients, plans, scenarios, references):
                client.port = port
                for route, path in paths(plan).items():
                    status, body, *_ = client.request(path)
                    if status != 200 or normalized(body) != refs[route]:
                        raise RuntimeError(f'Contrato divergente em {scenario}/{route}/{version}.')
                    measure(client, route, path, version, scenario, repeat)
            stop()
    for version, directory in [('before', args.before), ('after', args.after)]:
        port = launch(directory, diagnostic=True)
        for client, plan, scenario, user in zip(clients, plans, scenarios, users):
            client.port = port
            for route, path in paths(plan).items():
                diagnostic(client, route, path, version, scenario)
                if scenario == 'three_years' and route in ('delays', 'dashboard'):
                    explain(route, version, user, plan)
        stop()
    for source, destination, client, plan in [
            (args.before, args.after, clients[0], plans[0]),
            (args.after, args.before, clients[1], plans[1])]:
        client.port = launch(source)
        simulation = client.ok(paths(plan)['simulation'])
        token = simulation['tokenSimulacao']
        if not token:
            raise RuntimeError('Cenário sem proposta de reajuste.')
        stop()
        client.port = launch(destination)
        client.prepare_csrf()
        path = '/api/planos-biblicos/'+plan+'/calendario/reajustes'
        first = client.ok(path, 'POST', {'tokenSimulacao': token})
        repeated = client.ok(path, 'POST', {'tokenSimulacao': token})
        if first != repeated:
            raise RuntimeError('Reajuste repetido divergiu.')
        emit({'stage': 'cross_version_confirmation', 'first_and_repeat_equal': True,
              'source': 'before' if source == args.before else 'after'})
        stop()
finally:
    stop()
