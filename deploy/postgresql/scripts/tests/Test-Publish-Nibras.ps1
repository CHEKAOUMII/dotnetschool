# Offline Windows PowerShell smoke tests of confirmation, upload and rollback paths.
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot '..\Publish-Nibras.ps1'
. $path -Mode Check -OutputDirectory $env:TEMP -ProjectRoot $env:TEMP
$connection = @{ Target='offline.invalid'; Key='none'; Recipient=('0' * 64) }
$name = 'nibras-arm64-20261212-120000-01234567'
$folderName = "$name.01234567"
$ticketId = 'a' * 64
$script:calls = New-Object 'System.Collections.Generic.List[string]'
$age = { $script:calls.Add('key'); $global:LASTEXITCODE = [int]($fail -eq 'key') }
$pscp = {
    if ($args[-1] -cne "offline.invalid:/opt/pencil2/production/releases/$folderName/$name.tar.gz") { throw 'Incorrect upload destination' }
    $script:calls.Add('copy')
    $global:LASTEXITCODE = [int]($fail -eq 'copy')
}
$plink = {
    $command = [IO.File]::ReadAllText($args[-2])
    $header = $command.Split([char]10)[3]
    $action = $header.Split(' ')[2]
    $script:calls.Add($action)
    $global:LASTEXITCODE = [int]($fail -eq $action)
    if ($action -eq 'allocate') { "NIBRAS_RESULT $folderName" }
    elseif ($action -in 'prepare','review') {
        if ($fail -in 'pending','pending-zero') {
            $global:LASTEXITCODE = [int]($fail -eq 'pending')
            'NIBRAS_PENDING 0008_SchoolIdentity,0009_TenantAuthSessions,0010_TemporaryPasswordExpiry'
            return
        }
        if ($fail -eq 'extra') { 'unexpected output' }
        if ($fail -eq 'malformed') { 'NIBRAS_RESULT unknown' } else { "NIBRAS_RESULT $ticketId" }
    }
    elseif ($action -in 'rollback','activate' -and $header.Contains(" $ticketId ")) { 'NIBRAS_RESULT healthy' }
    else { throw 'Bad command' }
}
function New-NibrasPackage {
    $script:calls.Add('build')
    return @{ Name=$name; File='dummy'; Sha=('1' * 64) }
}
function Write-NibrasStatus([string]$Status, [string]$Release) {
    if ($Status -notlike 'ROLLBACK*' -and $Release -cne $name) { throw 'Incorrect release log' }
}
function Read-NibrasConfirmation { return $answers.Dequeue() }
function Test-NibrasFlow([string]$Mode, [string]$InputText, [string]$Expected, [string]$fail = '') {
    $script:calls.Clear()
    $answers = New-Object System.Collections.Queue
    foreach ($answer in $InputText.Split(',')) { $answers.Enqueue($answer) }
    $caught = $false
    try { Invoke-NibrasPublication 6>$null }
    catch {
        if (!$fail) { throw }
        if ($fail -like 'pending*' -and $_.Exception.Message -notlike 'Pending migrations: 0008_SchoolIdentity, 0009_TenantAuthSessions, 0010_TemporaryPasswordExpiry.*No activation.') { throw }
        $caught = $true
    }
    if ($caught -ne [bool]$fail -or ($script:calls -join ',') -cne $Expected) {
        throw "Unexpected flow: $($script:calls -join ',') for $InputText ($fail)"
    }
}
Test-NibrasFlow Publish '' 'build'
Test-NibrasFlow Publish 'UPLOAD,' 'build,key,allocate,copy,prepare'
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key,allocate,copy,prepare,activate'
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key' key
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key,allocate,copy' copy
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key,allocate,copy,prepare' prepare
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key,allocate,copy,prepare' malformed
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key,allocate,copy,prepare' pending
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key,allocate,copy,prepare' pending-zero
Test-NibrasFlow Publish 'UPLOAD,ACTIVATE' 'build,key,allocate,copy,prepare' extra
Test-NibrasFlow Rollback '' 'review'
Test-NibrasFlow Rollback 'ROLLBACK' 'review,rollback'
Write-Host '12 offline publication checks passed.'
