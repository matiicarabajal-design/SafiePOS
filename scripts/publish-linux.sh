#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."

echo "==> Publicando API (linux-x64)..."
dotnet publish SupermercadoERP.Api/SupermercadoERP.Api.csproj \
  -c Release -r linux-x64 --self-contained true \
  -o publish/linux-x64/api

echo "==> Publicando Desktop (linux-x64)..."
dotnet publish SupermercadoERP.Desktop/SupermercadoERP.Desktop.csproj \
  -c Release -r linux-x64 --self-contained true \
  -o publish/linux-x64/desktop

echo "==> Listo. Podés abrir la app desde el menú del sistema o con: ~/.local/bin/supermercado-erp"
