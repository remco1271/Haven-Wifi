"""Builds the offline harbour map (assets/harbour-map.json) from OpenStreetMap.

Only needed when the map must be refreshed; the app itself never goes online.
    python tools/build_map.py [cached-overpass-response.json]
Map data (c) OpenStreetMap contributors, ODbL 1.0.
"""
import json, os, sys, urllib.parse, urllib.request

S, W, N, E = 52.3065, 5.2420, 52.3150, 5.2555
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "assets", "harbour-map.json")

# Survey area, drawn by the user on an aerial photo and fitted to the OSM jetties
# (17 reference points, typical error about 3 m).
OUTLINE_FILE = os.path.join(HERE, "survey-area.json")

QUERY = f"""[out:json][timeout:60];
(way["building"]({S},{W},{N},{E}); way["highway"]({S},{W},{N},{E});
 way["man_made"="pier"]({S},{W},{N},{E}); way["natural"]({S},{W},{N},{E});
 way["landuse"~"grass|forest"]({S},{W},{N},{E});
 relation["natural"="water"]({S},{W},{N},{E}););
out geom;"""


def fetch():
    req = urllib.request.Request("https://overpass-api.de/api/interpreter",
                                 urllib.parse.urlencode({"data": QUERY}).encode(),
                                 {"User-Agent": "WifiSurveyTool/1.0"})
    return json.load(urllib.request.urlopen(req, timeout=90))


def clip_ring(ring):
    """Sutherland-Hodgman against the map rectangle; ring is [(lat, lon)]."""
    for axis, limit, keep_above in ((0, S, True), (0, N, False), (1, W, True), (1, E, False)):
        inside = lambda p: p[axis] >= limit if keep_above else p[axis] <= limit
        out = []
        for a, b in zip(ring, ring[1:] + ring[:1]):
            if inside(a):
                out.append(a)
            if inside(a) != inside(b):
                t = (limit - a[axis]) / (b[axis] - a[axis])
                out.append(tuple(a[i] + t * (b[i] - a[i]) for i in (0, 1)))
        ring = out
        if not ring:
            break
    return ring


def join_rings(ways):
    ways, rings = [w[:] for w in ways if len(w) > 1], []
    while ways:
        ring = ways.pop()
        while ring[0] != ring[-1]:
            for i, w in enumerate(ways):
                if w[0] == ring[-1]: ring += w[1:]
                elif w[-1] == ring[-1]: ring += w[::-1][1:]
                else: continue
                ways.pop(i); break
            else:
                break
        rings.append(ring)
    return rings


def kind(tags):
    if tags.get("man_made") == "pier": return "pier"
    if "building" in tags: return "building"
    h = tags.get("highway")
    if h in ("footway", "path", "steps", "cycleway", "pedestrian", "track"): return "path"
    if h: return "road"
    n = tags.get("natural")
    if n == "water": return "water"
    if n in ("wetland", "scrub", "wood", "grassland") or tags.get("landuse") in ("grass", "forest"): return "green"
    return None


def main():
    data = json.load(open(sys.argv[1], encoding="utf8")) if len(sys.argv) > 1 else fetch()
    shapes = []

    def add(k, pts, closed, name=None, role=None):
        if len(pts) < 2: return
        s = {"k": k, "c": closed, "p": [round(v, 6) for p in pts for v in p]}
        if name: s["n"] = name
        if role: s["r"] = role
        shapes.append(s)

    for e in data["elements"]:
        t = e.get("tags", {}); k = kind(t)
        if not k: continue
        name = t.get("ref") if k == "pier" and t.get("ref") else t.get("name")
        if e["type"] == "way":
            pts = [(p["lat"], p["lon"]) for p in e["geometry"]]
            closed = pts[0] == pts[-1] and (k not in ("road", "path", "pier") or t.get("area") == "yes")
            if k == "pier" and pts[0] == pts[-1]: closed = True
            if closed: pts = clip_ring(pts)
            add(k, pts, closed, name)
        else:
            for role in ("outer", "inner"):
                rings = join_rings([[(p["lat"], p["lon"]) for p in m["geometry"]]
                                    for m in e["members"] if m.get("role") == role and m.get("geometry")])
                for r in rings:
                    add("water" if role == "outer" else "land", clip_ring(r), True, None)

    order = ["water", "land", "green", "building", "path", "road", "pier"]
    shapes.sort(key=lambda s: order.index(s["k"]))
    json.dump({"attribution": "Map data © OpenStreetMap contributors (ODbL)",
               "timestamp": data.get("osm3s", {}).get("timestamp_osm_base"),
               "bounds": [S, W, N, E],
               "surveyArea": json.load(open(OUTLINE_FILE)), "shapes": shapes},
              open(OUT, "w", encoding="utf8"), ensure_ascii=False, separators=(",", ":"))
    from collections import Counter
    print(Counter(s["k"] for s in shapes), os.path.getsize(OUT), "bytes")


main()
