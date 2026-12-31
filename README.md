# Adaptive Bitrate Streaming for Jellyfin

Jellyfin picks one quality when a film starts and keeps it. If the connection slows down partway through, the picture
freezes. With this plugin, a film is offered in several qualities, and the player moves between them as the connection
changes, without restarting the film.

**Status: beta.** It is tested with Jellyfin 12.4 only. On a version that looks different inside, it does nothing and says so
in the log.

## Installing

You need Jellyfin 12.4. Hardware encoding is recommended: without it, the plugin only steps in for films that Jellyfin would
encode anyway.

1. In Jellyfin, open Dashboard > Plugins > Manage Repositories > New Repository. Enter any name and this address:

   ```
   https://raw.githubusercontent.com/andriykohut/jellyfin-plugin-adaptive-bitrate/main/manifest.json
   ```

2. Go back to Dashboard > Plugins, open **Adaptive Bitrate Streaming** and install it.
3. Restart Jellyfin.
4. If Jellyfin is behind a reverse proxy or a tunnel, read [the section about that](#behind-a-reverse-proxy).

There is nothing to set up in the apps. To see it work, play a film from outside your local network on a connection less than
twice as fast as the film needs, and look for `AdaptiveBitrateStreaming` in Jellyfin's log.

**By hand:** download the zip file from the [releases](https://github.com/andriykohut/jellyfin-plugin-adaptive-bitrate/releases),
stop Jellyfin, unpack the file into a new folder inside Jellyfin's `plugins` folder, named after the plugin and its version
(`Adaptive Bitrate Streaming_0.1.0.0`), and start Jellyfin.

**Removing it:** uninstall it under Dashboard > Plugins and restart Jellyfin. Films then play as they did before.

## What changes for viewers

- **Plenty of bandwidth:** nothing. They get the original file, as before.
- **Not much to spare:** the film is offered in up to six qualities, from its own bitrate down to 0.7 Mbps.
- **A speed picked by hand** in the app is never exceeded.
- **On your local network, live TV, music, and users who may not transcode:** nothing.
- **HDR and Dolby Vision:** nothing, unless tone mapping is on in Jellyfin's playback settings.

On slow connections a film can take 1 to 3 seconds longer to start in a browser. If the app's own speed test was far off,
the picture can pause once, briefly, in the first seconds.

## What it costs your server

More encoding. Films that used to be sent as they are get encoded when the viewer's connection has too little headroom, by
default less than twice the film's bitrate, and a change of quality or a skip can briefly run an extra encode.

## Settings

Under Dashboard > Plugins > Adaptive Bitrate Streaming.

| Setting | Default | Meaning |
|---|---|---|
| Encodes per viewer | 2 | How many qualities of one film may be encoded at once |
| Encodes for the whole server | 4 | Once this many are running, new films play without the plugin |
| Headroom for the original file | 2 | How many times the film's bitrate a viewer needs to get the original file. The web app reports 70% of the speed it measures, so 2 means about 2.9 times there |
| Slowest upload speed | 0 (unknown) | Your upload at its worst time of day. Films that don't fit within it are always adaptive |
| Apps to leave alone | none | Names of apps that keep Jellyfin's own playback |

The plugin writes a few lines per film to Jellyfin's log: the reported speed, what it decided and why, and every change of
quality. They help with choosing these settings.

## Tested with

| App | Result |
|---|---|
| Jellyfin's web player in Chrome | Works. After skipping ahead, the picture takes about 5 seconds to appear, can stop once more right after, and is then usually poor for about 6 seconds |
| Jellyfin for Android | Works |
| Everything else | Not tested yet |

## Behind a reverse proxy

Add the proxy's address under Dashboard > Networking > Known proxies. Otherwise Jellyfin takes every viewer for the proxy
itself, which is usually on your local network, where the plugin does nothing.

The proxy should also pass on the `Accept-Encoding` header, as most do by default. Without it, players download megabytes of
uncompressed playlists for each quality they move to, which can pause the film on slow connections.

## Building and testing

`./build.sh` builds the plugin into `dist/`. It needs the .NET 10 SDK.

`dotnet test tests/unit` tests the rules. The scripts in `tests/server` test against a real Jellyfin: set `JELLYFIN_DIR` to an
unpacked server release, run `./build.sh`, then for example `python3 tests/server/test_switching.py`.

To release a version, set it in `meta.json` and in the project file, push that to `main`, and push a tag with a message that
lists the changes: `git tag -a v0.2.0.0`. GitHub then builds and tests the plugin, publishes the zip file and adds it to
`manifest.json`. `gh attestation verify <zip file> --repo andriykohut/jellyfin-plugin-adaptive-bitrate` proves that a zip file
was built there. Version 0.1.0.0 was still built by hand.

## Credits and license

The approach, asking Jellyfin itself for each quality, comes from
[crocodile13's plugin](https://github.com/crocodile13/jellyfin-plugin-adaptive-bitrate). The idea that makes switching work,
one play session ID per quality, comes from [raleesound's fork](https://github.com/raleesound/jellyfin-plugin-adaptive-bitrate) of it. Both are GPL-3.0, and so is this plugin; see `LICENSE`.

Most of this plugin was written with AI (Claude), tested against a real Jellyfin server.
