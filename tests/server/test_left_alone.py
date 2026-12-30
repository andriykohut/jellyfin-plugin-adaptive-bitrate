"""Where the plugin should stay out, Jellyfin's answers are the same with and without it."""
import re
from concurrent.futures import ThreadPoolExecutor

from jellyfin import HARDWARE, HOME, Server, check

MEASURED = 20_123_457


def normal(text):
    text = re.sub(r"(?i)(apikey|playsessionid|deviceid|tag|starttimeticks)=[^&\"\s]*", r"\1=", text)
    return re.sub(r"\r", "", text)


def answer(viewer, speed, **kw):
    """Everything an app is told about a film, without the parts that differ on every request."""
    source, _ = viewer.playback(speed, **kw)
    told = {k: source.get(k) for k in ("SupportsDirectPlay", "SupportsDirectStream", "SupportsTranscoding", "TranscodingSubProtocol", "TranscodingContainer")}
    url = source.get("TranscodingUrl")
    told["url"] = url and normal(url)
    if url and "master.m3u8" in url:
        try:
            told["playlist"] = normal(viewer.call("GET", url, raw=True).decode())
        except OSError as e:
            told["playlist"] = str(e)
        told["head"] = len(viewer.call("HEAD", url, raw=True))
    return told


def answers(server):
    out = {"software encoding, video could be copied": answer(server.admin, MEASURED),
           "software encoding, MKV not supported": answer(server.admin, MEASURED, direct=False)}
    server.admin.call("POST", "/System/Configuration/encoding", {**server.admin.call("GET", "/System/Configuration/encoding"), **HARDWARE})
    out["viewer at home"] = answer(server.new_viewer("home", ip=HOME), MEASURED)
    out["user without video transcoding"] = answer(server.new_viewer("novideo", {"EnableVideoPlaybackTranscoding": False}), MEASURED)
    out["user without audio transcoding"] = answer(server.new_viewer("noaudio", {"EnableAudioPlaybackTranscoding": False}), MEASURED)
    out["listed app"] = answer(server.new_viewer("kodi", app="Kodi"), MEASURED)
    out["no reported speed"] = answer(server.admin, None)
    out["fast connection"] = answer(server.admin, 60_123_457)
    out["fast connection, MKV not supported"] = answer(server.admin, 60_123_457, direct=False)
    out["app without HLS"] = answer(server.admin, MEASURED, container="ts", protocol="http")
    out["a speed too low for two levels"] = answer(server.admin, 720_000)
    out["control"] = answer(server.admin, MEASURED)
    return out


def run(label, **kw):
    with Server(label, **kw) as s:
        return answers(s)


with ThreadPoolExecutor() as pool:
    plain = pool.submit(run, "plain", plugin=False)
    plugin = pool.submit(run, "alone", settings={"AppsToLeaveAlone": "Kodi"})
    without, with_plugin = plain.result(), plugin.result()
check("the plugin does step in for the control", without.pop("control") != with_plugin.pop("control"))

# Jellyfin assumes 8 Mbps for an app that reports nothing, and transcodes; lower levels may be added, but nothing above that
unknown, plain_unknown = with_plugin.pop("no reported speed"), without.pop("no reported speed")
check("no reported speed: the same stream is chosen", {**unknown, "playlist": ""} == {**plain_unknown, "playlist": ""}, unknown)
rates = [int(r) for r in re.findall(r"[:,]BANDWIDTH=(\d+)", unknown["playlist"])]
check("no reported speed: Jellyfin's quality stays the best and the first", rates[0] == max(rates) == 8_000_000, rates)
for case, expected in without.items():
    check(f"left alone: {case}", with_plugin[case] == expected, f"\nwithout: {expected}\nwith:    {with_plugin[case]}")
