#!/bin/sh
# Fails unless meta.json, the project file and, for a release, the tag name the same version.
set -eu
version=$(jq -r .version meta.json)
grep -q "<Version>$version</Version>" src/*/*.csproj || { echo "meta.json says $version, the project file does not"; exit 1; }
if [ "${GITHUB_REF_TYPE:-}" = tag ] && [ "$GITHUB_REF_NAME" != "v$version" ]; then
    echo "the tag is $GITHUB_REF_NAME, meta.json says $version"
    exit 1
fi
