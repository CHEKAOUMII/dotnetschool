param([switch]$InitOnly)

$ErrorActionPreference = 'Stop'
$proofProject = Join-Path $PSScriptRoot 'PdfPreviewProof.csproj'
& dotnet build $proofProject --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Explicit framework host avoids the observed apphost-specific temporary-access
# failure on the agent execution surface. Published apphost validation is separate.
$proofAssembly = Join-Path $PSScriptRoot 'bin/Debug/net10.0-windows/PdfPreviewProof.dll'
if ($InitOnly) { & dotnet $proofAssembly --init-only }
else { & dotnet $proofAssembly }
exit $LASTEXITCODE
