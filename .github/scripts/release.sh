#!/bin/sh
# Publishes the zip file in the current folder: creates the GitHub release for a tag, then adds the version to
# manifest.json on main, where Jellyfin looks for it. The tag's message becomes the list of changes.
# Usage: release.sh TAG
set -eu
tag=$1
version=${tag#v}
zip=adaptive-bitrate-streaming_$version.zip

# actions/checkout does not fetch the tag's message
git fetch --quiet --force origin "refs/tags/$tag:refs/tags/$tag"
[ "$(git cat-file -t "$tag")" = tag ] || { echo "$tag has no message, create it with git tag -a"; exit 1; }
changes=$(git for-each-ref --format='%(contents)' "refs/tags/$tag")

beta=
case $version in 0.*) beta=--prerelease ;; esac
gh release create "$tag" "$zip" --verify-tag --title "$version" --notes "$changes" $beta

entry=$(jq --arg changes "$changes" --arg sum "$(md5sum "$zip" | cut -d' ' -f1)" --arg time "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
    --arg url "https://github.com/andriykohut/jellyfin-plugin-adaptive-bitrate/releases/download/$tag/$zip" \
    '{version, changelog: $changes, targetAbi, sourceUrl: $url, checksum: $sum, timestamp: $time}' meta.json)
git fetch --quiet origin main
git checkout --quiet -B main origin/main
jq --argjson entry "$entry" '.[0].versions |= [$entry] + .' manifest.json > manifest.new
mv manifest.new manifest.json
git -c user.name='github-actions[bot]' -c user.email='41898282+github-actions[bot]@users.noreply.github.com' \
    commit --quiet -m "Offer $version to Jellyfin's plugin page" manifest.json
git push --quiet origin main
