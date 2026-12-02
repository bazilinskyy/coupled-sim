#!/usr/bin/env python3
"""
A new city map of any place, built as fully as the catalogue's maps, in one command:

  python3 Tools/new_place.py Valparaiso -33.0440 -71.6230 --radius 600 --city "Valparaíso" --population 300000

1. its OpenStreetMap data (OSM API, the square of --radius around the point) -> Assets/StreamingAssets/Maps/{Name}.osm.gz;
2. its country (OpenStreetMap Nominatim): the side of the road, the clock in June, the continent;
3. its entry in Assets/Scripts/Maps/MapCatalog.cs (so trials can use map={Name}), under "added with Tools/new_place.py";
4. its terrain (Tools/terrain_height.py: the national lidar model where the tool knows one, else GEDTM30, 30 m worldwide);
5. its aerial photo where an open source covers it (Tools/aerial_photo.py: the Netherlands, Flanders, Spain, Japan, the
   United States, New South Wales);
6. its real 3D buildings where an open model covers it (Tools/bag3d_buildings.py: the Netherlands), else OpenStreetMap's;
7. its trees: from Meta and WRI's 1 m canopy height map (Tools/city_data.py --layers trees, worldwide), where OpenStreetMap
   maps few.

Each step after the first can fail on its own (offline, no numpy, a service down): the map then lacks that layer, as a
map of any place does (trial parameter location=lat,lon). --skip terrain,aerial,buildings,trees leaves steps out;
--force replaces the map's files and catalogue entry when they exist. Without a catalogue entry a place can still be
driven at once with location=lat,lon[,radius] (OsmMap; it gets its country and terrain at load time, PlaceData.cs).
"""
import argparse, gzip, json, math, os, re, subprocess, sys, urllib.parse, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MAPS = os.path.join(ROOT, "Assets", "StreamingAssets", "Maps")
CATALOG = os.path.join(ROOT, "Assets", "Scripts", "Maps", "MapCatalog.cs")
UA = {"User-Agent": "coupled-sim-new-place/1.0 (open-source driving simulator; github.com/bazilinskyy/coupled-sim)"}

# as PlaceData.cs (the simulator's maps of any place)
LEFT_HAND = set(("GB IE IM JE GG MT CY JP AU NZ ZA IN PK BD LK NP BT MV MY SG BN ID TH TL HK MO KE UG TZ ZM ZW MW MZ BW NA LS SZ MU SC "
                 "JM BS BB TT GY SR AG DM GD KN LC VC VI FJ PG SB TO WS KI TV NR FK KY BM VG AI MS TC CK NU").split())
NAMES = {"NL": "Netherlands", "BE": "Belgium", "DE": "Germany", "FR": "France", "ES": "Spain", "PT": "Portugal", "IT": "Italy",
         "AT": "Austria", "CH": "Switzerland", "PL": "Poland", "CZ": "Czechia", "DK": "Denmark", "SE": "Sweden", "NO": "Norway",
         "FI": "Finland", "GB": "United Kingdom", "IE": "Ireland", "GR": "Greece", "US": "United States", "CA": "Canada",
         "MX": "Mexico", "BR": "Brazil", "AR": "Argentina", "CL": "Chile", "UY": "Uruguay", "PE": "Peru", "CO": "Colombia",
         "JP": "Japan", "KR": "South Korea", "CN": "China", "IN": "India", "VN": "Vietnam", "LA": "Laos", "TH": "Thailand",
         "SG": "Singapore", "MY": "Malaysia", "ID": "Indonesia", "AU": "Australia", "NZ": "New Zealand", "ZA": "South Africa",
         "KE": "Kenya", "EG": "Egypt", "MA": "Morocco", "NG": "Nigeria", "TR": "Turkey"}
CONTINENT = {**{c: "Europe" for c in "NL BE DE FR ES PT IT AT CH PL CZ DK SE NO FI GB IE GR IS LU HU RO BG HR SI SK EE LV LT UA".split()},
             **{c: "North America" for c in "US CA MX GT CR PA CU JM DO HN NI SV BZ".split()},
             **{c: "South America" for c in "BR AR CL UY PE CO VE EC BO PY".split()},
             **{c: "Asia" for c in "JP KR CN IN VN LA TH SG MY ID PH TW HK KH MM BD PK LK NP AE SA IL TR".split()},
             **{c: "Africa" for c in "ZA KE EG MA NG GH ET TZ UG RW SN TN DZ".split()},
             **{c: "Oceania" for c in "AU NZ FJ PG".split()}}


def utc_offset_june(code, lat, lon):
    """Hours ahead of UTC in June (as PlaceData.UtcOffsetJune)."""
    if code in ("GB", "IE", "PT", "MA"): return 1
    if code in ("NL", "BE", "DE", "FR", "ES", "IT", "AT", "CH", "PL", "CZ", "DK", "SE", "NO", "ZA"): return 2
    if code in ("FI", "GR", "TR", "EG", "KE"): return 3
    if code == "IN": return 5.5
    if code in ("VN", "LA", "TH"): return 7
    if code in ("CN", "SG", "MY"): return 8
    if code in ("JP", "KR"): return 9
    if code == "NZ": return 12
    if code in ("BR", "AR", "UY"): return -3
    if code == "CL": return -4
    if code in ("PE", "CO"): return -5
    if code == "ID": return 7 if lon < 115 else 8 if lon < 125 else 9
    if code == "AU": return 8 if lon < 129 else 9.5 if lon < 141 else 10
    if code in ("US", "CA"): return -4 if lon > -87 else -5 if lon > -102 else -6 if lon > -115 else -7 if lon > -141 else -8
    if code == "MX": return -6
    return round(lon / 15)


def aerial_source(code, lat, lon):
    """An open aerial photo source of Tools/aerial_photo.py covering the point, or None."""
    if code == "NL": return "pdok"
    if code == "BE" and lat > 50.68: return "flanders"     # (Flanders: the north of Belgium)
    if code == "ES": return "pnoa"
    if code == "JP": return "gsi"
    if code == "US": return "nys" if 40.4 < lat < 45.1 and -79.8 < lon < -71.8 else "usgs"
    if code == "AU" and -37.6 < lat < -28.1 and 140.9 < lon < 153.7: return "nsw"
    return None


def get(url, data=None):
    req = urllib.request.Request(url, data=data, headers=UA)
    with urllib.request.urlopen(req, timeout=180) as r: return r.read()


def country(lat, lon):
    q = urllib.parse.urlencode({"format": "jsonv2", "lat": "%.5f" % lat, "lon": "%.5f" % lon, "zoom": 3, "accept-language": "en"})
    j = json.loads(get("https://nominatim.openstreetmap.org/reverse?" + q))
    code = (j.get("address", {}).get("country_code") or "").upper()
    if not code: sys.exit("no country at %.5f, %.5f (at sea?)" % (lat, lon))
    return code, NAMES.get(code, j.get("address", {}).get("country", code))


def osm_data(name, lat, lon, radius, force):
    path = os.path.join(MAPS, name + ".osm.gz")
    if os.path.exists(path) and not force: print("  OpenStreetMap data: %s already there" % os.path.relpath(path, ROOT)); return
    dlat = radius / 111320.0; dlon = radius / (111320.0 * math.cos(math.radians(lat)))
    s, w, n, e = lat - dlat, lon - dlon, lat + dlat, lon + dlon
    try:
        xml = get("https://api.openstreetmap.org/api/0.6/map?bbox=%.6f,%.6f,%.6f,%.6f" % (w, s, e, n))
    except Exception as err:      # the API's limit (50,000 nodes): the Overpass API instead
        print("  OSM API: %s; Overpass instead" % err)
        q = "[out:xml][timeout:300];(nwr(%.6f,%.6f,%.6f,%.6f););(._;>;);out meta;" % (s, w, n, e)
        xml = get("https://overpass-api.de/api/interpreter", urllib.parse.urlencode({"data": q}).encode())
        if b"<bounds" not in xml[:2000]:   # (Overpass leaves out the bounds the tools read)
            i = xml.index(b">", xml.index(b"<osm")) + 1
            xml = xml[:i] + (b'\n <bounds minlat="%.7f" minlon="%.7f" maxlat="%.7f" maxlon="%.7f"/>' % (s, w, n, e)) + xml[i:]
    with gzip.open(path, "wb") as f: f.write(xml)
    print("  OpenStreetMap data: %d kB -> %s" % (len(xml) // 1024, os.path.relpath(path, ROOT)))


def catalogue(name, city, code, cname, pop, lat, lon, area, force):
    src = open(CATALOG, encoding="utf-8").read()
    entry = ('        new MapInfo { Name = "%s", City = "%s", Country = "%s", Continent = "%s", Population = %d, Latitude = %.5f, Longitude = %.5f, '
             'UtcOffsetJune = %s%s, Area = "%s" },\n') % (
        name, city.replace('"', "'"), cname, CONTINENT.get(code, ""), pop, lat, lon,
        ("%g" % utc_offset_june(code, lat, lon)).replace(".5", ".5f"), ", LeftHandTraffic = true" if code in LEFT_HAND else "", area.replace('"', "'"))
    old = re.search(r'^        new MapInfo \{ Name = "%s",.*\n' % re.escape(name), src, re.M)
    if old:
        if not force: print("  catalogue: %s already in MapCatalog.cs" % name); return
        src = src[:old.start()] + entry + src[old.end():]
    else:
        start = src.index("public static readonly MapInfo[] Maps =")
        end = src.index("\n    };", start) + 1
        marker = "        // added with Tools/new_place.py\n"
        if marker not in src[start:end]: src = src[:end] + marker + src[end:]; end += len(marker)
        src = src[:end] + entry + src[end:]
    open(CATALOG, "w", encoding="utf-8").write(src)
    print("  catalogue: %s (%s%s, UTC%+g in June) in MapCatalog.cs" % (name, cname, ", left-hand traffic" if code in LEFT_HAND else "", utc_offset_june(code, lat, lon)))


def tool(*args):
    print("  $ python3 Tools/%s" % " ".join(args), flush=True)
    r = subprocess.run([sys.executable, os.path.join(ROOT, "Tools", args[0])] + list(args[1:]), cwd=ROOT)
    if r.returncode != 0: print("  (%s failed: the map goes on without it)" % args[0])
    return r.returncode == 0


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("name", help="the map's name: letters only, e.g. Valparaiso (trials use map=Name)")
    a.add_argument("lat", type=float); a.add_argument("lon", type=float)
    a.add_argument("--radius", type=float, default=500.0, help="half the side of the map's square (m; 100-1500)")
    a.add_argument("--city", help="the city's name as shown (default: the map's name)")
    a.add_argument("--population", type=int, default=0)
    a.add_argument("--area", help="a few words on the area, e.g. 'historic centre, the port'")
    a.add_argument("--skip", default="", help="steps to leave out: terrain,aerial,buildings,trees")
    a.add_argument("--force", action="store_true", help="replace the map's data and catalogue entry")
    a = a.parse_args()
    if not re.fullmatch(r"[A-Za-z]+", a.name): sys.exit("the name must be letters only (MapCatalog, the tools' file names)")
    if not 100 <= a.radius <= 1500: sys.exit("the radius must be 100-1500 m")
    skip = set(filter(None, a.skip.split(",")))
    print("%s: %.5f, %.5f, %.0f m around" % (a.name, a.lat, a.lon, a.radius))
    code, cname = country(a.lat, a.lon)
    osm_data(a.name, a.lat, a.lon, a.radius, a.force)
    catalogue(a.name, a.city or a.name, code, cname, a.population, a.lat, a.lon, a.area or "%.0f m around %.4f, %.4f" % (a.radius, a.lat, a.lon), a.force)
    done = ["OpenStreetMap", "catalogue"]
    if "terrain" not in skip and tool("terrain_height.py", a.name): done.append("terrain")
    src = aerial_source(code, a.lat, a.lon)
    if "aerial" not in skip:
        if src and tool("aerial_photo.py", a.name, "--source", src): done.append("aerial photo (%s)" % src)
        elif not src: print("  aerial photo: no open source known for %s (Tools/aerial_photo.py SOURCES)" % cname)
    if "buildings" not in skip:
        if code == "NL" and tool("bag3d_buildings.py", a.name): done.append("3D BAG buildings")
        elif code != "NL": print("  buildings: OpenStreetMap's (open 3D models: Tools/citygml_buildings.py, Tools/scan_buildings.py)")
    if "trees" not in skip and tool("city_data.py", a.name, "--layers", "trees"): done.append("trees")
    print("%s: %s. Try it: a trial with map=%s, or -experiment with map: %s" % (a.name, ", ".join(done), a.name, a.name))


if __name__ == "__main__":
    main()
