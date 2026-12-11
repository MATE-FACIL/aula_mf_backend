#!/bin/sh
# Arranque para Render: DATABASE_URL (postgresql://user:pass@host[:port]/db) -> formato Npgsql.
# La URL interna de Render puede no traer puerto: en ese caso se usa 5432.
set -eu
u="${DATABASE_URL:?define DATABASE_URL (Render la inyecta desde la base de datos)}"
user=$(echo "$u" | sed -E 's#^[a-z]+://([^:]+):.*#\1#')
pass=$(echo "$u" | sed -E 's#^[a-z]+://[^:]+:([^@]+)@.*#\1#')
host=$(echo "$u" | sed -E 's#^.*@([^:/]+)(:[0-9]+)?/.*#\1#')
port=$(echo "$u" | sed -E 's#^.*@[^:/]+:([0-9]+)/.*#\1#')
case "$port" in ''|*[!0-9]*) port=5432 ;; esac
db=$(echo "$u" | sed -E 's#^.*/([^/?]+)([?].*)?$#\1#')
export ConnectionStrings__DefaultConnection="Host=${host};Port=${port};Database=${db};Username=${user};Password=${pass}"
# Migraciones y cuentas demo: por defecto las hace la propia API al arrancar (Startup__MigrateOnStartup=true), sin
# procesos extra: con la base al día tardan segundos. El procedimiento anterior (siete `dotnet ef`, unos 20 s cada
# uno en el plan gratis) queda de respaldo: basta poner Startup__MigrateOnStartup=false.
cd /src
if [ "${Startup__MigrateOnStartup:-}" != "true" ]; then
  sh docker/migrate.sh
fi
cd /app
# Cuentas de demostración (solo staging/render): idempotente, no toca cuentas existentes.
if [ "${SEED_DEMO_ACCOUNTS:-}" = "true" ]; then
  if [ "${Startup__MigrateOnStartup:-}" = "true" ]; then
    export Startup__SeedDemoAccounts=true
  else
    dotnet AulaVirtual.Api.dll --seed-demo-accounts || echo "[seed] fallo; la API arranca igual"
  fi
fi
export ASPNETCORE_URLS="http://+:${PORT:-10000}"
exec dotnet AulaVirtual.Api.dll
