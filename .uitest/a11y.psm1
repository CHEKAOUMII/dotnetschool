# UIA helper toolkit for testing the Pencil2 WPF app (no Win32 interop).
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

$script:APP_PID = (Get-Process -Name "Pencil2.App" -ErrorAction SilentlyContinue | Select-Object -First 1).Id

function Find-AppWindow {
    param([string]$TitlePart = "")
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $script:APP_PID)
    $wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
    foreach ($w in $wins) {
        if ($TitlePart -eq "" -or $w.Current.Name -like "*$TitlePart*") { return $w }
    }
    if ($wins.Count -gt 0) { return $wins[0] }
    return $null
}

function Find-El {
    param(
        [System.Windows.Automation.AutomationElement]$Parent,
        [string]$Id = "",
        [string]$Name = "",
        [string]$Type = ""
    )
    if (-not $Parent) { throw "no parent" }
    $all = $Parent.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $out = @()
    foreach ($e in $all) {
        $c = $e.Current
        $okId = ($Id -eq "") -or ($c.AutomationId -eq $Id)
        $okName = ($Name -eq "") -or ($c.Name -eq $Name) -or ($Name.EndsWith("*") -and $c.Name -like $Name)
        $okType = $Type -eq "" -or $c.LocalizedControlType -eq $Type
        if ($okId -and $okName -and $okType) { $out += $e }
    }
    return ,$out
}

function Invoke-Button {
    param([System.Windows.Automation.AutomationElement]$El)
    $pat = $null
    if ($El.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pat)) { $pat.Invoke(); return $true }
    if ($El.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pat)) { $pat.Toggle(); return $true }
    if ($El.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pat)) { $pat.Select(); return $true }
    if ($El.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$pat)) {
        if ($pat.ExpandCollapseState -eq "Collapsed") { $pat.Expand() } else { $pat.Collapse() }
        return $true
    }
    throw "no invoke pattern on '$($El.Current.Name)' ($($El.Current.ControlType.ProgrammaticName))"
}

function Set-Text {
    param([System.Windows.Automation.AutomationElement]$El, [string]$Value)
    $pat = $null
    if ($El.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pat)) { $pat.SetValue($Value); return $true }
    throw "no value pattern on '$($El.Current.Name)' ($($El.Current.ControlType.ProgrammaticName))"
}

function Get-Tree {
    param([System.Windows.Automation.AutomationElement]$Root, [int]$MaxDepth = 30)
    $sb = New-Object System.Text.StringBuilder
    function Walk($el, $depth) {
        if ($depth -gt $MaxDepth) { return }
        $c = $el.Current
        $v = ""
        $p = $null
        if ($el.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$p)) { $v = $p.Current.Value }
        if (-not $v) {
            $sp = $null
            if ($el.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern, [ref]$sp)) { $v = [string]$sp.Current.Value }
        }
        $line = ("  " * $depth) + "[" + $c.ControlType.LocalizedControlType + "] id='" + $c.AutomationId + "' name='" + $c.Name + "'" + $(if ($v) { " val='" + $v + "'" })
        [void]$sb.AppendLine($line)
        $kids = $el.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($k in $kids) { Walk $k ($depth + 1) }
    }
    Walk $Root 0
    return $sb.ToString()
}

function Get-Screenshot {
    param([System.Windows.Automation.AutomationElement]$El, [string]$Path)
    $r = $El.Current.BoundingRectangle
    if ($r.Width -le 0) { throw "empty rect" }
    $x = [int][Math]::Floor($r.X); $y = [int][Math]::Floor($r.Y)
    $w = [int][Math]::Ceiling($r.Width); $h = [int][Math]::Ceiling($r.Height)
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($x, $y, 0, 0, $bmp.Size)
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Output "saved $Path ($w x $h) at ($x,$y)"
}

Export-ModuleMember -Function Find-AppWindow, Find-El, Invoke-Button, Set-Text, Get-Tree, Get-Screenshot
