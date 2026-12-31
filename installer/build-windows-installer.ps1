<#
.SYNOPSIS
    Compila y empaqueta el instalador unificado de SafiePOS para Windows (Servidor + Cajas).
.DESCRIPTION
    Compatible con Windows PowerShell 5.1 y PowerShell 7+.
    1. Opcionalmente ejecuta git pull.
    2. Publica SupermercadoERP.Api y SupermercadoERP.Desktop en Release / win-x64 (self-contained).
    3. Verifica PostgreSQL portable en installer\pgsql\.
    4. Compila installer\SafiePOS.iss con Inno Setup (ISCC.exe) generando installer\output\SafiePOS-Setup-*.exe.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\installer\build-windows-installer.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\installer\build-windows-installer.ps1 -SkipPull
#>
param(
    [switch]$SkipPull,
    [string]$IsccPath = ""
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Set-Location $RepoRoot

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " SafiePOS — Generador de Instalador Windows (win-x64)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "Repositorio: $RepoRoot"

if (-not $SkipPull) {
    $git = Get-Command git -ErrorAction SilentlyContinue
    if ($git) {
        Write-Host "`n[1/4] Actualizando repositorio (git pull)..." -ForegroundColor Yellow
        & git pull --ff-only
        if ($LASTEXITCODE -ne 0) {
            throw "git pull falló ($LASTEXITCODE). Resolvé cambios locales o ejecutá con -SkipPull."
        }
    } else {
        Write-Host "`n[1/4] git no encontrado en PATH; continuando con los archivos actuales..." -ForegroundColor DarkYellow
    }
} else {
    Write-Host "`n[1/4] Omitiendo git pull (-SkipPull)." -ForegroundColor DarkGray
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    throw "No se encontró 'dotnet' en PATH. Instalá .NET 11 SDK antes de continuar."
}

$ApiOut     = Join-Path $RepoRoot "publish\win-x64\api"
$DesktopOut = Join-Path $RepoRoot "publish\win-x64\desktop"

Write-Host "`n[2/4] Publicando SupermercadoERP.Api (win-x64, self-contained)..." -ForegroundColor Yellow
if (Test-Path $ApiOut) { Remove-Item -Recurse -Force $ApiOut }
& dotnet publish "SupermercadoERP.Api\SupermercadoERP.Api.csproj" `
    -c Release -r win-x64 --self-contained true -o $ApiOut --nologo
if ($LASTEXITCODE -ne 0) { throw "Falló la publicación de SupermercadoERP.Api ($LASTEXITCODE)." }

Write-Host "`n[3/4] Publicando SupermercadoERP.Desktop (win-x64, self-contained)..." -ForegroundColor Yellow
if (Test-Path $DesktopOut) { Remove-Item -Recurse -Force $DesktopOut }
& dotnet publish "SupermercadoERP.Desktop\SupermercadoERP.Desktop.csproj" `
    -c Release -r win-x64 --self-contained true -o $DesktopOut --nologo
if ($LASTEXITCODE -ne 0) { throw "Falló la publicación de SupermercadoERP.Desktop ($LASTEXITCODE)." }

$PgExe = Join-Path $RepoRoot "installer\pgsql\bin\postgres.exe"
if (-not (Test-Path $PgExe)) {
    throw "Falta PostgreSQL portable en '$PgExe'. Descargá los binarios ZIP de PostgreSQL para Windows x64 y descomprimí la carpeta 'pgsql' dentro de installer\."
}

# Localizar Inno Setup Compiler (ISCC.exe)
if ([string]::IsNullOrWhiteSpace($IsccPath)) {
    $candidatos = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
        "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($c in $candidatos) {
        if (Test-Path $c) {
            $IsccPath = $c
            break
        }
    }
    if ([string]::IsNullOrWhiteSpace($IsccPath)) {
        $cmdIscc = Get-Command iscc -ErrorAction SilentlyContinue
        if ($cmdIscc) { $IsccPath = $cmdIscc.Source }
    }
}

if ([string]::IsNullOrWhiteSpace($IsccPath) -or -not (Test-Path $IsccPath)) {
    throw "No se encontró Inno Setup 6 (ISCC.exe). Instalalo desde https://jrsoftware.org/isinfo.php o pasá -IsccPath 'C:\ruta\ISCC.exe'."
}

Write-Host "`n[4/4] Compilando instalador con Inno Setup ($IsccPath)..." -ForegroundColor Yellow
$IssFile = Join-Path $RepoRoot "installer\SafiePOS.iss"
& $IsccPath $IssFile
if ($LASTEXITCODE -ne 0) { throw "ISCC.exe falló con código $LASTEXITCODE." }

$OutputDir = Join-Path $RepoRoot "installer\output"
$Exe = Get-ChildItem -Path $OutputDir -Filter "SafiePOS-Setup-*.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host " INSTALADOR GENERADO CORRECTAMENTE" -ForegroundColor Green
if ($Exe) {
    $mb = [Math]::Round($Exe.Length / 1MB, 1)
    Write-Host " Archivo: $($Exe.FullName) ($mb MB)" -ForegroundColor Green
}
Write-Host "============================================================" -ForegroundColor Green
