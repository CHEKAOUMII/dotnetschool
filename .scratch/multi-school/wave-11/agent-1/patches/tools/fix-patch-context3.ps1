$ErrorActionPreference = 'Stop'
$p = Join-Path $PSScriptRoot 'patches/01b-gateway-unavailable.patch'
$lines = [System.Collections.Generic.List[string]]::new()
foreach ($x in (Get-Content -LiteralPath $p)) { $lines.Add($x) }
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match 'return MapActivation\(wire, expectedCode\);' -and $lines[$i].StartsWith(' ')) {
        if ($lines[$i + 1] -match 'catch \(Exception ex\)') {
            $lines.Insert($i + 1, '         }')
        }
        break
    }
}
$tmp = $p + '.fixed'
[System.IO.File]::WriteAllText($tmp, (($lines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
Move-Item -LiteralPath $tmp -Destination $p -Force
Write-Output '01b brace restored'
