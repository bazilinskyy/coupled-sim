#!/usr/bin/env python3
"""
Buildings that OpenStreetMap lacks, for a map in a city where few are mapped (Ho Chi Minh City, Luang Prabang): their
footprints from Overture Maps' buildings, which joins OpenStreetMap with the footprints that Google (Open Buildings) and
Microsoft (Global ML Building Footprints) read from satellite and aerial pictures. Written as
Assets/StreamingAssets/Maps/{map}.footprints.osm.gz, a file of its own beside the map's OpenStreetMap data and in its
format: closed ways with building=*, source=*, a height or floors where the source has one, and ids below zero. The
simulator adds them to the map's data (Assets/Scripts/Maps/OpenFootprints.cs; -noOpenFootprints leaves them out) and
builds them like mapped ones, a height estimated where there is none.

  python3 Tools/open_footprints.py HoChiMinhCity             the footprints of Overture's latest release
  python3 Tools/open_footprints.py HoChiMinhCity --save F    ... and keeps what was downloaded (a parquet file)
  python3 Tools/open_footprints.py HoChiMinhCity --from F    the same from that file: the same data give the same file
  python3 Tools/open_footprints.py selftest                  (no download)

What is left out: a footprint more than a tenth of which lies on a building that is mapped (as a way or as a relation), on
water or on mapped open ground (a park, garden, pitch, square, car park, building site, ...), and one that loses more than
two fifths of itself to roads with their pavements, paths and railways. What is left of the others is cut back to clear all
of these and each other. One without a kind that stands alone is marked as a hut (under 50 m2) or a house (under 100 m2),
so that a kiosk on a square is not built as tall as the blocks around it. Maps whose buildings come from a file of real 3D buildings (all but a map's corridors) have no
use for it.

Source: Overture Maps Foundation, overturemaps.org; the buildings theme is under the Open Database License (ODbL), as
OpenStreetMap. (c) OpenStreetMap contributors, Microsoft, Google (CC BY 4.0), Esri Community Maps contributors (CC BY 4.0).

Needs shapely, and duckdb for the download.
"""
import argparse, gzip, io, json, math, os, sys, urllib.request, warnings, zlib
import xml.etree.ElementTree as ET
from xml.sax.saxutils import quoteattr

import shapely
from shapely import wkb, STRtree
from shapely.geometry import LineString, Polygon, box

warnings.filterwarnings("ignore", "invalid value encountered")     # (shapely on some machines; the shapes are fine)

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MAPS = os.path.join(ROOT, "Assets", "StreamingAssets", "Maps")
STAC = "https://stac.overturemaps.org/catalog.json"
BUCKET = "s3://overturemaps-us-west-2/release/%s/theme=buildings/type=building/*"

MAPPED = 0.1        # the share of a footprint on a mapped building or open ground from which it is left out
KEPT = 0.6          # the share of a footprint that must be left once it is cut back
SMALLEST = 15.0     # m2: smaller ones are sheds, cars and roofs of stalls
ALONE = 2.0         # m to the nearest other building from which one stands alone
PAVEMENT = 2.2      # m beside a street (the simulator's pavements are 2 m wide)

# as OsmMapGenerator.cs: CarRoads, RoadWidth
WIDTH = {"motorway": 14, "trunk": 14, "primary": 7.5, "secondary": 7, "tertiary": 6.5, "residential": 5.5, "unclassified": 5.5,
         "living_street": 4.5, "service": 3.5, "motorway_link": 5, "trunk_link": 5, "primary_link": 5, "secondary_link": 5,
         "tertiary_link": 5, "road": 5}
OPEN = {"leisure": {"park", "garden", "pitch", "playground", "track", "golf_course", "dog_park", "nature_reserve", "swimming_pool", "common"},
        "landuse": {"grass", "meadow", "recreation_ground", "village_green", "cemetery", "forest", "basin", "reservoir", "flowerbed",
                    "construction", "brownfield"},
        "natural": {"water", "wetland", "wood", "scrub", "grassland", "heath", "beach", "sand", "bare_rock"},
        "amenity": {"parking", "fountain", "grave_yard"}, "place": {"square"}, "waterway": {"riverbank", "dock"}}


def metres(value):
    """A length tag in metres, or None (3, 3.5, "3 m")."""
    try: return float(str(value).replace("m", "").strip())
    except ValueError: return None


def road_width(t):
    w = metres(t.get("width"))
    if w and w > 2: return w
    lanes = int(t["lanes"]) if t.get("lanes", "").isdigit() else 0
    oneway = t.get("oneway") in ("yes", "true", "1", "-1") or t.get("junction") in ("roundabout", "circular") or t["highway"] == "motorway"
    if lanes == 1 and not oneway: return 4.0
    if lanes: return lanes * (3.5 if t["highway"].startswith(("motorway", "trunk")) else 3.1)
    return 5.0 if t.get("service") == "parking_aisle" else WIDTH[t["highway"]]


def is_open(t):
    if t.get("amenity") == "parking" and t.get("parking") in ("underground", "multi-storey"): return False
    return any(t.get(k) in v for k, v in OPEN.items()) or t.get("highway") == "pedestrian" and "area" in t


def valid(p):
    return p if p.is_valid else shapely.make_valid(p)


def union(shapes):
    return shapely.union_all(shapes) if len(shapes) else Polygon()


class Map:
    """What an OpenStreetMap file has mapped, in metres round its middle."""
    def __init__(self, xml):
        root = ET.fromstring(xml)
        b = root.find("bounds")
        self.s, self.w, self.n, self.e = (float(b.get(k)) for k in ("minlat", "minlon", "maxlat", "maxlon"))
        self.lat0, self.lon0 = (self.s + self.n) / 2, (self.w + self.e) / 2
        self.kx = 111320.0 * math.cos(math.radians(self.lat0))
        self.box = box(*self.xy(self.w, self.s), *self.xy(self.e, self.n))
        nodes = {n.get("id"): self.xy(float(n.get("lon")), float(n.get("lat"))) for n in root.iter("node")}
        ways = {}
        for w in root.iter("way"):
            ways[w.get("id")] = ([nodes[d.get("ref")] for d in w.iter("nd") if d.get("ref") in nodes], {t.get("k"): t.get("v") for t in w.iter("tag")})
        self.buildings, self.open, self.streets = [], [], []
        for pts, t in ways.values():
            closed = len(pts) > 3 and pts[0] == pts[-1]
            if closed: self.area(valid(Polygon(pts)), t)
            if len(pts) > 1: self.line(LineString(pts), t, closed)
        for r in root.iter("relation"):
            t = {x.get("k"): x.get("v") for x in r.iter("tag")}
            if t.get("type") != "multipolygon": continue
            lines = lambda inner: [LineString(ways[m.get("ref")][0]) for m in r.iter("member") if m.get("type") == "way" and m.get("ref") in ways
                                   and (m.get("role") == "inner") == inner and len(ways[m.get("ref")][0]) > 1]
            outer = union(shapely.get_parts(shapely.polygonize(lines(False)))) if lines(False) else None
            if outer is None or outer.is_empty: continue
            # (a building's courtyards count as the building's: what stands in them is part of the block)
            if t.get("building", "no") == "no" and lines(True):
                outer = outer.difference(union(shapely.get_parts(shapely.polygonize(lines(True)))))
            self.area(outer, t)

    def xy(self, lon, lat): return (lon - self.lon0) * self.kx, (lat - self.lat0) * 111320.0
    def lonlat(self, x, y): return self.lon0 + x / self.kx, self.lat0 + y / 111320.0

    def area(self, p, t):
        if t.get("building", "no") != "no" or t.get("building:part", "no") != "no": self.buildings.append(p)
        elif is_open(t) and t.get("location") != "underground" and not t.get("layer", "0").startswith("-"): self.open.append(p)

    def line(self, l, t, closed):
        if t.get("tunnel", "no") != "no" or t.get("indoor", "no") != "no" or t.get("layer", "0").startswith("-"): return
        hw, half = t.get("highway"), None
        if hw in WIDTH: half = road_width(t) / 2 + (0.5 if hw == "service" else PAVEMENT)
        elif hw == "pedestrian": half = 2.3
        elif hw == "cycleway": half = 1.4
        elif hw in ("footway", "path", "steps", "track", "bridleway"): half = 1.2
        elif t.get("railway") in ("rail", "tram", "light_rail", "narrow_gauge"): half = 2.0
        elif t.get("waterway") in ("river", "canal", "stream", "drain", "ditch"): half = (metres(t.get("width")) or 3.0) / 2
        if half: self.streets.append(l.buffer(half, cap_style="flat", join_style="mitre", mitre_limit=2))


def largest(g):
    """The largest piece of a shape without its spikes and slivers (narrower than 1.2 m), or None."""
    g = g.buffer(-0.6, join_style="mitre").buffer(0.6, join_style="mitre").intersection(g)
    parts = [p for p in shapely.get_parts(g) if p.geom_type == "Polygon"]
    return max(parts, key=lambda p: p.area) if parts else None


def choose(m, features):
    """The features (id, polygon in metres, ...) to add, as (id, outline, feature), and how many were left out and why."""
    trees = {k: (STRtree(v), v) for k, v in (("mapped", m.buildings), ("open", m.open), ("street", m.streets))}
    def near(kind, p):
        tree, shapes = trees[kind]
        return [shapes[i] for i in sorted(tree.query(p, predicate="intersects"))] if shapes else []
    out, why = [], {"mapped": 0, "open ground": 0, "streets": 0, "small": 0, "each other": 0}
    taken = []
    for f in sorted(features, key=lambda f: (-round(f["shape"].area, 1), f["id"])):
        p = Polygon(f["shape"].exterior).simplify(0.3)
        if not p.is_valid or p.area < SMALLEST: why["small"] += 1; continue
        if not m.box.contains(p.centroid): continue
        mapped, open_ground = union(near("mapped", p)), union(near("open", p))
        if p.intersection(mapped).area > MAPPED * p.area: why["mapped"] += 1; continue
        if p.intersection(open_ground).area > MAPPED * p.area: why["open ground"] += 1; continue
        q = largest(p.difference(union([mapped, open_ground] + near("street", p))))
        if q is None or q.area < max(SMALLEST, KEPT * p.area): why["streets"] += 1; continue
        others = [t for t in taken if t.intersects(q)]
        if others:
            q = largest(q.difference(union(others)))
            if q is None or q.area < max(SMALLEST, KEPT * p.area): why["each other"] += 1; continue
        q = Polygon(q.exterior).simplify(0.02)
        taken.append(q); out.append((f["id"], q, f))
    tree = STRtree(m.buildings + taken)
    for i, (key, q, f) in enumerate(out):
        if f.get("class") or f.get("height") or f.get("floors") or q.area >= 100: continue
        if len(tree.query(q, predicate="dwithin", distance=ALONE)) == 1:      # (itself)
            out[i] = (key, q, dict(f, **{"class": "hut" if q.area < 50 else "house"}))
    return out, why


def write(m, chosen, release):
    """The OpenStreetMap file (bytes, gzipped without a date) of the chosen footprints."""
    o = io.StringIO()
    o.write('<?xml version="1.0" encoding="UTF-8"?>\n<osm version="0.6" generator=%s copyright="OpenStreetMap contributors, Microsoft, Google, '
            'Esri Community Maps contributors; Overture Maps Foundation" license="http://opendatacommons.org/licenses/odbl/1-0/">\n' % quoteattr("open_footprints.py, Overture Maps " + release))
    ids, ways, node = set(), [], 0
    for key, p, f in sorted(chosen, key=lambda c: c[0]):
        # (from the source's id: a building keeps its look when others come or go; above the outskirts' ids, -4e9 and below)
        wid = -1000000 - (zlib.crc32(key.encode()) >> 1)
        while wid in ids: wid -= 1
        ids.add(wid)
        tags = {"building": f.get("class") or "yes", "source": f["source"]}
        if f.get("height"): tags["height"] = "%.1f" % f["height"]
        if f.get("floors"): tags["building:levels"] = "%d" % f["floors"]
        refs = []
        for x, y in shapely.geometry.polygon.orient(p).exterior.coords[:-1]:
            node -= 1; lon, lat = m.lonlat(x, y)
            o.write('<node id="%d" lat="%.7f" lon="%.7f"/>\n' % (node, lat, lon)); refs.append(node)
        ways.append('<way id="%d">%s%s</way>\n' % (wid, "".join('<nd ref="%d"/>' % r for r in refs + refs[:1]),
                                                   "".join("<tag k=%s v=%s/>" % (quoteattr(k), quoteattr(v)) for k, v in tags.items())))
    o.write("".join(ways) + "</osm>\n")
    return gzip.compress(o.getvalue().encode("utf-8"), 9, mtime=0)


def download(m, path):
    """Overture's buildings in the map's square, its latest release, as a parquet file."""
    import duckdb
    with urllib.request.urlopen(STAC, timeout=60) as r: release = json.load(r)["latest"]
    c = duckdb.connect()
    c.execute("install httpfs; load httpfs; install spatial; load spatial; set s3_region='us-west-2'")
    c.execute("copy (select '%s' as release, id, ST_AsWKB(geometry) as geometry, height, num_floors, class, is_underground, sources from read_parquet('%s', hive_partitioning=0) "
              "where bbox.xmin<%f and bbox.xmax>%f and bbox.ymin<%f and bbox.ymax>%f order by id) to '%s' (format parquet)"
              % (release, BUCKET % release, m.e, m.w, m.n, m.s, path.replace("'", "''")))


def read(m, path):
    import duckdb
    rows = duckdb.connect().execute("select release, id, geometry, height, num_floors, class, is_underground, sources[1].dataset from read_parquet(?)", [path]).fetchall()
    features = []
    for _, key, geometry, height, floors, kind, underground, dataset in rows:
        if underground: continue
        shape = valid(shapely.transform(wkb.loads(bytes(geometry)), lambda a: [m.xy(x, y) for x, y in a]))
        for i, p in enumerate(q for q in shapely.get_parts(shape) if q.geom_type == "Polygon"):
            features.append({"id": key + ("/%d" % i if i else ""), "shape": p, "height": height, "floors": floors, "class": kind, "source": "Overture Maps (%s)" % dataset})
    return features, rows[0][0] if rows else "?"


def selftest():
    failed = []
    def check(name, ok):
        print(("OK    " if ok else "FAIL  ") + name)
        if not ok: failed.append(name)
    k = 111320.0
    nodes, ways = [], []
    def way(tags, *pts, closed=True):
        first = len(nodes) + 1
        nodes.extend(pts)
        ids = list(range(first, len(nodes) + 1)) + ([first] if closed else [])
        ways.append('<way id="%d">%s%s</way>' % (len(ways) + 1, "".join('<nd ref="%d"/>' % i for i in ids), "".join('<tag k="%s" v="%s"/>' % t for t in tags.items())))
    def square(x, y, a): return (x, y), (x + a, y), (x + a, y + a), (x, y + a)
    way({"highway": "residential"}, (-200, 0), (200, 0), closed=False)      # 5.5 m wide, with pavements 4.95 m each side
    way({"building": "yes"}, *square(20, 20, 20))
    way({"leisure": "park"}, *square(-100, 20, 50))
    way({}, *square(100, 20, 40)); way({}, *square(110, 30, 20))
    xml = ('<osm><bounds minlat="%.9f" minlon="%.9f" maxlat="%.9f" maxlon="%.9f"/>' % (-150 / k, -180 / k, 150 / k, 180 / k)
           + "".join('<node id="%d" lat="%.9f" lon="%.9f"/>' % (i + 1, y / k, x / k) for i, (x, y) in enumerate(nodes)) + "".join(ways)
           + '<relation id="1"><member type="way" ref="4" role="outer"/><member type="way" ref="5" role="inner"/><tag k="type" v="multipolygon"/><tag k="building" v="yes"/></relation></osm>')
    m = Map(xml)
    def f(key, x, y, a, **more): return dict({"id": key, "shape": Polygon(square(x, y, a)), "source": "test"}, **more)
    features = [f("free", -20, 40, 12, height=9.0), f("mapped", 22, 22, 12), f("beside", 39.5, 20, 12), f("park", -80, 30, 12), f("yard", 112, 32, 12), f("road", -20, -4, 8),
                f("front", 60, 3, 12), f("shed", 0, 60, 3), f("twin", -19, 41, 11), f("outside", 175, 60, 14)]
    chosen, why = choose(m, features)
    got = {c[0]: c[1] for c in chosen}
    check("a free footprint is added, as it is", "free" in got and abs(got["free"].area - 144) < 1)
    check("one on a mapped building, in a mapped block's courtyard, in a park, on a road, a shed and one outside the map are not",
          set(got) == {"free", "beside", "front"})
    check("one that touches a mapped building is cut back to it", "beside" in got and abs(got["beside"].bounds[0] - 40) < 0.05)
    check("one that reaches over the pavement is cut back to it", "front" in got and abs(got["front"].bounds[1] - 4.95) < 0.05)
    check("the same footprint twice is added once", why["each other"] == 1)
    data = write(m, chosen, "test")
    check("the same data give the same file, whatever their order", data == write(m, choose(m, features[::-1])[0], "test"))
    lone, _ = choose(m, [f("kiosk", 60, 60, 6), f("house", 60, 80, 9), f("row", 100, 80, 9), f("row2", 109.5, 80, 9), f("tall", 60, 100, 6, height=20.0)])
    check("a small one that stands alone is a hut or a house, one in a row or with a height is not",
          {c[0]: c[2].get("class") for c in lone} == {"kiosk": "hut", "house": "house", "row": None, "row2": None, "tall": None})
    root = ET.fromstring(gzip.decompress(data))
    tags = [{t.get("k"): t.get("v") for t in w.iter("tag")} for w in root.iter("way")]
    check("closed ways with ids below zero, tagged with their source, and a height where there is one",
          all(-4e9 < int(w.get("id")) < 0 and w.findall("nd")[0].get("ref") == w.findall("nd")[-1].get("ref") for w in root.iter("way"))
          and all(t["source"] == "test" for t in tags) and [t.get("height") for t in tags].count("9.0") == 1 and len(tags) == 3)
    print("selftest " + ("FAILED" if failed else "passed"))
    return 1 if failed else 0


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("map", help="the map's name (or selftest)")
    a.add_argument("--save", help="keep the downloaded footprints in this file")
    a.add_argument("--from", dest="source", help="read the footprints from a file kept with --save")
    a = a.parse_args()
    if a.map == "selftest": return selftest()
    if os.path.exists(os.path.join(MAPS, a.map + ".buildings.bin.gz")): sys.exit("%s has real 3D buildings (%s.buildings.bin.gz): it needs no footprints" % (a.map, a.map))
    m = Map(gzip.open(os.path.join(MAPS, a.map + ".osm.gz")).read())
    path = a.source or a.save or os.path.join(MAPS, a.map + ".footprints.tmp")
    try:
        if not a.source: download(m, path)
        features, release = read(m, path)
    finally:
        if not a.source and not a.save and os.path.exists(path): os.remove(path)
    chosen, why = choose(m, features)
    data = write(m, chosen, release)
    out = os.path.join(MAPS, a.map + ".footprints.osm.gz")
    with open(out, "wb") as f: f.write(data)
    print("%s: %d of %d footprints added (%.1f ha; %d with a height), Overture Maps %s; left out: %s -> %s, %d kB" % (
        a.map, len(chosen), len(features), sum(c[1].area for c in chosen) / 1e4, sum(1 for c in chosen if c[2].get("height")), release,
        ", ".join("%d %s" % (n, k) for k, n in why.items()), os.path.relpath(out, ROOT), len(data) // 1024))
    return 0


if __name__ == "__main__":
    sys.exit(main())
