<#
.SYNOPSIS
    Builds dist\BrakeCueSetup-<version>.exe, the one file users download.

.DESCRIPTION
    Runs the core tests, builds the plugin and the installer in Release without deploying to the
    local SimHub, and copies the installer (which embeds the plugin) to dist\. The version comes from
    Directory.Build.props. Needs SimHub installed for its reference assemblies.
#>
[CmdletBinding()]
param([string]$SimHubDir)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$props = @('-c', 'Release', '-p:DeployToSimHub=false')
if ($SimHubDir) { $props += "-p:SimHubDir=$($SimHubDir.TrimEnd('\'))\" }

dotnet test (Join-Path $root 'tests\BrakeCue.Core.Tests') -c Release
if ($LASTEXITCODE) { throw 'Tests failed.' }
dotnet build (Join-Path $root 'src\BrakeCue.Setup') @props
if ($LASTEXITCODE) { throw 'Build failed.' }

$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$out = Join-Path $dist "BrakeCueSetup-$version.exe"
Copy-Item (Join-Path $root 'src\BrakeCue.Setup\bin\Release\net48\BrakeCueSetup.exe') $out -Force
$hash = (Get-FileHash $out -Algorithm SHA256).Hash
Write-Host "Built $out"
Write-Host "SHA256 $hash"
