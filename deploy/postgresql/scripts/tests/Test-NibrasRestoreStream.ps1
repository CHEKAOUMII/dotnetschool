# Offline Windows PowerShell test. The synthetic identity and archive are local to this test.
param([string]$AgeDirectory = 'D:\NibrasPublish\recovery-tools\age')
$ErrorActionPreference='Stop'
$priorLocal = $env:LOCALAPPDATA
$testRoot = Join-Path $env:TEMP ('Nibras stream ' + [guid]::NewGuid().ToString('N'))
$profile = Join-Path $testRoot 'Pencil2-Backup-Recovery'
New-Item -ItemType Directory -Path $profile | Out-Null
try {
    . (Join-Path $PSScriptRoot '..\Publish-Nibras.ps1') -Mode Check -OutputDirectory $testRoot -ProjectRoot $testRoot
    $env:LOCALAPPDATA = $testRoot
    $identity = Join-Path $profile 'pencil2-backup-identity.age'
    $age = Join-Path $AgeDirectory 'age.exe'
    $keygen = Join-Path $AgeDirectory 'age-keygen.exe'
    & $keygen -o $identity
    if ($LASTEXITCODE) { throw 'Synthetic key generation failed.' }
    $recipient = & $keygen -y $identity
    $source = Join-Path $testRoot 'synthetic.dump'
    $payload = New-Object byte[] 1048589
    (New-Object Random 17).NextBytes($payload)
    [Text.Encoding]::ASCII.GetBytes('PGDMP').CopyTo($payload,0)
    [IO.File]::WriteAllBytes($source, $payload)
    $hash = Get-NibrasHash $source
    $archive = Join-Path $testRoot 'sample.dump.age'
    & $age -o $archive -r $recipient $source
    if ($LASTEXITCODE) { throw 'Test encryption failed.' }
    $plink = Join-Path $testRoot 'Simulated tunnel.exe'
    # Match plink arguments. The fake tunnel never opens a network connection.
    Add-Type -OutputAssembly $plink -OutputType ConsoleApplication -TypeDefinition @'
using System;
using System.IO;
using System.Security.Cryptography;
public class SyntheticTunnel {
    public static int Main(string[] args) {
        var cmd = File.ReadAllText(args[Array.IndexOf(args, "-m")+1]);
        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"command.sh"),cmd);
        if (!cmd.Contains("rehearse ") || cmd.Contains("pencil2-backup-identity.age")) return 2;
        using (var hasher = SHA256.Create()) {
            var actual = BitConverter.ToString(hasher.ComputeHash(Console.OpenStandardInput())).Replace("-","").ToLowerInvariant();
            if (actual != args[args.Length-1]) return 3;
        }
        Console.WriteLine("NIBRAS_RESULT " + new string('d',64));
        return 0;
    }
}
'@
    $connection = @{ Target=$hash; Key='offline test'; Recipient=('a'*64) }
    $pscp = {
        Copy-Item -LiteralPath $script:archive -Destination $args[-1]
        $global:LASTEXITCODE = 0
    }
    $name = 'pencil2_school_20261215T200000Z.dump.age'
    $copy = Get-NibrasRehearsalBackup (('b'*64) + '.' + (Get-NibrasHash $archive) + '.' + $name)
    if ($copy.Ticket -cne ('b'*64)) { throw 'Incorrect restore ticket' }
    $rejected = $false
    try { $null = Get-NibrasRehearsalBackup (('b'*64) + '.' + ('0'*64) + '.' + $name) }
    catch { $rejected = $_.Exception.Message -like '*SHA256*' }
    if (!$rejected) { throw 'Unexpected checksum accepted' }
    $result = Invoke-NibrasRemote @('rehearse',$copy.Ticket) $copy.File
    if ($result -cne ('d'*64)) { throw 'Invalid proof.' }
    $bash = Join-Path $env:ProgramFiles 'Git\bin\bash.exe'
    if (Test-Path -LiteralPath $bash) {
        & $bash -n (Join-Path $testRoot 'command.sh')
        if ($LASTEXITCODE) { throw 'Shell syntax failed' }
    }
    $bytes=[IO.File]::ReadAllBytes($archive)
    $bytes[-1] = $bytes[-1] -bxor 1
    [IO.File]::WriteAllBytes($archive,$bytes)
    $rejected=$false
    try { $null=Invoke-NibrasRemote @('rehearse',('b'*64)) $archive }
    catch { $rejected=$true }
    if (!$rejected) { throw 'Altered archive accepted.' }
    Write-Host 'Authenticated binary transport and corrupt-archive refusal passed.'
} finally {
    $env:LOCALAPPDATA=$priorLocal
    $actual = (Resolve-Path -LiteralPath $testRoot).Path
    if ([IO.Path]::GetDirectoryName($actual) -eq (Resolve-Path -LiteralPath $env:TEMP).Path -and
        [IO.Path]::GetFileName($actual) -match '^Nibras stream [a-f0-9]{32}$' -and
        !((Get-Item -LiteralPath $actual).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
