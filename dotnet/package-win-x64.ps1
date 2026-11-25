[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$WebView2InstallerPath,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "artifacts/win-x64")
)

$ErrorActionPreference = "Stop"
$manifestPath = Join-Path $PSScriptRoot "release/webview2-x64.json"
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$installer = Get-Item -LiteralPath $WebView2InstallerPath
$signature = Get-AuthenticodeSignature -LiteralPath $installer.FullName
$hash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash
if ($installer.Length -ne $manifest.bytes -or $hash -ne $manifest.sha256 -or
    $signature.Status -ne "Valid" -or $signature.SignerCertificate.Subject -notmatch "O=Microsoft Corporation") {
    throw "The offline WebView2 installer does not match the verified Microsoft dependency manifest."
}

$project = Join-Path $PSScriptRoot "src/Pencil2.App/Pencil2.App.csproj"
$publish = [System.IO.Path]::GetFullPath($OutputDirectory)
dotnet publish $project -p:PublishProfile=win-x64 -o $publish --nologo
if ($LASTEXITCODE -ne 0) { throw "Application publication failed." }

$dependencies = Join-Path $publish "Dependencies/WebView2"
$notices = Join-Path $publish "ThirdPartyNotices"
New-Item -ItemType Directory -Path $dependencies, $notices -Force | Out-Null
Copy-Item -LiteralPath $installer.FullName -Destination (Join-Path $dependencies $manifest.fileName) -Force
Copy-Item -LiteralPath $manifestPath -Destination $dependencies -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "release/README.md") -Destination $dependencies -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "src/Pencil2.UI/Fonts/OFL.txt") -Destination (Join-Path $notices "ArabicFonts-OFL.txt") -Force

[xml]$packages = Get-Content -LiteralPath (Join-Path $PSScriptRoot "Directory.Packages.props") -Raw
$questVersion = ($packages.Project.ItemGroup.PackageVersion | Where-Object Include -eq "QuestPDF").Version
$packageLocation = dotnet nuget locals global-packages --list
if ($LASTEXITCODE -ne 0) { throw "Cannot locate the restored QuestPDF license." }
$packageRoot = $packageLocation.Substring($packageLocation.IndexOf(":") + 1).Trim()
Copy-Item -LiteralPath (Join-Path $packageRoot "questpdf/$questVersion/LICENSE.md") -Destination (Join-Path $notices "QuestPDF-LICENSE.md") -Force
Write-Output "Prepared local win-x64 package with the verified offline dependency. Release verification remains required."
