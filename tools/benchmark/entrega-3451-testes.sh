#!/bin/zsh
set -eu
root=${0:A:h:h:h}
lab=sp3451-lab-20261224
forward=$lab-forward
label=entrega-3.4.5.1
test "$(docker inspect --format '{{ index .Config.Labels "servico-palavra.task" }}' "$lab-pg")" = "$label"
if docker container inspect "$forward" >/dev/null 2>&1; then
  print -u2 'O encaminhador já existe.'
  exit 1
fi
tmp=$(mktemp -d /private/tmp/sp3451-forward-XXXXXX)
cleanup() {
  if docker container inspect "$forward" >/dev/null 2>&1; then
    test "$(docker inspect --format '{{ index .Config.Labels "servico-palavra.task" }}' "$forward")" = "$label" || return 1
    docker rm -f "$forward" >/dev/null
  fi
  rm -f "$tmp/proxy.py" "$tmp/tuned"
  rmdir "$tmp"
}
trap cleanup EXIT
cp "$root/tools/benchmark/entrega-3451-proxy.py" "$tmp/proxy.py"
touch "$tmp/tuned"
docker exec -i "$lab-pg" psql -X -qAt -v ON_ERROR_STOP=1 -U sp3451lab -d sp3451lab <<'SQL' >/dev/null
SELECT 'CREATE ROLE servico_palavra_tests LOGIN SUPERUSER'
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname='servico_palavra_tests') \gexec
SQL
docker run --pull=never --platform linux/arm64 -d --name "$forward" --label "servico-palavra.task=$label" \
  --network "$lab" --mount "type=bind,source=$tmp,target=/probe,readonly" \
  -p 127.0.0.1::5432 python:3.12-alpine python /probe/proxy.py >/dev/null
port=$(docker port "$forward" 5432/tcp)
port=${port##*:}
export SERVICO_PALAVRA_TEST_POSTGRES_PORT=$port
export SERVICO_PALAVRA_TEST_REQUIRE_POSTGRES=true
export DOTNET_CLI_HOME=/private/tmp/sp3451-cli
export DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet test "$root/ServicoPalavra.sln" -c Release --no-restore -p:NuGetAudit=false
