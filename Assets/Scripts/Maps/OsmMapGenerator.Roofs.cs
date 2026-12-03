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
/// and hipped roofs need a footprint of four corners near right angles (after dropping corners of less than 12°),
/// pyramidal ones a convex footprint; the others keep their flat roofs. Tiles, red or anthracite; the gable ends in the
/// facade's material.
/// </summary>
public partial class OsmMapGenerator
{
    public int PitchedRoofs, PitchedRoofsTagged;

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
        var shape = w.Tag("roof:shape");
        bool tagged = shape != null;
        var kind = w.Tag("building");
        if (!tagged)
        {
            if (kind == null || !_houseKinds.Contains(kind)) return false;
            // ("residential" is often a block of flats: only a small one, a house mapped as such)
            if (kind == "residential" && Math.Abs(Geometry2D.SignedArea(poly)) > 160f) return false;
            if (float.TryParse(w.Tag("building:levels"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lv) && lv > 3f) return false;
            if (wallTop > 13f) return false;
            shape = "gabled";
        }
        if (shape == "half-hipped" || shape == "side_hipped") shape = "hipped";
        if (shape != "gabled" && shape != "hipped" && shape != "pyramidal") return false;

        var q = Corners(poly, 12f);
        if (q.Count < 3) return false;
        var mid = q.Aggregate(V2.Zero, (s, p) => s + p) / q.Count;
        Vector3 At(V2 p, float y) => new Vector3(p.X, y, p.Y);

        if (shape == "pyramidal" || q.Count != 4 || !Rectangular(q, 20f))
        {
            if (shape != "pyramidal" || !Convex(q) || q.Count > 12) return false;
            float half = DistanceToEdges(mid, q);
            float rhp = RoofHeight(w, half * 2f, tagged, wallTop);
            if (rhp <= 0f) return false;
            float eaves = Eaves(w, wallTop, rhp, wallBottom);
            var apex = At(mid, eaves + rhp);
            for (int i = 0; i < q.Count; i++) RoofTri(tileRoofs, w, At(q[i], eaves), At(q[(i + 1) % q.Count], eaves), apex);
            wallTop = eaves;
            Count(tagged);
            return true;
        }

        // the ridge along the longer sides (roof:orientation=across: along the shorter), q0-q1 and q2-q3 the eaves
        float l01 = V2.Distance(q[0], q[1]), l12 = V2.Distance(q[1], q[2]);
        bool along = l01 >= l12;
        if (w.Tag("roof:orientation") == "across") along = !along;
        if (!along) q = new List<V2> { q[1], q[2], q[3], q[0] };
        float depth = (V2.Distance(q[1], q[2]) + V2.Distance(q[3], q[0])) / 2f, length = (V2.Distance(q[0], q[1]) + V2.Distance(q[2], q[3])) / 2f;
        if (!tagged && depth > 14f) return false;
        float rh = RoofHeight(w, depth, tagged, wallTop);
        if (rh <= 0f) return false;
        float y0 = Eaves(w, wallTop, rh, wallBottom), y1 = y0 + rh;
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
            GableTri(facade, Q(1), Q(2), R1, centre);
            GableTri(facade, Q(3), Q(0), R0, centre);
        }
        wallTop = y0;
        Count(tagged);
        return true;
    }

    void Count(bool tagged) { PitchedRoofs++; if (tagged) PitchedRoofsTagged++; }

    /// <summary>The roof's height: roof:height, else roof:levels at 2.5 m, else from roof:angle (or 40° for a house, 30°
    /// for a hipped or pyramidal roof) over half the depth, at most 7 m (0: none).</summary>
    static float RoofHeight(OsmWay w, float depth, bool tagged, float wallTop)
    {
        float h = ParseMetres(w.Tag("roof:height"), 0f);
        if (h > 0.3f) return Mathf.Min(h, 20f);
        if (float.TryParse(w.Tag("roof:levels"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rl) && rl > 0f) return Mathf.Min(rl * 2.5f + 0.5f, 20f);
        float angle = float.TryParse(w.Tag("roof:angle"), NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && a > 5f && a < 75f ? a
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

    /// <summary>A roof triangle, facing up, in the tiles of the roof's colour (roof:colour; else red or anthracite by the id).</summary>
    static void RoofTri(MeshBuilder[] tileRoofs, OsmWay w, Vector3 a, Vector3 b, Vector3 c)
    {
        var n = Vector3.Cross(b - a, c - a);
        if (n.sqrMagnitude < 1e-8f) return;
        if (n.y < 0f) { var t = b; b = c; c = t; n = -n; }
        n.Normalize();
        var strike = Vector3.Cross(Vector3.up, n);
        if (strike.sqrMagnitude < 1e-4f) strike = Vector3.right;
        strike.Normalize();
        var dip = Vector3.Cross(n, strike);
        var col = (w.Tag("roof:colour") ?? "").ToLowerInvariant();
        bool dark = col.Contains("grey") || col.Contains("gray") || col.Contains("black") || col.Contains("anthracite") || col.Contains("dark")
            || (col.StartsWith("#") && col.Length >= 7 && int.TryParse(col.Substring(1, 2), NumberStyles.HexNumber, null, out var r) && int.TryParse(col.Substring(3, 2), NumberStyles.HexNumber, null, out var g) && Math.Abs(r - g) < 40);
        if (col.Length == 0) dark = ((uint)(Math.Abs(w.Id) * 2654435761L) >> 20) % 3 == 0;
        var mb = tileRoofs[dark ? 1 : 0];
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
