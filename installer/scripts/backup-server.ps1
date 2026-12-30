#Requires -RunAsAdministrator
param(
    [string]$InstallDir = "C:\Program Files\SafiePOS",
    [string]$ExternalBackupDir = "",
    [int]$RetainCount = 14
)

$ErrorActionPreference = "Stop"

$DataDir    = Join-Path $env:ProgramData "SupermercadoERP"
$ServerJson = Join-Path $DataDir "server.json"
$BackupDir  = Join-Path $DataDir "backups"
$PgDump     = Join-Path $InstallDir "pgsql\bin\pg_dump.exe"

if (-not (Test-Path $ServerJson)) { throw "No se encontró $ServerJson" }
if (-not (Test-Path $PgDump))     { throw "No se encontró $PgDump" }

$cfg = Get-Content $ServerJson -Raw | ConvertFrom-Json
$connStr = $cfg.ConnectionStrings.DefaultConnection
$parts = @{}
foreach ($kv in ($connStr -split ';')) {
    if ($kv -match '^\s*([^=]+)=(.*)$') { $parts[$matches[1].Trim().ToLowerInvariant()] = $matches[2].Trim() }
}

$pgHost = if ($parts.ContainsKey("host")) { $parts["host"] } else { "127.0.0.1" }
$pgPort = if ($parts.ContainsKey("port")) { $parts["port"] } else { "5433" }
$pgUser = if ($parts.ContainsKey("username")) { $parts["username"] } else { "postgres" }
$pgDb   = if ($parts.ContainsKey("database")) { $parts["database"] } else { "supermercado_erp" }
$pgPass = if ($parts.ContainsKey("password")) { $parts["password"] } else { "" }

New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null
$stamp = Get-Date -Format "yyyyMMdd_HHmmss"
$name  = "backup_$stamp.sql"
$out   = Join-Path $BackupDir $name

$env:PGPASSWORD = $pgPass
try {
    & $PgDump -h $pgHost -p $pgPort -U $pgUser -d $pgDb --no-owner --no-privileges -f $out
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $out)) { throw "pg_dump falló ($LASTEXITCODE)." }
} finally {
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
}

$hash = (Get-FileHash -Path $out -Algorithm SHA256).Hash
Set-Content -Path "$out.sha256" -Value "$hash  $name" -Encoding ASCII

Get-ChildItem -Path $BackupDir -Filter "backup_*.sql" |
    Sort-Object CreationTimeUtc -Descending |
    Select-Object -Skip $RetainCount |
    ForEach-Object {
        Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
        Remove-Item "$($_.FullName).sha256" -Force -ErrorAction SilentlyContinue
    }

Write-Host "==> Backup local generado: $out (SHA-256: $hash)"

if (-not [string]::IsNullOrWhiteSpace($ExternalBackupDir)) {
    New-Item -ItemType Directory -Force -Path $ExternalBackupDir | Out-Null
    $extFile = Join-Path $ExternalBackupDir $name
    Copy-Item -Path $out -Destination $extFile -Force
    Copy-Item -Path "$out.sha256" -Destination "$extFile.sha256" -Force

    $extHash = (Get-FileHash -Path $extFile -Algorithm SHA256).Hash
    if ($extHash -ne $hash) {
        throw "ERROR DE INTEGRIDAD: la copia externa en $extFile no coincide en SHA-256."
    }

    Get-ChildItem -Path $ExternalBackupDir -Filter "backup_*.sql" |
        Sort-Object CreationTimeUtc -Descending |
        Select-Object -Skip $RetainCount |
        ForEach-Object {
            Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
            Remove-Item "$($_.FullName).sha256" -Force -ErrorAction SilentlyContinue
        }

    Write-Host "==> Copia externa verificada: $extFile"
}
