param([string]$Out = "shot.png", [string]$TitlePart = "")
Import-Module "$PSScriptRoot\a11y.psm1"
$w = Find-AppWindow -TitlePart $TitlePart
if (-not $w) { Write-Output "NOWINDOW"; exit 1 }
Write-Output ("WINDOW: " + $w.Current.Name + " rect=" + $w.Current.BoundingRectangle.ToString())
Get-Screenshot -El $w -Path $Out
