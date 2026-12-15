$ErrorActionPreference = 'Stop'
$p = Join-Path $PSScriptRoot 'patches/01b-gateway-unavailable.patch'
$lines = [System.Collections.Generic.List[string]]::new()
foreach ($x in (Get-Content -LiteralPath $p)) { $lines.Add($x) }
# trailing context after the SendActivate return change
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match '503 handled above') {
        if ($i + 1 -ge $lines.Count -or $lines[$i + 1].StartsWith('@@ ')) {
            $lines.Insert($i + 1, '         }')
        }
        break
    }
}
# trailing context at end of the SendAsync hunk (last lines of file)
while ($lines.Count -gt 0 -and $lines[$lines.Count - 1] -eq '') { $lines.RemoveAt($lines.Count - 1) }
if ($lines[$lines.Count - 1] -match 'return null;') {
    $lines.Add('         }')
}
$tmp = $p + '.fixed'
[System.IO.File]::WriteAllText($tmp, (($lines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
Move-Item -LiteralPath $tmp -Destination $p -Force
Write-Output '01b trailing context added'
