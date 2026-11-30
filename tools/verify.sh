#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

echo "[verify] restoring solution and auditing direct and transitive NuGet dependencies"
echo "[verify] scope: application and build tooling under src/, test dependencies under tests/"
dotnet restore ServicoPalavra.sln --force --no-http-cache \
  -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low \
  -warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904,NU1905

echo "[verify] building solution"
dotnet build ServicoPalavra.sln --no-restore --configuration Release

echo "[verify] running tests"
dotnet test ServicoPalavra.sln --no-build --configuration Release

echo "[verify] backend gate passed"
