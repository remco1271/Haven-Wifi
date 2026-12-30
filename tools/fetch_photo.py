"""Fetches the offline aerial photo (assets/harbour-photo-<row>-<col>.jpg) for the same rectangle as harbour-map.json.

Source: PDOK Luchtfoto RGB (Beeldmateriaal Nederland), CC BY 4.0. Plate carree, so it lines up with the
app's local projection without warping.
"""
import json, os, urllib.parse, urllib.request
HERE = os.path.dirname(os.path.abspath(__file__))
S, W, N, E = json.load(open(os.path.join(HERE, "../assets/harbour-map.json"), encoding="utf8"))["bounds"]
for row in (0, 1):        # 0 = north
    for col in (0, 1):    # 0 = west
        n, w = N - row * (N - S) / 2, W + col * (E - W) / 2
        q = dict(service="WMS", version="1.3.0", request="GetMap", layers="Actueel_orthoHR", styles="", crs="EPSG:4326",
                 bbox=f"{n - (N - S) / 2},{w},{n},{w + (E - W) / 2}", width=1840, height=1890, format="image/jpeg")
        r = urllib.request.urlopen("https://service.pdok.nl/hwh/luchtfotorgb/wms/v1_0?" + urllib.parse.urlencode(q), timeout=60)
        data = r.read()
        if data[:2] != b"\xff\xd8":
            raise SystemExit("No image returned: " + data[:500].decode("utf8", "replace"))
        open(os.path.join(HERE, f"../assets/harbour-photo-{row}-{col}.jpg"), "wb").write(data)
        print(row, col, len(data), "bytes")
