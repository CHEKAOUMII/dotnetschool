$ErrorActionPreference = 'Stop'
$p = Join-Path $PSScriptRoot 'patches/01b-gateway-unavailable.patch'
$lines = [System.Collections.Generic.List[string]]::new()
foreach ($x in (Get-Content -LiteralPath $p)) { $lines.Add($x) }
$minus = -1
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i].StartsWith('-') -and $lines[$i] -match '401/400/503') { $minus = $i; break }
}
if ($minus -lt 0) { throw 'minus line not found' }
$header = $minus
while ($header -ge 0 -and -not $lines[$header].StartsWith('@@ ')) { $header-- }
if ($header -lt 0) { throw 'hunk header not found' }
$lines.Insert($header + 1, '         // Mirror of the body OperationId per pilot convention; the body id is authoritative.')
$lines.Insert($header + 2, '         message.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OperationId, operationId);')
$lines.Insert($header + 3, ' ')
$tmp = $p + '.fixed'
[System.IO.File]::WriteAllText($tmp, (($lines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
Move-Item -LiteralPath $tmp -Destination $p -Force
Write-Output '01b anchored'
