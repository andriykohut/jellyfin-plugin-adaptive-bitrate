"""An outside viewer is offered real levels: each has its own picture size and session, and they fit together without gaps."""
import gzip
import subprocess
import os

from jellyfin import HARDWARE, Server, check



def look(server, header, data, container):
    """Height, sound format, and first and last picture time of a chunk."""
    path = os.path.join(server.run, "chunk." + container)
    with open(path, "wb") as f:
        f.write((header or b"") + data)

    def probe(*args):
        return subprocess.run(["ffprobe", "-v", "error", *args, "-of", "csv=p=0", path], capture_output=True, text=True).stdout.split()
    times = sorted(float(t.strip(",")) for t in probe("-select_streams", "v:0", "-show_entries", "packet=pts_time") if t.strip(",") != "N/A")
    height = int(probe("-select_streams", "v:0", "-show_entries", "stream=height")[0].strip(","))
    return height, probe("-select_streams", "a:0", "-show_entries", "stream=codec_name,sample_rate,channels")[0], times[0], times[-1]


with Server("levels", encoding=HARDWARE) as s:
    v = s.admin
    for container in ("mp4", "ts"):
        source, session = v.playback(20_123_457, container)
        check(f"{container}: direct play is off", not source["SupportsDirectPlay"] and source["TranscodingUrl"])
        levels = v.levels(source["TranscodingUrl"])
        check(f"{container}: at least five levels", len(levels) >= 5, levels)
        check(f"{container}: every level has its own session", len({l["id"] for l in levels}) == len(levels) and all(l["id"].startswith(session.lower() + "-abr") for l in levels))
        ranked = sorted(levels, key=lambda l: -l["mbps"])
        end, sounds = None, set()
        for i, level in enumerate([ranked[0], ranked[0], ranked[-1], ranked[-1], ranked[2], ranked[2], ranked[0], ranked[3], ranked[-1]]):
            header, chunks = v.chunks(level["url"])
            height, sound, first, last = look(s, header and v.call("GET", header, raw=True), v.call("GET", chunks[i], raw=True), container)
            check("browsers may not keep the chunk", s.answer_headers["Cache-Control"] == "no-store", s.answer_headers.items())
            sounds.add(sound)
            gap = 0 if end is None else first - end - 1 / 24
            check(f"{container}: chunk {i} at {level['mbps']:.1f} Mbps is {height}p, gap {gap * 1000:+.0f} ms", abs(height - level["height"]) <= 4 and abs(gap) <= 0.05, level)
            end = last
        check(f"{container}: the sound format never changes", len(sounds) == 1, sounds)
        v.call("DELETE", f"/Videos/ActiveEncodings?deviceId=abrtest&playSessionId={session}")
        for level in levels:
            v.call("DELETE", f"/Videos/ActiveEncodings?deviceId=abrtest&playSessionId={level['id']}")

    source, _ = v.playback(5_123_457)
    levels = v.levels(source["TranscodingUrl"])
    check("a measured 5.1 Mbps can climb above 8 Mbps", max(l["mbps"] for l in levels) > 8, levels)
    check("and starts at a level that fits", levels[0]["mbps"] <= 5.13, levels[0])

    plain = v.call("GET", levels[0]["url"], raw=True)
    check("the list of chunks is sent as is to apps that cannot unpack it", s.answer_headers["Content-Encoding"] is None and plain.startswith(b"#EXTM3U"))
    s.headers["Accept-Encoding"] = "gzip;q=0, identity"
    check("and to apps that refuse", v.call("GET", levels[0]["url"], raw=True) == plain)
    s.headers["Accept-Encoding"] = "gzip, deflate, br"
    packed = v.call("GET", levels[0]["url"], raw=True)
    check("others get it compressed", s.answer_headers["Content-Encoding"] == "gzip" and gzip.decompress(packed) == plain, s.answer_headers.items())
    check(f"at a tenth of the size or less ({len(plain)} -> {len(packed)} bytes)", len(packed) * 10 <= len(plain))
    del s.headers["Accept-Encoding"]

    source, _ = v.playback(3_000_000)
    levels = v.levels(source["TranscodingUrl"])
    check("3 Mbps picked by hand is never exceeded", len(levels) > 1 and max(l["mbps"] for l in levels) <= 3, levels)
