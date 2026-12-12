# Read one request and return one compact JSON line on stdout.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Read-StatusPage($uri) {
    Invoke-RestMethod -Uri $uri -TimeoutSec 2 -MaximumRedirection 0
}

try {
    $request = [Console]::In.ReadLine() | ConvertFrom-Json
    if ($request.version -ne 1 -or $request.op -ne 'meters') {
        $answer = @{ error = 'unsupported' }
    } else {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $sites = Get-Content (Join-Path $PSScriptRoot 'sites.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $severity = @{ minor = 0.33; major = 0.67; critical = 1.0 }
        $meters = foreach ($site in $sites) {
            $meter = @{ label = $site.name; detail = 'Status unavailable' }
            try {
                $status = (Read-StatusPage $site.statusUrl).status
                if ($status.description) { $meter.detail = $status.description }
                if ($status.indicator -and $severity.ContainsKey($status.indicator)) {
                    $meter.fraction = $severity[$status.indicator]
                    try {
                        $incidentsUrl = $site.statusUrl -replace '/status\.json$', '/incidents/unresolved.json'
                        $incident = (Read-StatusPage $incidentsUrl).incidents | Select-Object -First 1
                        if ($incident.name) { $meter.detail = $incident.name }
                    } catch { } # Keep the status description if the incident feed is unavailable.
                }
            } catch { } # One site can fail while the others still report their status.
            $meter
        }
        $answer = @{ meters = @($meters) }
    }
} catch {
    $answer = @{ error = 'could not read the request or sites.json' }
}
[Console]::Out.WriteLine(($answer | ConvertTo-Json -Compress -Depth 4))
