#!/usr/bin/env python3
"""Realism images: compares rendered dashcam-like frames of each city map with real dashcam frames of the same city,
and gives every map numbers that should fall as the simulator gets more realistic (feature distance, class mix) or move
towards the real ones (sense of place, told apart, low-level look), what is in the street: people and vehicles as
an object detector counts them, and how its trees and grass look: their brightness, saturation and hue.

    ~/realism-bench/.venv/bin/python realism_images.py --real DIR --sim DIR --out DIR [--previous report.json]
        [--device cuda|cpu] [--maps Eindhoven,NewYork] [--batch 8]
    python3 realism_images.py --selftest      (the measures on made-up data, no models; needs numpy for most of them)

DIR has one folder per map with jpg/png frames (Eindhoven, NewYork, HoChiMinhCity, ...); the maps in both are compared.
Name real frames <videoid>_<seconds>.jpg and rendered ones <run>_<n>.jpg, so that frames of one video or run are kept
together. Writes OUT/report.json and OUT/report.md; what was computed per frame is kept in OUT/../cache, so a nightly
run only computes new frames. Packages: realism_images_requirements.txt. Models come from Hugging Face on first use
(HF_HOME, else ~/realism-bench/hf). Run it from one process at a time per cache.
"""
import argparse, datetime, json, os, sys
from pathlib import Path

try:
    import numpy as np
except ImportError:             # --selftest still checks what needs no numpy
    np = None

FEATURE_MODEL = "facebook/dinov2-base"
SEGMENT_MODEL = "nvidia/segformer-b2-finetuned-cityscapes-1024-1024"
FEATURE_SIZE = (518, 294)       # width, height: 37 x 21 patches of 14 px, close to 16:9
SEGMENT_SIZE = (1024, 576)
DETECT_MODEL = "PekingU/rtdetr_v2_r50vd"    # RT-DETRv2, trained on COCO
DETECT_SIZE = (640, 640)        # width, height, as it was trained (the picture is stretched, the same on both sides)
DETECT_SCORE = 0.5              # a box counts from this confidence
MAX_BOXES = 100                 # kept per frame, the surest first
STATS_WIDTH = 480
CACHE_VERSION = "4"             # raise when a model, a size or a per-frame measure changes
MEAN, STD = (0.485, 0.456, 0.406), (0.229, 0.224, 0.225)
MIN_FREE_GB = 3                 # less free video memory than this: use the processor
PRESENT = 0.005                 # a frame "has" people or vehicles above this pixel share
SEEDS = 10                      # splits of the real set averaged for the noise floor

# the 19 Cityscapes classes (by train id) in the groups reported
GROUPS = (("road", (0,)), ("pavement", (1,)), ("building", (2, 3, 4)), ("street furniture", (5, 6, 7)),
          ("vegetation", (8, 9)), ("sky", (10,)), ("people", (11, 12)), ("vehicles", (13, 14, 15, 16, 17, 18)))
GROUP_NAMES = [n for n, _ in GROUPS]
STATS = ("luminance", "contrast", "colourfulness", "saturation", "edge_density")
# the road users counted, with the names a COCO detector may give them
KINDS = (("persons", ("person",)), ("bicycles", ("bicycle",)), ("motorcycles", ("motorcycle", "motorbike")),
         ("cars", ("car",)), ("buses", ("bus",)), ("trucks", ("truck",)))
KIND_NAMES = [n for n, _ in KINDS]
# the plants whose look is measured, by their Cityscapes class (its "terrain" is grass and bare earth), and what of them
PLANTS = (("trees", 8), ("grass", 9))
PLANT_LOOK = ("brightness", "saturation", "hue", "brightness_spread", "saturation_spread", "hue_spread")
PLANTS_SEEN = 0.01              # a frame says how a plant looks above this pixel share
FULL_OF_PLANTS = 0.40           # vegetation "fills" a frame above this pixel share
# how near a road user is, by the height of its box as a share of the compared picture's: a standing person some
# 40 m or more away is "far" (under 8%), within some 15 m "near" (20% and more)
SIZES = (("far", 0.0), ("middle", 0.08), ("near", 0.20))
SIZE_NAMES = [n for n, _ in SIZES]


# ---- the measures (pure functions) ----

def group_of(name):
    """The video or run a frame came from: its file name without the last _<seconds> or _<n>."""
    stem = Path(name).stem
    head, sep, tail = stem.rpartition("_")
    return head if sep and head and tail.replace(".", "", 1).isdigit() else stem


def kid(a, b):
    """Unbiased MMD^2 x1000 with the cubic kernel (x.y/d + 1)^3, for unit vectors scaled to length sqrt(d), so
    x.y/d is their cosine (left at length 1 the kernel is all but linear and sees only the two means)."""
    if len(a) < 2 or len(b) < 2:
        return None
    k = lambda x, y: (x @ y.T / x.shape[1] + 1.0) ** 3
    kaa, kbb, m, n = k(a, a), k(b, b), len(a), len(b)
    within = (kaa.sum() - np.trace(kaa)) / (m * (m - 1)) + (kbb.sum() - np.trace(kbb)) / (n * (n - 1))
    return float(1000 * (within - 2 * k(a, b).mean()))


def kid_floor(x, groups, seeds=SEEDS):
    """KID between two random halves of one set. Whole videos go to one half: frames of one video on both sides would
    make the halves look more alike than two sets of videos of a city are."""
    groups = np.asarray(groups)
    names = np.unique(groups)
    values = []
    for seed in range(seeds):
        rng = np.random.default_rng(seed)
        if len(names) >= 4:
            first = np.isin(groups, rng.permutation(names)[: len(names) // 2])
        else:
            first = np.zeros(len(x), bool)
            first[rng.permutation(len(x))[: len(x) // 2]] = True
        v = kid(x[first], x[~first])
        if v is not None:
            values.append(v)
    return float(np.mean(values)) if values else None


def unit(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-12)


def place_ranks(frames, centroids, own):
    """For each frame the rank (0 = nearest) of its own city's centroid among all cities' by cosine similarity."""
    sim = unit(frames) @ unit(centroids).T
    return (sim > sim[:, [own]]).sum(axis=1)


def ceiling_ranks(cities, groups, city):
    """place_ranks for one city's real frames, each against a centroid of its city without its own video (without
    only itself when the city has one video)."""
    x, g = cities[city], np.asarray(groups[city])
    names = sorted(cities)
    cents = np.stack([cities[c].mean(0) for c in names])
    own = names.index(city)
    ranks = []
    for i in range(len(x)):
        others = g != g[i]
        if not others.any():
            others = np.arange(len(x)) != i
        if not others.any():
            continue
        c = cents.copy()
        c[own] = x[others].mean(0)
        ranks.append(int(place_ranks(x[i:i + 1], c, own)[0]))
    return np.array(ranks)


def group_shares(class_shares):
    """N x 19 class shares to N x 8 group shares."""
    return np.stack([class_shares[:, list(ids)].sum(1) for _, ids in GROUPS], axis=1)


def total_variation(p, q):
    return float(0.5 * np.abs(np.asarray(p) - np.asarray(q)).sum())


def box_array(found, height):
    """The detections of a frame, (label, score, top, bottom) each, as a MAX_BOXES x 3 array of (kind, score, box
    height as a share of the picture's), surest first; rows without a box have kind -1. Other labels are left out."""
    kind_of = {label: k for k, (_, labels) in enumerate(KINDS) for label in labels}
    rows = [(kind_of[label], score, min(max((bottom - top) / height, 0.0), 1.0))
            for label, score, top, bottom in found if label in kind_of and score >= DETECT_SCORE]
    rows.sort(key=lambda r: -r[1])
    out = np.zeros((MAX_BOXES, 3), np.float32)
    out[:, 0] = -1
    if rows:
        out[:len(rows[:MAX_BOXES])] = rows[:MAX_BOXES]
    return out


def street_counts(boxes):
    """N x MAX_BOXES x 3 boxes to N x kinds counts and N x sizes counts."""
    kind, height = boxes[..., 0], boxes[..., 2]
    kinds = np.stack([(kind == k).sum(1) for k in range(len(KINDS))], axis=1)
    edges = [low for _, low in SIZES] + [np.inf]
    sizes = np.stack([((kind >= 0) & (height >= lo) & (height < hi)).sum(1) for lo, hi in zip(edges, edges[1:])], axis=1)
    return kinds, sizes


def mix_distance(sim, real):
    """How different two sets of mean counts per kind are (Bray-Curtis): 0 the same, 1 nothing in common. Both too
    few or too many of a kind and the wrong kinds count; the common kinds count most."""
    total = sum(sim) + sum(real)
    return float(sum(abs(a - b) for a, b in zip(sim, real)) / total) if total else 0.0


def image_stats(rgb):
    """STATS of an H x W x 3 uint8 image: luminance and contrast on 0..1, colourfulness as Hasler and Suesstrunk
    (on 0..255), mean HSV saturation, mean Sobel gradient magnitude of the grey image."""
    x = rgb.astype(np.float64)
    r, g, b = x[..., 0], x[..., 1], x[..., 2]
    y = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255
    rg, yb = r - g, 0.5 * (r + g) - b
    colour = np.hypot(rg.std(), yb.std()) + 0.3 * np.hypot(rg.mean(), yb.mean())
    top = x.max(-1)
    sat = np.where(top > 0, (top - x.min(-1)) / np.maximum(top, 1), 0).mean()
    p = np.pad(y, 1, mode="edge")
    s = p[:-2] + 2 * p[1:-1] + p[2:]                    # smoothed down the columns
    t = p[:, :-2] + 2 * p[:, 1:-1] + p[:, 2:]           # smoothed along the rows
    edges = np.hypot(s[:, 2:] - s[:, :-2], t[2:] - t[:-2]).mean()
    return [float(v) for v in (y.mean(), y.std(), colour, sat, edges)]


def mean_hue(hues, weights):
    """The mean of hues in degrees, round the circle (350 and 10 give 0, not 180), and their spread in degrees (the
    circular standard deviation). None for both when nothing has a hue."""
    total = float(np.sum(weights))
    if total <= 0:
        return None, None
    a = np.radians(hues)
    x, y = float((np.cos(a) * weights).sum()) / total, float((np.sin(a) * weights).sum()) / total
    length = min(max(np.hypot(x, y), 1e-12), 1.0)
    return float(np.degrees(np.arctan2(y, x)) % 360), float(np.degrees(np.sqrt(-2 * np.log(length))))


def plant_look(rgb, classes):
    """A PLANTS x PLANT_LOOK array for an H x W x 3 uint8 image and its H x W classes: the mean brightness (luminance,
    0..1), HSV saturation and hue (degrees; each pixel weighs as much as it has colour) of the pixels of each plant, and
    their spreads. A plant below PLANTS_SEEN of the picture has only nan."""
    out = np.full((len(PLANTS), len(PLANT_LOOK)), np.nan)
    for k, (_, c) in enumerate(PLANTS):
        here = classes == c
        if here.mean() < PLANTS_SEEN:
            continue
        x = rgb[here].astype(np.float64) / 255
        r, g, b = x.T
        top, chroma = x.max(1), x.max(1) - x.min(1)
        light = 0.2126 * r + 0.7152 * g + 0.0722 * b
        sat = chroma / np.maximum(top, 1 / 255)
        d = np.maximum(chroma, 1e-9)
        hue = 60 * np.where(top == r, ((g - b) / d) % 6, np.where(top == g, (b - r) / d + 2, (r - g) / d + 4))
        h, spread = mean_hue(hue, chroma)
        out[k] = (light.mean(), sat.mean(), np.nan if h is None else h,
                  light.std(), sat.std(), np.nan if spread is None else spread)
    return out


def plants_of(looks):
    """{plant: {PLANT_LOOK: mean over the frames that show it, "frames": their share}} of an N x PLANTS x PLANT_LOOK
    array of plant_look()s."""
    out = {}
    for k, (name, _) in enumerate(PLANTS):
        rows = looks[:, k]
        e = {n: mean_or_none(rows[:, i]) for i, n in enumerate(PLANT_LOOK)}
        hues = rows[:, PLANT_LOOK.index("hue")]
        hues = hues[~np.isnan(hues)]
        e["hue"] = mean_hue(hues, np.ones(len(hues)))[0]
        e["frames"] = float((~np.isnan(rows[:, 0])).mean())
        out[name] = e
    return out


# ---- frames to numbers (models) ----

def list_frames(root):
    out = {}
    for d in sorted(Path(root).expanduser().iterdir()):
        if d.is_dir():
            files = sorted(f for f in d.iterdir() if f.suffix.lower() in (".jpg", ".jpeg", ".png") and f.is_file())
            if files:
                out[d.name] = files
    return out


def key_of(path):
    s = path.stat()
    return "%s|%d|%d|%s" % (path.resolve(), s.st_size, s.st_mtime_ns, CACHE_VERSION)


KEEP = 0.8                      # the share of a frame's width and height that is compared (view())


def view(im):
    """What is compared of a frame: of its middle 16:9, the upper 80% of the height and the middle 80% of the width.
    Real recordings show their car's bonnet or dashboard in the lower fifth, and captions and logos in the corners;
    the rendered views have neither, and both would count as a difference of the street."""
    w, h = im.size
    if w * 9 > h * 16:
        nw = round(h * 16 / 9)
        box = ((w - nw) // 2, 0, (w - nw) // 2 + nw, h)
    else:
        nh = round(w * 9 / 16)
        box = (0, (h - nh) // 2, w, (h - nh) // 2 + nh)
    bw, bh = box[2] - box[0], box[3] - box[1]
    side = round(bw * (1 - KEEP) / 2)
    return im.crop((box[0] + side, box[1], box[2] - side, box[1] + round(bh * KEEP)))


class Models:
    def __init__(self, device):
        os.environ.setdefault("HF_HOME", str(Path("~/realism-bench/hf").expanduser()))
        # (a card shared with other jobs: memory in pieces that can be given back)
        os.environ.setdefault("PYTORCH_CUDA_ALLOC_CONF", "expandable_segments:True")
        import torch
        from transformers import (AutoImageProcessor, AutoModel, AutoModelForObjectDetection,
                                  SegformerForSemanticSegmentation)
        if device != "cpu":
            free = torch.cuda.mem_get_info()[0] / 2**30 if torch.cuda.is_available() else 0
            if free < MIN_FREE_GB:
                if device == "cuda":
                    print("only %.1f GB of video memory free, --device cuda asked: trying anyway" % free)
                else:
                    print("%.1f GB of video memory free: using the processor" % free)
                    device = "cpu"
            else:
                device = "cuda"
        if device == "cpu":     # the machine is shared: with a thread per core they spend their time waiting
            torch.set_num_threads(min(8, torch.get_num_threads()))
        self.torch, self.device = torch, device
        self.no_room = torch.cuda.OutOfMemoryError
        self.make_room = torch.cuda.empty_cache if device != "cpu" else None
        self.features = AutoModel.from_pretrained(FEATURE_MODEL).to(device).eval()
        self.segment = SegformerForSemanticSegmentation.from_pretrained(SEGMENT_MODEL).to(device).eval()
        self.boxes_of = AutoImageProcessor.from_pretrained(DETECT_MODEL)
        self.detect = AutoModelForObjectDetection.from_pretrained(DETECT_MODEL).to(device).eval()

    def run(self, images):
        """Embeddings (unit length), 19 class shares, STATS, boxes (box_array) and plant_look of a batch of PIL images."""
        from PIL import Image
        torch = self.torch
        images = [view(im) for im in images]

        def tensor(size):
            a = np.stack([np.asarray(im.resize(size, Image.BICUBIC), np.float32) for im in images]) / 255
            return torch.from_numpy(((a - MEAN) / STD).astype(np.float32)).permute(0, 3, 1, 2).to(self.device)

        with torch.inference_mode():
            emb = self.features(pixel_values=tensor(FEATURE_SIZE)).last_hidden_state[:, 0]
            emb = torch.nn.functional.normalize(emb.float(), dim=1).cpu().numpy()
            classes = self.segment(pixel_values=tensor(SEGMENT_SIZE)).logits.argmax(1)  # at a quarter of the size
            shares = np.stack([torch.bincount(c.flatten(), minlength=19).cpu().numpy() / c.numel() for c in classes])
        classes = classes.cpu().numpy()
        plants = [plant_look(np.asarray(im.resize(c.shape[::-1], Image.BOX)), c) for im, c in zip(images, classes)]
        small = (STATS_WIDTH, STATS_WIDTH * 9 // 16)
        stats = np.array([image_stats(np.asarray(im.resize(small, Image.LANCZOS))) for im in images])
        a = np.stack([np.asarray(im.resize(DETECT_SIZE, Image.BICUBIC), np.float32) for im in images]) / 255
        with torch.inference_mode():
            found = self.detect(pixel_values=torch.from_numpy(a).permute(0, 3, 1, 2).to(self.device))
        found = self.boxes_of.post_process_object_detection(found, threshold=DETECT_SCORE,
                                                             target_sizes=[(im.height, im.width) for im in images])
        label = self.detect.config.id2label
        boxes = [box_array([(label[int(c)], float(p), float(b[1]), float(b[3]))
                            for c, p, b in zip(f["labels"], f["scores"], f["boxes"])], im.height)
                 for f, im in zip(found, images)]
        return emb, shares, stats, boxes, plants


def run_in_parts(run, images, no_room, before_halving=None):
    """run(images), a tuple of one sequence per measure with a row per image. A batch that raises no_room (the
    graphics card is out of memory: other jobs use it too) is run as two halves, down to single images."""
    try:
        return run(images)
    except no_room:
        if len(images) == 1:
            raise
    if before_halving:
        before_halving()
    half = len(images) // 2
    first = run_in_parts(run, images[:half], no_room, before_halving)
    second = run_in_parts(run, images[half:], no_room, before_halving)
    return tuple(list(x) + list(y) for x, y in zip(first, second))


def per_frame(paths, cache_file, device, batch):
    """{path: (embedding, class shares, stats, boxes, plants)}, from the cache where the file has not changed. A frame that cannot be
    read (broken, or removed since it was listed) is left out, so one bad file does not cost a night's run."""
    cache = {}
    if cache_file.exists():
        z = np.load(cache_file, allow_pickle=False)
        if "plants" in z:   # (a cache from before the plants: everything in it is computed again)
            cache = {str(k): v for k, v in zip(z["keys"], zip(z["emb"], z["shares"], z["stats"], z["boxes"], z["plants"]))}
    keys = {}
    for p in paths:
        try:
            keys[p] = key_of(p)
        except OSError:
            print("left out, gone: %s" % p)
    paths = list(keys)
    todo = [p for p in paths if keys[p] not in cache]
    print("%d frames, %d from the cache, %d to compute" % (len(paths), len(paths) - len(todo), len(todo)))

    def save():
        # entries of files that are gone or have changed are dropped
        current = set(keys.values())
        named = {k.split("|")[0] for k in current}
        live = [k for k in cache if k in current or (k.split("|")[0] not in named and os.path.exists(k.split("|")[0]))]
        if not live:
            return
        cache_file.parent.mkdir(parents=True, exist_ok=True)
        tmp = cache_file.with_name(cache_file.stem + ".tmp.npz")
        np.savez(tmp, keys=np.array(live), emb=np.stack([cache[k][0] for k in live]),
                 shares=np.stack([cache[k][1] for k in live]), stats=np.stack([cache[k][2] for k in live]),
                 boxes=np.stack([cache[k][3] for k in live]), plants=np.stack([cache[k][4] for k in live]))
        os.replace(tmp, cache_file)

    if todo:
        from PIL import Image
        models = Models(device)
        print("models on %s" % models.device)
        for i in range(0, len(todo), batch):
            part, images = [], []
            for p in todo[i:i + batch]:
                try:
                    images.append(Image.open(p).convert("RGB"))
                    part.append(p)
                except OSError as e:
                    print("left out, cannot be read: %s (%s)" % (p, e))
            if part:
                for p, *values in zip(part, *run_in_parts(models.run, images, models.no_room, models.make_room)):
                    cache[keys[p]] = tuple(values)
            if (i // batch) % 25 == 24:     # so a stopped run keeps what it did
                save()
        save()
    return {p: cache[keys[p]] for p in paths if keys[p] in cache}


# ---- the comparison ----

def told_apart(real, sim, real_groups, sim_groups):
    """Out-of-fold probability of "real" for every frame from a logistic regression on the embeddings, the frames of
    one video or run in one fold. None when there are too few videos or runs to hold any out."""
    from sklearn.linear_model import LogisticRegression
    from sklearn.model_selection import StratifiedGroupKFold
    x = np.concatenate([real, sim])
    y = np.r_[np.ones(len(real)), np.zeros(len(sim))]
    g = np.unique(np.r_[real_groups, sim_groups], return_inverse=True)[1]
    folds = min(5, len(set(real_groups)), len(set(sim_groups)))
    if folds < 2:
        return None, None
    p = np.full(len(x), np.nan)
    for train, test in StratifiedGroupKFold(folds, shuffle=True, random_state=0).split(x, y, g):
        if len(set(y[train])) == 2:
            model = LogisticRegression(class_weight="balanced", max_iter=2000).fit(x[train], y[train])
            p[test] = model.predict_proba(x[test])[:, 1]
    return p[:len(real)], p[len(real):]


def mean_or_none(v):
    v = np.asarray(v, float)
    v = v[~np.isnan(v)]
    return float(v.mean()) if len(v) else None


def look(shares, stats, boxes, plants):
    """Mean group shares, share of frames with people and with vehicles, mean STATS, and of the road users of a set of
    frames the mean count per frame of each kind, the share of frames with one, and the mean count of each size;
    how the trees and the grass look (plants_of) and the share of frames that vegetation fills."""
    g = group_shares(shares)
    kinds, sizes = street_counts(boxes)
    return {"count": dict(zip(KIND_NAMES, kinds.mean(0).tolist())),
            "seen": dict(zip(KIND_NAMES, (kinds > 0).mean(0).tolist())),
            "size": dict(zip(SIZE_NAMES, sizes.mean(0).tolist())),
            "shares": dict(zip(GROUP_NAMES, g.mean(0).tolist())),
            "plants": plants_of(plants),
            "full_of_plants": {"frames": float((g[:, GROUP_NAMES.index("vegetation")] > FULL_OF_PLANTS).mean())},
            "present": {n: float((g[:, GROUP_NAMES.index(n)] > PRESENT).mean()) for n in ("people", "vehicles")},
            "stats": dict(zip(STATS, stats.mean(0).tolist()))}


def pooled_plants(parts):
    """The mean of several maps' plants_of(), each map that shows a plant counting the same."""
    out = {}
    for name, _ in PLANTS:
        of = lambda n: [p[name][n] for p in parts if p[name][n] is not None]
        out[name] = {n: float(np.mean(of(n))) if of(n) else None for n in PLANT_LOOK + ("frames",)}
        out[name]["hue"] = mean_hue(np.array(of("hue")), np.ones(len(of("hue"))))[0]
    return out


def add_differences(entry):
    """The differences of entry["real"] and entry["sim"], as look() gives them."""
    r, s = entry["real"], entry["sim"]
    entry["street_distance"] = mix_distance([s["count"][n] for n in KIND_NAMES], [r["count"][n] for n in KIND_NAMES])
    entry["share_difference"] = {n: s["shares"][n] - r["shares"][n] for n in GROUP_NAMES}
    entry["share_distance"] = total_variation([s["shares"][n] for n in GROUP_NAMES],
                                              [r["shares"][n] for n in GROUP_NAMES])
    entry["stats_ratio"] = {n: s["stats"][n] / r["stats"][n] if r["stats"][n] else None for n in STATS}


def compare(real_files, sim_files, maps, data):
    """The report's numbers from the frames of each map and what per_frame() gave for them."""
    take = lambda files, i: np.stack([data[p][i] for p in files]).astype(np.float64)
    real_emb = {m: take(f, 0) for m, f in real_files.items()}
    real_groups = {m: [group_of(p.name) for p in f] for m, f in real_files.items()}
    cities = sorted(real_emb)                                   # every real city competes, also one without renders
    centroids = np.stack([real_emb[c].mean(0) for c in cities])
    scale = np.sqrt(centroids.shape[1])

    sim_emb = {m: take(sim_files[m], 0) for m in maps}
    p_real = told_apart(np.concatenate([real_emb[m] for m in maps]), np.concatenate([sim_emb[m] for m in maps]),
                        [g for m in maps for g in real_groups[m]],
                        [m + "/" + group_of(p.name) for m in maps for p in sim_files[m]])
    report = {"maps": {}}
    at = 0
    all_ranks, all_ceiling = [], []
    for m in maps:
        e = {"frames_sim": len(sim_files[m]), "frames_real": len(real_files[m]),
             "videos_real": len(set(real_groups[m])), "runs_sim": len({group_of(p.name) for p in sim_files[m]})}
        e["kid"] = kid(sim_emb[m] * scale, real_emb[m] * scale)
        e["kid_floor"] = kid_floor(real_emb[m] * scale, real_groups[m])
        ranks = place_ranks(sim_emb[m], centroids, cities.index(m))
        ceil = ceiling_ranks(real_emb, real_groups, m)
        all_ranks.extend(ranks)
        all_ceiling.extend(ceil)
        for name, r in (("top1", 1), ("top3", 3)):
            e[name] = float((ranks < r).mean())
            e[name + "_ceiling"] = float((ceil < r).mean()) if len(ceil) else None
        e["p_real"] = None if p_real[1] is None else mean_or_none(p_real[1][at:at + len(sim_files[m])])
        at += len(sim_files[m])
        e["real"] = look(take(real_files[m], 1), take(real_files[m], 2), take(real_files[m], 3), take(real_files[m], 4))
        e["sim"] = look(take(sim_files[m], 1), take(sim_files[m], 2), take(sim_files[m], 3), take(sim_files[m], 4))
        add_differences(e)
        report["maps"][m] = e

    every_real = np.concatenate([real_emb[m] for m in maps])
    pooled = {"maps": len(maps), "cities": len(cities),
              "frames_sim": sum(len(sim_files[m]) for m in maps), "frames_real": len(every_real)}
    pooled["kid"] = kid(np.concatenate([sim_emb[m] for m in maps]) * scale, every_real * scale)
    pooled["kid_floor"] = kid_floor(every_real * scale, [g for m in maps for g in real_groups[m]])
    for name, r in (("top1", 1), ("top3", 3)):
        pooled[name] = float((np.array(all_ranks) < r).mean())
        pooled[name + "_ceiling"] = float((np.array(all_ceiling) < r).mean()) if all_ceiling else None
    pooled["p_real"] = pooled["auc"] = None
    if p_real[1] is not None:
        from sklearn.metrics import roc_auc_score
        p = np.r_[p_real[0], p_real[1]]
        y = np.r_[np.ones(len(p_real[0])), np.zeros(len(p_real[1]))]
        ok = ~np.isnan(p)
        pooled["p_real"] = mean_or_none(p_real[1])
        if len(set(y[ok])) == 2:
            pooled["auc"] = float(roc_auc_score(y[ok], p[ok]))
    # every map counts the same here, however many frames it has
    for side in ("real", "sim"):
        parts = [report["maps"][m][side] for m in maps]
        pooled[side] = {k: {n: float(np.mean([p[k][n] for p in parts])) for n in parts[0][k]} for k in parts[0]
                        if k != "plants"}
        pooled[side]["plants"] = pooled_plants([p["plants"] for p in parts])
    add_differences(pooled)
    report["pooled"] = pooled
    return report


# ---- the report ----

def fmt(value, before=None, digits=1, pct=False, unit_word=""):
    """A number, with its change from the run before."""
    if value is None:
        return "-"
    k = 100 if pct else 1
    text = "%.*f%s%s" % (digits, value * k, "%" if pct else "", unit_word)
    if before is not None:
        d = round((value - before) * k, digits)
        text += " (%+.*f)" % (digits, d) if d else " (=)"
    return text


def biggest_differences(e, before):
    d = e["share_difference"]
    out = []
    for n in sorted(d, key=lambda n: -abs(d[n]))[:2]:
        text = "%s %+.0f pts" % (n, 100 * d[n])
        if before and "share_difference" in before:
            change = round(100 * (d[n] - before["share_difference"][n]))
            text += " (%+d)" % change if change else " (=)"
        out.append(text)
    return ", ".join(out)


def size_shares(side):
    """"far/middle/near" of a look()'s boxes in per cent."""
    total = sum(side["size"].values())
    return "/".join("%.0f" % (100 * side["size"][n] / total) for n in SIZE_NAMES) if total else "-"


def street_table(report, previous, order):
    """The lines of report.md on what is in the street."""
    old = (previous or {}).get("maps", {})
    pooled, was = report["pooled"], (previous or {}).get("pooled", {})

    def row(name, e, b):
        counts = ["%s / %.1f" % (fmt(e["sim"]["count"][n], b.get("sim", {}).get("count", {}).get(n)),
                                 e["real"]["count"][n]) for n in KIND_NAMES]
        return "| %s | %s | %s / %s | %s |" % (name, " | ".join(counts), size_shares(e["sim"]), size_shares(e["real"]),
                                              fmt(e["street_distance"], b.get("street_distance"), 2))

    lines = ["## What is in the street", "",
             "Road users per frame, rendered / real, as an object detector counts them.", "",
             "| map | %s | far/middle/near %% | distance |" % " | ".join(KIND_NAMES),
             "|---" * (len(KINDS) + 3) + "|"]
    lines += [row(m, report["maps"][m], old.get(m, {})) for m in order]
    lines += [row("**all maps**", pooled, was), "",
              "All maps, share of frames with at least one, rendered / real: %s." % ", ".join(
                  "%s %s / %.0f%%" % (n, fmt(pooled["sim"]["seen"][n], was.get("sim", {}).get("seen", {}).get(n), 0, True),
                                      100 * pooled["real"]["seen"][n]) for n in KIND_NAMES),
              "",
              "- Distance: between the rendered and the real mean counts per kind (Bray-Curtis; 0 the same, 1 nothing"
              " in common). Far/middle/near: boxes under 8%, 8 to 20% and over 20% of the compared picture's height.",
              "- A rider counts as a person, and the vehicle under them as a motorcycle or bicycle. The detector misses"
              " more in blurred and dim frames, which real ones more often are.", ""]
    return lines


def plants_table(report, previous, order):
    """The lines of report.md on how the vegetation looks."""
    old = (previous or {}).get("maps", {})

    def row(name, e, b):
        r, s, was = e["real"], e["sim"], b.get("sim", {})
        cells = []
        for plant, _ in PLANTS:
            now, before = s["plants"][plant], was.get("plants", {}).get(plant, {})
            for n, digits in (("brightness", 2), ("saturation", 2), ("hue", 0)):
                cells.append("%s / %s" % (fmt(now[n], before.get(n), digits), fmt(r["plants"][plant][n], None, digits)))
            if plant == "trees":
                cells.append("%s / %s" % tuple(" ".join(fmt(p[n], None, d) for n, d in (
                    ("brightness_spread", 2), ("saturation_spread", 2), ("hue_spread", 0)))
                    for p in (now, r["plants"][plant])))
        cells.append("%s / %s" % (fmt(s["shares"]["vegetation"], was.get("shares", {}).get("vegetation"), 0, True),
                                  fmt(r["shares"]["vegetation"], None, 0, True)))
        cells.append("%s / %s" % (fmt(s["full_of_plants"]["frames"], was.get("full_of_plants", {}).get("frames"), 0, True),
                                  fmt(r["full_of_plants"]["frames"], None, 0, True)))
        return "| %s | %s |" % (name, " | ".join(cells))

    lines = ["## How the vegetation looks", "",
             "Pixels labelled as trees and shrubs, and as grass and bare earth, rendered / real.", "",
             "| map | trees: brightness | saturation | hue | spread of the three | grass: brightness | saturation | hue |"
             " share of the view | frames over %.0f%% |" % (100 * FULL_OF_PLANTS), "|---" * 10 + "|"]
    lines += [row(m, report["maps"][m], old.get(m, {})) for m in order]
    lines += [row("**all maps**", report["pooled"], (previous or {}).get("pooled", {})), "",
              "- Brightness (luminance) and saturation from 0 to 1; hue in degrees (60 yellow, 120 green, 180 cyan): means"
              " over the frames in which the plant covers at least %.0f%%. Spread: the standard deviation among one frame's"
              " pixels." % (100 * PLANTS_SEEN),
              "- Share of the view: trees and grass together. The last column: frames of which they fill more than"
              " %.0f%%." % (100 * FULL_OF_PLANTS), ""]
    return lines


def markdown(report, previous):
    old = (previous or {}).get("maps", {})
    pooled, was = report["pooled"], (previous or {}).get("pooled", {})
    lines = ["# Realism, images: rendered against real frames", "",
             "%s. %d maps, %d rendered and %d real frames.%s" % (
                 report["date"], pooled["maps"], pooled["frames_sim"], pooled["frames_real"],
                 " Changes in brackets are against the report of %s." % previous.get("date", "?") if previous else ""),
             "",
             "| map | frames sim/real | KID (floor) | place top-1 (ceiling) | P(real) | mix distance |"
             " largest differences (sim - real) | detail ratio |",
             "|---|---|---|---|---|---|---|---|"]

    def row(name, e, b):
        return "| %s | %d/%d | %s (%s) | %s (%s) | %s | %s | %s | %s |" % (
            name, e["frames_sim"], e["frames_real"], fmt(e["kid"], b.get("kid")), fmt(e["kid_floor"]),
            fmt(e["top1"], b.get("top1"), 0, True), fmt(e["top1_ceiling"], pct=True, digits=0),
            fmt(e["p_real"], b.get("p_real"), 2), fmt(e["share_distance"], b.get("share_distance"), 3),
            biggest_differences(e, b),
            fmt(e["stats_ratio"]["edge_density"], b.get("stats_ratio", {}).get("edge_density"), 2))

    order = sorted(report["maps"], key=lambda m: -(report["maps"][m]["kid"] if report["maps"][m]["kid"] is not None
                                                  else float("-inf")))
    lines += [row(m, report["maps"][m], old.get(m, {})) for m in order]
    ratios = ", ".join("%s %s" % (n.replace("_", " "),
                                  fmt(pooled["stats_ratio"][n], was.get("stats_ratio", {}).get(n), 2)) for n in STATS)
    lines += [row("**all maps**", pooled, was), "",
              "All maps: real and rendered told apart with AUC %s; right city among the nearest three %s (ceiling %s),"
              " of %d cities; sim/real ratios: %s." % (
                  fmt(pooled["auc"], was.get("auc"), 3), fmt(pooled["top3"], was.get("top3"), 0, True),
                  fmt(pooled["top3_ceiling"], pct=True, digits=0), pooled["cities"], ratios),
              "",
              "- KID: how far the rendered frames are from the real ones as an image network sees them; lower is better,"
              " and the floor is what two halves of the real frames differ by (near 0, sometimes below).",
              "- Place top-1: rendered frames that look most like their own city (higher is better, ceiling = real"
              " frames). P(real): how real a classifier finds them (0 to 1, higher is better); AUC 0.5 = cannot tell,"
              " 1 = always can.",
              "- Mix distance: how different the share of road, sky, buildings and so on is (0 = the same, 1 = nothing"
              " in common). Detail ratio: edges in rendered over real frames (1 is best, below 1 = too smooth).", ""]
    lines += street_table(report, previous, order)
    lines += plants_table(report, previous, order)
    return "\n".join(lines)


def run(args):
    previous = json.loads(Path(args.previous).read_text()) if args.previous else None
    real_files, sim_files = list_frames(args.real), list_frames(args.sim)
    maps = sorted(set(real_files) & set(sim_files))
    if args.maps:
        wanted = set(args.maps.split(","))
        if wanted - set(maps):
            print("not in both folders: %s" % ", ".join(sorted(wanted - set(maps))))
        maps = [m for m in maps if m in wanted]
    if not maps:
        sys.exit("no map with frames in both %s and %s" % (args.real, args.sim))
    for words, extra in (("rendered only", set(sim_files) - set(real_files)),
                         ("real only", set(real_files) - set(sim_files))):
        if extra:
            print("%s, not compared: %s" % (words, ", ".join(sorted(extra))))
    out = Path(args.out).expanduser().resolve()
    paths = [p for f in real_files.values() for p in f] + [p for m in maps for p in sim_files[m]]
    data = per_frame(paths, out.parent / "cache" / "frames.npz", args.device, args.batch)
    readable = lambda files: {m: [p for p in f if p in data] for m, f in files.items() if any(p in data for p in f)}
    real_files, sim_files = readable(real_files), readable(sim_files)
    maps = [m for m in maps if m in real_files and m in sim_files]
    if not maps:
        sys.exit("no map left with readable frames on both sides")
    report = compare(real_files, sim_files, maps, data)
    report = dict({"date": datetime.datetime.now().strftime("%Y-%m-%d %H:%M"), "real": str(args.real),
                   "sim": str(args.sim), "models": [FEATURE_MODEL, SEGMENT_MODEL, DETECT_MODEL]}, **report)
    out.mkdir(parents=True, exist_ok=True)
    (out / "report.json").write_text(json.dumps(report, indent=1))
    text = markdown(report, previous)
    (out / "report.md").write_text(text)
    print(text)


# ---- self-test ----

def selftest():
    failed = []

    def check(name, ok):
        print("%s  %s" % ("OK  " if ok else "FAIL", name))
        if not ok:
            failed.append(name)

    check("video of a real frame", group_of("dQw4_w9Wg_XcQ_125.jpg") == "dQw4_w9Wg_XcQ")
    check("video with decimal seconds", group_of("abc_12.5.jpg") == "abc")
    check("run of a rendered frame", group_of("dusk_sydney_03.jpg") == "dusk_sydney")
    check("name without a number", group_of("frame.png") == "frame" and group_of("a_b.png") == "a_b")
    check("change in brackets", fmt(2.0, 2.5) == "2.0 (-0.5)" and fmt(0.5, 0.5, 0, True) == "50% (=)")
    if np is None:
        print("numpy not installed: the other checks are skipped")
    else:
        rng = np.random.default_rng(1)
        d = 32
        cloud = lambda shift, n=200: unit(rng.standard_normal((n, d)) + shift * np.eye(d)[0]) * np.sqrt(d)
        a, b, far = cloud(0), cloud(0), cloud(4)
        check("KID of one distribution is near 0", abs(kid(a, b)) < 0.05 * kid(a, far))
        check("KID grows with the shift", 0 < kid(a, cloud(1)) < kid(a, far))
        # the kernel of two unit vectors lies in 0..8, so MMD^2 x1000 cannot leave this range
        check("KID in range", 0 < kid(a, far) < 16000)
        check("KID noise floor", abs(kid_floor(a, ["v%d" % (i // 10) for i in range(len(a))])) < 0.1 * kid(a, far))
        check("total variation", total_variation([0.5, 0.5], [0.5, 0.5]) == 0
              and total_variation([1, 0], [0, 1]) == 1 and abs(total_variation([0.7, 0.3], [0.5, 0.5]) - 0.2) < 1e-9)
        shares = np.eye(19)[[0, 3, 12, 18]]
        g = group_shares(shares)
        check("class groups", np.allclose(g.sum(1), 1) and [GROUP_NAMES[i] for i in g.argmax(1)]
              == ["road", "building", "people", "vehicles"])
        grey = np.full((27, 48, 3), 128, np.uint8)
        colour = rng.integers(0, 256, (27, 48, 3), dtype=np.uint8)
        one = box_array([("car", 0.9, 0, 50), ("motorbike", 0.6, 0, 10), ("person", 0.7, 10, 13), ("dog", 0.9, 0, 50),
                         ("car", 0.3, 0, 50)], 100)
        check("boxes: known labels above the score, surest first", one.shape == (MAX_BOXES, 3)
              and [int(k) for k in one[:4, 0]] == [3, 0, 2, -1] and abs(one[0, 2] - 0.5) < 1e-6)
        kinds, sizes = street_counts(np.stack([one, box_array([], 100)]))
        check("road users counted by kind and size", kinds.tolist() == [[1, 0, 1, 1, 0, 0], [0] * 6]
              and sizes.tolist() == [[1, 1, 1], [0, 0, 0]])
        check("no more boxes than are kept", len(box_array([("car", 0.9, 0, 10)] * (MAX_BOXES + 5), 100)) == MAX_BOXES)
        check("mix distance", mix_distance([1, 2], [1, 2]) == 0 and mix_distance([3, 0], [0, 3]) == 1
              and mix_distance([0, 0], [0, 0]) == 0 and abs(mix_distance([1, 0], [3, 0]) - 0.5) < 1e-9)
        asked = []

        def two_at_most(images):
            asked.append(len(images))
            if len(images) > 2:
                raise MemoryError
            return [i * 2 for i in images], [str(i) for i in images]

        check("a batch too large for the card is halved until it fits",
              run_in_parts(two_at_most, [1, 2, 3, 4, 5], MemoryError) == ([2, 4, 6, 8, 10], ["1", "2", "3", "4", "5"])
              and asked == [5, 2, 3, 1, 2])
        h, spread = mean_hue(np.array([350.0, 10.0]), np.ones(2))
        check("hues are averaged round the circle", min(h, 360 - h) < 1e-6 and 9 < spread < 11
              and mean_hue(np.array([120.0]), np.zeros(1)) == (None, None))
        # the left half trees of pure green, the right a dull yellow field, a strip of sky too thin to matter
        scene, label = np.zeros((100, 100, 3), np.uint8), np.full((100, 100), 8)
        scene[:, :50], scene[:, 50:], label[:, 50:] = (0, 255, 0), (128, 128, 64), 9
        p = plant_look(scene, label)
        check("trees and grass each with their own colour",
              np.allclose(p[0], (0.7152, 1, 120, 0, 0, 0), atol=1e-4) and np.allclose(p[1, 1:3], (0.5, 60), atol=1e-4))
        label[:, 50:] = 10
        label[0, 50:60] = 9
        p = plant_look(scene, label)
        check("a plant hardly in the picture says nothing", np.isnan(p[1]).all() and not np.isnan(p[0]).any())
        few = plants_of(np.stack([p, np.full_like(p, np.nan)]))
        check("the look of plants over frames", abs(few["trees"]["hue"] - 120) < 1e-6 and few["trees"]["frames"] == 0.5
              and few["grass"]["hue"] is None and few["grass"]["frames"] == 0
              and pooled_plants([few, few])["grass"]["brightness"] is None)
        none = np.zeros((2, MAX_BOXES, 3)) - 1
        full = look(np.eye(19)[[8, 0]], np.zeros((2, len(STATS))), none, np.stack([p, p]))
        check("frames that vegetation fills", full["full_of_plants"]["frames"] == 0.5)
        sg, sc = image_stats(grey), image_stats(colour)
        check("grey has no colour, contrast or edges", max(abs(v) for v in sg[1:]) < 1e-9)
        check("coloured noise has all three", sc[2] > 20 and sc[3] > 0.2 and sc[4] > 0.1)
        cities = {"A": unit(rng.standard_normal((40, d)) * 0.2 + np.eye(d)[0]),
                  "B": unit(rng.standard_normal((40, d)) * 0.2 + np.eye(d)[1])}
        groups = {c: ["v%d" % (i // 10) for i in range(40)] for c in cities}
        cents = np.stack([cities[c].mean(0) for c in "AB"])
        check("sense of place", (place_ranks(cities["A"], cents, 0) == 0).mean() > 0.9
              and (place_ranks(cities["A"], cents, 1) == 1).mean() > 0.9
              and (ceiling_ranks(cities, groups, "B") == 0).mean() > 0.9)
    print("selftest %s" % ("FAILED" if failed else "passed"))
    return 1 if failed else 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--real")
    ap.add_argument("--sim")
    ap.add_argument("--out")
    ap.add_argument("--previous", help="an earlier report.json, to show the changes")
    ap.add_argument("--device", choices=("cuda", "cpu"), help="default: cuda when enough video memory is free")
    ap.add_argument("--maps", help="only these, comma-separated")
    ap.add_argument("--batch", type=int, default=8)
    ap.add_argument("--selftest", action="store_true")
    args = ap.parse_args()
    if args.selftest:
        sys.exit(selftest())
    if not (args.real and args.sim and args.out):
        ap.error("--real, --sim and --out are needed")
    if np is None:
        sys.exit("numpy and the packages in realism_images_requirements.txt are needed")
    run(args)


if __name__ == "__main__":
    main()
