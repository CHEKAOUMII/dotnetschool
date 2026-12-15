$ErrorActionPreference = 'Stop'
function Save-Lines($path, $lines) {
    $tmp = $path + '.fixed'
    [System.IO.File]::WriteAllText($tmp, (($lines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $tmp -Destination $path -Force
}

# --- 01b: first hunk context must be the actual lines 27-28 of the gateway file ---
$p = Join-Path $PSScriptRoot 'patches/01b-gateway-unavailable.patch'
$lines = [System.Collections.Generic.List[string]]::new()
foreach ($l in (Get-Content -LiteralPath $p)) { $lines.Add($l) }
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match 'InvitationActivationRequest \{ invitationToken') {
        $lines[$i] = ' //              rejection. Token and password are never echoed.'
        if ($i + 1 -lt $lines.Count -and $lines[$i + 1] -match 'userName, fullName') {
            $lines.RemoveAt($i + 1)
        }
        break
    }
}
Save-Lines $p $lines
Write-Output '01b context fixed'

# --- 03 LoginWindow.xaml: SchoolCodeBox spans two lines in the real file ---
$p3 = Join-Path $PSScriptRoot 'patches/03-login-window-ux.patch'
$lines = [System.Collections.Generic.List[string]]::new()
foreach ($l in (Get-Content -LiteralPath $p3)) { $lines.Add($l) }
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match 'FlowDirection="LeftToRight" Margin="0,0,0,12" AutomationProperties\.Name') {
        $indent = ' ' * 18
        $lines[$i] = ' ' + $indent + 'FlowDirection="LeftToRight"'
        $lines.Insert($i + 1, ' ' + $indent + 'Margin="0,0,0,12" AutomationProperties.Name="رمز المؤسسة" />')
        break
    }
}
# --- 03 LoginViewModel.cs: </summary> is on the same line as the text ---
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match 'Hidden means byte-identical login\.' -and $lines[$i] -notmatch '</summary>') {
        $lines[$i] = $lines[$i] + '</summary>'
        if ($i + 1 -lt $lines.Count -and $lines[$i + 1].Trim() -eq '/// </summary>') {
            $lines.RemoveAt($i + 1)
        }
        break
    }
}
Save-Lines $p3 $lines
Write-Output '03 context fixed'
