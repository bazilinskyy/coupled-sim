#!/usr/bin/env python3
"""Realism benchmark, the rendered side: a drive (by day, or with --light night by night) through every city map seen as a dashcam sees it, cut into
frames that Tools/realism_images.py compares with real dashcam frames of the same cities (Tools/realism_reference.py).

    python3 Tools/realism_views.py render --project ~/repos/coupled-sim-bench --unity ~/unity/6000.6.9f1/Editor/Unity \\
        --out ~/realism-views [--maps Ghent,Tokyo] [--light day|night] [--starts 2] [--seconds 75] [--every 2.5] [--port 7796]
        [--lock-gate F --lock-editor F] [--ffmpeg ffmpeg]
    python3 Tools/realism_views.py starts --project . [--maps Ghent] [--starts 3]     (the start points only)
    python3 Tools/realism_views.py selftest                                           (the parts that need no Unity)

`render` writes OUT/DATE/views/<Map>/<Map>-s<k>_<nn>.jpg (960 px wide), OUT/DATE/video/<Map>-s<k>.mp4 and
OUT/DATE/views.json. Each map is driven from several places: its own start, then points on its car streets chosen from
the map's OpenStreetMap file with a fixed seed, so that every run looks at the same streets and a change in the numbers
is a change in the simulator; the first drive is at 11:00 under a clear sky, the second at 15:00 under cloud, and so on
in turn. With --light night the same streets are driven at 22:00, under a clear sky and in light rain in turn (give it
another --out than the day's, as the frames have the same names). A frame that shows the same as the one before (the car waits at a red light) is left out.
"""
import argparse, datetime, fcntl, gzip, json, math, os, random, re, shutil, subprocess, sys, time
from pathlib import Path

# the camera: at a dashcam's height over the front of the car (no bonnet or cabin in the picture, which differ from
# car to car in real footage and are cut off there too), 70° vertical, tilted 10° up as real dashcams are: in CROWD's
# frames the road begins 70% down the picture and the sky ends at 47% (medians); at 10° up the rendered views have
# them at 66% and 45%, at 2° down they had them at 51% and 33%
CAMERA = "dashcam=rel:0,1.3,2.2,0,-10,70"
SIZE = "960x540"
FPS = 10                       # frames rendered per game second (the simulation steps with them: 0.1 s steps)
WARM_UP = 8                    # game seconds before the recording (traffic has set off, the car is at speed)
SUMMER_SOUTH = "01-20"         # the date for maps south of 25° S: 21 June, the default, is their winter (bare trees)
STREETS = ("primary", "secondary", "tertiary", "unclassified", "residential")
# mean difference (of 255) of two 32x18 grey thumbnails under which the view is the same; a night picture is mostly
# dark, so two different views of it differ by less
SAME_VIEW = {"day": 2.0, "night": 1.0}
IGNORED_EXCEPTIONS = ("DllNotFoundException: UnityOpenXR",)


def catalog(project):
    """The maps of MapCatalog.cs: name, latitude and longitude of the centre."""
    text = (Path(project) / "Assets/Scripts/Maps/MapCatalog.cs").read_text(encoding="utf-8")
    return [(m.group(1), float(m.group(2)), float(m.group(3)))
            for m in re.finditer(r'new MapInfo \{ Name = "(\w+)".*?Latitude = (-?[\d.]+), Longitude = (-?[\d.]+)', text)]


def metres(a, b):
    """Distance of two (lat, lon) points, flat-earth (a map is a few kilometres wide)."""
    k = math.cos(math.radians(a[0]))
    return 111320.0 * math.hypot(a[0] - b[0], (a[1] - b[1]) * k)


def starts(project, name, centre, count, seed=1):
    """Start points on the map's car streets: (lat, lon, heading), the same for a seed. Within 150-700 m of the map's
    centre (a map can reach far out along a corridor, where there is little to see and a route soon ends), 250 m apart,
    not in tunnels or on bridges."""
    path = Path(project) / "Assets/StreamingAssets/Maps" / f"{name}.osm.gz"
    if count <= 0 or not path.exists():
        return []
    text = gzip.open(path, "rt", encoding="utf-8").read()
    nodes = {}
    for m in re.finditer(r"<node\b[^>]*>", text):    # (the attributes come in any order)
        tag = m.group(0)
        i, la, lo = (re.search(rf'\b{k}=["\'](-?[\d.]+)["\']', tag) for k in ("id", "lat", "lon"))
        if i and la and lo:
            nodes[i.group(1)] = (float(la.group(1)), float(lo.group(1)))
    candidates = []
    for w in re.finditer(r"<way\b.*?</way>", text, re.S):
        body = w.group(0)
        tags = dict(re.findall(r'<tag k=["\']([^"\']+)["\'] v=["\']([^"\']*)["\']', body))
        if tags.get("highway") not in STREETS or tags.get("tunnel") or tags.get("bridge") or tags.get("access") in ("no", "private"):
            continue
        refs = [nodes[r] for r in re.findall(r'<nd ref=["\'](-?\d+)["\']', body) if r in nodes]
        if len(refs) < 2 or sum(metres(a, b) for a, b in zip(refs, refs[1:])) < 60:
            continue    # (a stub: the car would be at a junction at once)
        i = len(refs) // 2 - (len(refs) % 2 == 0)
        a, b = refs[i], refs[i + 1]
        if 150 <= metres(a, centre) <= 700:
            heading = math.degrees(math.atan2((b[1] - a[1]) * math.cos(math.radians(a[0])), b[0] - a[0])) % 360
            candidates.append((round(a[0], 6), round(a[1], 6), round(heading)))
    candidates.sort()
    random.Random(f"{name}/{seed}").shuffle(candidates)
    chosen = []
    for c in candidates:
        if all(metres(c, d) >= 250 for d in chosen):
            chosen.append(c)
        if len(chosen) == count:
            break
    return chosen


# the drives of a map differ in light too, as real recordings do: by day late morning under a clear sky and afternoon
# under cloud, by night a dry and a wet evening
CONDITIONS = {"day": ("time=11:00;weather=Clear", "time=15:00;weather=Overcast"),
              "night": ("time=22:00;weather=Clear", "time=22:00;weather=LightRain")}


def scenes(project, wanted, n_starts, seconds, light="day"):
    out = []
    for name, lat, lon in catalog(project):
        if wanted and name not in wanted:
            continue
        places = [""] + [f";start={la},{lo},{h}" for la, lo, h in starts(project, name, (lat, lon), n_starts - 1)]
        for k, place in enumerate(places):
            params = f"map={name};{CONDITIONS[light][k % len(CONDITIONS[light])]}" + (f";date={SUMMER_SOUTH}" if lat < -25 else "") + place
            out.append({"map": name, "run": f"s{k}", "params": params, "seconds": seconds})
    return out


def run_unity(sc, args, log):
    """One drive, rendered (as Tools/realism_check.py runs its scenes). Returns the video."""
    videos = Path(args.project) / "ExperimentLogs" / "Videos"
    shutil.rmtree(videos, ignore_errors=True)
    cmd = [args.unity, "-batchmode", "-projectPath", str(args.project), "-executeMethod", "SmokeTest.Run",
           "-netPort", str(args.port), "-smokeStartTimeout", "2400", "-smokeOut", str(log.with_suffix("")), "-logFile", str(log),
           "-smokeGameSeconds", str(WARM_UP + sc["seconds"] + 4), "-smokeSeconds", "6000", "-smokeExperiment", "4", "-smokeRole", "0",
           "-smokeParams", sc["params"], "-autopilot", "40", "-driverCar", "ToyotaCorolla", "-debugTraffic",
           "-videoCams", args.camera, "-videoStart", str(WARM_UP), "-videoSeconds", str(sc["seconds"]), "-videoFps", str(FPS),
           "-videoSize", SIZE, "-videoCrf", "18", "-videoAudio", "0", "-ffmpeg", shutil.which(args.ffmpeg) or args.ffmpeg]
    try:
        for attempt in range(3):    # (Unity now and then crashes within seconds of starting, in its licensing thread)
            for f in ("Temp/UnityLockfile", "Library/EditorInstance.json"):
                try: os.remove(Path(args.project) / f)
                except FileNotFoundError: pass
            begun = time.monotonic()
            code = subprocess.run(cmd, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=7200).returncode
            if code >= 0 or time.monotonic() - begun > 60: break
            print(f"{sc['map']} {sc['run']}: Unity crashed while starting (signal {-code}, attempt {attempt + 1})", flush=True)
    except subprocess.TimeoutExpired:
        pass
    found = sorted(videos.glob("*dashcam*.mp4"), key=lambda p: p.stat().st_mtime) if videos.exists() else []
    return found[-1] if found else None


class GpuLocks:
    """A workstation's GPU locks, as Tools/realism_check.py takes them per scene (the editor lock shared, through the
    gate), but kept from one drive to the next: a job that needs the GPU to itself often runs in between, and forty
    drives would each wait for one. It is handed over as soon as someone waits at the gate."""
    def __init__(self, gate, editor):
        self.gate, self.editor, self.held = gate, editor, None

    def take(self):
        if not self.editor:
            return
        if self.held and self.gate:
            with open(self.gate, "w") as g:
                try:
                    fcntl.flock(g, fcntl.LOCK_EX | fcntl.LOCK_NB)   # (free: nobody waits)
                    return
                except OSError:
                    self.release()
        if not self.held:
            g = open(self.gate, "w") if self.gate else None
            if g: fcntl.flock(g, fcntl.LOCK_EX)
            self.held = open(self.editor, "w")
            fcntl.flock(self.held, fcntl.LOCK_SH)
            if g: g.close()

    def release(self):
        if self.held:
            self.held.close()
            self.held = None


def cut_frames(video, folder, prefix, every, ffmpeg, light="day"):
    """The video's frame every `every` seconds as jpg, without the ones that show the same as the frame kept before."""
    folder.mkdir(parents=True, exist_ok=True)
    for old in folder.glob(f"{prefix}_*.jpg"):
        old.unlink()
    tmp = folder / f".{prefix}"
    shutil.rmtree(tmp, ignore_errors=True); tmp.mkdir()
    base = [ffmpeg, "-nostdin", "-v", "error", "-y", "-i", str(video), "-vf"]
    subprocess.run(base + [f"fps=1/{every}", "-q:v", "3", str(tmp / "%03d.jpg")], stdin=subprocess.DEVNULL, check=False)
    grey = subprocess.run(base + [f"fps=1/{every},scale=32:18,format=gray", "-f", "rawvideo", "-"], stdin=subprocess.DEVNULL, capture_output=True).stdout
    kept, last = 0, None
    for i, f in enumerate(sorted(tmp.glob("*.jpg"))):
        thumb = grey[i * 576:(i + 1) * 576]
        if last is not None and len(thumb) == 576 and same_view(thumb, last, light):
            continue
        last = thumb if len(thumb) == 576 else last
        kept += 1
        f.rename(folder / f"{prefix}_{kept:02d}.jpg")
    shutil.rmtree(tmp, ignore_errors=True)
    return kept


def same_view(a, b, light="day"):
    return sum(abs(x - y) for x, y in zip(a, b)) / len(a) < SAME_VIEW[light]


def log_measures(text):
    speeds = [float(v) for v in re.findall(r"TrafficDebug: participant t=[\d.]+ .*? v=([\d.]+)", text)]
    lines = text.splitlines()
    # (not the editor's own, e.g. its search index at start-up: their stack has no line of the simulator's code)
    exceptions = [l for i, l in enumerate(lines) if re.match(r"^\w+Exception\b", l) and not l.startswith(IGNORED_EXCEPTIONS)
                  and not ("UnityEditor." in "\n".join(lines[i + 1:i + 6]) and "Assets/" not in "\n".join(lines[i + 1:i + 6]))]
    return {"mean_kmh": round(3.6 * sum(speeds) / len(speeds), 1) if speeds else None,
            "standing_s": sum(1 for v in speeds if v < 0.5), "exceptions": len(exceptions), "compile_errors": text.count("error CS"),
            "no_route": "no route from here" in text}


def selftest(project):
    """The parts that need no Unity, on the repository's own maps."""
    failed = []
    def check(name, ok):
        print(("OK    " if ok else "FAIL  ") + name)
        if not ok: failed.append(name)
    maps = catalog(project)
    check("the catalog's maps are read", len(maps) >= 20 and all(-90 < la < 90 and -180 < lo < 180 for _, la, lo in maps))
    check("a degree of latitude is 111 km", abs(metres((51, 5), (52, 5)) - 111320) < 1)
    sc = scenes(project, {"Ghent", "Sydney"}, 3, 75)
    check("three drives per map, in turn clear and overcast", [s["run"] for s in sc] == ["s0", "s1", "s2"] * 2
          and "weather=Clear" in sc[0]["params"] and "weather=Overcast" in sc[1]["params"] and "weather=Clear" in sc[2]["params"])
    check("the map's own start first, then street points", "start=" not in sc[0]["params"] and "start=" in sc[1]["params"])
    check("summer south of 25° S only", all(("date=" in s["params"]) == (s["map"] == "Sydney") for s in sc))
    for name, lat, lon in maps:
        a, b = starts(project, name, (lat, lon), 2), starts(project, name, (lat, lon), 2)
        check(f"{name}: two street points near the centre, the same each time",
              len(a) == 2 and a == b and all(150 <= metres(p, (lat, lon)) <= 700 for p in a) and metres(a[0], a[1]) >= 250)
    night = scenes(project, {"Ghent", "Sydney"}, 3, 75, "night")
    check("by night the same drives at 22:00, clear and light rain in turn",
          [s["params"].split(";", 3)[3:] for s in night] == [s["params"].split(";", 3)[3:] for s in sc]
          and all("time=22:00" in s["params"] for s in night)
          and "weather=Clear" in night[0]["params"] and "weather=LightRain" in night[1]["params"])
    grey = bytes([100] * 576)
    check("the same view is left out, another is kept", same_view(grey, bytes([101] * 576)) and not same_view(grey, bytes([110] * 576))
          and same_view(grey, grey, "night") and not same_view(grey, bytes([102] * 576), "night"))
    check("a drive's log is measured", log_measures("TrafficDebug: participant t=1.0 at (0,0) heading 0 v=10.0 off=0\n"
          "TrafficDebug: participant t=2.0 at (0,0) heading 0 v=0.0 off=0\nNullReferenceException: x\n  at Foo () in Assets/A.cs\n"
          "ArgumentOutOfRangeException: y\n  at UnityEditor.Search.SearchDatabase.X ()\n")
          == {"mean_kmh": 18.0, "standing_s": 1, "exceptions": 1, "compile_errors": 0, "no_route": False})
    print("selftest " + ("FAILED" if failed else "passed"))
    return 1 if failed else 0


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    for name in ("render", "starts"):
        p = sub.add_parser(name)
        p.add_argument("--project", required=True, type=Path)
        p.add_argument("--maps", help="comma-separated map names (default: all of MapCatalog.cs)")
        p.add_argument("--starts", type=int, default=2, help="drives per map: the map's own start and seeded street points")
        if name == "render":
            p.add_argument("--unity", required=True)
            p.add_argument("--out", required=True, type=Path)
            p.add_argument("--seconds", type=int, default=75, help="game seconds recorded per drive")
            p.add_argument("--every", type=float, default=2.5, help="seconds between frames")
            p.add_argument("--light", choices=("day", "night"), default="day")
            p.add_argument("--camera", default=CAMERA)
            p.add_argument("--port", type=int, default=7796)
            p.add_argument("--ffmpeg", default="ffmpeg")
            p.add_argument("--lock-gate"); p.add_argument("--lock-editor")
    sub.add_parser("selftest").add_argument("--project", type=Path, default=Path(__file__).resolve().parent.parent)
    args = ap.parse_args()
    if args.cmd == "selftest":
        return selftest(args.project)
    wanted = set(args.maps.split(",")) if args.maps else None

    if args.cmd == "starts":
        for name, lat, lon in catalog(args.project):
            if not wanted or name in wanted:
                print(name, starts(args.project, name, (lat, lon), args.starts - 1))
        return 0

    day = datetime.date.today().isoformat()
    out = args.out / day
    (out / "video").mkdir(parents=True, exist_ok=True); (out / "logs").mkdir(exist_ok=True)
    commit = subprocess.run(["git", "-C", str(args.project), "log", "--oneline", "-1"], capture_output=True, text=True).stdout.strip()
    results = {}
    locks = GpuLocks(args.lock_gate, args.lock_editor)
    for sc in scenes(args.project, wanted, args.starts, args.seconds, args.light):
        tag = f"{sc['map']}-{sc['run']}"
        log = out / "logs" / f"{tag}.log"
        locks.take()
        video = run_unity(sc, args, log)
        m = log_measures(log.read_text(encoding="utf-8", errors="replace") if log.exists() else "")
        m["params"] = sc["params"]; m["frames"] = 0
        if video:
            kept = out / "video" / f"{tag}.mp4"
            shutil.copy2(video, kept)
            m["frames"] = cut_frames(kept, out / "views" / sc["map"], tag, args.every, shutil.which(args.ffmpeg) or args.ffmpeg, args.light)
        results[tag] = m
        print(f"{tag}: {m['frames']} frames, {m['mean_kmh']} km/h, standing {m['standing_s']} s"
              + (", NO VIDEO" if not video else "") + (f", {m['exceptions']} exceptions" if m["exceptions"] else "")
              + (", no route from its start" if m["no_route"] else ""), flush=True)
    locks.release()
    (out / "views.json").write_text(json.dumps({"date": day, "commit": commit, "camera": args.camera, "light": args.light, "runs": results}, indent=1))
    per_map = {}
    for tag, m in results.items():
        per_map[tag.rsplit("-", 1)[0]] = per_map.get(tag.rsplit("-", 1)[0], 0) + m["frames"]
    print("frames per map:", ", ".join(f"{k} {v}" for k, v in per_map.items()))
    return 1 if any(v == 0 for v in per_map.values()) else 0


if __name__ == "__main__":
    sys.exit(main())
