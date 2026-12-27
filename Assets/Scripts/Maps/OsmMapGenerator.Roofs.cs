using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Pitched roofs on OpenStreetMap's buildings (where the map has no real 3D buildings): roof:shape gabled, hipped
/// (half-hipped, too) and pyramidal, with roof:height, roof:levels or roof:angle, roof:orientation and roof:colour; houses
/// without a roof:shape (house, detached, semidetached_house, terrace, farm, bungalow, cabin, barn and such, of up to
/// three floors and up to 14 m deep) get a gabled roof, as most such houses in Europe and North America have. Gabled
/// and hipped roofs need a footprint of four corners near right angles (after dropping corners of less than 12°), or of
/// 6 to 12 right angles (an L, T, U: in rectangles, each with its roof, <see cref="Wings"/>), pyramidal ones a convex
/// footprint; the others keep their flat roofs. Tiles, red or anthracite; the gable ends in the
/// facade's material.
/// <para>Plain buildings (building=yes, by far the most common tag outside Europe) of one or two floors and up to
/// 300 m² get a pitched roof too (<see cref="PlainPitched"/>), four in five of them, outside the deserts, where roofs are
/// flat: in Luang Prabang, Cusco, Stellenbosch and Boulder nearly every house was a flat-roofed box. In the tropics of
/// Africa, Asia and Oceania most roofs are corrugated metal sheet, at a lower pitch (<see cref="RoofMaterial"/>).</para>
/// </summary>
public partial class OsmMapGenerator
{
    public int PitchedRoofs, PitchedRoofsTagged, PitchedRoofsPlain, MetalRoofs;

    /// <summary>The roofs' materials, as <see cref="RoofMaterial"/> numbers them.</summary>
    public const int RoofRed = 0, RoofAnthracite = 1, RoofMetal = 2, RoofMetalPainted = 3, RoofMaterials = 4;

    int _roofMat;

    /// <summary>
    /// Whether a plain building (building=yes, no roof:shape) gets a pitched roof: up to two floors (walls up to 7.5 m),
    /// 20 to 300 m², outside the deserts (<see cref="Arid"/>: flat roofs there), and four in five such buildings by
    /// the id (the others flat: a newer house, a shop, a concrete extension).
    /// </summary>
    public static bool PlainPitched(string kind, float wallTop, float area, bool arid, long id) =>
        kind == "yes" && wallTop <= 7.5f && area >= 20f && area <= 300f && !arid
        && ((uint)(Math.Abs(id) * 2654435761L) >> 16) % 5 != 0;

    /// <summary>
    /// A pitched roof's material: roof:material or roof:colour where mapped; else in the tropics (within 23.5° of the
    /// equator) of Africa, Asia and Oceania two in three corrugated metal sheet (a third of those painted), in the
    /// tropical Americas one in four (clay tiles mostly, as in Cusco), elsewhere tiles, red or one in three anthracite.
    /// </summary>
    public static int RoofMaterial(long id, string material, string colour, double lat, double lon)
    {
        uint hsh = (uint)(Math.Abs(id) * 2654435761L);
        material = (material ?? "").ToLowerInvariant();
        colour = (colour ?? "").ToLowerInvariant();
        bool painted = colour.Length > 0 && !colour.Contains("grey") && !colour.Contains("gray") && !colour.Contains("silver");
        if (material == "metal" || material == "metal_sheet" || material == "tin" || material == "copper") return painted ? RoofMetalPainted : RoofMetal;
        if (colour.Length > 0)
        {
            bool dark = colour.Contains("grey") || colour.Contains("gray") || colour.Contains("black") || colour.Contains("anthracite") || colour.Contains("dark")
                || (colour.StartsWith("#") && colour.Length >= 7 && int.TryParse(colour.Substring(1, 2), NumberStyles.HexNumber, null, out var r) && int.TryParse(colour.Substring(3, 2), NumberStyles.HexNumber, null, out var g) && Math.Abs(r - g) < 40);
            return dark ? RoofAnthracite : RoofRed;
        }
        bool tropics = Math.Abs(lat) < 23.5;
        bool americas = lon < -30 && lon > -120;
        if (tropics && (americas ? (hsh >> 20) % 4 == 0 : (hsh >> 20) % 3 != 0)) return (hsh >> 8) % 3 == 0 ? RoofMetalPainted : RoofMetal;
        return (hsh >> 20) % 3 == 0 ? RoofAnthracite : RoofRed;
    }

    static readonly HashSet<string> _houseKinds = new HashSet<string>
    {
        "house", "detached", "semidetached_house", "terrace", "farm", "bungalow", "cabin", "hut", "barn", "farm_auxiliary",
        "stable", "chapel", "villa", "residential",
    };

    /// <summary>
    /// A pitched roof for building <paramref name="w"/> on <paramref name="poly"/> (counter-clockwise, open), when it has
    /// one: its slopes go to <paramref name="tileRoofs"/>, its gable ends to <paramref name="facade"/>, and
    /// <paramref name="wallTop"/> becomes the eaves' height (the mapped height is the ridge's; a height from floors, or a
    /// guess, the eaves', with the roof on top). False: a flat roof.
    /// </summary>
    bool PitchedRoof(OsmWay w, List<V2> poly, ref float wallTop, float wallBottom, MeshBuilder facade, MeshBuilder[] tileRoofs)
    {
        if (w.Courtyards > 0) return false;   // (the roof shapes below know no footprint with a hole)
        var shape = w.Tag("roof:shape");
        bool tagged = shape != null;
        var kind = w.Tag("building");
        bool plain = false;
        if (!tagged)
        {
            plain = PlainPitched(kind, wallTop, Math.Abs(Geometry2D.SignedArea(poly)), Arid(_map.Latitude, _map.Longitude), w.Id);
            if (kind == null || (!_houseKinds.Contains(kind) && !plain)) return false;
            // ("residential" is often a block of flats: only a small one, a house mapped as such)
            if (kind == "residential" && Math.Abs(Geometry2D.SignedArea(poly)) > 160f) return false;
            if (float.TryParse(w.Tag("building:levels"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lv) && lv > 3f) return false;
            if (wallTop > 13f) return false;
            // (plain buildings: one in three hipped, as are many of the tropics' and the southern hemisphere's houses)
            shape = plain && ((uint)(Math.Abs(w.Id) * 2654435761L) >> 4) % 3 == 0 ? "hipped" : "gabled";
        }
        _roofMat = RoofMaterial(w.Id, w.Tag("roof:material"), w.Tag("roof:colour"), _map.Latitude, _map.Longitude);
        // (the region's own share of metal sheet, where the material is not mapped: Luang Prabang's roofs are mostly tiled)
        if (Look.MetalRoofs >= 0f && w.Tag("roof:material") == null && w.Tag("roof:colour") == null)
        {
            uint hsh = (uint)(Math.Abs(w.Id) * 2654435761L);
            bool metal = (hsh >> 20) % 100 < Look.MetalRoofs * 100f;
            _roofMat = metal ? ((hsh >> 8) % 3 == 0 ? RoofMetalPainted : RoofMetal) : (hsh >> 12) % 5 == 0 ? RoofAnthracite : RoofRed;
        }
        if (shape == "half-hipped" || shape == "side_hipped") shape = "hipped";
        if (shape != "gabled" && shape != "hipped" && shape != "pyramidal") return false;

        var q = Corners(poly, 12f);
        if (q.Count < 3) return false;
        var mid = q.Aggregate(V2.Zero, (s, p) => s + p) / q.Count;
        Vector3 At(V2 p, float y) => new Vector3(p.X, y, p.Y);

        // (an L, T, U or cross: in rectangles, each with its own roof)
        if (shape != "pyramidal" && q.Count >= 6 && q.Count <= 12 && q.Count % 2 == 0 && Rectangular(q, 8f))
        {
            int fv = facade.V.Count;
            var tv = tileRoofs.Select(m => m.V.Count).ToArray();
            if (Wings(w, q, poly, shape, tagged, ref wallTop, wallBottom, facade, tileRoofs)) { Count(tagged, plain); return true; }
            // (a part that could not have a roof: none of them, a flat roof)
            for (int k = 0; k < tileRoofs.Length; k++) Truncate(tileRoofs[k], tv[k]);
            Truncate(facade, fv);
            return false;
        }
        if (shape == "pyramidal" || q.Count != 4 || !Rectangular(q, 20f))
        {
            if (shape != "pyramidal" || !Convex(q) || q.Count > 12) return false;
            float half = DistanceToEdges(mid, q);
            float rhp = RoofHeight(w, half * 2f, tagged, wallTop, MetalPitch);
            if (rhp <= 0f) return false;
            float eaves = Eaves(w, wallTop, rhp, wallBottom);
            var apex = At(mid, eaves + rhp);
            for (int i = 0; i < q.Count; i++) RoofTri(tileRoofs, w, At(q[i], eaves), At(q[(i + 1) % q.Count], eaves), apex);
            wallTop = eaves;
            Count(tagged, plain);
            return true;
        }

        if (!Box(w, q, shape, tagged, ref wallTop, wallBottom, facade, tileRoofs)) return false;
        Count(tagged, plain);
        return true;
    }

    /// <summary>
    /// A gabled or hipped roof on a footprint of four corners near right angles: the ridge along the longer sides
    /// (roof:orientation=across: along the shorter). With <paramref name="eaves"/> given (a part of a bigger footprint,
    /// <see cref="Wings"/>), at that height, and without gable ends where the footprint goes on beyond them
    /// (<paramref name="poly"/>: inside the building, under the other part's roof). False: none (too deep for a house).
    /// </summary>
    bool Box(OsmWay w, List<V2> q, string shape, bool tagged, ref float wallTop, float wallBottom, MeshBuilder facade, MeshBuilder[] tileRoofs,
        float eaves = float.NaN, List<V2> poly = null)
    {
        Vector3 At(V2 p, float y) => new Vector3(p.X, y, p.Y);
        var mid = q.Aggregate(V2.Zero, (s, p) => s + p) / q.Count;
        // q0-q1 and q2-q3 the eaves
        float l01 = V2.Distance(q[0], q[1]), l12 = V2.Distance(q[1], q[2]);
        bool along = l01 >= l12;
        if (w.Tag("roof:orientation") == "across") along = !along;
        if (!along) q = new List<V2> { q[1], q[2], q[3], q[0] };
        float depth = (V2.Distance(q[1], q[2]) + V2.Distance(q[3], q[0])) / 2f, length = (V2.Distance(q[0], q[1]) + V2.Distance(q[2], q[3])) / 2f;
        if (!tagged && depth > 14f) return false;
        float rh = RoofHeight(w, depth, tagged, wallTop, MetalPitch);
        if (rh <= 0f) return false;
        float y0 = float.IsNaN(eaves) ? Eaves(w, wallTop, rh, wallBottom) : eaves, y1 = y0 + rh;
        var m0 = (q[3] + q[0]) / 2f; var m1 = (q[1] + q[2]) / 2f;   // the ridge's ends over the gables
        if (shape == "hipped")
        {
            var axis = V2.Normalize(m1 - m0);
            float inset = Math.Min(depth / 2f, length / 2f - 0.05f);
            m0 += axis * inset; m1 -= axis * inset;
        }
        Vector3 Q(int i) => At(q[i], y0);
        Vector3 R0 = At(m0, y1), R1 = At(m1, y1);
        RoofTri(tileRoofs, w, Q(0), Q(1), R1); RoofTri(tileRoofs, w, Q(0), R1, R0);
        RoofTri(tileRoofs, w, Q(2), Q(3), R0); RoofTri(tileRoofs, w, Q(2), R0, R1);
        var centre = At(mid, y0);
        if (shape == "hipped")
        {
            RoofTri(tileRoofs, w, Q(1), Q(2), R1);
            RoofTri(tileRoofs, w, Q(3), Q(0), R0);
        }
        else
        {
            // (an end whose wall the footprint goes on past, 0.3 m out from its middle: inside the building)
            bool Outer(V2 a, V2 b) => poly == null || !Geometry2D.PointInPolygon((a + b) / 2f + V2.Normalize((a + b) / 2f - mid) * 0.3f, poly);
            if (Outer(q[1], q[2])) GableTri(facade, Q(1), Q(2), R1, centre);
            if (Outer(q[3], q[0])) GableTri(facade, Q(3), Q(0), R0, centre);
        }
        wallTop = y0;
        return true;
    }

    /// <summary>
    /// A gabled or hipped roof on a footprint whose corners are all near right angles (an L, T, U or cross of 6 to 12
    /// corners): the footprint in the fewest largest rectangles that cover it, overlapping (in the frame of its longest
    /// side, the corners snapped to a grid within 0.6 m), each with its own roof at the same eaves height, the widest
    /// first (its eaves set the height); where two cross, their slopes meet in valleys, as on a cross-gabled house. None
    /// where a rectangle, or what it adds to those before it, is narrower than 2.5 m (a bay or a step: a flat roof), nor of
    /// more than five rectangles. In
    /// Boulder 187 houses got pitched roofs and many L-shaped ones stayed flat beside them.
    /// </summary>
    bool Wings(OsmWay w, List<V2> q, List<V2> poly, string shape, bool tagged, ref float wallTop, float wallBottom, MeshBuilder facade, MeshBuilder[] tileRoofs)
    {
        // the frame: along the longest side
        int li = 0; float ll = 0f;
        for (int i = 0; i < q.Count; i++) { float l = V2.Distance(q[i], q[(i + 1) % q.Count]); if (l > ll) { ll = l; li = i; } }
        var u = V2.Normalize(q[(li + 1) % q.Count] - q[li]); var v = new V2(-u.Y, u.X); var o = q[li];
        var loc = q.Select(p => new V2(V2.Dot(p - o, u), V2.Dot(p - o, v))).ToList();
        List<float> Snap(IEnumerable<float> xs)
        {
            var sorted = xs.OrderBy(x => x).ToList(); var outv = new List<float>();
            var group = new List<float>();
            foreach (var x in sorted)
            {
                if (group.Count > 0 && x - group[0] > 0.6f) { outv.Add(group.Average()); group.Clear(); }
                group.Add(x);
            }
            if (group.Count > 0) outv.Add(group.Average());
            return outv;
        }
        var gx = Snap(loc.Select(p => p.X)); var gy = Snap(loc.Select(p => p.Y));
        int nx = gx.Count - 1, ny = gy.Count - 1;
        if (nx < 1 || ny < 1 || nx > 6 || ny > 6) return false;
        var inside = new bool[nx, ny];
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
                inside[i, j] = Geometry2D.PointInPolygon(new V2((gx[i] + gx[i + 1]) / 2f, (gy[j] + gy[j + 1]) / 2f), loc);
        bool Full(int i0, int i1, int j0, int j1)
        {
            for (int i = i0; i < i1; i++) for (int j = j0; j < j1; j++) if (!inside[i, j]) return false;
            return true;
        }
        var covered = new bool[nx, ny];
        var rects = new List<(int i0, int i1, int j0, int j1)>();
        while (true)
        {
            (int, int, int, int) best = default; float bestArea = 0f; int bestNew = 0;
            for (int i0 = 0; i0 < nx; i0++) for (int i1 = i0 + 1; i1 <= nx; i1++)
                for (int j0 = 0; j0 < ny; j0++) for (int j1 = j0 + 1; j1 <= ny; j1++)
                {
                    if (!Full(i0, i1, j0, j1)) continue;
                    int fresh = 0;
                    for (int i = i0; i < i1; i++) for (int j = j0; j < j1; j++) if (!covered[i, j]) fresh++;
                    if (fresh == 0) continue;
                    float area = (gx[i1] - gx[i0]) * (gy[j1] - gy[j0]);
                    if (area > bestArea) { bestArea = area; best = (i0, i1, j0, j1); bestNew = fresh; }
                }
            if (bestNew == 0) break;
            var (a0, a1, b0, b1) = best;
            if (gx[a1] - gx[a0] < 2.5f || gy[b1] - gy[b0] < 2.5f) return false;
            // (what it adds at least 2.5 m each way: a bay or a step of the wall out is no wing of its own)
            float fx0 = float.MaxValue, fx1 = float.MinValue, fy0 = float.MaxValue, fy1 = float.MinValue;
            for (int i = a0; i < a1; i++) for (int j = b0; j < b1; j++)
                if (!covered[i, j]) { fx0 = Math.Min(fx0, gx[i]); fx1 = Math.Max(fx1, gx[i + 1]); fy0 = Math.Min(fy0, gy[j]); fy1 = Math.Max(fy1, gy[j + 1]); }
            if (fx1 - fx0 < 2.5f || fy1 - fy0 < 2.5f) return false;
            rects.Add(best);
            for (int i = a0; i < a1; i++) for (int j = b0; j < b1; j++) covered[i, j] = true;
            if (rects.Count > 5) return false;
        }
        for (int i = 0; i < nx; i++) for (int j = 0; j < ny; j++) if (inside[i, j] && !covered[i, j]) return false;
        if (rects.Count < 2) return false;
        // the widest first: its roof sets the eaves
        V2 World(float x, float y) => o + u * x + v * y;
        var boxes = rects.Select(r => new List<V2> { World(gx[r.i0], gy[r.j0]), World(gx[r.i1], gy[r.j0]), World(gx[r.i1], gy[r.j1]), World(gx[r.i0], gy[r.j1]) })
            .OrderByDescending(b => Math.Min(V2.Distance(b[0], b[1]), V2.Distance(b[1], b[2]))).ToList();
        float top = wallTop, eaves = float.NaN;
        foreach (var b in boxes)
        {
            float t = top;
            if (!Box(w, b, shape, tagged, ref t, wallBottom, facade, tileRoofs, eaves, poly)) return false;
            if (float.IsNaN(eaves)) eaves = t;
        }
        wallTop = eaves;
        return true;
    }

    /// <summary>A mesh builder back to its first <paramref name="vertices"/> vertices (and the triangles among them).</summary>
    static void Truncate(MeshBuilder mb, int vertices)
    {
        if (mb.V.Count <= vertices) return;
        int t = mb.T.Count;
        while (t >= 3 && (mb.T[t - 1] >= vertices || mb.T[t - 2] >= vertices || mb.T[t - 3] >= vertices)) t -= 3;
        mb.T.RemoveRange(t, mb.T.Count - t);
        mb.V.RemoveRange(vertices, mb.V.Count - vertices);
        if (mb.UV.Count > vertices) mb.UV.RemoveRange(vertices, mb.UV.Count - vertices);
    }

    void Count(bool tagged, bool plain)
    {
        PitchedRoofs++; if (tagged) PitchedRoofsTagged++; if (plain) PitchedRoofsPlain++;
        if (_roofMat >= RoofMetal) MetalRoofs++;
    }

    /// <summary>The pitch of an untagged metal sheet roof (20°: sheets need less than tiles), else 0 (the usual).</summary>
    float MetalPitch => _roofMat >= RoofMetal ? 20f : 0f;

    /// <summary>The roof's height: roof:height, else roof:levels at 2.5 m, else from roof:angle (or 40° for a house, 30°
    /// for a hipped or pyramidal roof) over half the depth, at most 7 m (0: none).</summary>
    static float RoofHeight(OsmWay w, float depth, bool tagged, float wallTop, float untaggedAngle = 0f)
    {
        float h = ParseMetres(w.Tag("roof:height"), 0f);
        if (h > 0.3f) return Mathf.Min(h, 20f);
        if (float.TryParse(w.Tag("roof:levels"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rl) && rl > 0f) return Mathf.Min(rl * 2.5f + 0.5f, 20f);
        float angle = float.TryParse(w.Tag("roof:angle"), NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && a > 5f && a < 75f ? a
            : !tagged && untaggedAngle > 0f ? untaggedAngle
            : w.Tag("roof:shape") == "gabled" || !tagged ? 40f : 30f;
        return Mathf.Min(depth / 2f * Mathf.Tan(angle * Mathf.Deg2Rad), 7f);
    }

    /// <summary>The eaves' height: under a mapped height (the ridge's) by the roof's height, at least 2.5 m over the
    /// building's foot; a height from floors or a guess is the walls' own.</summary>
    static float Eaves(OsmWay w, float wallTop, float roofHeight, float wallBottom)
    {
        if (ParseMetres(w.Tag("height"), 0f) > 2f) return Mathf.Max(wallBottom + 2.5f, wallTop - roofHeight);
        return wallTop;
    }

    /// <summary>A roof triangle, facing up, in the roof's material (<see cref="RoofMaterial"/>).</summary>
    void RoofTri(MeshBuilder[] tileRoofs, OsmWay w, Vector3 a, Vector3 b, Vector3 c)
    {
        var n = Vector3.Cross(b - a, c - a);
        if (n.sqrMagnitude < 1e-8f) return;
        if (n.y < 0f) { var t = b; b = c; c = t; n = -n; }
        n.Normalize();
        var strike = Vector3.Cross(Vector3.up, n);
        if (strike.sqrMagnitude < 1e-4f) strike = Vector3.right;
        strike.Normalize();
        var dip = Vector3.Cross(n, strike);
        var mb = tileRoofs[_roofMat];
        mb.Tri(a, b, c, Uv(a), Uv(b), Uv(c));
        Vector2 Uv(Vector3 p) => new Vector2(Vector3.Dot(p, strike), Vector3.Dot(p, dip)) / 2.5f;
    }

    /// <summary>A gable end: a wall triangle facing away from the building's middle, in the facade's material.</summary>
    static void GableTri(MeshBuilder facade, Vector3 a, Vector3 b, Vector3 top, Vector3 centre)
    {
        var n = Vector3.Cross(b - a, top - a);
        if (n.sqrMagnitude < 1e-8f) return;
        if (Vector3.Dot(n, (a + b) / 2f - centre) < 0f) { var t = a; a = b; b = t; }
        var tan = (b - a); tan.y = 0f; tan.Normalize();
        Vector2 Uv(Vector3 p) => new Vector2(Vector3.Dot(p - a, tan) / 3f, p.y / 3f);
        facade.Tri(a, b, top, Uv(a), Uv(b), Uv(top));
    }

    /// <summary>The polygon's corners: points where it turns by at least <paramref name="minTurn"/>°.</summary>
    static List<V2> Corners(List<V2> poly, float minTurn)
    {
        var pts = new List<V2>(poly);
        bool changed = true;
        while (changed && pts.Count > 3)
        {
            changed = false;
            for (int i = 0; i < pts.Count && pts.Count > 3; i++)
            {
                var a = pts[(i + pts.Count - 1) % pts.Count]; var b = pts[i]; var c = pts[(i + 1) % pts.Count];
                var d1 = b - a; var d2 = c - b;
                if (d1.LengthSquared() < 0.04f || d2.LengthSquared() < 0.04f) { pts.RemoveAt(i); changed = true; break; }
                float turn = MathF.Abs(MathF.Atan2(d1.X * d2.Y - d1.Y * d2.X, V2.Dot(d1, d2))) * 180f / MathF.PI;
                if (turn < minTurn) { pts.RemoveAt(i); changed = true; break; }
            }
        }
        return pts;
    }

    static bool Rectangular(List<V2> q, float tolerance)
    {
        for (int i = 0; i < q.Count; i++)
        {
            var a = q[(i + q.Count - 1) % q.Count]; var b = q[i]; var c = q[(i + 1) % q.Count];
            var d1 = V2.Normalize(a - b); var d2 = V2.Normalize(c - b);
            if (MathF.Abs(V2.Dot(d1, d2)) > MathF.Sin(tolerance * MathF.PI / 180f)) return false;
        }
        return true;
    }

    static bool Convex(List<V2> q)
    {
        int sign = 0;
        for (int i = 0; i < q.Count; i++)
        {
            var a = q[i]; var b = q[(i + 1) % q.Count]; var c = q[(i + 2) % q.Count];
            float cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            int s = cross > 1e-4f ? 1 : cross < -1e-4f ? -1 : 0;
            if (s == 0) continue;
            if (sign == 0) sign = s; else if (s != sign) return false;
        }
        return true;
    }

    static float DistanceToEdges(V2 p, List<V2> q)
    {
        float best = float.MaxValue;
        for (int i = 0; i < q.Count; i++)
        {
            var a = q[i]; var d = q[(i + 1) % q.Count] - a;
            float len2 = d.LengthSquared();
            float u = len2 > 1e-6f ? Math.Clamp(V2.Dot(p - a, d) / len2, 0f, 1f) : 0f;
            best = Math.Min(best, V2.Distance(a + d * u, p));
        }
        return best;
    }
}
