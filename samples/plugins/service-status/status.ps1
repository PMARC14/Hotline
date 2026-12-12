# Read one request and return one compact JSON line on stdout.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Read-StatusPage($uri) {
    $response = $client.GetAsync([uri]$uri).GetAwaiter().GetResult()
    try {
        [void]$response.EnsureSuccessStatusCode()
        $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    } finally { $response.Dispose() }
}

function Read-Detail($value, $fallback) {
    if ($value -isnot [string] -or [string]::IsNullOrWhiteSpace($value)) { return $fallback }
    if ($value.Length -le 160) { return $value }
    $length = if ([char]::IsHighSurrogate($value[159])) { 159 } else { 160 }
    $value.Substring(0, $length)
}

try {
    $request = [Console]::In.ReadLine() | ConvertFrom-Json
    if ($request.version -ne 1 -or $request.op -ne 'meters') {
        $answer = @{ error = 'unsupported' }
    } else {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Add-Type -AssemblyName System.Net.Http
        $handler = [Net.Http.HttpClientHandler]::new()
        $handler.AllowAutoRedirect = $false
        $client = New-Object System.Net.Http.HttpClient -ArgumentList $handler
        $client.Timeout = [TimeSpan]::FromSeconds(2)
        $client.MaxResponseContentBufferSize = 256KB
        $sites = Get-Content (Join-Path $PSScriptRoot 'sites.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $severity = @{ minor = 0.33; major = 0.67; critical = 1.0 }
        $meters = foreach ($site in ($sites | Select-Object -First 16)) {
            $meter = @{ label = $site.name; detail = 'Status unavailable' }
            try {
                $status = (Read-StatusPage $site.statusUrl).status
                $meter.detail = Read-Detail ($status.description) $meter.detail
                if ($status.indicator -is [string] -and $severity.ContainsKey($status.indicator)) {
                    $meter.fraction = $severity[$status.indicator]
                    try {
                        $incidentsUrl = $site.statusUrl -replace '/status\.json$', '/incidents/unresolved.json'
                        $incident = (Read-StatusPage $incidentsUrl).incidents | Select-Object -First 1
                        $meter.detail = Read-Detail ($incident.name) $meter.detail
                    } catch { } # Keep the status description if the incident feed is unavailable.
                }
            } catch { } # One site can fail while the others still report their status.
            $meter
        }
        $answer = @{ meters = @($meters) }
    }
} catch {
    $answer = @{ error = 'could not read the request or sites.json' }
} finally {
    if ($client) { $client.Dispose() }
}
[Console]::Out.WriteLine(($answer | ConvertTo-Json -Compress -Depth 4))
