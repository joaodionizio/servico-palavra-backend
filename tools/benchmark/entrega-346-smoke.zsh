#!/bin/zsh
set -eu
arch=$1
name=sp346-smoke-$arch
image=servico-palavra:entrega-346-$arch-local
test "$(docker inspect --format '{{ index .Config.Labels "servico-palavra.task" }}' sp346-lab-postgres)" = entrega-3.4.6-local
if docker container inspect "$name" >/dev/null 2>&1; then echo 'Nome ocupado'; exit 1; fi
umask 077
envfile=$(mktemp /private/tmp/sp346-smoke-env-XXXXXX)
cleanup() {
  if docker container inspect "$name" >/dev/null 2>&1; then
    test "$(docker inspect --format '{{ index .Config.Labels "servico-palavra.task" }}' "$name")" = entrega-3.4.6-local && docker rm -f "$name" >/dev/null
  fi
  rm -f "$envfile"
}
trap cleanup EXIT
cat > "$envfile" <<ENV
ASPNETCORE_ENVIRONMENT=Development
ASPNETCORE_URLS=http://+:8080
DATABASE_PROVIDER=postgresql
ConnectionStrings__DefaultConnection=Host=127.0.0.1;Port=5432;Database=sp346lab;Username=sp346lab;SSL Mode=Disable
Maintenance__Mode=open
TrustedClientIdentity__Mode=disabled
Email__PasswordReset__Enabled=false
Email__PasswordReset__Queue__HmacKey=$(openssl rand -hex 32)
ENV
docker run -d --pull=never --platform linux/$arch --name "$name" --label servico-palavra.task=entrega-3.4.6-local --network container:sp346-lab-postgres --env-file "$envfile" "$image" >/dev/null
for i in {1..60}; do
 if docker run --rm --pull=never --platform linux/arm64 --network container:sp346-lab-postgres python:3.12-alpine python -c 'import urllib.request; assert urllib.request.urlopen("http://127.0.0.1:8080/health",timeout=3).status==200' >/dev/null 2>&1; then
   echo "Health $arch HTTP 200"; exit 0
 fi
 if test "$(docker inspect --format '{{.State.Running}}' "$name")" != true; then docker logs "$name" 2>&1 | tail -12; exit 1; fi
 sleep 2
done
echo 'Timeout health'; exit 1
