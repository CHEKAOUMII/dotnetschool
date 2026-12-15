# Run from an office workstation or an independent monitor. This never changes the active server.
[CmdletBinding()]
param(
    [uri]$Origin = 'https://nibras.flashhub.net/',
    [ValidateRange(1, 30)][int]$TimeoutSeconds = 6
)

if (-not $Origin -or -not $Origin.IsAbsoluteUri -or $Origin.Scheme -ne 'https' -or
    $Origin.UserInfo -or $Origin.Query -or $Origin.Fragment -or $Origin.AbsolutePath -ne '/') {
    throw 'Expected an HTTPS origin without credentials, path, query or fragment.'
}

function Get-NibrasProbeResult {
    param([string]$Path)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $status = $null
    $ok = $false
    try {
        $response = Invoke-WebRequest -Uri ([uri]::new($Origin, $Path)) -Method Get -UseBasicParsing `
            -TimeoutSec $TimeoutSeconds -MaximumRedirection 0 -ErrorAction Stop -Headers @{ 'Cache-Control' = 'no-cache' }
        $status = [int]$response.StatusCode
        if ($status -eq 200) {
            $body = ConvertFrom-Json -InputObject $response.Content -ErrorAction Stop
            $ok = $body.status -is [string] -and $body.status -ceq 'ok'
        }
    }
    catch {
        # Do not echo exception text or the response body. A gateway can return an HTML error page.
        if ($null -ne $_.Exception.Response) {
            $status = [int]$_.Exception.Response.StatusCode
        }
    }

    [pscustomobject]@{ ok = $ok; http = $status; milliseconds = $timer.ElapsedMilliseconds }
}

$live = Get-NibrasProbeResult '/healthz'
$ready = Get-NibrasProbeResult '/readyz'
if ($live.ok -and $ready.ok) { $result = 'ready'; $code = 0 }
elseif ($live.ok) { $result = 'readiness_failed'; $code = 1 }
elseif ($ready.ok) { $result = 'inconsistent'; $code = 2 }
else { $result = 'unavailable_from_here'; $code = 3 }

[pscustomobject]@{
    checkedUtc = [DateTime]::UtcNow.ToString('o')
    origin = $Origin.AbsoluteUri
    result = $result
    healthz = $live
    readyz = $ready
} | ConvertTo-Json -Depth 3 -Compress
exit $code
