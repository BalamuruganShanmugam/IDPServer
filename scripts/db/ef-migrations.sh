#!/usr/bin/env bash
# Bold IDP EF Core migrations for BOTH database engines (PostgreSQL and SQL Server), in one command.
# Developer tool only: customers never run this.
#
#   ./scripts/db/ef-migrations.sh add InitialCreate   # create a migration for both engines
#   ./scripts/db/ef-migrations.sh list                # list migrations for both engines
#   ./scripts/db/ef-migrations.sh remove              # remove the last (not yet released) migration for both engines
#   ./scripts/db/ef-migrations.sh script              # idempotent SQL scripts for DBAs -> artifacts/sql/
set -euo pipefail

command="${1:-}"; name="${2:-}"
cd "$(dirname "$0")/../.."
common=(--project src/BoldIdp.Infrastructure --startup-project src/BoldIdp.Api)

run() { # context folder sqlfile
  local context="$1" folder="$2" sql="$3"
  case "$command" in
    add)
      [[ -n "$name" ]] || { echo "Usage: ef-migrations.sh add <MigrationName>"; exit 1; }
      dotnet ef migrations add "$name" "${common[@]}" --context "$context" \
        --output-dir "Persistence/Migrations/$folder" \
        --namespace "BoldIdp.Infrastructure.Persistence.Migrations.$folder" ;;
    list)   dotnet ef migrations list "${common[@]}" --context "$context" --no-connect ;;
    remove) dotnet ef migrations remove "${common[@]}" --context "$context" ;;
    script) mkdir -p artifacts/sql
            dotnet ef migrations script --idempotent "${common[@]}" --context "$context" --output "artifacts/sql/$sql" ;;
    *) echo "Usage: ef-migrations.sh add <Name> | list | remove | script"; exit 1 ;;
  esac
}

run PostgreSqlBoldIdpDbContext PostgreSql boldidp-postgresql.sql
run SqlServerBoldIdpDbContext  SqlServer  boldidp-sqlserver.sql
