<#
.SYNOPSIS
    Sets up BrakeCue on a Simagic haptic pedal (P1000/P2000/P700/P500) in SimHub.

.DESCRIPTION
    Edits the Simagic device's ShakeIt profile used for iRacing:
      * removes any earlier BrakeCue custom effects,
      * adds ONE custom effect on the brake channel that plays [BrakeCue.HapticLevel] at
        [BrakeCue.HapticFrequency] (Force frequencies on, so the plugin picks buzz or thump),
      * takes every other enabled effect off the brake channel (unless -KeepOtherBrakeEffects).
        SimHub mixes all effects on a pedal into one frequency (a gain-weighted average), so
        anything else on the brake channel blurs the cue.
    The device settings are backed up next to the original first. SimHub must be closed,
    otherwise it overwrites the file when it exits.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\Install-SimagicEffect.ps1
#>
[CmdletBinding()]
param(
    [string]$SimHubDir = 'C:\Program Files (x86)\SimHub',
    # Device instance folder name; found automatically when there is one Simagic haptic device.
    [string]$DeviceInstanceId,
    # Profile to edit; defaults to the one SimHub uses for iRacing on this device.
    [string]$ProfileName,
    # Pedal channel of the brake: 0 = clutch, 1 = brake, 2 = throttle.
    [int]$BrakeChannel = 1,
    [double]$Gain = 100,
    [switch]$KeepOtherBrakeEffects,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

if (-not $DryRun -and (Get-Process SimHubWPF -ErrorAction SilentlyContinue)) {
    throw 'SimHub is running. Close it first (it rewrites the device settings when it exits).'
}

$devicesDir = Join-Path $SimHubDir 'PluginsData\Common\Devices'
if (-not $DeviceInstanceId) {
    $index = Get-Content (Join-Path $devicesDir 'index.json') -Raw | ConvertFrom-Json
    $found = @($index.Instances | Where-Object { $_.DeviceTypeName -like 'Simagic Haptic*' })
    if ($found.Count -ne 1) {
        throw "Found $($found.Count) Simagic haptic devices; pass -DeviceInstanceId (a folder in $devicesDir)."
    }
    $DeviceInstanceId = $found[0].InstanceId
}
$settingsPath = Join-Path $devicesDir "$DeviceInstanceId\settings.json"
$doc = Get-Content $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
$s = $doc.Settings

if ($ProfileName) {
    $profile = $s.Profiles | Where-Object { $_.Name -eq $ProfileName } | Select-Object -First 1
} else {
    $id = $s.LastGameProfiles.iracing
    if (-not $id -or $id -eq [guid]::Empty.ToString()) { $id = $s.activeProfileId }
    $profile = $s.Profiles | Where-Object { $_.ProfileId -eq $id } | Select-Object -First 1
}
if (-not $profile) { throw 'Profile not found; pass -ProfileName.' }
Write-Host "Device  : $DeviceInstanceId"
Write-Host "Profile : $($profile.Name)"

function Test-BrakeCueEffect($c) {
    if ($c.ContainerType -ne 'CustomEffectContainer') { return $false }
    if ("$($c.Description)" -like 'BrakeCue*') { return $true }
    foreach ($p in $c.PSObject.Properties) {
        if ($p.Name -like '*Formula' -and "$($p.Value.Expression)" -match 'BrakeCue\.') { return $true }
    }
    return $false
}

function New-Channels([bool]$brakeOn, [bool]$othersOn) {
    $o = [ordered]@{}
    foreach ($i in 0..2) { $o["$i"] = [ordered]@{ IsEnabled = $(if ($i -eq $BrakeChannel) { $brakeOn } else { $othersOn }) } }
    [pscustomobject]@{ Channels = [pscustomobject]$o }
}

# 1. Drop earlier BrakeCue effects.
$kept = @($profile.EffectsContainers | Where-Object { -not (Test-BrakeCueEffect $_) })
$removed = @($profile.EffectsContainers).Count - $kept.Count
if ($removed) { Write-Host "Removed : $removed earlier BrakeCue effect(s)" }

# 2. Take other enabled effects off the brake channel. Every placement an aggregation mode can
#    use gets an entry, because a missing entry means "enabled" in SimHub.
$placements = 'All', 'Front', 'Rear', 'Left', 'Right', 'FrontLeft', 'FrontRight', 'RearLeft', 'RearRight'
if (-not $KeepOtherBrakeEffects) {
    foreach ($c in $kept | Where-Object { $_.IsEnabled }) {
        if (-not $c.SettingsStore) {
            $c | Add-Member SettingsStore ([pscustomobject]@{ Settings = @([pscustomobject]@{ Channels = [pscustomobject]@{}; TypeName = 'DeviceChannelActivationSettings' }) })
        }
        $act = $c.SettingsStore.Settings | Where-Object { $_.TypeName -eq 'DeviceChannelActivationSettings' } | Select-Object -First 1
        if (-not $act) { continue }
        # New placements copy the clutch/throttle choice of 'All', so nothing gains a channel.
        $template = $act.Channels.All
        $changed = $false
        foreach ($pl in $placements) {
            $entry = $act.Channels.$pl
            if (-not $entry) {
                $o = [ordered]@{}
                foreach ($i in 0..2) {
                    $on = $true
                    if ($i -eq $BrakeChannel) { $on = $false }
                    elseif ($template -and $template.Channels."$i") { $on = [bool]$template.Channels."$i".IsEnabled }
                    $o["$i"] = [ordered]@{ IsEnabled = $on }
                }
                $act.Channels | Add-Member $pl ([pscustomobject]@{ Channels = [pscustomobject]$o })
                continue
            }
            $ch = $entry.Channels."$BrakeChannel"
            if (-not $ch) { $entry.Channels | Add-Member "$BrakeChannel" ([pscustomobject]@{ IsEnabled = $false }); $changed = $true }
            elseif ($ch.IsEnabled) { $ch.IsEnabled = $false; $changed = $true }
        }
        # Nothing left to drive: switch it off so SimHub doesn't list it as active.
        $anyOn = $false
        foreach ($pl in $placements) { foreach ($p in $act.Channels.$pl.Channels.PSObject.Properties) { if ($p.Value.IsEnabled) { $anyOn = $true } } }
        if (-not $anyOn) { $c.IsEnabled = $false }
        if ($changed -or -not $anyOn) { Write-Host ("Brake off: {0}{1}" -f $c.ContainerType, $(if ($anyOn) { '' } else { ' (disabled, it only drove the brake)' })) }
    }
}

# 3. The single BrakeCue effect.
$level = [pscustomobject]@{ Expression = '[BrakeCue.HapticLevel]' }
$freq = [pscustomobject]@{ Expression = '[BrakeCue.HapticFrequency]' }
$effect = [pscustomobject][ordered]@{
    ContainerType              = 'CustomEffectContainer'
    IsEnabled                  = $true
    Gain                       = $Gain
    Description                = 'BrakeCue: buzz near the limit, thump past it'
    FrontLeftFormula           = $level
    FrontRightFormula          = $level
    RearLeftFormula            = $level
    RearRightFormula           = $level
    ForceFrequencies           = $true
    FrontLeftFrequencyFormula  = $freq
    FrontRightFrequencyFormula = $freq
    RearLeftFrequencyFormula   = $freq
    RearRightFrequencyFormula  = $freq
    AlwaysExecute              = $true
    SettingsStore              = [pscustomobject]@{ Settings = @([pscustomobject][ordered]@{
                Channels = [pscustomobject]@{ All = (New-Channels -brakeOn $true -othersOn $false) }
                TypeName = 'DeviceChannelActivationSettings'
            }) }
    ContainerId                = [guid]::NewGuid().ToString()
    AggregationMode            = 'Mono'
    Filter                     = [pscustomobject][ordered]@{ GammaValue = 1.0; InputGain = 100.0; MinimumForce = 0; Threshold = 0; FilterType = 'GammaFilter' }
    Output                     = [pscustomobject][ordered]@{
        UseHighFrequency = $false; HighFrequency = 50; WhiteNoise = 10; UseWhiteNoise = $false
        FrequencyBasedOnPreFilter = $false; UsePrehemptiveMode = $false; Frequency = 50; OutputType = 'ToneOutput'
    }
}
$profile.EffectsContainers = @($kept) + $effect
Write-Host "Added   : BrakeCue effect on channel $BrakeChannel (gain $Gain)"

if ($DryRun) { Write-Host 'Dry run: nothing written.'; return }

$backup = "$settingsPath.brakecue-$(Get-Date -Format yyyyMMdd-HHmmss-fff).bak"
Copy-Item $settingsPath $backup
[IO.File]::WriteAllText($settingsPath, ($doc | ConvertTo-Json -Depth 100), (New-Object Text.UTF8Encoding $false))
Write-Host "Backup  : $backup"
Write-Host 'Done. Start SimHub, open BrakeCue settings and press Test buzz / Test thump.'
