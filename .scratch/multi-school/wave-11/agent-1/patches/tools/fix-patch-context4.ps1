$ErrorActionPreference = 'Stop'
$p = Join-Path $PSScriptRoot 'patches/01b-gateway-unavailable.patch'
$lines = [System.Collections.Generic.List[string]]::new()
foreach ($x in (Get-Content -LiteralPath $p)) { $lines.Add($x) }
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match '401/400/503 all collapse' -and $lines[$i].StartsWith('-')) {
        $lines[$i] = '-            return null; // 401/400/503 all collapse to the uniform rejection; the body is never surfaced.'
        if ($i + 1 -lt $lines.Count -and $lines[$i + 1] -match '401/400 collapse') {
            $lines[$i + 1] = '+            return null; // 401/400 collapse to the uniform rejection; 503 handled above as unavailable.'
        }
        break
    }
}
$tmp = $p + '.fixed'
[System.IO.File]::WriteAllText($tmp, (($lines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
Move-Item -LiteralPath $tmp -Destination $p -Force
Write-Output '01b return-comment context fixed'
