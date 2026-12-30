"""Starts a throwaway Jellyfin with the plugin from dist/, for tests against a real server.

JELLYFIN_DIR is the unpacked server release (it contains the `jellyfin` program). ABR_TEST_DIR is where the test film
and the servers' data go; the film is made once and reused. ABR_DIST replaces dist/. ffmpeg and ffprobe must be on the PATH.
"""
import glob
import json
import os
import re
import secrets
import shutil
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
WORK = os.environ.get("ABR_TEST_DIR") or os.path.join(tempfile.gettempdir(), "abr-tests")
GUID = "a6c69d89-6bf7-460a-b192-852e5b995400"
NAME = "Adaptive Bitrate Streaming"
OUTSIDE, HOME = "203.0.113.5", "192.168.1.50"
# Jellyfin settings that make it encode on this machine's graphics chip
HARDWARE = {"HardwareAccelerationType": "videotoolbox" if os.uname().sysname == "Darwin" else "vaapi"}


def check(what, ok, detail=""):
    if not ok:
        raise SystemExit(f"FAILED: {what} {detail}")
    print(f"ok: {what}", flush=True)


def film():
    folder = os.path.join(WORK, "media", "Test Movie (2020)")
    path = os.path.join(folder, "Test Movie (2020).mkv")
    if not os.path.exists(path):
        os.makedirs(folder, exist_ok=True)
        subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=24,noise=alls=30:allf=t",
                        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "240", "-c:v", "libx264", "-preset", "ultrafast",
                        "-pix_fmt", "yuv420p", "-b:v", "14M", "-maxrate", "14M", "-bufsize", "14M", "-g", "120", "-c:a", "ac3", "-b:a", "384k",
                        path + ".part.mkv"], check=True)
        os.rename(path + ".part.mkv", path)
    return os.path.join(WORK, "media")


def long_film():
    """
    The same film with two hours of sound, so that its lists of chunks are as long as a real film's. Jellyfin works out the
    bitrate from the file's size, so an empty element makes up for the missing picture. It takes no space on the disk.
    """
    folder = os.path.join(WORK, "media-long", "Long Movie (2021)")
    path = os.path.join(folder, "Long Movie (2021).mkv")
    if not os.path.exists(path):
        os.makedirs(folder, exist_ok=True)
        subprocess.run(["ffmpeg", "-v", "error", "-i", os.path.join(film(), "Test Movie (2020)", "Test Movie (2020).mkv"),
                        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "ac3", "-b:a", "64k",
                        "-t", "7200", path + ".part.mkv"], check=True)
        with open(path + ".part.mkv", "r+b") as f:
            missing = 14_400_000 // 8 * 7200 - f.seek(0, os.SEEK_END)
            f.write(b"\xec" + (1 << 56 | missing).to_bytes(8, "big"))
            f.truncate(f.tell() + missing)
        os.rename(path + ".part.mkv", path)
    return os.path.join(WORK, "media-long")


class Viewer:
    """One signed-in app on one device. `ip` is the address Jellyfin sees."""

    def __init__(self, server, name, password, app="abrtest", device="abrtest", ip=OUTSIDE):
        self.server, self.app, self.device, self.ip, self.token = server, app, device, ip, None
        who = self.call("POST", "/Users/AuthenticateByName", {"Username": name, "Pw": password})
        self.token, self.user = who["AccessToken"], who["User"]["Id"]

    def call(self, method, path, body=None, raw=False, timeout=60):
        auth = f'MediaBrowser Client="{self.app}", Device="{self.device}", DeviceId="{self.device}", Version="1.0"'
        if self.token:
            auth += f', Token="{self.token}"'
        return self.server.request(method, path, {"Authorization": auth, "X-Forwarded-For": self.ip}, body, raw, timeout)

    def playback(self, speed, container="mp4", protocol="hls", direct=True, codecs="h264"):
        """What an app does when someone presses Play. Returns Jellyfin's media source and the play session ID."""
        profile = {"CodecProfiles": [], "SubtitleProfiles": [],
                   "DirectPlayProfiles": [{"Type": "Video", "Container": "mkv,mp4", "VideoCodec": "h264", "AudioCodec": "aac,ac3"}] if direct else [],
                   "TranscodingProfiles": [{"Type": "Video", "Container": container, "Protocol": protocol, "Context": "Streaming",
                                            "VideoCodec": codecs, "AudioCodec": "aac", "MaxAudioChannels": "2", "MinSegments": 1}]}
        body = {"EnableTranscoding": True, "DeviceProfile": profile}
        if speed:
            body["MaxStreamingBitrate"] = profile["MaxStreamingBitrate"] = profile["MaxStaticBitrate"] = speed
        r = self.call("POST", f"/Items/{self.server.item}/PlaybackInfo", body)
        return r["MediaSources"][0], r["PlaySessionId"]

    def levels(self, transcoding_url):
        """The qualities in the master playlist, in the order listed."""
        url = urllib.parse.urljoin(self.server.base, transcoding_url)
        out, info = [], None
        for line in self.call("GET", url, raw=True).decode().splitlines():
            if line.startswith("#EXT-X-STREAM-INF:"):
                info = line
            elif line and not line.startswith("#"):
                size = re.search(r"RESOLUTION=(\d+)x(\d+)", info)
                full = urllib.parse.urljoin(url, line)
                out.append({"mbps": int(re.search(r"[:,]BANDWIDTH=(\d+)", info)[1]) / 1e6, "height": size and int(size[2]), "url": full,
                            "id": urllib.parse.parse_qs(urllib.parse.urlsplit(full).query.lower()).get("playsessionid", [None])[0]})
        return out

    def chunks(self, level_url):
        """The header (fMP4 only) and the chunks of one level, as URLs."""
        text = self.call("GET", level_url, raw=True).decode()
        header = re.search(r'#EXT-X-MAP:URI="([^"]+)"', text)
        return (header and urllib.parse.urljoin(level_url, header[1]),
                [urllib.parse.urljoin(level_url, line) for line in text.splitlines() if line and not line.startswith("#")])


class Server:
    def __init__(self, label, settings=None, encoding=None, plugin=True, web=False, media=None, network=""):
        with socket.socket() as free:
            free.bind(("127.0.0.1", 0))
            port = free.getsockname()[1]
        self.port, self.base = port, f"http://127.0.0.1:{port}"
        self.settings, self.encoding, self.plugin, self.web, self.media, self.headers = settings, encoding, plugin, web, media, {}
        self.run = os.path.join(WORK, f"run-{label}-{os.getpid()}")
        self.encode_logs = {}
        self.dirs = {k: os.path.join(self.run, k) for k in ("data", "config", "cache", "log")}
        for d in self.dirs.values():
            os.makedirs(d)
        if plugin:
            shutil.copytree(os.environ.get("ABR_DIST") or os.path.join(REPO, "dist"), os.path.join(self.dirs["data"], "plugins", NAME + "_0.1.0.0"))
        with open(os.path.join(self.dirs["config"], "network.xml"), "w") as f:
            f.write(f'<?xml version="1.0" encoding="utf-8"?><NetworkConfiguration><InternalHttpPort>{port}</InternalHttpPort>'
                    f"<PublicHttpPort>{port}</PublicHttpPort><AutoDiscovery>false</AutoDiscovery>"
                    "<LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>"
                    f"<KnownProxies><string>127.0.0.1</string></KnownProxies>{network}</NetworkConfiguration>")

    def request(self, method, path, headers, body=None, raw=False, timeout=60):
        req = urllib.request.Request(path if path.startswith("http") else self.base + path, method=method, headers={"User-Agent": "abrtest", **self.headers, **headers})
        data = None
        if body is not None:
            data = json.dumps(body).encode()
            req.add_header("Content-Type", "application/json")
        with urllib.request.urlopen(req, data, timeout=timeout) as r:
            self.answer_headers = r.headers
            out = r.read()
        return out if raw else (json.loads(out) if out.strip() else None)

    def wait(self, what, fn, limit=60):
        end, last = time.time() + limit, None
        while time.time() < end:
            try:
                value = fn()
                if value:
                    return value
            except (urllib.error.URLError, OSError, ValueError, KeyError) as e:
                last = e
            time.sleep(0.5)
        raise SystemExit(f"FAILED: timed out waiting for {what}: {last}")

    def start(self):
        args = [os.path.join(os.environ["JELLYFIN_DIR"], "jellyfin"), "--datadir", self.dirs["data"], "--configdir", self.dirs["config"],
                "--cachedir", self.dirs["cache"], "--logdir", self.dirs["log"], "--ffmpeg", shutil.which("ffmpeg")]
        self.out = open(os.path.join(self.run, "server.out"), "a")
        self.proc = subprocess.Popen(args + ([] if self.web else ["--nowebclient"]), stdout=self.out, stderr=self.out)
        self.version = self.wait("the server", lambda: (self.request("GET", "/System/Info/Public", {}) or {}).get("Version"))

    def stop(self):
        self.proc.terminate()
        try:
            self.proc.wait(20)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait()
        self.out.close()

    def restart(self):
        self.stop()
        self.start()
        self.wait("the film after a restart", lambda: self.admin.call("GET", f"/Items/{self.item}"))

    def __enter__(self):
        media = self.media or film()
        self.start()
        try:
            self.set_up(media)
        except BaseException:
            self.stop()
            raise
        return self

    def __exit__(self, kind, *_):
        self.stop()
        if kind is None:
            shutil.rmtree(self.run, ignore_errors=True)
        else:
            print(f"server log kept in {self.dirs['log']}")

    def set_up(self, media):
        anyone = {"Authorization": 'MediaBrowser Client="abrtest", Device="abrtest", DeviceId="abrtest", Version="1.0"', "X-Forwarded-For": OUTSIDE}
        self.wait("the first user", lambda: self.request("GET", "/Startup/User", anyone))
        self.password = secrets.token_urlsafe(16)
        self.request("POST", "/Startup/User", anyone, {"Name": "admin", "Password": self.password})
        self.request("POST", "/Startup/Complete", anyone)
        self.admin = Viewer(self, "admin", self.password)
        self.admin.call("POST", "/Library/VirtualFolders?name=Movies&collectionType=movies&refreshLibrary=true", {"LibraryOptions": {
            "EnableInternetProviders": False, "EnableRealtimeMonitor": False, "PathInfos": [{"Path": media}],
            "TypeOptions": [{"Type": "Movie", "MetadataFetchers": [], "ImageFetchers": []}]}})
        asked = [time.time()]

        def scanned():
            # the scan started by the wizard can finish before the library exists, so ask again now and then
            if time.time() - asked[-1] > 5:
                asked.append(time.time())
                self.admin.call("POST", "/Library/Refresh")
            for it in self.admin.call("GET", "/Items?recursive=true&includeItemTypes=Movie&fields=MediaSources")["Items"]:
                if it.get("MediaSources") and it["MediaSources"][0].get("MediaStreams"):
                    return it
        found = self.wait("the library scan", scanned)
        self.item, self.film_mbps = found["Id"], found["MediaSources"][0]["Bitrate"] / 1e6
        if self.settings:
            self.configure(**self.settings)
        if self.encoding:
            self.admin.call("POST", "/System/Configuration/encoding", {**self.admin.call("GET", "/System/Configuration/encoding"), **self.encoding})

    def configure(self, **settings):
        current = self.admin.call("GET", f"/Plugins/{GUID}/Configuration")
        unknown = [k for k in settings if k not in current]
        assert not unknown, f"the plugin has no setting {unknown}"
        self.admin.call("POST", f"/Plugins/{GUID}/Configuration", {**current, **settings})

    def new_viewer(self, name, policy=None, **kw):
        """A new user with the given policy changes, signed in on a device of their own."""
        user = self.admin.call("POST", "/Users/New", {"Name": name, "Password": self.password})
        if policy:
            self.admin.call("POST", f"/Users/{user['Id']}/Policy", {**user["Policy"], **policy})
        return Viewer(self, name, self.password, **{"device": name, **kw})

    def encodes(self):
        """The running ffmpeg encodes of this server, as 'bitrate@first chunk'."""
        out = subprocess.run(["ps", "-axww", "-o", "command="], capture_output=True, text=True, errors="replace").stdout
        return [self.describe(line) for line in out.splitlines() if self.run in line and "-start_number" in line]

    def encodes_started(self):
        """Every encode started so far, oldest first, as 'bitrate@first chunk'."""
        for path in sorted(glob.glob(os.path.join(self.dirs["log"], "FFmpeg.*.log"))):
            # noted in the order they are found: file times change for as long as an encode runs
            self.encode_logs.setdefault(path)
        return [self.describe(open(p, errors="replace").read()) for p in self.encode_logs]

    @staticmethod
    def describe(command):
        rate, start = re.search(r"-(?:maxrate|b:v) (\d+)", command), re.search(r"-start_number (\d+)", command)
        return f"{'copy' if not rate else round(int(rate[1]) / 1e6, 2)}@{start and start[1]}"

    def transcode_files(self):
        found = [f for d in (self.dirs["cache"], self.dirs["data"]) for f in glob.glob(os.path.join(d, "**", "*"), recursive=True)]
        return [f for f in found if re.search(r"transcodes/.*\.(ts|mp4|m4s|m3u8)$", f)]

    def log(self):
        return "\n".join(open(p, errors="replace").read() for p in sorted(glob.glob(os.path.join(self.dirs["log"], "log_*.log"))))
