"""Jellyfin loads the plugin under its own name, with the default settings and a page to change them."""
from jellyfin import GUID, NAME, Server, check

with Server("loads") as s:
    mine = [p for p in s.admin.call("GET", "/Plugins") if p["Id"].replace("-", "") == GUID.replace("-", "")]
    check("Jellyfin lists the plugin", len(mine) == 1)
    check("its name and status", (mine[0]["Name"], mine[0]["Status"]) == (NAME, "Active"), mine[0])
    settings = s.admin.call("GET", f"/Plugins/{GUID}/Configuration")
    check("default settings", settings == {"EncodesPerViewer": 2, "EncodesPerServer": 4, "Headroom": 2, "SlowestUploadMbps": 0, "AppsToLeaveAlone": ""}, settings)
    page = s.admin.call("GET", "/web/ConfigurationPage?name=AdaptiveBitrateStreaming", raw=True).decode()
    check("the settings page has a field for every setting", all(f'data-setting="{name}"' in page for name in settings) and GUID in page)
