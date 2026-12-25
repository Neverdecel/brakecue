# Telemetry

[Documentation index](index.md)

**Not in use yet:** no server is deployed, `TelemetryConfig.DefaultEndpoint` is empty, and so this version neither asks for consent nor sends anything. The rest of this page describes how it works once an endpoint is set.

Opt-in. After each session the [recording](recordings.md), plus sim, car, track, versions, changed settings and errors, is gzipped into `PluginsData\Common\BrakeCue\Outbox` and uploaded in the background to a Cloudflare Worker (`telemetry/`), which stores it in R2 (EU). [TELEMETRY.md](../TELEMETRY.md) is the user-facing description. The action `BrakeCue.FlagZone`, mapped to a button, marks a zone that felt wrong (`flags.csv`), so the cases to look at first come labelled.

Deploying the Worker (once):

```
cd telemetry
npx wrangler r2 bucket create brakecue-telemetry --jurisdiction eu
npx wrangler secret put ADMIN_TOKEN
npx wrangler deploy
```

Then put the deployed URL in `TelemetryConfig.DefaultEndpoint` (`src/BrakeCue.Core`), which switches on the consent question in the installer and on the settings page. Only use a URL you control. Set `BRAKECUE_TELEMETRY_URL` to point a development SimHub at another Worker. `node telemetry/test.mjs` tests the Worker.

Pulling it down for analysis gives one recording folder per session, so the replay tool runs on users' driving as it does on yours:

```
$env:BRAKECUE_TELEMETRY_URL = 'https://<your worker>.workers.dev'
$env:BRAKECUE_ADMIN_TOKEN = '...'
powershell -File tools\Pull-Telemetry.ps1 -OutDir D:\brakecue-telemetry
dotnet run --project tools/BrakeCue.Replay -- "D:\brakecue-telemetry\<install>\<session>"
```
