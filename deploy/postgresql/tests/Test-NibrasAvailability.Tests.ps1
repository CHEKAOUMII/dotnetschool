# Offline contract checks. The script under test resolves Invoke-WebRequest in this scope.
$ErrorActionPreference = 'Stop'
$probe = Join-Path $PSScriptRoot '../Test-NibrasAvailability.ps1'
function Invoke-WebRequest {
    param([uri]$Uri, $Method, [switch]$UseBasicParsing, $TimeoutSec, $MaximumRedirection, $ErrorAction, $Headers)
    $calls.Add($Uri.AbsoluteUri)
    if ($Method -ne 'Get' -or $MaximumRedirection -ne 0 -or $TimeoutSec -ne 3) {
        $calls.Add('unexpected arguments')
    }
    $value = $answers[$Uri.AbsolutePath]
    if ($value -eq 'offline') { throw 'synthetic network error' }
    if ($value -eq '503') {
        $problem = [System.Exception]::new('synthetic 503')
        Add-Member -InputObject $problem -NotePropertyName Response -NotePropertyValue @{StatusCode = 503}
        throw $problem
    }
    [pscustomobject]@{ StatusCode = 200; Content = $value }
}

$success = '{"status":"ok","provider":"","configVersion":0}'
foreach ($case in @(
    @($success, $success, 0, 'ready'),
    @($success, '503', 1, 'readiness_failed'),
    @($success, '{"status":"unavailable"}', 1, 'readiness_failed'),
    @($success, '<html>unexpected gateway page</html>', 1, 'readiness_failed'),
    @('offline', $success, 2, 'inconsistent'),
    @('offline', 'offline', 3, 'unavailable_from_here')
)) {
    $calls = [Collections.Generic.List[string]]::new()
    $answers = @{ '/healthz' = $case[0]; '/readyz' = $case[1] }
    $output = & $probe -Origin 'https://office.invalid' -TimeoutSeconds 3
    $actualCode = $LASTEXITCODE
    $data = $output | ConvertFrom-Json
    if ($actualCode -ne $case[2] -or $data.result -ne $case[3] -or
        ($case[1] -eq '503' -and $data.readyz.http -ne 503) -or
        ($calls -join ',') -ne 'https://office.invalid/healthz,https://office.invalid/readyz' -or
        $output -match 'synthetic|gateway page') { throw "Unexpected probe result: $output" }
}
foreach ($invalid in 'http://office.invalid', 'https://office.invalid/path', 'https://user@office.invalid', 'https://office.invalid/?q=1') {
    $calls.Clear()
    $rejected = $false
    try { & $probe -Origin $invalid } catch { $rejected = $true }
    if (-not $rejected -or $calls.Count) { throw 'Unsafe origin was not rejected before probing.' }
}
'PASS: 6 availability scenarios and 4 invalid origins (offline).'
