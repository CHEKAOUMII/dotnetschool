[CmdletBinding()]
param(
    [ValidateSet('Publish','Build','Check','Rollback')]
    [string]$Mode = 'Publish',
    [string]$OutputDirectory = 'D:\NibrasPublish',
    [string]$ProjectRoot = 'D:\Projects\dotnetschool'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $ProjectRoot).Path
$deploy = Join-Path $root 'deploy\postgresql'
$out = (Resolve-Path -LiteralPath $OutputDirectory).Path
$utf8 = New-Object System.Text.UTF8Encoding($false)
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'

function Get-NibrasHash([string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($Path)
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
}

function New-NibrasPackage {
    $id = 'nibras-arm64-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
    $work = Join-Path $out ('.work-' + $id)
    $stage = Join-Path $work 'package'
    $file = Join-Path $out "$id.tar.gz"
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        foreach ($item in 'Server','Migrator') {
            $name = "Pencil2.$item"
            $project = Join-Path $root "dotnet\src\$name\$name.csproj"
            $dest = Join-Path $stage $item.ToLowerInvariant()
            Write-Host "Publishing $name for linux-arm64..."
            & dotnet publish $project -c Release -r linux-arm64 --self-contained false -p:UseAppHost=false -p:DebugType=None -p:DebugSymbols=false --artifacts-path "$work\build" -o $dest | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "$name publish failed." }
            foreach ($suffix in 'dll','deps.json','runtimeconfig.json') {
                if (!(Test-Path -LiteralPath "$dest\$name.$suffix" -PathType Leaf)) { throw "Incomplete $name publish." }
            }
            $deps = Get-Content -Raw -LiteralPath "$dest\$name.deps.json" | ConvertFrom-Json
            if ($deps.runtimeTarget.name -ne '.NETCoreApp,Version=v10.0/linux-arm64') { throw "Incorrect $name runtime." }
            foreach ($dev in 'appsettings.Development.json','web.config') {
                $path = Join-Path $dest $dev
                if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
            }
            foreach ($entry in Get-ChildItem -LiteralPath $dest -Force) {
                if ($entry.PSIsContainer -or $entry.Name -notmatch '^([\w.+-]+\.(dll|so)|Pencil2\.(Server|Migrator)\.(deps|runtimeconfig|staticwebassets\.endpoints)\.json|appsettings\.json)$') {
                    throw "Unexpected publish entry: $($entry.Name). Review before packaging."
                }
            }
        }
        $settings = Get-Content -LiteralPath "$stage\server\appsettings.json" -Raw | ConvertFrom-Json
        if ($settings.Database.Provider -ne 'PostgreSql' -or $settings.Database.Password) { throw 'Unsafe server database defaults.' }
        foreach ($key in $settings.Server.PSObject.Properties.Name) {
            if ($key -match 'Key|Password|Secret|Token$' -and $settings.Server.$key) { throw "Unexpected server secret: $key" }
        }
        foreach ($dll in 'Application','Domain','Infrastructure','Infrastructure.PostgreSql') {
            if ((Get-NibrasHash "$stage\server\Pencil2.$dll.dll") -ne (Get-NibrasHash "$stage\migrator\Pencil2.$dll.dll")) {
                throw "Shared assembly changed during build: $dll"
            }
        }
        Copy-Item -LiteralPath "$deploy\Dockerfile.server-runtime","$deploy\scripts\academic-integrity-preflight.sql" -Destination $stage
        $archive = Join-Path $work "$id.tar.gz"
        & $tar -czf $archive -C $stage server migrator Dockerfile.server-runtime academic-integrity-preflight.sql
        if ($LASTEXITCODE -ne 0) { throw 'Archive creation failed.' }
        $entries = & $tar -tzf $archive
        if ($LASTEXITCODE -ne 0 -or $entries -notcontains 'server/Pencil2.Server.dll' -or $entries -notcontains 'migrator/Pencil2.Migrator.dll') {
            throw 'Archive verification failed.'
        }
        $sha = Get-NibrasHash $archive
        [IO.File]::Move($archive, $file)
        [IO.File]::WriteAllText("$file.sha256", "$sha  $id.tar.gz" + [char]10, $utf8)
        Write-Host "LOCAL PACKAGE VERIFIED  $file" -ForegroundColor Green
        Write-Host "SHA256  $sha"
        return @{ File=$file; Name=$id; Sha=$sha }
    }
    finally {
        if ((Resolve-Path -LiteralPath $work).Path -eq (Join-Path $out ".work-$id") -and
            !((Get-Item -LiteralPath $work).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $work -Recurse -Force
        }
    }
}

function Get-NibrasConnection {
    # Reuse the workstation's configured host, recipient fingerprint and PuTTY key.
    # No workstation-specific values are stored in the repository or the archive.
    $upload = Get-Content -Raw -LiteralPath "$out\Upload-Nibras.ps1"
    $preflight = Get-Content -Raw -LiteralPath "$out\recovery-tools\preflight-server.sh"
    if ($upload -notmatch '(?m)^\$target\s*=\s*''ubuntu@([0-9.]+)''\s*$') { throw 'Cannot identify the existing upload target.' }
    $address = $Matches[1]
    if ([ipaddress]::Parse($address).ToString() -ne $address) { throw 'Invalid upload address.' }
    if ($preflight -notmatch '(?m)^expected = "([a-f0-9]{64})"\s*$') { throw 'Missing backup recipient fingerprint.' }
    $recipient = $Matches[1]
    $putty = 'HKCU:\Software\SimonTatham\PuTTY'
    if ((Get-Item -LiteralPath "$putty\SshHostKeys").GetValueNames() -notcontains "ssh-ed25519@22:$address") {
        throw 'Verify and save the host key in PuTTY before publishing.'
    }
    $keys = @(Get-ChildItem -LiteralPath "$putty\Sessions" | ForEach-Object {
        if ($_.GetValue('HostName') -in @($address,"ubuntu@$address") -and $_.GetValue('PortNumber') -eq 22) {
            $path = [string]$_.GetValue('PublicKeyFile')
            if ([IO.Path]::GetFileName($path) -eq 'ubuntu.ppk' -and (Test-Path -LiteralPath $path -PathType Leaf)) { $path }
        }
    } | Sort-Object -Unique)
    if ($keys.Count -ne 1) { throw 'Expected one matching PuTTY key.' }
    return @{ Target="ubuntu@$address"; Key=$keys[0]; Recipient=$recipient }
}

function Invoke-NibrasRemote([string[]]$CommandArguments) {
    foreach ($word in $CommandArguments) {
        if ($word -cnotmatch '^[A-Za-z0-9_.-]+$') { throw 'Invalid deployment argument.' }
    }
    $body = [IO.File]::ReadAllText("$PSScriptRoot\nibras_release.py").Replace([string][char]13,'')
    $scriptFile = [IO.Path]::GetTempFileName()
    try {
        $command = "set -eu" + [char]10 + "cd /opt/pencil2/production" + [char]10 +
            'if [ -O .env ] && [ -w . ]; then set -- python3 -I; else set -- sudo -n python3 -I; fi' + [char]10 +
            '"$@" - ' + ($CommandArguments -join ' ') + " $($connection.Recipient) <<'NIBRAS_PY'" + [char]10 +
            $body + [char]10 + 'NIBRAS_PY' + [char]10
        [IO.File]::WriteAllText($scriptFile,$command,$utf8)
        $lines = & $plink -batch -ssh -T -a -P 22 -i $connection.Key -m $scriptFile $connection.Target
        $remoteExit = $LASTEXITCODE
        $lines = @($lines)
        foreach ($line in $lines) {
            if ($line -cmatch '^NIBRAS_PENDING ([A-Za-z0-9_]+(?:,[A-Za-z0-9_]+)*)$') {
                $ids = $Matches[1] -replace ',', ', '
                if ($CommandArguments[0] -eq 'prepare') {
                    Write-NibrasStatus "PENDING MIGRATIONS - NO ACTIVATION $ids" ($CommandArguments[1].Split('.')[0])
                }
                throw "Pending migrations: $ids. Verify encrypted backup and rehearse restore, then upgrade the schema separately. No activation."
            }
        }
        if ($remoteExit -ne 0) { throw "Remote step '$($CommandArguments[0])' failed (exit $remoteExit). Check the messages above before retrying." }
        if ($lines.Count -ne 1 -or $lines[0] -cnotmatch '^NIBRAS_RESULT ([A-Za-z0-9_.-]+)$') { throw "Missing or invalid server confirmation for '$($CommandArguments[0])'. Verify release state before retrying." }
        return $Matches[1]
    }
    finally { Remove-Item -LiteralPath $scriptFile -Force }
}

function Write-NibrasStatus([string]$Status, [string]$Release = '') {
    try {
        $line = ('{0:u} {1} {2}' -f [DateTime]::UtcNow, $Status, $Release).TrimEnd()
        [IO.File]::AppendAllText((Join-Path $out 'Publish-Nibras.log'), $line + [Environment]::NewLine, $utf8)
    } catch { Write-Warning 'Could not save the local deployment status.' }
}

function Read-NibrasConfirmation([string]$Prompt) { Read-Host $Prompt }

function Invoke-NibrasPublication {
    Write-Host 'Production target: nibras.flashhub.net'
    if ($Mode -eq 'Rollback') {
        $ticket = Invoke-NibrasRemote @('review')
        if ($ticket -cnotmatch '^[0-9a-f]{64}$') { throw 'Unexpected rollback ticket.' }
        if ((Read-NibrasConfirmation 'Type ROLLBACK to restore the previous server image, Enter to cancel') -cne 'ROLLBACK') { Write-Host 'Cancelled.'; return }
        Write-NibrasStatus 'ROLLBACK REQUESTED'
        $result = Invoke-NibrasRemote @('rollback',$ticket)
    } else {
        $package = New-NibrasPackage
        Write-NibrasStatus 'BUILT' $package.Name
        if ((Read-NibrasConfirmation 'Type UPLOAD to upload this package, build the image and run preflight, Enter to stop') -cne 'UPLOAD') {
            Write-Host 'Local build only. No upload.'; return
        }
        Write-Host 'Check the local recovery key against the synthetic test message.'
        & $age --decrypt -i "$env:LOCALAPPDATA\Pencil2-Backup-Recovery\pencil2-backup-identity.age" "$out\recovery-tools\nibras-check.age" > $null
        if ($LASTEXITCODE -ne 0) { throw 'Recovery key check failed.' }
        Write-NibrasStatus 'UPLOAD REQUESTED' $package.Name
        $folder = Invoke-NibrasRemote @('allocate',$package.Name)
        if ($folder -cnotmatch ('^' + [regex]::Escape($package.Name) + '\.[A-Za-z0-9_-]{8}$')) { throw 'Unexpected release directory.' }
        $remote = "/opt/pencil2/production/releases/$folder/$($package.Name).tar.gz"
        Write-Host "Uploading to $remote"
        & $pscp -batch -sftp -P 22 -i $connection.Key $package.File "$($connection.Target):$remote"
        if ($LASTEXITCODE -ne 0) { throw 'Upload failed. No activation requested.' }
        Write-NibrasStatus 'TRANSFERRED, VERIFICATION PENDING' $package.Name
        $ticket = Invoke-NibrasRemote @('prepare',$folder,$package.Sha)
        if ($ticket -cnotmatch '^[0-9a-f]{64}$') { throw 'Unexpected release ticket.' }
        Write-NibrasStatus 'PREFLIGHT PASSED' $package.Name
        Write-Host 'Upload and preflight passed. Activation runs an encrypted backup and replaces only pencil2-server.' -ForegroundColor Green
        if ((Read-NibrasConfirmation "Type ACTIVATE to activate $($package.Name) within 30 minutes, Enter to leave it inactive") -cne 'ACTIVATE') {
            Write-Host 'No activation requested.'; return
        }
        Write-NibrasStatus 'ACTIVATION REQUESTED' $package.Name
        $result = Invoke-NibrasRemote @('activate',$ticket)
    }
    if ($result -ne 'healthy') { throw 'No confirmed healthy release. Inspect the server before retrying.' }
    if ($Mode -eq 'Rollback') { Write-NibrasStatus 'ROLLBACK HEALTHY' } else { Write-NibrasStatus 'ACTIVATION HEALTHY' $package.Name }
    Write-Host 'Server image, readiness and HTTPS verified.' -ForegroundColor Green
}

if ($MyInvocation.InvocationName -eq '.') { return }
if ($Mode -eq 'Build') {
    $package = New-NibrasPackage
    return
}

$age = "$out\recovery-tools\age\age.exe"
$connection = Get-NibrasConnection
$plink = Join-Path $env:ProgramFiles 'PuTTY\plink.exe'
$pscp = Join-Path $env:ProgramFiles 'PuTTY\pscp.exe'
foreach ($required in $plink,$pscp,"$PSScriptRoot\nibras_release.py","$out\recovery-tools\age\age.exe",
    "$out\recovery-tools\nibras-check.age","$env:LOCALAPPDATA\Pencil2-Backup-Recovery\pencil2-backup-identity.age") {
    if (!(Test-Path -LiteralPath $required -PathType Leaf)) { throw "Missing local dependency: $required" }
}
if ($Mode -eq 'Check') {
    Write-Host 'Local files and PuTTY configuration found. No SSH connection or key decryption attempted.' -ForegroundColor Green
    return
}
try {
    Invoke-NibrasPublication
} catch {
    Write-NibrasStatus 'STOPPED - SEE CONSOLE AND VERIFY RELEASE STATE'
    throw
}
