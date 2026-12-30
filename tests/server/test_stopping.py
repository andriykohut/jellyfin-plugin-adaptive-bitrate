"""When someone stops, all their levels stop and their files go, and nobody else's do."""
import re
import threading
import time

from jellyfin import Server, check


def film(viewer):
    source, session = viewer.playback(5_123_457)
    levels = sorted(viewer.levels(source["TranscodingUrl"]), key=lambda l: -l["mbps"])
    return session, [viewer.chunks(l["url"])[1] for l in levels]


def report(server, session, **kw):
    return {"ItemId": server.item, "MediaSourceId": server.item, "PlaySessionId": session, "PlayMethod": "Transcode", "PositionTicks": 30_000_000, "CanSeek": True, **kw}


def now_playing(viewer):
    mine = [x for x in viewer.call("GET", "/Sessions") if x["DeviceId"] == viewer.device]
    return mine[0]["PlayState"].get("PlayMethod"), "TranscodingInfo" in mine[0]


with Server("stopping", settings={"EncodesPerServer": 8}) as s:
    v = s.admin

    session, levels = film(v)
    v.call("GET", levels[0][0], raw=True)
    v.call("GET", levels[-1][1], raw=True)
    v.call("POST", "/Sessions/Playing", report(s, session))
    check("a start report shows as transcoding, with details", now_playing(v) == ("Transcode", True), now_playing(v))
    v.call("POST", "/Sessions/Playing/Progress", report(s, session))
    check("a progress report does too", now_playing(v) == ("Transcode", True), now_playing(v))
    v.call("POST", f"/PlayingItems/{s.item}/Progress?playSessionId={session}&playMethod=Transcode&positionTicks=30000000&mediaSourceId={s.item}")
    check("and so does the older progress report", now_playing(v) == ("Transcode", True), now_playing(v))

    other = s.new_viewer("other")
    before = len(s.transcode_files())
    other.call("DELETE", f"/Videos/ActiveEncodings?deviceId=abrtest&playSessionId={session}")
    other.call("POST", "/Sessions/Playing/Stopped", report(s, session))
    time.sleep(3)
    check("another user can't stop the film", len(s.transcode_files()) >= before, (before, len(s.transcode_files())))

    log = [line for line in s.log().splitlines() if "AdaptiveBitrateStreaming" in line]
    check("the log doesn't claim the film was left to Jellyfin", not any("left to Jellyfin" in l for l in log), log)
    check("the log says what the plugin decided", any(session in l and "5.1 Mbps" in l and f"{s.film_mbps:.1f} Mbps" in l and "6 levels" in l for l in log), log)
    check("and when the level changed, and how long that took", any(re.search(session + r".*-abr700.* after \d+\.\d s", l) for l in log), log)

    second, more = film(v)
    v.call("GET", more[2][0], raw=True)
    v.call("POST", "/Sessions/Playing/Stopped", report(s, session))
    s.wait("the first film's files to go", lambda: len({f.split("/")[-1][:32] for f in s.transcode_files()}) == 1, 15)
    v.call("GET", more[2][1], raw=True)
    check("stopping one of two films on a device leaves the other", True)
    v.call("DELETE", f"/Videos/ActiveEncodings?deviceId=abrtest&playSessionId={second}")
    s.wait("everything to be gone", lambda: not s.transcode_files() and not s.encodes(), 15)
    check("closing the player stops and deletes everything", True)
    s.new_viewer("fast").playback(60_123_457)
    log = "\n".join(line for line in s.log().splitlines() if "AdaptiveBitrateStreaming" in line)
    check("the log says how the film ended", re.search(session + r'"?: "?the viewer stopped', log), log)
    check("and why the plugin stayed out", "fast enough" in log, log)
    check("without addresses, tokens or names", not any(x in log for x in ("203.0.113", v.token, "admin")), log)

    session, levels = film(v)
    v.call("GET", levels[-1][0], raw=True)
    s.wait("the encode to finish", lambda: not s.encodes(), 90)
    check("a finished encode leaves files while the viewer watches", len(s.transcode_files()) > 50)
    v.call("DELETE", f"/PlayingItems/{s.item}?playSessionId={session}&mediaSourceId={s.item}")
    s.wait("the finished files to go", lambda: not s.transcode_files(), 15)
    check("the older stop report deletes a finished encode's files", True)

    s.configure(EncodesPerViewer=1)
    session, levels = film(v)
    v.call("GET", levels[2][0], raw=True)
    v.call("GET", levels[4][1], raw=True)
    back = threading.Thread(target=lambda: v.call("GET", levels[2][2], raw=True))
    back.start()
    time.sleep(0.3)
    v.call("DELETE", f"/Videos/ActiveEncodings?deviceId=abrtest&playSessionId={session}")
    back.join()
    s.wait("an encode that started while the film was being stopped to go", lambda: not s.encodes() and not s.transcode_files(), 15)
    check("closing the player while a level is being opened again leaves nothing", True)
