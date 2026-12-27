using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using CoupledSim.Maps;
using V2 = System.Numerics.Vector2;

/// <summary>
/// The asphalt between a road and the pavements mapped beside it. OpenStreetMap gives a road's lanes, not its width from
/// kerb to kerb: where the pavements are ways of their own (footway=sidewalk, as in most of New York, Montreal, Sydney
/// or Auckland), several metres of parking lane or margin lay between the two as open paving, and the street read as a
/// strip of asphalt across a square. They are drawn as asphalt, with a kerb along the pavement. Only the picture: the
/// lanes, the traffic and what a wheel stands on stay as they were.
/// </summary>
public partial class OsmMapGenerator
{
    /// <summary>The widest gap between a road's edge and a pavement that is taken for its margin (m).</summary>
    const float WidestMargin = 7f;
    /// <summary>Points along a road where its margin is measured (m), and how many without a pavement (a side street, a
    /// driveway) the asphalt runs on past.</summary>
    const float MarginStep = 2f;
    const int MarginHole = 8;
    const float FootwayHalf = 0.9f;

    Dictionary<(int, int), List<(V2 p, V2 dir)>> _sidewalkCells;
    List<(List<V2> ring, V2 min, V2 max)> _notPaved;
    Dictionary<(int, int), List<V2>> _treeCells;
    /// <summary>The kerb's distance to the middle of a trunk (m), and how far along the road a tree holds it back: trees
    /// of one row stand up to twice this apart.</summary>
    const float TrunkToKerb = 0.8f, TreeReach = 8f;

    /// <summary>The strip left before the pavement for trees whose place is not data (m): planted by rule, or a crown seen
    /// over the road, up to CrownOverRoad past its edge.</summary>
    const float RuleTreeStrip = 1.7f, CrownOverRoad = 1.3f;
    readonly List<(V2 at, V2 edge)> _crownsOverRoad = new List<(V2, V2)>();

    /// <summary>Whether a crown seen over the road belongs to a tree on this side of it, near here along the road.</summary>
    bool CrownBeside(V2 middle, V2 along, V2 outward, float width) => _crownsOverRoad.Any(c =>
        V2.DistanceSquared(c.edge, middle) < (width + TreeReach) * (width + TreeReach) && Math.Abs(V2.Dot(c.edge - middle, along)) <= TreeReach && Math.Abs(V2.Dot(c.edge - middle, outward) - width / 2f) < 1f);

    readonly MeshBuilder _margins = new MeshBuilder(), _marginKerbs = new MeshBuilder();

    void IndexSidewalks()
    {
        _sidewalkCells = new Dictionary<(int, int), List<(V2, V2)>>();
        _notPaved = new List<(List<V2>, V2, V2)>();
        _treeCells = new Dictionary<(int, int), List<V2>>();
        void Tree(V2 p) { if (!_treeCells.TryGetValue(Cell(p), out var l)) _treeCells[Cell(p)] = l = new List<V2>(); l.Add(p); }
        var register = MapExtras.Load(DataName, "trees", _proj, out _);
        if (register != null) foreach (var r in register)
        {
            // (a crown seen over the road is a tree beside it, which gets a strip before the pavement)
            var at = new V2(r.X, r.Z);
            if (r["kind"] == "canopy" && InCarriageway(at, CrownOverRoad, 0f, out var edge)) _crownsOverRoad.Add((at, edge)); else Tree(at);
        }
        foreach (var n in _data.Nodes.Values) if (n.Tag("natural") == "tree" && _pos.TryGetValue(n.Id, out var q)) Tree(q);
        foreach (var w in _data.Ways)
        {
            if (w.Tag("highway") == "footway" && w.Tag("footway") == "sidewalk" && Layer(w) == 0 && (w.Tag("bridge") ?? "no") == "no" && w.Tag("tunnel") != "yes")
            {
                var line = Line(w);
                for (int i = 1; i < line.Count; i++)
                {
                    float len = V2.Distance(line[i - 1], line[i]); if (len < 1e-3f) continue;
                    var dir = (line[i] - line[i - 1]) / len;
                    for (float d = 0f; d < len; d += 1f)
                    {
                        var p = line[i - 1] + dir * d; var key = Cell(p);
                        if (!_sidewalkCells.TryGetValue(key, out var l)) _sidewalkCells[key] = l = new List<(V2, V2)>();
                        l.Add((p, dir));
                    }
                }
            }
            else if (w.Tag("natural") == "tree_row")
            {
                var row = Line(w); float len = Geometry2D.Length(row);
                if (row.Count >= 2) for (float d = 0f; d <= len; d += TreeReach / 2f) Tree(Geometry2D.PointAt(row, Math.Min(d, len - 0.01f)).point);
            }
            else if (w.IsClosed && w.Tag("building") == null)
            {
                var lu = w.Tag("landuse"); var le = w.Tag("leisure"); var nat = w.Tag("natural");
                if (!(lu == "grass" || lu == "meadow" || lu == "village_green" || lu == "recreation_ground" || lu == "flowerbed" || lu == "basin" || le == "park" || le == "garden"
                      || nat == "water" || nat == "grassland" || nat == "scrub" || nat == "wood")) continue;
                var ring = Line(w); if (ring.Count < 4) continue;
                _notPaved.Add((ring, new V2(ring.Min(q => q.X), ring.Min(q => q.Y)), new V2(ring.Max(q => q.X), ring.Max(q => q.Y))));
            }
        }
    }

    static (int, int) Cell(V2 p) => ((int)Math.Floor(p.X / 10f), (int)Math.Floor(p.Y / 10f));

    /// <summary>Whether a place is a lawn, a verge or water, on the map or in the aerial photo.</summary>
    bool Unpaved(V2 p) =>
        Aerial != null && Aerial.ClassAt(p.X, p.Y) != AerialPhoto.Paved
        || _notPaved.Any(g => p.X >= g.min.X && p.X <= g.max.X && p.Y >= g.min.Y && p.Y <= g.max.Y && Geometry2D.PointInPolygon(p, g.ring));

    /// <summary>How wide the asphalt beside a road can be before it reaches a row of trees: those stand in the strip behind
    /// the kerb, not in the asphalt.</summary>
    float UpToTrees(V2 middle, V2 along, V2 outward, float width)
    {
        float most = float.MaxValue; var (cx, cz) = Cell(middle);
        int reach = (int)Math.Ceiling((width / 2f + WidestMargin + TreeReach) / 10f);
        for (int x = cx - reach; x <= cx + reach; x++)
            for (int z = cz - reach; z <= cz + reach; z++)
                if (_treeCells.TryGetValue((x, z), out var l))
                    foreach (var p in l)
                    {
                        var v = p - middle; float across = V2.Dot(v, outward);
                        if (across > 0f && Math.Abs(V2.Dot(v, along)) <= TreeReach) most = Math.Min(most, across - width / 2f - TrunkToKerb);
                    }
        return most;
    }

    /// <summary>The metres between a road's edge and the pavement mapped along it, at a point of the road's middle, on the
    /// side of <paramref name="outward"/>; -1 where there is none, or a verge between them.</summary>
    float MarginAt(V2 middle, V2 along, V2 outward, float width)
    {
        if (TopographyGround) return -1f;
        if (_sidewalkCells == null) IndexSidewalks();
        float best = float.MaxValue; var (cx, cz) = Cell(middle);
        int reach = (int)Math.Ceiling((width / 2f + WidestMargin + FootwayHalf) / 10f);
        for (int x = cx - reach; x <= cx + reach; x++)
            for (int z = cz - reach; z <= cz + reach; z++)
                if (_sidewalkCells.TryGetValue((x, z), out var l))
                    foreach (var (p, dir) in l)
                    {
                        var v = p - middle; float across = V2.Dot(v, outward);
                        if (across < width / 2f || across > best || Math.Abs(V2.Dot(v, along)) > 1.1f || Math.Abs(V2.Dot(dir, along)) < 0.9f) continue;
                        best = across;
                    }
        float gap = best - width / 2f - FootwayHalf;
        if (gap > WidestMargin) return -1f;
        gap = Math.Max(0f, gap);
        // (trees planted by rule, or moved from over the road, stand in a strip before the pavement, not in the way of the people on it)
        if (_map.StreetTreesByRule || CrownBeside(middle, along, outward, width)) gap = gap >= RuleTreeStrip + 0.5f ? gap - RuleTreeStrip : 0f;
        if (gap > 0.5f && (gap = Math.Min(gap, UpToTrees(middle, along, outward, width))) < 0.5f) return -1f;
        return gap > 0.5f && (Unpaved(middle + outward * (width / 2f + gap * 0.5f)) || Unpaved(middle + outward * (width / 2f + gap * 0.85f))) ? -1f : gap;
    }

    /// <summary>The margins along a road as they are drawn: short holes filled from what lies on both sides of them, single
    /// odd ones evened out, strays (under 8 m) left out. -1: no margin there. (Pure: tested.)</summary>
    static float[] EvenMargins(float[] at, bool[] measured)
    {
        int n = at.Length; var g = (float[])at.Clone();
        for (int i = 0; i < n; i++) measured[i] = at[i] >= 0f;
        // stray bits of a few points
        for (int i = 0; i < n;)
        {
            if (g[i] < 0f) { i++; continue; }
            int j = i; while (j < n && g[j] >= 0f) j++;
            if (j - i < 4) for (int k = i; k < j; k++) { g[k] = -1f; measured[k] = false; }
            i = j;
        }
        // holes, and the ends up to the junction
        for (int i = 0; i < n;)
        {
            if (g[i] >= 0f) { i++; continue; }
            int j = i; while (j < n && g[j] < 0f) j++;
            if (j - i <= MarginHole && !(i == 0 && j == n))
                for (int k = i; k < j; k++)
                    g[k] = i == 0 ? g[j] : j == n ? g[i - 1] : Mathf.Lerp(g[i - 1], g[j], (k - i + 1f) / (j - i + 1f));
            i = j;
        }
        var even = (float[])g.Clone(); var near = new List<float>();
        for (int i = 0; i < n; i++)
        {
            if (g[i] < 0f) continue;
            near.Clear();
            for (int k = Math.Max(0, i - 2); k <= Math.Min(n - 1, i + 2); k++) if (g[k] >= 0f) near.Add(g[k]);
            near.Sort(); even[i] = near[near.Count / 2];
        }
        return even;
    }

    /// <summary>Asphalt from a road's edges to the pavements mapped beside it, and the kerb there.</summary>
    void Margins(List<V2> line, float width)
    {
        float len = Geometry2D.Length(line);
        int n = Math.Max(2, (int)Math.Ceiling(len / MarginStep) + 1);
        if (len < 4f) return;
        var mid = new V2[n]; var dirs = new V2[n];
        for (int i = 0; i < n; i++) (mid[i], dirs[i]) = Geometry2D.PointAt(line, Math.Min(len - 0.01f, i * len / (n - 1)));
        foreach (int side in new[] { -1, 1 })
        {
            V2 Out(int i) => new V2(dirs[i].Y, -dirs[i].X) * side;
            var at = new float[n]; var measured = new bool[n];
            for (int i = 0; i < n; i++) at[i] = Inside(mid[i]) ? MarginAt(mid[i], dirs[i], Out(i), width) : -1f;
            var gap = EvenMargins(at, measured);
            // (over a hole only where the ground is paved)
            for (int i = 0; i < n; i++) if (!measured[i] && gap[i] > 0f && Unpaved(mid[i] + Out(i) * (width / 2f + gap[i] * 0.6f))) gap[i] = -1f;
            // (and never past a tree)
            for (int i = 0; i < n; i++)
                if (gap[i] > 0.5f && (gap[i] = Math.Min(gap[i], UpToTrees(mid[i], dirs[i], Out(i), width))) < 0.5f) gap[i] = -1f;
            float along = 0f;
            for (int i = 0; i + 1 < n; i++)
            {
                along += len / (n - 1);
                if (gap[i] < 0f || gap[i + 1] < 0f || gap[i] + gap[i + 1] < 0.3f) continue;
                V2 In(int k, float t) => mid[k] + Out(k) * (width / 2f - 0.15f + (gap[k] + 0.35f) * t);
                int parts = Math.Max(1, (int)Math.Ceiling(Math.Max(gap[i], gap[i + 1]) / 2.5f));   // (as fine as the ground, to follow it)
                for (int k = 0; k < parts; k++)
                {
                    V2 a = In(i, k / (float)parts), b = In(i + 1, k / (float)parts), c = In(i + 1, (k + 1f) / parts), d = In(i, (k + 1f) / parts);
                    if (side < 0) (a, b, c, d) = (d, c, b, a);
                    // (a bend's inside, where the strip folds over itself, faces down: left out)
                    if ((b.X - a.X) * (d.Y - a.Y) - (b.Y - a.Y) * (d.X - a.X) > 0f) continue;
                    NoteMargin(new List<V2> { a, b, c, d });
                    _margins.Quad(P(a, 0.013f), P(b, 0.013f), P(c, 0.013f), P(d, 0.013f), new Vector2(a.X, a.Y) / 4f, new Vector2(b.X, b.Y) / 4f, new Vector2(c.X, c.Y) / 4f, new Vector2(d.X, d.Y) / 4f);
                }
                if (!measured[i] || !measured[i + 1]) continue;
                V2 e0 = mid[i] + Out(i) * (width / 2f + gap[i]), e1 = mid[i + 1] + Out(i + 1) * (width / 2f + gap[i + 1]);
                if (InCarriageway((e0 + e1) / 2f, 0.6f, 0f, out _)) continue;   // (a side street's or a car park's mouth)
                V2 f0 = e0 + Out(i) * KerbWidth, f1 = e1 + Out(i + 1) * KerbWidth;
                float v0 = (along - len / (n - 1)) / 1.5f, v1 = along / 1.5f; const float top = 0.08f;
                Vector2 A(float u, float v) => new Vector2(u, v);
                if (side > 0)
                {
                    _marginKerbs.Quad(P(e0, top), P(e1, top), P(f1, top), P(f0, top), A(0, v0), A(0, v1), A(1, v1), A(1, v0));
                    _marginKerbs.Quad(P(e0, -0.05f), P(e1, -0.05f), P(e1, top), P(e0, top), A(0, v0), A(0, v1), A(1, v1), A(1, v0));
                }
                else
                {
                    _marginKerbs.Quad(P(f0, top), P(f1, top), P(e1, top), P(e0, top), A(0, v0), A(0, v1), A(1, v1), A(1, v0));
                    _marginKerbs.Quad(P(e0, top), P(e1, top), P(e1, -0.05f), P(e0, -0.05f), A(1, v0), A(1, v1), A(0, v1), A(0, v0));
                }
            }
        }
    }

    /// <summary>The margins' pieces by the 10 m cells they touch.</summary>
    readonly Dictionary<(int, int), List<List<V2>>> _marginCells = new Dictionary<(int, int), List<List<V2>>>();

    void NoteMargin(List<V2> piece)
    {
        foreach (var key in piece.Select(Cell).Distinct())
        {
            if (!_marginCells.TryGetValue(key, out var l)) _marginCells[key] = l = new List<List<V2>>();
            l.Add(piece);
        }
    }

    /// <summary>Whether a place is asphalt between a road and a pavement: it has no collider, so a ray finds the lawn
    /// under it, and tufts of grass stood on the asphalt.</summary>
    bool OnMargin(V2 p) => _marginCells.TryGetValue(Cell(p), out var l) && l.Any(q => Geometry2D.PointInPolygon(p, q));

    /// <summary>A footpath without what lies on the asphalt between a road and its pavement: a pedestrian street that ends
    /// at a road was paved over it, up to the road's old edge.</summary>
    List<List<V2>> OffMargins(List<V2> line)
    {
        const float step = 0.5f;
        float len = Geometry2D.Length(line);
        var cuts = new List<(float, float)>();
        for (float d = step / 2f; d < len; d += step)
            if (OnMargin(Geometry2D.PointAt(line, d).Item1)) cuts.Add((d, step / 2f + 0.01f));
        if (cuts.Count == 0) return new List<List<V2>> { line };
        return Geometry2D.Remaining(len, cuts).Where(r => r.Item2 - r.Item1 > step).Select(r => Geometry2D.SubLine(line, r.Item1, r.Item2)).Where(l => l.Count >= 2).ToList();
    }

    /// <summary>Square metres of asphalt between roads and mapped pavements.</summary>
    public float MarginArea { get; private set; }

    void EmitMargins(Transform world, Material asphalt)
    {
        for (int i = 0; i + 3 < _margins.V.Count; i += 4)
            MarginArea += Vector3.Cross(_margins.V[i + 1] - _margins.V[i], _margins.V[i + 3] - _margins.V[i]).magnitude;
        // (no colliders: the ground a few centimetres under them stays what wheels and feet stand on)
        Emit(world, "Road margins", _margins, asphalt, false);
        Emit(world, "Kerbs along mapped pavements", _marginKerbs, KerbStones(), false);
        if (MarginArea > 0f) Debug.Log($"OsmMap: {MarginArea / 1e4f:F2} ha of asphalt between roads and the pavements mapped beside them");
    }
}
