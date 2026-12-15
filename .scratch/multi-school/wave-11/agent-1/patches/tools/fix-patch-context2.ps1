$ErrorActionPreference = 'Stop'
function Save-Lines($path, $lines) {
    $tmp = $path + '.fixed'
    [System.IO.File]::WriteAllText($tmp, (($lines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $tmp -Destination $path -Force
}
function Load-Lines($path) {
    $l = [System.Collections.Generic.List[string]]::new()
    foreach ($x in (Get-Content -LiteralPath $path)) { $l.Add($x) }
    return ,$l
}

# 01b activate-catch hunk: real context is the MapActivation return in ActivateAsync.
$p = Join-Path $PSScriptRoot 'patches/01b-gateway-unavailable.patch'
$lines = Load-Lines $p
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match 'return new FirstSetupActivationResult\(' -and $lines[$i].StartsWith(' ')) {
        $lines[$i] = '             return MapActivation(wire, expectedCode);'
        # following context lines until the catch: Activated, / wire.TenantId, / expectedCode); / }
        $j = $i + 1
        while ($j -lt $lines.Count -and $lines[$j] -notmatch 'catch \(Exception ex\) when \(IsUniformTransportFailure') {
            $lines.RemoveAt($j)
        }
        break
    }
}
Save-Lines $p $lines
Write-Output '01b activate context fixed'

# 03 LoginWindow: continuation indent in the real file is 17 spaces of content.
$p3 = Join-Path $PSScriptRoot 'patches/03-login-window-ux.patch'
$lines = Load-Lines $p3
$indent = ' ' * 17
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match 'FlowDirection="LeftToRight"$') {
        $lines[$i] = ' ' + $indent + 'FlowDirection="LeftToRight"'
        if ($i + 1 -lt $lines.Count -and $lines[$i + 1] -match 'Margin="0,0,0,12" AutomationProperties\.Name') {
            $lines[$i + 1] = ' ' + $indent + 'Margin="0,0,0,12" AutomationProperties.Name="رمز المؤسسة" />'
        }
        break
    }
}
Save-Lines $p3 $lines
Write-Output '03 indent fixed'
