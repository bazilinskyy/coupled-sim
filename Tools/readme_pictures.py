"""Puts the README's pictures (ReadmeFiles/*.jpg) together from the renders of Tools/readme_pictures.sh.

Usage: python3 Tools/readme_pictures.py RENDERDIR [OUTDIR] [picture ...]
  RENDERDIR  the renders: RENDERDIR/r-RUN/view0.png, view1.png, ... (the -smokeShot cameras, in order) and
             camera*_Camera.png (the participants' own cameras), as readme_pictures.sh writes them
  OUTDIR     where the pictures go: an existing folder or a path with a / (default: the repository's ReadmeFiles)
  picture    the pictures to make (world or world.jpg); none: every one whose renders are there
Needs only Pillow. Takes seconds; the renders take hours (readme_pictures.sh). Each picture is a grid of panels,
each panel cropped to the grid's aspect ratio around its centre (or a given part of it) and scaled; JPEG quality 85.
Look at every picture before committing it: renders differ a little from run to run.
Not made here: shared_car.jpg, dashboard.jpg, thumbnail_demo_video.jpg (by hand); the top row of
detailed_vehicles.jpg is taken from the picture already in OUTDIR (or ReadmeFiles).
"""
import glob
import os
import sys

from PIL import Image, ImageDraw, ImageFont, ImageStat

HERE = os.path.dirname(os.path.abspath(__file__))
README_FILES = os.path.join(HERE, "..", "ReadmeFiles")
R = OUT = None


class Missing(Exception):
    pass


def _open(path, crop=None):
    if not path or not os.path.exists(path):
        raise Missing(os.path.relpath(path, R) if path else "?")
    im = Image.open(path).convert("RGB")
    if crop:  # (x0, y0, x1, y1) as fractions of the picture
        w, h = im.size
        im = im.crop((int(crop[0] * w), int(crop[1] * h), int(crop[2] * w), int(crop[3] * h)))
    return im


def view(run, i, crop=None):
    """the run's i-th -smokeShot picture"""
    return _open(os.path.join(R, "r-" + run, "view%d.png" % i), crop)


def file(run, name, crop=None):
    return _open(os.path.join(R, "r-" + run, name), crop)


def own(run, crop=None):
    """the participant's own view: the first camera*Camera.png (not the overlay's ClearCamera)"""
    fs = sorted(f for f in glob.glob(os.path.join(R, "r-" + run, "camera*Camera.png")) if "ClearCamera" not in f)
    return _open(fs[0] if fs else os.path.join(R, "r-" + run, "camera*_Camera.png"), crop)


def brightest(run):
    """the brightest camera*_Main_Camera.png (the town's driver view, not a dark one of another camera)"""
    fs = sorted(glob.glob(os.path.join(R, "r-" + run, "camera*_Main_Camera.png")))
    if not fs:
        raise Missing("r-%s/camera*_Main_Camera.png" % run)
    return max((_open(f) for f in fs), key=lambda im: ImageStat.Stat(im.convert("L")).mean[0])


def fit(t, w, h):
    """crop to w:h around the centre, then scale to w x h"""
    tw, th = t.size
    a = w / h
    if tw / th > a:
        nw = int(th * a); t = t.crop(((tw - nw) // 2, 0, (tw - nw) // 2 + nw, th))
    else:
        nh = int(tw / a); t = t.crop((0, (th - nh) // 2, tw, (th - nh) // 2 + nh))
    return t.resize((w, h), Image.LANCZOS)


def zoom_fit(t, w, h, zoom=1.0, cx=0.5, cy=0.5):
    """crop to w:h, zoomed in by zoom around (cx, cy) (fractions of the picture), then scale to w x h"""
    tw, th = t.size
    a = w / h
    cw, ch = (th * a, th) if tw / th > a else (tw, tw / a)
    cw /= zoom; ch /= zoom
    x0 = min(max(cx * tw - cw / 2, 0), tw - cw); y0 = min(max(cy * th - ch / 2, 0), th - ch)
    return t.crop((int(x0), int(y0), int(x0 + cw), int(y0 + ch))).resize((w, h), Image.LANCZOS)


def grid(cols, w, h, tiles, zoomed=False):
    """tiles in rows of cols, each w x h; zoomed: tiles are (picture, zoom, cx, cy) or pictures, cut by zoom_fit"""
    rows = (len(tiles) + cols - 1) // cols
    o = Image.new("RGB", (cols * w, rows * h))
    for k, t in enumerate(tiles):
        if zoomed:
            t = zoom_fit(t[0], w, h, *t[1:]) if isinstance(t, tuple) else zoom_fit(t, w, h)
        else:
            t = fit(t, w, h)
        o.paste(t, ((k % cols) * w, (k // cols) * h))
    return o


def rows(spec):
    """spec: [(w, h, [tiles]), ...] rows of w x h tiles, top to bottom"""
    W = max(w * len(ts) for w, h, ts in spec)
    o = Image.new("RGB", (W, sum(h for w, h, ts in spec)))
    y = 0
    for w, h, ts in spec:
        for k, t in enumerate(ts):
            o.paste(fit(t, w, h), (k * w, y))
        y += h
    return o


def stack(w, tiles):
    """each picture under the one before, scaled to the full width w (line-ups: nothing cut off at the sides)"""
    rs = [x.resize((w, int(x.size[1] * w / x.size[0])), Image.LANCZOS) for x in tiles]
    o = Image.new("RGB", (w, sum(r.size[1] for r in rs)))
    y = 0
    for r in rs:
        o.paste(r, (0, y)); y += r.size[1]
    return o


def kept(name, box):
    """part of the picture already there (OUTDIR, else ReadmeFiles): what has no recipe"""
    for d in (OUT, README_FILES):
        p = os.path.join(d, name)
        if os.path.exists(p):
            return Image.open(p).convert("RGB").crop(box)
    raise Missing(name + " (kept from the committed picture)")


def pedestrians():
    """the line-up cut out, with a label under each person"""
    im = view("peds", 0)  # 3200 x 1800; the people stand between x 300..2860, y 720..930
    crop = im.crop((260, 650, 2900, 960))
    w, h = crop.size
    out = Image.new("RGB", (w, h + 70), (245, 245, 243))
    out.paste(crop, (0, 0))
    d = ImageDraw.Draw(out)
    f = None
    for name in ("/System/Library/Fonts/Helvetica.ttc", "Helvetica.ttc", "Arial.ttf", "DejaVuSans.ttf"):
        try:
            f = ImageFont.truetype(name, 26); break
        except OSError:
            pass
    f = f or ImageFont.load_default()
    labels = ["girl", "boy"] + ["woman"] * 5 + ["man"] * 7
    xs = [176, 264, 362, 460, 563, 656, 746, 836, 937, 1038, 1141, 1243, 1321, 1395]  # in a 1600-wide preview
    for x, label in zip(xs, labels):
        cx = x * 2 - 260
        d.text((cx - d.textlength(label, font=f) / 2, h + 18), label, fill=(40, 40, 40), font=f)
    return out.resize((w * 3 // 4, (h + 70) * 3 // 4), Image.LANCZOS), dict(quality=88)


def xosc_frame(n):
    ds = sorted(glob.glob(os.path.join(R, "r-xosc", "*g-*")))
    return file("xosc", os.path.join(os.path.basename(ds[-1]) if ds else "g-*", "frame_%06d.jpg" % n)).crop((0, 0, 868, 488))


C = (0.22, 0.14, 0.94, 0.86)  # eHMI pictures: the car and the kerb
PICTURES = {
    "agents": lambda: stack(1800, [view("lu-agents", 0, crop=(0.0, 0.26, 1.0, 0.56)), view("lu-animals", 0, crop=(0.0, 0.22, 1.0, 0.52))]),
    "aerial_photos": lambda: grid(2, 800, 450, [view("aer-delft-off", 0), view("aer-delft", 0), view("aer-bcn", 0), view("aer-bcn", 1)]),
    "animals": lambda: grid(3, 600, 338, [view("animals-ghent", 0), view("animals-ghent2", 0), view("animals-ghent2", 1)]),
    "building_walls": lambda: grid(1, 1200, 450, [view("facade-london", 4), view("rwd-groundfloor", 0)]),
    "city_maps": lambda: grid(2, 640, 360, [view("cm-Eindhoven", 0), view("cm-Tokyo", 1), view("cm-NewYork", 1), view("cm-Sydney", 0)]),
    "city_maps_3dbag": lambda: grid(2, 800, 450, [view("bag-delft", 0), own("shelter-delft"), view("bag-ein-stop", 1), view("bag-ein-stop", 0, crop=(0.3, 0.0, 1.0, 0.7))]),
    "city_night": lambda: grid(2, 800, 450, [view("night-ny", 2), view("night-sydney", 0)]),
    "citygml_newyork_montreal": lambda: grid(2, 800, 450, [view("citygml-ny", 1), view("citygml-mtl", 1)]),
    "cyclist": lambda: grid(2, 600, 450, [view("bike-ghent", 0, crop=(0.0, 0.0, 0.75, 1.0)), view("bike-ghent", 3, crop=(0.25, 0.0, 1.0, 1.0))]),
    "detailed_vehicles": lambda: rows([(1800, 630, [kept("detailed_vehicles.jpg", (0, 0, 1800, 630))]),
                                       (600, 338, [own("drv-corolla"), own("drv-daf"), view("bus-top", 0)])]),
    "drones": lambda: grid(3, 640, 360, [(file("drone1", "camera5_Camera.png"), 1.9, 0.5, 0.6), (view("drone2", 0), 1.4, 0.5, 0.47),
                                         (view("drone2", 1), 1.8, 0.469, 0.463)], zoomed=True),
    "ehmi_designs": lambda: grid(2, 640, 360, [view("eh3-" + n, 0, crop=C) for n in ("hood", "top", "bumper", "road")]),
    "facade_styles": lambda: grid(2, 720, 405, [view("facade-delft", 1), view("facade-london", 0)]),
    "graphics_overview": lambda: grid(2, 800, 450, [view("gfx-aer-bcn", 0), view("gfx-aer-delft", 0), view("gfx-ghent", 0), view("gfx-ein-night", 1)]),
    "highway_a270": lambda: grid(3, 600, 338, [view("hw-a270", 3), view("hw-a270", 4), view("hw-a270", 2)]),
    "highway_hudson_us36": lambda: grid(3, 600, 338, [view("hw-hudson", 0), view("hw-hudson", 1), view("hw-us36", 0)]),
    "incar_displays": lambda: grid(2, 800, 450, [brightest("disp-b"), brightest("tor-b")]),
    "instrument_cluster": lambda: grid(2, 900, 450, [view("cluster2", 0), own("cluster2")]),
    "live_reflections": lambda: grid(2, 800, 450, [view("refl-off", 1), view("refl-on", 1)]),
    "night_view": lambda: grid(2, 800, 450, [view("town-night", 4), view("town-night", 0)]),
    "night_windows": lambda: grid(2, 800, 450, [view("nightwin-delft", 0), view("nightwin-delft", 1)]),
    "opendrive_gridtown": lambda: grid(2, 720, 405, [view("grid1", 0), view("grid1", 2)]),
    "openscenario_video": lambda: grid(2, 480, 270, [xosc_frame(n) for n in (2, 14, 45, 58)], zoomed=True),
    "overview": lambda: grid(3, 600, 338, [view("ov-ein", 0), view("ov-tokyo", 2), view("bike-ghent", 0), view("rain-london", 0), view("night-bcn", 0), view("ov-bus", 1)]),
    "pedestrian_group": lambda: grid(1, 960, 540, [view("pedgroup", 2)]),
    "pedestrians": pedestrians,
    "real_world_data": lambda: grid(3, 600, 338, [view("rwd-signs2", 1), view("rwd-groundfloor", 0), view("rwd-ein-top", 0), view("rwd-wellington", 0), view("rwd-delft-night", 0), view("gfx-aer-bcn", 0)]),
    "replay": lambda: grid(2, 960, 540, [file("replay", "replay0.png"), file("replay", "replay1.png")]),
    "response_panel": lambda: grid(1, 800, 450, [own("response-montreal", crop=(0.1, 0.15, 0.9, 0.95))]),
    "right_hand_drive": lambda: grid(2, 800, 450, [view("rhd-london", 0), own("rhd-london", crop=(0.0, 0.2, 1.0, 0.92))]),
    "road_details": lambda: grid(3, 640, 360, [view("rdp-dry", 0), view("rd-rain-Ghent", 0), view("rd-night-Ghent", 0)]),
    "road_surfaces": lambda: grid(3, 600, 338, [view("surf-delft", 1), view("surf-ghent", 2, crop=(0.0, 0.0, 0.93, 1.0)), view("surf-ghent", 4)]),
    "snow_wind": lambda: grid(2, 800, 450, [view("snow-delft", 0), view("snow-london", 0), view("snow-london", 2), view("rain-london", 1)]),
    "take_over_request": lambda: grid(1, 960, 540, [brightest("tor-b")]),
    "tokyo_plateau": lambda: grid(1, 1200, 675, [view("tokyo-plateau", 2)]),
    "traffic_lights_map": lambda: grid(2, 960, 540, [view("sig-ein", 2), view("sig-ein", 1), view("sig-bcn", 0), view("sig-lon", 0, crop=(0.0, 0.0, 0.82, 0.92))]),
    "traffic_signs": lambda: grid(3, 600, 338, [view("rwd-signs2", 1), view("rwd-signs2", 4), view("rwd-signs2", 6)]),
    "traffic_turn_arrows": lambda: grid(2, 800, 450, [view("sig-arrow", 0, crop=(0.36, 0.24, 0.64, 0.52)), view("sig-arrow", 1)]),
    "vehicle_range": lambda: stack(1800, [view("vr-cars1", 0, crop=(0.1, 0.22, 0.98, 0.58)), view("vr-cars2", 0, crop=(0.1, 0.22, 0.98, 0.58)),
                                          view("vr-trucks1", 0, crop=(0.1, 0.18, 0.98, 0.58)), view("vr-trucks2", 0, crop=(0.1, 0.18, 0.98, 0.58))]),
    "weather": lambda: grid(5, 384, 216, [view("wx-" + w, 0) for w in ("Clear", "Overcast", "HeavyRain", "Fog", "Night")]),
    "windshield_ehmi": lambda: view("ws5", 1),  # the full render, 2936 x 1362
    "world": lambda: grid(2, 800, 450, [view("world2", 0), view("world2", 1)]),
}


def main(argv):
    global R, OUT
    if len(argv) < 2 or argv[1] in ("-h", "--help"):
        print(__doc__.strip()); return 2
    R = os.path.abspath(argv[1])
    rest = argv[2:]
    if rest and (os.path.isdir(rest[0]) or "/" in rest[0] or os.sep in rest[0]):
        OUT = os.path.abspath(rest.pop(0))
    else:
        OUT = os.path.abspath(README_FILES)
    names = [os.path.basename(n).replace(".jpg", "") for n in rest]
    for n in names:
        if n not in PICTURES:
            print("no recipe for %s; pictures: %s" % (n, " ".join(sorted(PICTURES)))); return 2
    os.makedirs(OUT, exist_ok=True)
    done = 0
    for name in names or sorted(PICTURES):
        try:
            o = PICTURES[name]()
        except Missing as e:
            print("skip %s.jpg: no %s" % (name, e)); continue
        o, opts = o if isinstance(o, tuple) else (o, dict(quality=85, optimize=True))
        o.save(os.path.join(OUT, name + ".jpg"), **opts)
        print("wrote %s.jpg %dx%d" % (name, *o.size)); done += 1
    print("%d pictures in %s" % (done, OUT))
    return 0 if done else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
