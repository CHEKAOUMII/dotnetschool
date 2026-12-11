[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$WebView2InstallerPath,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "artifacts/win-x64"),
    # Authorized central-server origins (exact https origins, e.g. https://host).
    # Supplied values are compiled into the binary; omit for an unlocked dev/staging build.
    [string[]]$AllowedServerOrigins = @(),
    # Base64 SPKI SHA-256 pins for the serving certificate (32-byte digests).
    # Supply at least two pins (current + next/backup) to survive certificate rotation.
    [string[]]$CertificateSpkiPinsSha256Base64 = @(),
    # Require an authorized origin, SPKI pins, and a code-signing certificate.
    [switch]$RequireProductionTransport,
    # Thumbprint of a code-signing certificate ALREADY installed in the CurrentUser or
    # LocalMachine "My" store. This script never imports, exports, or generates certificates.
    [string]$CodeSigningCertificateThumbprint,
    # Optional RFC 3161 timestamp server for Authenticode (omit to sign without a timestamp).
    [string]$TimestampServer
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

# --- Production transport lock-in (H4): validate operator-supplied values, then compile them in. ---
$allowedOrigins = @($AllowedServerOrigins | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
foreach ($origin in $allowedOrigins) {
    $uri = $null
    if (-not [Uri]::TryCreate($origin, [UriKind]::Absolute, [ref]$uri) -or
        $uri.Scheme -ne "https" -or -not $uri.Host -or $uri.UserInfo -or
        $uri.AbsolutePath -ne "/" -or $uri.Query -or $uri.Fragment) {
        throw "Each allowed server origin must contain only an HTTPS scheme, host, and optional port."
    }
}

$pins = @($CertificateSpkiPinsSha256Base64 | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
foreach ($pin in $pins) {
    try {
        $decoded = [Convert]::FromBase64String($pin)
    }
    catch {
        throw "Each certificate SPKI pin must be a base64 SHA-256 digest (32 bytes)."
    }

    if ($decoded.Length -ne 32) {
        throw "Each certificate SPKI pin must decode to exactly 32 bytes."
    }
}

if ($RequireProductionTransport -and ($allowedOrigins.Count -eq 0 -or $pins.Count -eq 0 -or
    -not $CodeSigningCertificateThumbprint)) {
    throw "Production packaging requires AllowedServerOrigins, CertificateSpkiPinsSha256Base64, and CodeSigningCertificateThumbprint."
}

function Resolve-SignTool {
    $command = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $roots = @(${env:ProgramFiles(x86)}, $env:ProgramFiles) | Where-Object { $_ } |
        ForEach-Object { Join-Path $_ "Windows Kits\10\bin" } |
        Where-Object { Test-Path -LiteralPath $_ }

    $candidates = foreach ($root in $roots) {
        Get-ChildItem -LiteralPath $root -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
            Where-Object { $_.DirectoryName -like "*\x64*" }
    }

    $latest = $candidates | Sort-Object -Property FullName -Descending | Select-Object -First 1
    if (-not $latest) {
        throw "signtool.exe was not found. Install the Windows SDK to enable Authenticode signing."
    }

    return $latest.FullName
}

function Find-CodeSigningCertificate([string]$thumbprint) {
    $normalized = ($thumbprint -replace '\s', '').ToUpperInvariant()
    foreach ($store in @("Cert:\CurrentUser\My", "Cert:\LocalMachine\My")) {
        try {
            $cert = Get-ChildItem -Path $store -ErrorAction Stop |
                Where-Object { $_.Thumbprint -eq $normalized } | Select-Object -First 1
        }
        catch {
            continue
        }

        if ($cert) {
            return [pscustomobject]@{ Certificate = $cert; MachineStore = $store -eq "Cert:\LocalMachine\My" }
        }
    }

    return $null
}

$signing = $null
if ($CodeSigningCertificateThumbprint) {
    $signing = Find-CodeSigningCertificate $CodeSigningCertificateThumbprint
    if (-not $signing) {
        throw "The requested code-signing certificate was not found in the CurrentUser or LocalMachine certificate store. " +
              "Provision it beforehand; this script never installs certificates."
    }

    $signingCertificate = $signing.Certificate
    if (-not $signingCertificate.HasPrivateKey) {
        throw "The located certificate has no private key and cannot sign."
    }

    $now = Get-Date
    if ($signingCertificate.NotBefore -gt $now -or $signingCertificate.NotAfter -le $now) {
        throw "The located code-signing certificate is not currently valid."
    }

    $ekuOids = @($signingCertificate.EnhancedKeyUsageList | ForEach-Object { $_.Value })
    if ($ekuOids.Count -gt 0 -and $ekuOids -notcontains "1.3.6.1.5.5.7.3.3") {
        throw "The located certificate is not issued for code signing (EKU 1.3.6.1.5.5.7.3.3 missing)."
    }

    $signTool = Resolve-SignTool
    $signArgs = @("sign", "/fd", "SHA256", "/sha1", $signingCertificate.Thumbprint)
    if ($signing.MachineStore) {
        $signArgs += "/sm"
    }
    if ($TimestampServer) {
        $signArgs += @("/tr", $TimestampServer, "/td", "SHA256")
    }
}

$project = Join-Path $PSScriptRoot "src/Pencil2.App/Pencil2.App.csproj"
$publish = [System.IO.Path]::GetFullPath($OutputDirectory)
$publishArgs = @($project, "-p:PublishProfile=win-x64", "-o", $publish, "--nologo")
# Pipe is the list separator here: semicolons would be parsed as MSBuild property separators.
if ($allowedOrigins.Count -gt 0) {
    $publishArgs += "-p:Pencil2AllowedServerOrigins=" + ($allowedOrigins -join "|")
}

if ($pins.Count -gt 0) {
    $publishArgs += "-p:Pencil2CertificateSpkiPinsSha256Base64=" + ($pins -join "|")
}

dotnet publish @publishArgs
if ($LASTEXITCODE -ne 0) { throw "Application publication failed." }

if ($signing) {
    $appExe = Get-Item -LiteralPath (Join-Path $publish "Pencil2.App.exe")
    $appDll = Get-Item -LiteralPath (Join-Path $publish "Pencil2.App.dll")
    $binaries = @($appExe, $appDll)
    $binaries += @(Get-ChildItem -LiteralPath $publish -File -Filter "Pencil2.*.dll" |
        Where-Object { $_.Name -ne $appDll.Name })
    foreach ($binary in $binaries) {
        & $signTool @signArgs $binary.FullName
        if ($LASTEXITCODE -ne 0) { throw "Authenticode signing failed for $($binary.Name)." }

        $appSignature = Get-AuthenticodeSignature -LiteralPath $binary.FullName
        if ($appSignature.Status -ne "Valid" -or
            $appSignature.SignerCertificate.Thumbprint -ne $signingCertificate.Thumbprint) {
            throw "Authenticode verification failed after signing $($binary.Name)."
        }
    }
}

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
if ($allowedOrigins.Count -gt 0) {
    Write-Output "Production transport compiled in: authorized server origin(s) locked$(if ($pins.Count -gt 0) { ' with SPKI pinning' })."
}
else {
    Write-Output "WARNING: no authorized server origins were compiled in; the published build accepts any https server address (development/staging only)."
}

if ($CodeSigningCertificateThumbprint) {
    Write-Output "Authenticode signatures verified for the Pencil2 executable and assemblies."
}
else {
    Write-Output "WARNING: Pencil2.App.exe was not Authenticode-signed (supply -CodeSigningCertificateThumbprint with a preinstalled certificate for production)."
}
