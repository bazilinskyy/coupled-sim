#!/usr/bin/env python3
"""
The land on the horizon around a city map: the terrain from the map out to 80 km (Boulder's Flatirons and the Front Range,
Wellington's hills), from the Terrain Tiles (Mapzen/Tilezen on AWS Open Data: SRTM, 3DEP, GMTED2010 and others; no
key needed). The simulator draws it as a distant land mesh without colliders or shadows (OsmMapGenerator.EmitHorizon),
rising out of the far ground beyond the map, so a street or a motorway ends in mountains where there are mountains.

  python3 Tools/horizon.py Boulder [--radius 80000] [--zoom 10]

Writes Assets/StreamingAssets/Maps/{map}.horizon.bin.gz: "HOR1", lat0, lon0 (float64), the ground's height at the map
centre above sea level (float32), nA, nR (int32), credit (int32 length + UTF-8), nR ring radii (float32, m), then nR
rows of nA heights (float32, m, relative to the ground at the centre; bearing k * 360 / nA from north, clockwise).
The Earth's curvature is left to the simulator.
"""
import argparse, gzip, math, os, struct, sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from terrain_height import MAPS, ROOT, TERRARIUM_CREDIT, centre, terrarium_sampler  # noqa: E402


def despike(H, k=4):
    """Each height kept within 4 robust deviations (and at least 80 m) of the median of the 9 x 9 around it (bearings
    wrapping round): the tiles have glitches, as a spike of 880 m beside a pit of 320 m on the plains 7.6 km east of
    Boulder, which stood on the horizon like a needle; the mountains' peaks stay."""
    from numpy.lib.stride_tricks import sliding_window_view
    n_r, n_a = H.shape
    P = np.concatenate([H[:, -k:], H, H[:, :k]], 1)
    P = np.pad(P, ((k, k), (0, 0)), mode="edge")
    W = sliding_window_view(P, (2 * k + 1, 2 * k + 1)).reshape(n_r, n_a, -1)
    m = np.median(W, -1)
    mad = np.median(np.abs(W - m[..., None]), -1)
    x = np.maximum(80.0, 4 * 1.4826 * mad)
    out = np.clip(H, m - x, m + x)
    print("despiked %d heights (at most %.0f m)" % (int((np.abs(out - H) > 1).sum()), float(np.abs(out - H).max())))
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("map")
    ap.add_argument("--radius", type=float, default=80000, help="out to this many metres (default 80 km)")
    ap.add_argument("--inner", type=float, default=300, help="from this many metres from the centre")
    ap.add_argument("--zoom", type=int, default=10, help="Terrain Tiles zoom (10: about 120 m a pixel at 40 degrees)")
    ap.add_argument("--bearings", type=int, default=720)
    a = ap.parse_args()
    lat0, lon0 = centre(a.map)
    # rings ever wider apart: 1.5% of their radius (about two pixels of the tiles near, a few hundred metres far)
    radii = [a.inner]
    while radii[-1] < a.radius: radii.append(min(a.radius, radii[-1] + max(60.0, radii[-1] * 0.015)))
    radii = np.array(radii)
    bear = np.radians(np.arange(a.bearings) * 360.0 / a.bearings)
    R, B = np.meshgrid(radii, bear, indexing="ij")
    X, Z = R * np.sin(B), R * np.cos(B)
    # (the simulator's local metres to degrees, as Tools/terrain_height.py; at 80 km under 1% off: fine for distant land)
    lats = lat0 + Z / 111320.0
    lons = lon0 + X / (111320.0 * math.cos(math.radians(lat0)))
    print("%s: %d bearings x %d rings, %.0f m to %.0f km, zoom %d" % (a.map, a.bearings, len(radii), a.inner, a.radius / 1000, a.zoom))
    H = terrarium_sampler(lats, lons, z=a.zoom)
    H = np.maximum(H, 0.0)   # (the tiles give the seabed: sea level)
    H = despike(H)
    h0 = float(terrarium_sampler(np.array([lat0]), np.array([lon0]), z=min(15, a.zoom + 4))[0])
    H = H - h0
    path = os.path.join(MAPS, a.map + ".horizon.bin.gz")
    with gzip.open(path, "wb") as f:
        f.write(b"HOR1"); f.write(struct.pack("<dd", lat0, lon0)); f.write(struct.pack("<f", h0))
        f.write(struct.pack("<ii", a.bearings, len(radii)))
        c = TERRARIUM_CREDIT.encode("utf-8"); f.write(struct.pack("<i", len(c))); f.write(c)
        f.write(radii.astype("<f4").tobytes()); f.write(H.astype("<f4").tobytes())
    print("%s: centre %.0f m above sea level, land %.0f .. %.0f m around it -> %s (%d kB)"
          % (a.map, h0, H.min(), H.max(), os.path.relpath(path, ROOT), os.path.getsize(path) // 1024))


if __name__ == "__main__":
    main()
