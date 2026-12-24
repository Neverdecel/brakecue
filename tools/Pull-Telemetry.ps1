<#
.SYNOPSIS
    Downloads uploaded telemetry and unpacks every session into a recording folder.

.DESCRIPTION
    Each bundle becomes <OutDir>\<install>\<object name>\ with zones.csv, samples.csv, flags.csv
    (when the driver flagged zones) and meta.json: the same layout the plugin records, so
    BrakeCue.Replay runs on it directly. Bundles already unpacked are skipped.

.EXAMPLE
    $env:BRAKECUE_TELEMETRY_URL = 'https://<your worker>.workers.dev'
    $env:BRAKECUE_ADMIN_TOKEN = '...'
    powershell -File tools\Pull-Telemetry.ps1 -OutDir D:\brakecue-telemetry
    dotnet run --project tools\BrakeCue.Replay -- "D:\brakecue-telemetry\<install>\<session>"
#>
[CmdletBinding()]
param(
    [string]$Endpoint = $env:BRAKECUE_TELEMETRY_URL,
    [string]$Token = $env:BRAKECUE_ADMIN_TOKEN,
    [Parameter(Mandatory)][string]$OutDir
)

$ErrorActionPreference = 'Stop'
if (-not $Endpoint) { throw 'Pass -Endpoint or set BRAKECUE_TELEMETRY_URL to the URL of the deployed Worker.' }
if (-not $Token) { throw 'Pass -Token or set BRAKECUE_ADMIN_TOKEN.' }
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$headers = @{ Authorization = "Bearer $Token" }

$new = 0; $cursor = $null
do {
    $uri = "$Endpoint/v1/admin/list" + $(if ($cursor) { "?cursor=$([uri]::EscapeDataString($cursor))" } else { '' })
    $page = Invoke-RestMethod -Uri $uri -Headers $headers
    foreach ($o in $page.objects) {
        # installs/<id>/<date>/<uuid>.json.gz
        $parts = $o.key.Split('/')
        $dir = Join-Path $OutDir (Join-Path $parts[1] ($parts[2] + '-' + $parts[3].Replace('.json.gz', '')))
        if (Test-Path (Join-Path $dir 'meta.json')) { continue }

        $tmp = [IO.Path]::GetTempFileName()
        try {
            Invoke-WebRequest -Uri "$Endpoint/v1/admin/object/$([uri]::EscapeDataString($o.key))" -Headers $headers -OutFile $tmp -UseBasicParsing
            $fs = [IO.File]::OpenRead($tmp)
            $gz = New-Object IO.Compression.GZipStream($fs, [IO.Compression.CompressionMode]::Decompress)
            $reader = New-Object IO.StreamReader($gz, [Text.Encoding]::UTF8)
            $bundle = $reader.ReadToEnd() | ConvertFrom-Json
            $reader.Dispose()
        } finally {
            Remove-Item $tmp -ErrorAction SilentlyContinue
        }

        New-Item -ItemType Directory -Force $dir | Out-Null
        foreach ($f in $bundle.files.PSObject.Properties) {
            [IO.File]::WriteAllText((Join-Path $dir $f.Name), $f.Value, (New-Object Text.UTF8Encoding $false))
        }
        $bundle.meta | Add-Member schema $bundle.schema -Force
        [IO.File]::WriteAllText((Join-Path $dir 'meta.json'), ($bundle.meta | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding $false))
        $new++
        Write-Host ("{0}  {1} {2} {3}  flags {4}" -f $o.key, $bundle.meta.sim, $bundle.meta.car_name, $bundle.meta.track, $bundle.meta.flags)
    }
    $cursor = $page.cursor
} while ($cursor)
Write-Host "$new new session(s) in $OutDir"
