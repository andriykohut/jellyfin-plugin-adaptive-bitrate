"""Films that are better off with the original file keep it: tiny ones, and ones with a version the link can carry."""
import os
import subprocess

from jellyfin import HARDWARE, WORK, Server, check, film

media = os.path.join(WORK, "media-versions")
big = os.path.join(film(), "Test Movie (2020)", "Test Movie (2020).mkv")
CLIPS = {("Tiny Movie (2021)", "Tiny Movie (2021).mkv"): "0.6M", ("Two Versions (2022)", "Two Versions (2022) - big.mkv"): None,
         ("Two Versions (2022)", "Two Versions (2022) - small.mkv"): "2.5M"}
for (folder, name), rate in CLIPS.items():
    path = os.path.join(media, folder, name)
    if not os.path.exists(path):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        how = ["-c:v", "libx264", "-preset", "ultrafast", "-b:v", rate, "-maxrate", rate, "-bufsize", rate, "-c:a", "copy"] if rate else ["-c", "copy"]
        subprocess.run(["ffmpeg", "-v", "error", "-i", big, "-t", "20", *how, path + ".part.mkv"], check=True)
        os.rename(path + ".part.mkv", path)


def direct(viewer, item, speed):
    """Which versions the app may play directly, by bitrate in Mbps."""
    viewer.server.item = item["Id"]
    profile = {"DirectPlayProfiles": [{"Type": "Video", "Container": "mkv", "VideoCodec": "h264", "AudioCodec": "ac3"}],
               "TranscodingProfiles": [{"Type": "Video", "Container": "mp4", "Protocol": "hls", "Context": "Streaming", "VideoCodec": "h264", "AudioCodec": "aac"}]}
    r = viewer.call("POST", f"/Items/{item['Id']}/PlaybackInfo", {"DeviceProfile": profile, "MaxStreamingBitrate": speed})
    return {round(m["Bitrate"] / 1e6, 1): m["SupportsDirectPlay"] for m in r["MediaSources"]}


with Server("versions", settings={"AppsToLeaveAlone": "Kodi"}, encoding=HARDWARE, media=media) as s:
    def scanned():
        found = sorted(s.admin.call("GET", "/Items?recursive=true&includeItemTypes=Movie&fields=MediaSources")["Items"], key=lambda i: len(i["MediaSources"]))
        return [len(i["MediaSources"]) for i in found] == [1, 2] and all(m.get("Bitrate") for i in found for m in i["MediaSources"]) and found
    tiny, two = s.wait("all versions", scanned)
    kodi = s.new_viewer("kodi", app="Kodi")
    enough = tiny["MediaSources"][0]["Bitrate"] * 13 // 100_000 * 10_000 + 3_457
    plain = direct(kodi, tiny, enough)
    check(f"a film too small for two levels stays as it is ({enough / 1e6:.1f} Mbps)", direct(s.admin, tiny, enough) == plain and all(plain.values()), plain)
    plain = direct(kodi, two, 9_123_457)
    check("a version the link can carry stays available", direct(s.admin, two, 9_123_457) == plain and any(plain.values()), plain)
    check("on a slower link no version is played directly", not any(direct(s.admin, two, 4_623_457).values()))
