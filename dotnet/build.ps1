<# Pencil2 CI entry point (plan F1/G1 gate).
   Usage: pwsh -File build.ps1 [-Configuration Release] [-SkipTests]
#>
[CmdletBinding()]
param(
  [string]$Configuration = "Release",
  [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

Get-Process -Name "testhost*", "Pencil2.App*" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
  Write-Error "dotnet SDK not found. Install .NET 10 SDK (see global.json) and retry."
  exit 1
}

Write-Host "== restore ==" -ForegroundColor Cyan
dotnet restore Pencil2.sln
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "== build ($Configuration, warnings as errors) ==" -ForegroundColor Cyan
dotnet build Pencil2.sln --no-restore -c $Configuration -warnaserror
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipTests) {
  Write-Host "== test ==" -ForegroundColor Cyan
  dotnet test Pencil2.sln --no-build -c $Configuration --nologo
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Write-Host "BUILD GREEN" -ForegroundColor Green
