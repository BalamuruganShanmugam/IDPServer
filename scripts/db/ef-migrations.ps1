<#
.SYNOPSIS
  Bold IDP EF Core migrations for BOTH database engines (PostgreSQL and SQL Server), in one command.
  Developer tool only: customers never run this. Run from anywhere inside the repository.

.EXAMPLES
  ./scripts/db/ef-migrations.ps1 add InitialCreate     # create a migration for both engines
  ./scripts/db/ef-migrations.ps1 list                  # list migrations for both engines
  ./scripts/db/ef-migrations.ps1 remove                # remove the last (not yet released) migration for both engines
  ./scripts/db/ef-migrations.ps1 script                # idempotent SQL scripts for DBAs -> artifacts/sql/
#>
param(
    [Parameter(Mandatory = $true, Position = 0)][ValidateSet('add', 'list', 'remove', 'script')][string] $Command,
    [Parameter(Position = 1)][string] $Name
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
Set-Location $root

$common = @('--project', 'src/BoldIdp.Infrastructure', '--startup-project', 'src/BoldIdp.Api')
$engines = @(
    @{ Context = 'PostgreSqlBoldIdpDbContext'; Folder = 'PostgreSql'; Sql = 'boldidp-postgresql.sql' },
    @{ Context = 'SqlServerBoldIdpDbContext';  Folder = 'SqlServer';  Sql = 'boldidp-sqlserver.sql' }
)

foreach ($engine in $engines) {
    $context = @('--context', $engine.Context)
    switch ($Command) {
        'add' {
            if (-not $Name) { throw 'Usage: ef-migrations.ps1 add <MigrationName>' }
            dotnet ef migrations add $Name @common @context `
                --output-dir "Persistence/Migrations/$($engine.Folder)" `
                --namespace "BoldIdp.Infrastructure.Persistence.Migrations.$($engine.Folder)"
        }
        'list'   { dotnet ef migrations list @common @context --no-connect }
        'remove' { dotnet ef migrations remove @common @context }
        'script' {
            New-Item -ItemType Directory -Force -Path 'artifacts/sql' | Out-Null
            dotnet ef migrations script --idempotent @common @context --output "artifacts/sql/$($engine.Sql)"
        }
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet ef failed for $($engine.Context)" }
}
