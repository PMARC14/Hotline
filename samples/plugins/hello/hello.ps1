# The smallest Hotline plugin: read one request line, write one line of JSON, exit.
$request = [Console]::In.ReadLine() | ConvertFrom-Json
if ($request.op -eq 'meters') {
    $answer = @{ meters = @(@{ label = 'Hello'; fraction = 0.5; detail = 'Half full, always' }) }
} else {
    $answer = @{ error = 'unsupported' }
}
[Console]::Out.WriteLine(($answer | ConvertTo-Json -Compress -Depth 4))
