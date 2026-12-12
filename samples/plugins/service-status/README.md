# Service status plugin

Shows one meter each for Claude, OpenAI and GitHub. It contacts public status APIs when Hotline opens the Usage limits
notice, with at least five minutes between reads. The sample is off when installed.

## Files

- `plugin.json` names the plugin, runs `status.ps1` in Windows PowerShell, declares `meters` and sets `refreshSeconds` to 300.
- `sites.json` lists the service name and its HTTPS Statuspage `api/v2/status.json` URL. Replace or add entries to check other sites.
- `status.ps1` reads `{"op":"meters","version":1}` on stdin and writes a single JSON line to stdout. For a degraded site it
  uses the first unresolved incident's name when available and a fraction for the severity (minor, major or critical).
  It uses the status description when there is no incident name. An unreachable site shows “Status unavailable”.

See the [plugin protocol](../README.md) for the manifest and answer fields.

## Test by hand

From this folder, run the following command. It contacts the configured sites.

```powershell
'{"op":"meters","version":1}' | powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File .\status.ps1
```

Check that the reply is one JSON line with a meter for each site. Healthy sites omit `fraction`. Re-run with
`{"op":"text","version":1}` to check that the script returns `{"error":"unsupported"}` without contacting a site.

In Hotline, choose **Settings › Plugins › Install samples**, then enable **Service status** after reviewing its command.
Add **Usage limits** in **Settings › Window › Button rows** and open its notice to see the three readings.
