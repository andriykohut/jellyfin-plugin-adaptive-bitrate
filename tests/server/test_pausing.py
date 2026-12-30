"""A long pause keeps the level being watched and drops the one left behind. Jellyfin gives up on an encode after 60 seconds."""
import os
import time

from jellyfin import Server, check

# slow enough that both encodes are still running when Jellyfin's 60 seconds are over
SLOW = {"EncodingThreadCount": 1, "EncoderPreset": "medium"}

with Server("pausing", encoding=SLOW) as s:
    v = s.admin
    source, session = v.playback(5_123_457)
    levels = sorted(v.levels(source["TranscodingUrl"]), key=lambda l: -l["mbps"])
    left, watched = v.chunks(levels[0]["url"])[1], v.chunks(levels[2]["url"])[1]
    v.call("GET", left[0], raw=True)
    v.call("GET", watched[1], raw=True)
    check("two encodes run at the start of the pause", len(s.encodes()) == 2, s.encodes())
    end = time.time() + 75
    while time.time() < end:
        v.call("POST", "/Sessions/Playing/Progress", {"ItemId": s.item, "MediaSourceId": s.item, "PlaySessionId": session, "PlayMethod": "Transcode",
                                                      "PositionTicks": 30_000_000, "IsPaused": True, "CanSeek": True})
        time.sleep(10)
    kept = {os.path.basename(f)[:32] for f in s.transcode_files()}
    check("one level is left", len(kept) == 1, kept)
    began, started = time.time(), len(s.encodes_started())
    v.call("GET", watched[2], raw=True)
    check("it is the watched one, and the film goes on at once", time.time() - began < 0.5 and len(s.encodes_started()) == started, time.time() - began)
