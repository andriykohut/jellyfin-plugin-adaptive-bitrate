"""Changing level: encodes stay within the limit, start where the viewer is, and survive quick changes and a restart."""
import time

from jellyfin import Server, check

# one thread keeps software encodes running long enough to be counted
SLOW = {"EncodingThreadCount": 1}


def film(viewer):
    """Starts a film Jellyfin would transcode anyway. Returns the levels from high to low as (level, header, chunks)."""
    source, session = viewer.playback(5_123_457)
    levels = sorted(viewer.levels(source["TranscodingUrl"]), key=lambda l: -l["mbps"])
    return session, [(l, *viewer.chunks(l["url"])) for l in levels]


def watch(viewer, level, number, header=True):
    """Asks for a chunk the way a player does when it opens a level. Returns the seconds it took."""
    began = time.time()
    if header:
        viewer.call("GET", level[1], raw=True)
    data = viewer.call("GET", level[2][number], raw=True)
    check(f"chunk {number} at {level[0]['mbps']:.1f} Mbps arrives ({time.time() - began:.1f} s)", len(data) > 10_000)
    return time.time() - began


def close(viewer, session, levels):
    for level in levels:
        viewer.call("DELETE", f"/Videos/ActiveEncodings?deviceId=x&playSessionId={level[0]['id']}")


with Server("switching", encoding=SLOW) as s:
    v = s.admin
    for limit in (2, 1):
        s.configure(EncodesPerViewer=limit)
        session, levels = film(v)
        for number, level in enumerate((levels[0], levels[-1], levels[2])):
            watch(v, level, number)
        time.sleep(4)
        running = s.encodes()
        check(f"limit {limit}: {len(running)} encodes after three levels", 1 <= len(running) <= limit, running)
        close(v, session, levels)
    s.configure(EncodesPerViewer=2)

    started = len(s.encodes_started())
    session, levels = film(v)
    watch(v, levels[0], 39)
    s.wait("the level that fits the reported speed to open early, where the viewer is", lambda: "4.23@39" in s.encodes_started()[started:])
    before = len(s.encodes_started())
    watch(v, levels[3], 40)
    new = s.encodes_started()[before:]
    check("a level opened late in the film starts one encode, where the viewer is", len(new) == 1 and new[0].split("@")[1] in ("39", "40"), new)

    watch(v, levels[4], 41)
    watch(v, levels[0], 42)
    before = len(s.encodes_started())
    time.sleep(4)
    took = watch(v, levels[0], 42)
    check("a level reopened while it was being stopped keeps its files", took < 0.5 and len(s.encodes_started()) == before, (took, s.encodes_started()[before:]))
    close(v, session, levels)

    session, levels = film(v)
    watch(v, levels[0], 10)
    before = len(s.encodes_started())
    try:
        v.call("GET", levels[0][2][70], raw=True, timeout=0.2)
        check("the player gives up before the chunk it skipped to is there", False)
    except OSError:
        pass
    watch(v, levels[-1], 70)
    new = [e for e in s.encodes_started()[before:] if e.startswith("0.7@")]
    check("a level opened after a skip starts one encode, where the viewer skipped to", new == ["0.7@70"], new)
    close(v, session, levels)

    session, levels = film(v)
    watch(v, levels[1], 40)
    check("resuming in the middle of a film plays", True)
    s.restart()
    watch(v, levels[1], 41, header=False)
    check("the film goes on after a server restart", True)
