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

function Get-NibrasRehearsalBackup([string]$Descriptor) {
    if ($Descriptor -cnotmatch '^([a-f0-9]{64})\.([a-f0-9]{64})\.(pencil2_[A-Za-z0-9_]+_\d{8}T\d{6}Z\.dump\.age)$') {
        throw 'Invalid encrypted backup confirmation.'
    }
    $restoreTicket = $Matches[1]
    $expected = $Matches[2]
    $archive = $Matches[3]
    $dest = Join-Path $env:LOCALAPPDATA ('Pencil2-Backup-Recovery\archives\verified-download-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    $file = Join-Path $dest $archive
    & $pscp -batch -sftp -P 22 -i $connection.Key ($connection.Target + ':/var/backups/pencil2/' + $archive) $file
    if ($LASTEXITCODE -ne 0 -or (Get-NibrasHash $file) -cne $expected) {
        throw 'Encrypted backup download or SHA256 verification failed. No upgrade.'
    }
    [IO.File]::WriteAllText("$file.sha256","$expected  $archive" + [char]10,$utf8)
    Write-Host "Encrypted backup verified and saved: $file"
    return @{ File=$file; Ticket=$restoreTicket }
}

function Invoke-NibrasRestoreStream([string]$ScriptFile, [string]$BackupFile) {
    # Windows PowerShell text pipelines corrupt binary pg_dump archives.
    $decrypt = New-Object System.Diagnostics.Process
    $tunnel = New-Object System.Diagnostics.Process
    $started = $false
    $connected = $false
    try {
        $identity = Join-Path $env:LOCALAPPDATA 'Pencil2-Backup-Recovery\pencil2-backup-identity.age'
        $decrypt.StartInfo.FileName = $age
        $decrypt.StartInfo.Arguments = '--decrypt -i "{0}" "{1}"' -f $identity,$BackupFile
        $decrypt.StartInfo.UseShellExecute = $false
        $decrypt.StartInfo.RedirectStandardOutput = $true
        $tunnel.StartInfo.FileName = $plink
        $tunnel.StartInfo.Arguments = '-batch -T -ssh -a -P 22 -i "{0}" -m "{1}" {2}' -f $connection.Key,$ScriptFile,$connection.Target
        $tunnel.StartInfo.UseShellExecute = $false
        $tunnel.StartInfo.RedirectStandardInput = $true
        $tunnel.StartInfo.RedirectStandardOutput = $true
        Write-Host 'Enter the recovery passphrase again at the local age prompt to verify the real backup.'
        $started = $decrypt.Start()
        $data = $decrypt.StandardOutput.BaseStream
        $header = [Text.Encoding]::ASCII.GetBytes('PGDMP')
        foreach ($byte in $header) {
            if ($data.ReadByte() -ne $byte) { throw 'Cannot open the PostgreSQL backup. No upgrade.' }
        }
        $connected = $tunnel.Start()
        $response = $tunnel.StandardOutput.ReadToEndAsync()
        $pipe = $tunnel.StandardInput.BaseStream
        try {
            $pipe.Write($header,0,$header.Length)
            $data.CopyTo($pipe)
            $decrypt.WaitForExit()
            if ($decrypt.ExitCode -ne 0) { throw 'Backup authentication failed. No upgrade.' }
        } finally {
            $pipe.Close()
        }
        if (!$tunnel.WaitForExit(1800000) -or $tunnel.ExitCode -ne 0) {
            throw 'Remote restore rehearsal failed. No upgrade.'
        }
        $reply = $response.GetAwaiter().GetResult().Trim()
        if ($reply -cnotmatch '^NIBRAS_RESULT ([a-f0-9]{64})$') { throw 'Missing rehearsal proof. No upgrade.' }
        return $Matches[1]
    } finally {
        if ($started -and !$decrypt.HasExited) { $decrypt.Kill() }
        if ($connected -and !$tunnel.HasExited) {
            $tunnel.StandardInput.BaseStream.Close()
            if (!$tunnel.WaitForExit(30000)) { $tunnel.Kill() }
        }
        $decrypt.Dispose()
        $tunnel.Dispose()
    }
}

function Invoke-NibrasRemote([string[]]$CommandArguments, [string]$BackupFile = '') {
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
        if ($CommandArguments[0] -eq 'rehearse') {
            # Pass the Python source as one shell argument so stdin stays binary, even under sudo.
            if (!$BackupFile) { throw 'Encrypted backup required.' }
            $command = "set -eu" + [char]10 + "cd /opt/pencil2/production" + [char]10 +
                'if [ -O .env ] && [ -w . ]; then set -- python3 -I; else set -- sudo -n python3 -I; fi' + [char]10 +
                'exec "$@" -c "$(cat <<''NIBRAS_PY''' + [char]10 + $body + [char]10 + 'NIBRAS_PY' + [char]10 +
                ')" ' + ($CommandArguments -join ' ') + " $($connection.Recipient)" + [char]10
            [IO.File]::WriteAllText($scriptFile,$command,$utf8)
            return Invoke-NibrasRestoreStream $scriptFile $BackupFile
        }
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
        if ($ticket -cmatch '^pending\.([0-9a-f]{64})\.([A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)*)$') {
            $snapshotTicket = $Matches[1]
            $ids = $Matches[2].Replace('.',', ')
            Write-NibrasStatus "UPGRADE AVAILABLE $ids" $package.Name
            Write-Host "Pending school migrations: $ids" -ForegroundColor Yellow
            Write-Host 'Rehearsal runs an encrypted backup, downloads it here and streams it over SSH to an isolated database.'
            Write-Host 'Use an authorized workstation in Morocco. The live school database will not be upgraded yet.'
            if ((Read-NibrasConfirmation 'Type REHEARSE to test the upgrade, Enter to stop') -cne 'REHEARSE') {
                Write-NibrasStatus 'REHEARSAL DECLINED' $package.Name
                Write-Host 'No upgrade or activation requested.'; return
            }
            $copy = Get-NibrasRehearsalBackup (Invoke-NibrasRemote @('snapshot',$snapshotTicket))
            Write-NibrasStatus 'ENCRYPTED BACKUP VERIFIED' $package.Name
            $upgradeTicket = Invoke-NibrasRemote @('rehearse',$copy.Ticket) $copy.File
            if ($upgradeTicket -cnotmatch '^[0-9a-f]{64}$') { throw 'Unexpected rehearsal ticket.' }
            Write-NibrasStatus 'RESTORE AND UPGRADE REHEARSAL PASSED' $package.Name
            Write-Host 'Restore and upgrade rehearsal passed. Close the office clients now.' -ForegroundColor Green
            Write-Host "UPGRADE will stop the server briefly, back up again, apply $ids and activate $($package.Name)." -ForegroundColor Yellow
            Write-Host 'An image rollback cannot undo a database upgrade. Do not close this window once confirmed.'
            if ((Read-NibrasConfirmation 'Type UPGRADE within 30 minutes to upgrade AND activate, Enter to stop') -cne 'UPGRADE') {
                Write-NibrasStatus 'UPGRADE DECLINED' $package.Name
                Write-Host 'No upgrade or activation requested.'; return
            }
            Write-NibrasStatus "UPGRADE AND ACTIVATION REQUESTED $ids" $package.Name
            $result = Invoke-NibrasRemote @('upgrade',$upgradeTicket)
            if ($result -cne 'healthy') { throw 'Upgrade outcome unknown. Verify database and service before retrying.' }
            Write-NibrasStatus "UPGRADE VERIFIED $ids" $package.Name
            Write-NibrasStatus 'ACTIVATION HEALTHY' $package.Name
            Write-Host 'School database upgraded. Server image, readiness and HTTPS verified.' -ForegroundColor Green
            return
        }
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
