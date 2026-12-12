# The smallest Hotline plugin: read one request line, write one line of JSON, exit.
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$request = [Console]::In.ReadLine() | ConvertFrom-Json
if ($request.version -ne 1) {
    $answer = @{ error = 'unsupported version' }
} elseif ($request.op -eq 'meters') {
    $answer = @{ meters = @(@{ label = 'Hello'; fraction = 0.5; detail = 'Half full, always' }) }
} elseif ($request.op -eq 'text') {
    $answer = @{ title = 'Hello'; text = "Hello from a Hotline plugin.`nThis is the second line." }
} else {
    $answer = @{ error = 'unsupported' }
}
[Console]::Out.WriteLine(($answer | ConvertTo-Json -Compress -Depth 4))
