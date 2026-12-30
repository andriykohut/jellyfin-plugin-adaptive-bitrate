"""Jellyfin's own web player in Chrome, on a link that slows down and recovers: no pause, and the quality follows.

Run it alone. A busy machine encodes too slowly, and the picture then really does pause.
"""
import http.server
import json
import os
import re
import shutil
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.request

from jellyfin import HARDWARE, OUTSIDE, Server, check, long_film

LINK = [(20, 12.0), (38, 1.5), (35, 30.0)]  # seconds, Mbps
TOTAL = sum(s for s, _ in LINK)
CHROME = os.environ.get("CHROME") or ("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" if os.uname().sysname == "Darwin" else shutil.which("chromium") or "google-chrome")

# signs in, opens the film, presses Play and reports what is on the screen; /__test/close makes it leave the player
SCRIPT = """<script>(() => {
localStorage.setItem('jellyfin_credentials', JSON.stringify({Servers: [{Id: 'SERVER', Name: 'test', ManualAddress: location.origin, LastConnectionMode: 2, manualAddressOnly: true,
  DateLastAccessed: Date.now(), UserId: 'USER', AccessToken: 'TOKEN'}]}));
const film = '#/details?id=ITEM&serverId=SERVER';
if (!location.hash.includes('details')) location.hash = film;
let pressed = 0, watched = null, last = 0, pauses = [], sizes = [];
const frame = (now, meta) => {
  if (last && now - last > 120) pauses.push([watched.currentTime, Math.round(now - last)]);
  if (!sizes.length || sizes.at(-1)[1] !== meta.height) sizes.push([watched.currentTime, meta.height]);
  last = now; watched.requestVideoFrameCallback(frame);
};
setInterval(async () => {
  const video = document.querySelector('video'), button = [...document.querySelectorAll('.btnPlay')].find(b => b.offsetParent);
  if (!video && button && Date.now() - pressed > 8000 && !watched) { pressed = Date.now(); button.click(); }
  if (video && video !== watched) { watched = video; video.requestVideoFrameCallback(frame); }
  const answer = await (await fetch('/__test/report', {method: 'POST', body: JSON.stringify({time: video ? video.currentTime : null, pauses, sizes,
    dropped: video ? video.getVideoPlaybackQuality().droppedVideoFrames : 0, where: location.hash, text: document.body.innerText.slice(0, 300)})})).text();
  if (answer === 'close' && video) history.back();
}, 500);
})()</script>"""

state = {"start": None, "report": {}, "close": False, "chunks": [], "free": 0.0}
lock = threading.Lock()


def link_speed():
    t = time.time() - (state["start"] or time.time())
    for seconds, mbps in LINK:
        if t < seconds:
            return mbps
        t -= seconds
    return LINK[-1][1]


class Link(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_under_test = None
    page = ""

    def log_message(self, *_):
        pass

    def answer(self, status, headers, body, slow):
        self.send_response(status)
        for name, value in headers:
            if name.lower() not in ("transfer-encoding", "content-length", "connection", "date", "server"):
                self.send_header(name, value)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        if self.command == "HEAD":
            return
        for i in range(0, len(body), 8192):
            part = body[i:i + 8192]
            if slow:
                with lock:
                    state["free"] = max(time.time(), state["free"]) + len(part) * 8 / link_speed() / 1e6
                    delay = state["free"] - time.time()
                time.sleep(max(0, delay))
            self.wfile.write(part)

    def forward(self):
        body = self.rfile.read(int(self.headers.get("Content-Length") or 0)) or None
        if self.path == "/__test/report":
            state["report"] = json.loads(body)
            return self.answer(200, [], b"close" if state["close"] else b"", False)
        if self.headers.get("Upgrade"):
            return self.answer(503, [], b"", False)
        chunk = re.search(r"/hls1/[^/]+/(\d+)\..*-abr(\d+)", self.path)
        if "/hls1/" in self.path and state["start"] is None:
            state["start"] = time.time()
        headers = {k: v for k, v in self.headers.items() if k.lower() not in ("host", "connection", "content-length") and (k.lower() != "accept-encoding" or ".m3u8" in self.path)}
        request = urllib.request.Request(self.server_under_test.base + self.path, data=body, method=self.command, headers={**headers, "X-Forwarded-For": OUTSIDE})
        began = time.time()
        try:
            with urllib.request.urlopen(request, timeout=60) as r:
                status, sent, data = r.status, r.getheaders(), r.read()
        except urllib.error.HTTPError as e:
            status, sent, data = e.code, e.headers.items(), e.read()
        if chunk:
            state["chunks"].append((began - state["start"], int(chunk[1]), int(chunk[2]), time.time() - began))
        if self.path.split("?")[0] in ("/web/", "/web/index.html"):
            data = data.replace(b"<head>", b"<head>" + self.page.encode(), 1)
        self.answer(status, sent, data, "/hls1/" in self.path or ".m3u8" in self.path or "BitrateTest" in self.path or "/stream" in self.path)

    def do_GET(self):
        try:
            self.forward()
        except (BrokenPipeError, ConnectionResetError):
            self.close_connection = True

    do_POST = do_HEAD = do_DELETE = do_GET


with Server("smooth", encoding=HARDWARE, web=True, media=long_film()) as s:
    Link.server_under_test = s
    server_id = s.admin.call("GET", "/System/Info/Public")["Id"]
    Link.page = SCRIPT.replace("SERVER", server_id).replace("USER", s.admin.user).replace("TOKEN", s.admin.token).replace("ITEM", s.item)
    proxy = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Link)
    proxy.daemon_threads = True
    threading.Thread(target=proxy.serve_forever, daemon=True).start()
    with tempfile.TemporaryDirectory(dir=s.run, ignore_cleanup_errors=True) as profile:
        chrome = subprocess.Popen([CHROME, "--headless=new", "--mute-audio", "--no-first-run", "--no-default-browser-check", "--disable-background-networking", "--window-size=1280,800",
                                   "--autoplay-policy=no-user-gesture-required", f"--user-data-dir={profile}", f"http://127.0.0.1:{proxy.server_port}/web/"],
                                  stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            limit = time.time() + 60
            while state["start"] is None and time.time() < limit:
                time.sleep(0.5)
            check("the web player plays the film as a stream", state["start"] is not None, state["report"])
            most = 0
            while time.time() - state["start"] < TOTAL:
                time.sleep(1)
                most = max(most, len(s.encodes()))
            seen = state["report"]
            state["close"] = True
            s.wait("the player to clean up", lambda: not s.transcode_files() and not s.encodes(), 20)
        finally:
            chrome.terminate()
            chrome.wait(15)
    ends = [sum(s for s, _ in LINK[:i + 1]) for i in range(len(LINK))]
    modest, slow, good = [[rate for t, _, rate, _ in state["chunks"] if end - LINK[i][0] < t < end] for i, end in enumerate(ends)]
    print(f"loaded: up to {max(modest)} kbps at first, down to {min(slow)} on the slow link, up to {max(good)} on the good one; most encodes at once: {most}")
    print("picture height:", ", ".join(f"{h}p from {t:.0f} s" for t, h in seen["sizes"]), "| played", round(seen["time"]), "s | frames dropped:", seen["dropped"])
    print("longest wait for the server:", f"{max(w for *_, w in state['chunks']):.1f} s", "| pauses:", seen["pauses"] or "none")
    check("the film starts at a quality the link can carry", max(modest) < 12_000, modest)
    check("the quality goes down when the link gets slow", min(slow) < 1500, slow)
    check("and up again when it recovers", max(good) > min(slow) * 2, (slow, good))
    check("no pause over half a second", not [p for p in seen["pauses"] if p[1] > 500], seen["pauses"])
    check("no more than one encode over the limit", most <= 3, most)
    check("nothing is left after closing the player", True)
