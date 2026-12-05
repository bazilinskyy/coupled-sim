"""Night window lights for the town's buildings (MainScene): three emission maps for Buildings_DS_Atlas.

The town's buildings all use one texture atlas (Assets/Textures/Buildings/Buildings_DS_Atlas.tif). Its window glass is
bluish grey; this finds the panes (bluish pixels, in window-sized blobs, on the atlas's building tiles: not the props and
signs in its lower half) and writes Assets/Resources/TownWindowLights_0..2.png (1024 px), each with a different
two in five of the windows lit, warm white mostly, some cooler, at different brightness. EnvironmentController gives each
building one of them at night (TownWindowLights).

    python tools/town_window_lights.py      (needs numpy, scipy and Pillow)
"""
import os
import numpy as np
from PIL import Image
from scipy import ndimage

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
SRC = os.path.join(ROOT, "Assets/Textures/Buildings/Buildings_DS_Atlas.tif")
OUT = os.path.join(ROOT, "Assets/Resources/TownWindowLights_{}.png")
N = 2048   # analysed at this size
SIZE = 1024   # written at this size

Image.MAX_IMAGE_PIXELS = None
im = np.asarray(Image.open(SRC).convert("RGB").resize((N, N), Image.BOX)).astype(np.float32) / 255
r, g, b = im[..., 0], im[..., 1], im[..., 2]
lum = im.mean(2)
glass = (b > r + 0.025) & (b >= g) & (lum > 0.12) & (lum < 0.85)
# the building tiles: the atlas's upper half and the right three quarters of its lowest row (image rows top down);
# not the blue sign in the top right corner
allowed = np.zeros_like(glass)
allowed[: N // 2, :] = True
allowed[int(N * 0.75):, N // 4:] = True
allowed[: int(N * 0.07), int(N * 0.93):] = False
glass &= allowed
glass = ndimage.binary_closing(glass, iterations=1)
lab, n = ndimage.label(glass)
objs = ndimage.find_objects(lab)
area = ndimage.sum(glass, lab, range(1, n + 1))
panes = []
for i, sl in enumerate(objs):
    h, w = sl[0].stop - sl[0].start, sl[1].stop - sl[1].start
    if h < 6 or w < 6 or max(h, w) > 260 or max(h, w) / min(h, w) > 6:
        continue
    if area[i] / (h * w) < 0.35:   # speckle: weathering, roof tiles
        continue
    panes.append((i + 1, sl))
# the panes of one window (between its glazing bars) are switched on together: grouped by nearness
kept = np.zeros_like(glass)
for k, sl in panes:
    kept[sl] |= lab[sl] == k
groups, ng = ndimage.label(ndimage.binary_dilation(kept, iterations=5))
print(f"{len(panes)} panes in {ng} windows")

for variant in range(3):
    rng = np.random.default_rng(1234 + variant)
    out = np.zeros((N, N, 3), np.float32)
    on = rng.random(ng + 1) < 0.4
    look = {}
    for k, sl in panes:
        grp = int(np.bincount(groups[sl][lab[sl] == k]).argmax())
        if not on[grp]:
            continue
        if grp not in look:
            look[grp] = (np.array([1.0, 0.78, 0.5]) if rng.random() < 0.75 else np.array([0.8, 0.88, 1.0]), 0.3 + 0.4 * rng.random())
        tint, bright = look[grp]
        h = sl[0].stop - sl[0].start
        # a little brighter towards the top (the room's ceiling light), the pane's own texture showing through
        grad = np.linspace(1.0, 0.75, h)[:, None]
        tex = 0.7 + 0.3 * lum[sl] / max(1e-3, lum[sl].max())
        # (the whole pane, inside a pixel of its edge: by the glass colour alone the panes had ragged edges)
        inner = (slice(sl[0].start + 1, sl[0].stop - 1), slice(sl[1].start + 1, sl[1].stop - 1))
        out[inner] = (tint[None, None, :] * (bright * grad * tex)[..., None])[1:-1, 1:-1]
    img = Image.fromarray((np.clip(out, 0, 1) * 255).astype(np.uint8)).resize((SIZE, SIZE), Image.BOX)
    img.save(OUT.format(variant), optimize=True)
    print("wrote", OUT.format(variant))
