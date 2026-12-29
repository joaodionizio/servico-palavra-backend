#!/bin/zsh
set -eu
root=${0:A:h:h:h}
guard="$root/../manutencao-armazenamento/storage-guard.py"
python3 "$guard" check --need-gb 3
runtime=/private/tmp/sp3451-runtime
if test -e "$runtime"; then
  print -u2 'O diretório temporário do laboratório já existe.'
  exit 1
fi
tmp=$(mktemp -d /private/tmp/sp3451-build-XXXXXX)
cleanup() {
  rm -rf "$tmp"
}
trap cleanup EXIT
export DOTNET_CLI_HOME=/private/tmp/sp3451-cli
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export NUGET_PACKAGES="$HOME/.nuget/packages"
mkdir -p "$runtime" "$tmp/src"
printf "%s\n" "entrega-3.4.5.1" > "$runtime/.entrega-3451"
git -C "$root" archive d63e620c23a90e9c7d1b80dd1223196a541fbdf2 | tar -x -C "$tmp/src"
api="$tmp/src/src/ServicoPalavra.Api"
dotnet build "$api/ServicoPalavra.Api.csproj" -c Release -p:NuGetAudit=false --ignore-failed-sources
cp -R "$api/bin/Release/net10.0" "$runtime/api"
git -C "$root" show c43ee30717597a1419118354d2147a0fd9cfe830:src/ServicoPalavra.Infrastructure/Persistence/Repositories/DashboardReadRepository.cs > \
  "$tmp/src/src/ServicoPalavra.Infrastructure/Persistence/Repositories/DashboardReadRepository.cs"
dotnet build "$api/ServicoPalavra.Api.csproj" -c Release -p:NuGetAudit=false --no-restore
cp -R "$api/bin/Release/net10.0" "$runtime/separate"
dotnet build "$root/tools/benchmark/entrega-345-metrics/Metrics.csproj" -c Release -p:NuGetAudit=false
cp -R "$root/tools/benchmark/entrega-345-metrics/bin/Release/net10.0" "$runtime/metrics"
dotnet build "$root/src/ServicoPalavra.Api/ServicoPalavra.Api.csproj" -c Release -p:NuGetAudit=false
