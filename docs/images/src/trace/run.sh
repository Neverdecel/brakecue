#!/bin/sh
# Writes ../stop.json. Needs the .NET SDK 8 or newer; build output goes to a temporary folder.
set -e
here=$(cd "$(dirname "$0")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/trace"
sed "s|\.\./\.\./\.\./\.\./|$here/../../../../|g" "$here/StopTrace.csproj" > "$tmp/trace/StopTrace.csproj"
cp "$here/Program.cs" "$tmp/trace/"
dotnet run --project "$tmp/trace/StopTrace.csproj" -- "$here/../stop.json"
