# Wave-11 agent-1 helper: recompute @@ hunk counts in draft .patch files.
# Empty context lines (git wants one leading space) are normalized.
# Only touches .patch files under this agent folder.
$ErrorActionPreference = 'Stop'
$patchFiles = Get-ChildItem -Path $PSScriptRoot -Recurse -Filter '*.patch'
foreach ($file in $patchFiles) {
    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($l in (Get-Content -LiteralPath $file.FullName)) { $lines.Add($l) }
    $out = [System.Collections.Generic.List[string]]::new()
    $i = 0
    while ($i -lt $lines.Count) {
        if ($lines[$i] -match '^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@(.*)$') {
            $oldStart = $Matches[1]; $newStart = $Matches[3]; $rest = $Matches[5]
            $oldCount = 0; $newCount = 0
            $j = $i + 1
            $hunk = [System.Collections.Generic.List[string]]::new()
            while ($j -lt $lines.Count -and $lines[$j] -notmatch '^@@ ' -and $lines[$j] -notmatch '^diff --git ') {
                $line = $lines[$j]
                if ($line -eq '') { $line = ' ' }
                if ($line.StartsWith('-') -and -not $line.StartsWith('---')) { $oldCount++ }
                elseif ($line.StartsWith('+') -and -not $line.StartsWith('+++')) { $newCount++ }
                elseif ($line.StartsWith(' ')) { $oldCount++; $newCount++ }
                elseif ($line.StartsWith('\')) { }
                else { break }
                $hunk.Add($line)
                $j++
            }
            $out.Add("@@ -$oldStart,$oldCount +$newStart,$newCount @@$rest")
            foreach ($h in $hunk) { $out.Add($h) }
            $i = $j
        } else {
            $out.Add($lines[$i])
            $i++
        }
    }
    $tmp = $file.FullName + '.fixed'
    [System.IO.File]::WriteAllText($tmp, (($out -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $tmp -Destination $file.FullName -Force
    Write-Output ("fixed counts: " + $file.Name)
}
