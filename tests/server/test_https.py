"""Opening a level early works on a server that requires HTTPS, has a base URL and publishes an address of its own."""
import os
import socket
import ssl
import subprocess
import tempfile

from jellyfin import HARDWARE, Server, check

ssl._create_default_https_context = ssl._create_unverified_context
with socket.socket() as free:
    free.bind(("127.0.0.1", 0))
    port = free.getsockname()[1]

with tempfile.TemporaryDirectory() as folder:
    key, cert, both = (os.path.join(folder, n) for n in ("key.pem", "cert.pem", "both.pfx"))
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", key, "-out", cert, "-days", "2", "-subj", "/CN=films.example"],
                   check=True, capture_output=True)
    subprocess.run(["openssl", "pkcs12", "-export", "-inkey", key, "-in", cert, "-out", both, "-passout", "pass:x"], check=True, capture_output=True)
    # 192.0.2.1 is reserved for documentation, so nothing answers there
    network = ("<EnableHttps>true</EnableHttps><RequireHttps>true</RequireHttps><BaseUrl>/jf</BaseUrl>"
               f"<InternalHttpsPort>{port}</InternalHttpsPort><PublicHttpsPort>{port}</PublicHttpsPort>"
               f"<CertificatePath>{both}</CertificatePath><CertificatePassword>x</CertificatePassword>"
               "<PublishedServerUriBySubnet><string>all=http://192.0.2.1:9</string></PublishedServerUriBySubnet>")
    s = Server("https", encoding=HARDWARE, network=network)
    plain = s.base + "/jf"
    s.base = f"https://127.0.0.1:{port}/jf"
    with s:
        for how in ("over HTTPS", "through a proxy that adds HTTPS"):
            if how != "over HTTPS":
                s.base, s.headers = plain, {"X-Forwarded-Proto": "https"}
            started = len(s.encodes_started())
            source, session = s.admin.playback(5_123_457)
            lowest = min(s.admin.levels(s.base + source["TranscodingUrl"]), key=lambda l: l["mbps"])
            header, chunks = s.admin.chunks(lowest["url"])
            s.admin.call("GET", header, raw=True)
            s.admin.call("GET", chunks[0], raw=True)
            s.wait(f"the level that fits to open early {how}", lambda: "4.23@0" in s.encodes_started()[started:], 15)
            check(f"the level that fits opens early {how}", True)
            s.admin.call("DELETE", f"/Videos/ActiveEncodings?deviceId=abrtest&playSessionId={session}")
            s.wait("the encodes to stop", lambda: not s.encodes() and not s.transcode_files(), 20)
        check("nothing is left afterwards", True)
