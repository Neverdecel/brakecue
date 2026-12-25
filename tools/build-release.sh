#!/usr/bin/env bash
# Builds dist/BrakeCueSetup-<version>.exe on Linux, the same steps as Build-Release.ps1 on Windows.
#
#     tools/build-release.sh [--simhub-dir DIR]
#
# The first run downloads the .NET SDK and SimHub into ~/.cache/brakecue-build (set BRAKECUE_CACHE to
# use another folder) and checks their hashes. SimHub is unpacked, never run: the plugin only needs its
# DLLs as references. With --simhub-dir they come from a SimHub folder you already have.
# Needs bash, curl, tar, python3 and an x64 machine. Removes the projects' bin/ and obj/ first.
set -euo pipefail

SDK_VERSION=8.0.428
SDK_SHA512=33212bb99a2bf003973d41106c7e8fe94208a12958ff601d4a476be379403c85a7dc9183a6ec64dfb44ded7102965be09f35add1758e68e9251bae7891d7b7bf
SDK_URL=https://builds.dotnet.microsoft.com/dotnet/Sdk/$SDK_VERSION/dotnet-sdk-$SDK_VERSION-linux-x64.tar.gz
# Keep in step with TestedVersion in src/BrakeCue.Setup/SimHub.cs. SimHub publishes no hashes; this is
# the hash of the file the official site served when this script was written.
SIMHUB_VERSION=9.13.2
SIMHUB_SHA256=9eeba279cc48bde4aea87671f04b0cecfb2e8c05a7d8b6f5484d229c0ad39589
SIMHUB_URL=https://www.simhubdash.com/official/SimHub.$SIMHUB_VERSION.zip

die() { echo "build-release: $*" >&2; exit 1; }

simhub=
while (($#)); do
    case $1 in
        --simhub-dir) (($# > 1)) || die "--simhub-dir needs a folder"; simhub=$(realpath -e -- "$2"); shift 2 ;;
        *) die "unknown option $1. Usage: tools/build-release.sh [--simhub-dir DIR]" ;;
    esac
done

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)
cache=${BRAKECUE_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/brakecue-build}
mkdir -p "$cache"
cache=$(cd "$cache" && pwd -P)

# fetch URL SUM_TOOL HASH FILE: downloads FILE unless a good copy is there.
fetch() {
    if [[ -f $4 ]] && echo "$3  $4" | "$2" --check --status; then return; fi
    echo "Downloading $1"
    curl --fail --location --silent --show-error --proto '=https' --output "$4.part" "$1"
    echo "$3  $4.part" | "$2" --check --status || die "$1 does not have the expected hash"
    mv "$4.part" "$4"
}

mkdir -p "$cache/downloads"
sdk=$cache/dotnet-$SDK_VERSION
if [[ ! -d $sdk ]]; then
    fetch "$SDK_URL" sha512sum "$SDK_SHA512" "$cache/downloads/dotnet-sdk-$SDK_VERSION-linux-x64.tar.gz"
    rm -rf "$sdk.part"
    mkdir "$sdk.part"
    tar -xzf "$cache/downloads/dotnet-sdk-$SDK_VERSION-linux-x64.tar.gz" -C "$sdk.part"
    mv "$sdk.part" "$sdk"
fi
if [[ -z $simhub ]]; then
    simhub=$cache/simhub-$SIMHUB_VERSION
    if [[ ! -d $simhub ]]; then
        fetch "$SIMHUB_URL" sha256sum "$SIMHUB_SHA256" "$cache/downloads/SimHub.$SIMHUB_VERSION.zip"
        rm -rf "$simhub.part"
        python3 -I "$root/tools/extract-simhub.py" "$cache/downloads/SimHub.$SIMHUB_VERSION.zip" "$simhub.part"
        mv "$simhub.part" "$simhub"
    fi
fi
for dll in SimHub.Plugins GameReaderCommon SimHub.Logging log4net Newtonsoft.Json; do
    [[ -f $simhub/$dll.dll ]] || die "$dll.dll is not in $simhub"
done

# Keep everything dotnet writes in the cache, and leave no build servers running.
export DOTNET_ROOT=$sdk DOTNET_CLI_HOME=$cache/home DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export NUGET_PACKAGES=$cache/nuget NUGET_HTTP_CACHE_PATH=$cache/nuget-http
export MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false

cd "$root"
for project in src/BrakeCue.Core src/BrakeCue.Plugin src/BrakeCue.Setup tests/BrakeCue.Core.Tests; do
    rm -rf "$project/bin" "$project/obj"
done

"$sdk/dotnet" test tests/BrakeCue.Core.Tests -c Release
# PathMap keeps this machine's folder names out of the exe and the DLL. SourceLink would put them in the
# PDB, which is not shipped but whose ID is in the exe, so the hash would depend on the folder.
"$sdk/dotnet" build src/BrakeCue.Setup -c Release -p:DeployToSimHub=false "-p:SimHubDir=$simhub/" \
    "-p:PathMap=$root/=/_/" -p:EnableSourceLink=false

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
[[ -n $version ]] || die "no version in Directory.Build.props"
built=src/BrakeCue.Setup/bin/Release/net48/BrakeCueSetup.exe
for path in "$root" "$HOME" "$cache"; do
    # The plugin is embedded uncompressed, so this covers both files.
    python3 -I -c 'import sys; d = open(sys.argv[1], "rb").read(); sys.exit(any(sys.argv[2].encode(e) in d for e in ("utf-8", "utf-16le")))' \
        "$built" "$path" || die "the exe contains the local path $path"
done
mkdir -p dist
out=$root/dist/BrakeCueSetup-$version.exe
install -m 644 "$built" "$out"
echo "Built $out"
echo "SHA256 $(sha256sum "$out" | cut -d ' ' -f 1)"
