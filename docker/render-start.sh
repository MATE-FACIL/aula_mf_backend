#!/bin/sh
# Arranque para Render: DATABASE_URL (postgresql://user:pass@host:port/db) -> formato Npgsql.
set -eu
u="${DATABASE_URL:?define DATABASE_URL (Render la inyecta desde la base de datos)}"
user=$(echo "$u" | sed -E 's#^[a-z]+://([^:]+):.*#\1#')
pass=$(echo "$u" | sed -E 's#^[a-z]+://[^:]+:([^@]+)@.*#\1#')
host=$(echo "$u" | sed -E 's#^.*@([^:/]+)(:[0-9]+)?/.*#\1#')
port=$(echo "$u" | sed -E 's#^.*@[^:/]+:([0-9]+)/.*#\1#')
db=$(echo "$u" | sed -E 's#^.*/([^/?]+)([?].*)?$#\1#')
export ConnectionStrings__DefaultConnection="Host=${host};Port=${port};Database=${db};Username=${user};Password=${pass}"
cd /src
sh docker/migrate.sh
cd /app
export ASPNETCORE_URLS="http://+:${PORT:-10000}"
exec dotnet AulaVirtual.Api.dll
