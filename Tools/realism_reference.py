#!/usr/bin/env python3
"""Real reference frames for the realism benchmark: still views from car dashcam videos of the CROWD dataset, one set
per simulator map, to compare the simulator's rendered views with. Runs on a machine that holds the videos; needs
ffmpeg and only the standard library (Python 3.8+).

    python3 Tools/realism_reference.py --mapping mapping.csv --inventory video_inventory.csv --out DIR \\
        [--per-map 60] [--per-video 6] [--time day|night] [--maps Delft,Tokyo] [--seed 1] [--jobs 4]

--mapping is CROWD's mapping.csv and --inventory its tools/video_inventory.py list (video, folder, duration, problem).
Writes DIR/<Map>/<videoid>_<seconds>.jpg (960 px wide) and DIR/manifest.csv; a map with fewer than 20 usable frames
gets none. The same seed gives the same choice, so
a re-run only extracts what is missing. Frames of a video skipped later stay in DIR but leave manifest.csv: read
the frames from the manifest. The frames are other people's YouTube footage: never commit or upload them.
"""
import argparse, csv, math, os, random, re, subprocess, sys
from concurrent.futures import ThreadPoolExecutor

# map name -> CROWD's locality, country, state ("" = any); the country keeps namesakes out (London in Canada)
MAPS = {
    "Eindhoven": ("Eindhoven", "Netherlands", ""),
    "Delft": ("Delft", "Netherlands", ""),
    "London": ("London", "United Kingdom", ""),
    "Barcelona": ("Barcelona", "Spain", ""),
    "Ghent": ("Ghent", "Belgium", ""),
    "Tokyo": ("Tokyo", "Japan", ""),
    "HoChiMinhCity": ("Ho Chi Minh City", "Vietnam", ""),
    "LuangPrabang": ("Luang Prabang", "Laos", ""),
    "Cairo": ("Cairo", "Egypt", ""),
    "Nairobi": ("Nairobi", "Kenya", ""),
    "Stellenbosch": ("Stellenbosch", "South Africa", ""),
    "NewYork": ("New York", "United States", "NY"),
    "Montreal": ("Montreal", "Canada", ""),
    "Boulder": ("Boulder", "United States", "CO"),
    "SaoPaulo": ("Sao Paulo", "Brazil", ""),
    "Montevideo": ("Montevideo", "Uruguay", ""),
    "Cusco": ("Cusco", "Peru", ""),
    "Sydney": ("Sydney", "Australia", ""),
    "Auckland": ("Auckland", "New Zealand", ""),
    "Wellington": ("Wellington", "New Zealand", ""),
}
CAR = "0"               # CROWD's vehicle_type (analysis.py VEHICLE_MAP): only a car's view matches the simulator's
MARGIN = 5              # s kept clear of a segment's ends (title fades, the cut itself)
FEWEST = 20             # a map with fewer frames gets none: too few to compare with
APART = 10              # s between two frames of one video, so that they are not the same view
TRIES = 8               # times tried in one video before it is given up
# What makes a frame unusable, by time of day: mean luminance under which it is near-black (a tunnel, a lens cap),
# spread of it under which it is blank (a fade, a title card), mean luminance under which an edge row or column of
# the thumbnail is a black bar, and the thumbnail's size. A street at night is dark, its sky and sides often darker
# than 16: with day's limits about a quarter of good night frames would go, and the set would be the brightly lit
# streets only. A painted black bar is all but 0, but only in a thumbnail fine enough not to mix the picture into it
LIMITS = {"day": (40, 12, 16, (32, 18)), "night": (20, 12, 2.5, (160, 90))}
# videos whose frames cannot be compared, seen by looking at them: a map drawn into the picture
SKIP_VIDEOS = {"UvyaGPYFdNI", "PFDwQDOSLvg", "uCmush78B0E"}
# and channels all of whose videos are so: a map and a frame drawn around the picture (London at night), a colour
# filter that turns the street teal and magenta (Tokyo at night)
SKIP_CHANNELS = {"UCi_jopWHC21r9AjcwkbZkqg", "UC-pn6bHquco2M82OoWlNxew"}


def segments(cell):
    """'[[0, 5],[7]]' as lists of numbers, one per video."""
    return [[float(x) for x in inner.split(",") if x.strip()] for inner in re.findall(r"\[([^\[\]]*)\]", cell)]


def flat(cell):
    return [x.strip() for x in cell.strip().strip("[]").split(",")]


def car_videos(rows, locality, country, state, night):
    """Video id -> [(start, end), ...] of the car videos' segments of the wanted time of day."""
    out = {}
    for r in rows:
        if r["locality"] != locality or r["country"] != country or (state and r["state"] != state):
            continue
        videos = flat(r["videos"])
        channels = flat(r.get("channel") or "")
        channels += [""] * (len(videos) - len(channels))
        for vid, channel, kind, tod, starts, ends in zip(videos, channels, flat(r["vehicle_type"]),
                                                         segments(r["time_of_day"]), segments(r["start_time"]),
                                                         segments(r["end_time"])):
            if kind == CAR and vid not in SKIP_VIDEOS and channel not in SKIP_CHANNELS:
                out.setdefault(vid, []).extend((s, e) for d, s, e in zip(tod, starts, ends) if int(d) == night)
    return {v: s for v, s in out.items() if s}


def read_inventory(path):
    """Video id -> (file, length in s or 0), and every folder that holds videos."""
    files, folders = {}, []
    with open(path, newline="", encoding="utf-8") as f:
        for r in csv.DictReader(f):
            if r["folder"] not in folders:
                folders.append(r["folder"])
            if "unreadable" not in r["problem"] and r["video"] not in files:
                files[r["video"]] = (os.path.join(r["folder"], r["video"] + ".mp4"), float(r["duration"] or 0))
    return files, folders


def find(vid, files, folders):
    """The video's file and length; looks in the other folders when it has moved since the inventory."""
    path, length = files.get(vid, ("", 0))
    if os.path.exists(path):
        return path, length
    for folder in folders:
        path = os.path.join(folder, vid + ".mp4")
        if os.path.exists(path):
            return path, length
    return None


class Video:
    def __init__(self, vid, path, length, spans, seed):
        self.vid, self.path, self.taken, self.dead = vid, path, [], False
        rng = random.Random(seed)
        self.rank = rng.random()        # its turn among the videos; unchanged when another video is skipped
        times = set()
        for start, end in spans:
            end = min(end, length) if length else end
            times.update(range(math.ceil(start + MARGIN), math.floor(end - MARGIN) + 1))
        self.times = sorted(times)
        rng.shuffle(self.times)


def reason(raw, w, time):
    """Why a w-wide grey thumbnail cannot be used ("bars", "dark", "blank"), or "" when it can."""
    min_mean, min_spread, bar = LIMITS[time][:3]
    # bars on two opposite sides (letterbox, a picture set in a black frame) would count as part of the view
    for a, b in ((raw[:w], raw[-w:]), (raw[::w], raw[w - 1::w])):
        if max(sum(a) / len(a), sum(b) / len(b)) < bar:
            return "bars"
    mean = sum(raw) / len(raw)
    if mean < min_mean:
        return "dark"
    return "blank" if math.sqrt(sum((p - mean) ** 2 for p in raw) / len(raw)) < min_spread else ""


def usable(jpg, time):
    w, h = LIMITS[time][3]
    raw = subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-i", jpg, "-vf", "scale=%d:%d,format=gray" % (w, h),
                          "-f", "rawvideo", "-"], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE).stdout
    return bool(raw) and not reason(raw, w, time)


def extract(video, folder, time):
    """The video's next usable frame as (seconds, file), or None when it has none left."""
    tries = 0
    while video.times and tries < TRIES:
        t = video.times.pop(0)
        if any(abs(t - u) < APART for u in video.taken):
            continue
        jpg = os.path.join(folder, "%s_%d.jpg" % (video.vid, t))
        if not os.path.exists(jpg):
            tries += 1
            part = jpg + ".part.jpg"    # renamed when complete, so an interrupted run leaves no half frame
            subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-y", "-ss", str(t), "-i", video.path, "-an",
                            "-frames:v", "1", "-vf", "scale=960:-2", "-q:v", "3", part], stdin=subprocess.DEVNULL)
            if not os.path.exists(part):
                continue
            if not usable(part, time):
                os.remove(part)
                continue
            os.replace(part, jpg)
        video.taken.append(t)
        return t, jpg
    video.dead = True
    return None


def gather(videos, folder, wanted, per_video, time, pool):
    """Up to `wanted` frames, one per video per round; the per-video limit rises only when the videos run out."""
    frames, limit = [], per_video
    while len(frames) < wanted:
        alive = [v for v in videos if not v.dead]
        if not alive:
            break
        turn = sorted((v for v in alive if len(v.taken) < limit), key=lambda v: (len(v.taken), v.rank))
        if not turn:
            limit += 1
            continue
        turn = turn[:wanted - len(frames)]
        for video, got in zip(turn, pool.map(lambda v: extract(v, folder, time), turn)):
            if got:
                frames.append((video.vid,) + got)
    return frames


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--mapping", required=True)
    ap.add_argument("--inventory", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--per-map", type=int, default=60)
    ap.add_argument("--per-video", type=int, default=6)
    ap.add_argument("--time", choices=("day", "night"), default="day")
    ap.add_argument("--maps", default=",".join(MAPS))
    ap.add_argument("--seed", type=int, default=1)
    ap.add_argument("--jobs", type=int, default=4)
    a = ap.parse_args()
    names = [n for n in a.maps.split(",") if n]
    unknown = [n for n in names if n not in MAPS]
    if unknown:
        sys.exit("unknown maps: " + ", ".join(unknown))

    csv.field_size_limit(10 ** 9)       # a big city's cells run to hundreds of kB
    with open(a.mapping, newline="", encoding="utf-8") as f:
        rows = list(csv.DictReader(f))
    files, folders = read_inventory(a.inventory)
    os.makedirs(a.out, exist_ok=True)
    manifest = os.path.join(a.out, "manifest.csv")
    kept = []                           # the other maps' rows stay when only some are redone
    if os.path.exists(manifest):
        with open(manifest, newline="", encoding="utf-8") as f:
            kept = [r for r in csv.reader(f) if r and r[0] != "map" and r[0] not in names]

    with ThreadPoolExecutor(a.jobs) as pool:
        for name in names:
            spans = car_videos(rows, *MAPS[name], night=int(a.time == "night"))
            found = {v: find(v, files, folders) for v in spans}
            videos = [Video(v, f[0], f[1], spans[v], "%d/%s/%s" % (a.seed, name, v)) for v, f in found.items() if f]
            folder = os.path.join(a.out, name)
            os.makedirs(folder, exist_ok=True)
            frames = gather(videos, folder, a.per_map, a.per_video, a.time, pool)
            found_frames = len(frames)
            if found_frames < min(FEWEST, a.per_map):
                for _, _, jpg in frames:
                    os.remove(jpg)
                frames = []
                if not os.listdir(folder):
                    os.rmdir(folder)
            kept += [[name, vid, t, os.path.relpath(jpg, a.out)] for vid, t, jpg in sorted(frames)]
            most = max((len(v.taken) for v in videos), default=0)
            print("%s: %d frames, %d videos used of %d on disk, %d missing on disk%s%s" % (
                name, found_frames, sum(1 for v in videos if v.taken), len(videos), len(spans) - len(videos),
                ", up to %d per video" % most if most > a.per_video else "",
                (", SHORT of %d" % a.per_map if found_frames < a.per_map else "")
                + (", none kept" if found_frames and not frames else "")), flush=True)
            with open(manifest, "w", newline="", encoding="utf-8") as f:
                w = csv.writer(f)
                w.writerow(["map", "video", "seconds", "file"])
                w.writerows(kept)


if __name__ == "__main__":
    main()
