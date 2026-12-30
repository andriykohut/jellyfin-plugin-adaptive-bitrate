#!/bin/sh
# Builds the plugin into dist/, ready to copy into a folder under Jellyfin's plugins folder.
set -e
cd "$(dirname "$0")"
dotnet build src/Jellyfin.Plugin.AdaptiveBitrateStreaming -c Release -nodeReuse:false -v quiet --nologo
rm -rf dist
mkdir dist
cp src/Jellyfin.Plugin.AdaptiveBitrateStreaming/bin/Release/net10.0/Jellyfin.Plugin.AdaptiveBitrateStreaming.dll meta.json dist/
