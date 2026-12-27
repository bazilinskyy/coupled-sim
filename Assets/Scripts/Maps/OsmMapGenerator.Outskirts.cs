using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// The outskirts: what stands along the roads that run on beyond the map's data. A map's data are a square; the ways that
/// touch it come whole, so its roads (and the traffic and pedestrians on them) run on up to 1.5 km past the last building
/// and the last piece of ground, over the bare far ground (Luang Prabang, São Paulo, Montevideo) or up to tens of metres
/// above the flat surroundings photo (Wellington, Auckland). Along those stretches this makes
/// <list type="bullet">
/// <item>ground: a strip <see cref="OutskirtsReach"/> m to each side at the terrain's height, sloping down to the far ground at
/// its rim: grass (bare earth in deserts);</item>
/// <item>buildings: the map's own footprints with their kinds and heights, drawn at random and set along the road as far
/// apart and as far back as the map is built up, also across the end of a road that just stops;</item>
/// <item>trees between and behind them.</item>
/// </list>
/// They are made up, not mapped, and the same on every run and every agent (seeded by the map's name). The buildings and
/// trees go into the map's data before it is built, so walls, roofs and heights come out as the others'. Not on maps with
/// corridors (they have ground of their own beyond their area) and not on road networks without buildings.
/// <c>-noOutskirts</c> leaves them out.
/// </summary>
public partial class OsmMapGenerator
{
    static readonly bool _noOutskirts = Array.IndexOf(CommandLine.Args, "-noOutskirts") >= 0;
    /// <summary>How far the outskirts' ground reaches to each side of a road (m), and the width of its sloping rim.</summary>
    public const float OutskirtsReach = 80f, OutskirtsRim = 30f;
    const float OutskirtsCell = 5f;
    const int MaxOutskirtsBuildings = 700, MaxOutskirtsTrees = 700;
    /// <summary>Ids of what the outskirts add to the map's data: below this (OpenStreetMap's are positive).</summary>
    const long OutskirtsId = -4000000000L;

    public int OutskirtsBuildings { get; private set; }
    public int OutskirtsTrees { get; private set; }
    // the grid of the outskirts' ground (corners every OutskirtsCell m from the origin): the distance to the nearest road
    readonly Dictionary<(int, int), float> _outskirts = new Dictionary<(int, int), float>();
    float _outskirtsCover;
    // the stretches of road on the ground out there (their middle line and width)
    readonly List<(List<V2> line, float width)> _outskirtsRoads = new List<(List<V2>, float)>();

    public bool HasOutskirts => _outskirts.Count > 0;
    static bool IsOutskirts(OsmWay w) => w.Id <= OutskirtsId;

    /// <summary>Distance (m) of a point to the nearest road that runs beyond the map (from the grid; infinite past the reach).</summary>
    float OutskirtsDistance(float x, float z) =>
        _outskirts.TryGetValue((Mathf.RoundToInt(x / OutskirtsCell), Mathf.RoundToInt(z / OutskirtsCell)), out var d) ? d : float.PositiveInfinity;

    /// <summary>How far a point of the outskirts' ground is down its rim: 0 on the level part, 1 at its edge.</summary>
    public float OutskirtsEdge(float x, float z) =>
        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(OutskirtsReach - OutskirtsRim, OutskirtsReach - OutskirtsCell, Mathf.Min(OutskirtsDistance(x, z), OutskirtsReach)));

    /// <summary>In the map or on the level ground of its outskirts.</summary>
    bool InsideOrOutskirts(V2 p) => Inside(p) || OutskirtsDistance(p.X, p.Y) < OutskirtsReach - OutskirtsRim;

    /// <summary>Plans the outskirts: the ground's grid, and the buildings and trees into the map's data.</summary>
    void PlanOutskirts(WaterIndex water)
    {
        if (_noOutskirts || Area != null) return;
        var own = _data.Ways.Where(w => w.IsClosed && w.Tag("building") != null).ToList();
        if (own.Count < 8) return;
        float Out(V2 p) => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) - HalfSize;

        // the stretches of car road beyond the data, a point every 4 m
        var stretches = new List<(OsmWay way, List<V2> line)>();
        foreach (var w in _data.Ways)
        {
            if (!CarRoads.Contains(w.Tag("highway") ?? "") || w.Tag("area") == "yes" || (w.Tag("tunnel") ?? "no") != "no" || Layer(w) < 0) continue;
            var line = Line(w);
            if (line.Count < 2) continue;
            List<V2> cur = null;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                int n = Math.Max(1, (int)Math.Ceiling(V2.Distance(line[i], line[i + 1]) / 4f));
                for (int k = i == 0 ? 0 : 1; k <= n; k++)
                {
                    var p = V2.Lerp(line[i], line[i + 1], k / (float)n);
                    if (Out(p) <= 0f) { cur = null; continue; }
                    if (cur == null) stretches.Add((w, cur = new List<V2>()));
                    cur.Add(p);
                }
            }
        }
        if (stretches.Count == 0) return;
        foreach (var (w, line) in stretches) if (line.Count >= 2 && Layer(w) == 0 && (w.Tag("bridge") ?? "no") == "no") _outskirtsRoads.Add((line, RoadWidth(w)));
        int reach = Mathf.CeilToInt(OutskirtsReach / OutskirtsCell);
        foreach (var (_, line) in stretches)
            foreach (var p in line)
            {
                int ci = Mathf.RoundToInt(p.X / OutskirtsCell), cj = Mathf.RoundToInt(p.Y / OutskirtsCell);
                for (int i = ci - reach; i <= ci + reach; i++)
                    for (int j = cj - reach; j <= cj + reach; j++)
                    {
                        float d = V2.Distance(p, new V2(i * OutskirtsCell, j * OutskirtsCell));
                        if (d >= OutskirtsReach) continue;
                        if (!_outskirts.TryGetValue((i, j), out var old) || d < old) _outskirts[(i, j)] = d;
                    }
            }

        // what is taken, in cells of 2 m: every road, path and railway with a strip beside it, the buildings, the water
        const float Cell = 2f;
        var taken = new HashSet<(int, int)>();
        (int, int) At(V2 p) => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell));
        void Take(V2 p, float r)
        {
            for (float x = -r; x <= r; x += Cell) for (float z = -r; z <= r; z += Cell) if (x * x + z * z <= r * r + 1f) taken.Add(At(p + new V2(x, z)));
        }
        foreach (var w in _data.Ways)
        {
            var hw = w.Tag("highway");
            bool rail = w.Tag("railway") != null, building = w.IsClosed && w.Tag("building") != null;
            if (hw == null && !rail && !building) continue;
            var line = Line(w);
            if (!line.Any(p => Out(p) > -30f)) continue;
            float half = building ? 1.5f : rail ? 5f : CarRoads.Contains(hw) ? RoadWidth(w) / 2f + 1.8f : 2.2f;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                int n = Math.Max(1, (int)Math.Ceiling(V2.Distance(line[i], line[i + 1]) / 1.5f));
                for (int k = 0; k <= n; k++) { var p = V2.Lerp(line[i], line[i + 1], k / (float)n); if (Out(p) > -40f) Take(p, half); }
            }
        }
        bool Free(V2 p) => Out(p) > 1f && !taken.Contains(At(p)) && (water == null || !water.Any || !water.Inside(p));

        // the map's own houses as patterns: a footprint of up to 12 corners, turned so its longest wall runs along x
        float area = 0f;
        var patterns = new List<(OsmWay way, List<V2> poly, float width, float depth, float height)>();
        foreach (var w in own)
        {
            var poly = w.NodeIds.Where(_pos.ContainsKey).Select(id => _pos[id]).ToList();
            if (poly.Count < 5) continue;
            poly.RemoveAt(poly.Count - 1);
            float a = Math.Abs(Geometry2D.SignedArea(poly));
            if (poly.All(p => Out(p) <= 0f)) area += a;
            if (w.Courtyards > 0 || poly.Count > 12 || a < 45f || a > 1200f || ParseMetres(w.Tag("min_height"), 0f) > 0.5f || !OutskirtsKind(w.Tag("building"))) continue;
            int best = 0; for (int i = 1; i < poly.Count; i++) if (V2.Distance(poly[i], poly[(i + 1) % poly.Count]) > V2.Distance(poly[best], poly[(best + 1) % poly.Count])) best = i;
            var u = V2.Normalize(poly[(best + 1) % poly.Count] - poly[best]); var v = new V2(-u.Y, u.X);
            var turned = poly.Select(p => new V2(V2.Dot(p, u), V2.Dot(p, v))).ToList();
            float x0 = turned.Min(p => p.X), x1 = turned.Max(p => p.X), z0 = turned.Min(p => p.Y), z1 = turned.Max(p => p.Y);
            if (x1 - x0 > 40f || z1 - z0 > 32f || z1 - z0 < 5f) continue;
            var mid = new V2((x0 + x1) / 2f, (z0 + z1) / 2f);
            patterns.Add((w, turned.Select(p => p - mid).ToList(), x1 - x0, z1 - z0, BuildingHeight(w)));
        }
        _outskirtsCover = area / (4f * HalfSize * HalfSize);
        var rng = new System.Random(StableSeed(_map.Name));
        float Rand(float a, float b) => a + (b - a) * (float)rng.NextDouble();
        var (setMin, setMax, gapMin, gapMax, empty) = OutskirtsSpacing(_outskirtsCover);

        long next = OutskirtsId;
        // (a house with its middle there, its front towards the road: whether it had room)
        bool House(V2 front, V2 away, float set)
        {
            if (OutskirtsBuildings >= MaxOutskirtsBuildings) return false;
            var (src, poly, width, depth, height) = patterns[rng.Next(patterns.Count)];
            var along = new V2(-away.Y, away.X); var mid = front + away * (set + depth / 2f);
            var spots = new List<V2>();
            for (float x = -width / 2f - 1f; x <= width / 2f + 1f; x += 1.5f)
                for (float z = -depth / 2f; z <= depth / 2f + 1f; z += 1.5f) spots.Add(mid + along * x + away * z);
            // (on the level ground: a house on the rim would stand on a bank)
            if (!spots.All(p => Free(p) && (Out(p) < 40f || OutskirtsDistance(p.X, p.Y) < OutskirtsReach - OutskirtsRim))) return false;
            foreach (var p in spots) taken.Add(At(p));
            var way = new OsmWay { Id = --next };
            foreach (var kv in src.Tags) if (kv.Key.StartsWith("building") || kv.Key.StartsWith("roof:")) way.Tags[kv.Key] = kv.Value;
            way.Tags["height"] = height.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var p in poly) { _pos[--next] = mid + along * p.X + away * p.Y; way.NodeIds.Add(next); }
            way.NodeIds.Add(way.NodeIds[0]);
            _data.Ways.Add(way);
            OutskirtsBuildings++;
            return true;
        }
        void Tree(V2 p)
        {
            if (OutskirtsTrees >= MaxOutskirtsTrees || !Free(p) || OutskirtsDistance(p.X, p.Y) > OutskirtsReach - 10f) return;
            Take(p, 2f);
            var node = new OsmNode { Id = --next };
            node.Tags["natural"] = "tree"; node.Tags["height"] = Rand(6f, 13f).ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
            _proj.ToGeo(p.X, p.Y, out node.Lat, out node.Lon);
            _pos[node.Id] = p; _data.Nodes[node.Id] = node;
            OutskirtsTrees++;
        }
        // the ends of roads that stop out there (one way's end, shared with no other)
        var ends = new Dictionary<long, int>();
        foreach (var w in _data.Ways) if (CarRoads.Contains(w.Tag("highway") ?? "")) foreach (var id in w.NodeIds.Distinct()) ends[id] = ends.TryGetValue(id, out var c) ? c + 1 : 1;

        // (the stretches nearest the map first, should there be more than the most houses)
        foreach (var (w, line) in stretches.OrderBy(s => s.line.Min(Out)).ThenBy(s => s.way.Id).ToList())
        {
            bool bridge = (w.Tag("bridge") ?? "no") != "no" || Layer(w) > 0;
            var hw = w.Tag("highway");
            float road = RoadWidth(w) / 2f + (hw.StartsWith("motorway") || hw.StartsWith("trunk") ? 14f : 2.6f);
            if (line.Count >= 2 && !bridge)
            {
                foreach (var id in new[] { w.NodeIds[0], w.NodeIds[w.NodeIds.Count - 1] })
                {
                    if (!_pos.TryGetValue(id, out var e) || ends[id] != 1) continue;
                    bool last = V2.Distance(line[line.Count - 1], e) < 1f;
                    if (!last && V2.Distance(line[0], e) >= 1f) continue;
                    var dir = last ? e - line[line.Count - 2] : e - line[1];
                    if (dir.LengthSquared() < 1e-4f) continue;
                    dir = V2.Normalize(dir);
                    var side = new V2(-dir.Y, dir.X);
                    if (patterns.Count > 0) for (int t = 0; t < 12 && !House(e, dir, 9f + t); t++) { }
                    for (int k = -3; k <= 3; k++) Tree(e + dir * Rand(6f, 9f) + side * (k * 7f + Rand(-1.5f, 1.5f)));
                }
                float total = Geometry2D.Length(line);
                foreach (int s in new[] { -1, 1 })
                {
                    if (patterns.Count > 0)
                        for (float d = Rand(0f, gapMax); d < total;)
                        {
                            var (p, dir) = Geometry2D.PointAt(line, d);
                            var away = new V2(dir.Y, -dir.X) * s;
                            int before = OutskirtsBuildings;
                            float set = road + Rand(setMin, setMax);
                            if (rng.NextDouble() < empty) { d += Rand(10f, 25f); continue; }
                            if (House(p, away, set)) d += Rand(gapMin, gapMax);
                            d += 4f;
                        }
                }
                // the trees: by the road and behind the houses, more of them the less built-up the map
                float each = _outskirtsCover < 0.15f ? 14f : _outskirtsCover < 0.3f ? 22f : 45f;
                if (Arid(_map.Latitude, _map.Longitude)) each *= 3f;
                foreach (int s in new[] { -1, 1 })
                    for (float d = Rand(0f, each); d < total; d += each * Rand(0.6f, 1.4f))
                    {
                        var (p, dir) = Geometry2D.PointAt(line, d);
                        Tree(p + new V2(dir.Y, -dir.X) * s * (rng.NextDouble() < 0.4 ? road + Rand(0.8f, 2.5f) : road + Rand(6f, 50f)));
                    }
            }
        }
        Debug.Log($"OsmMap: outskirts along {stretches.Sum(s => Geometry2D.Length(s.line)) / 1000f:F1} km of road beyond the map's data: {OutskirtsBuildings} buildings after {patterns.Count} of its own ({_outskirtsCover * 100f:F0}% built up), {OutskirtsTrees} trees");
    }

    /// <summary>The setback from the pavement and the gap between houses (least and most, m) and the share of empty plots in
    /// the outskirts, by the share of the map's ground that buildings cover.</summary>
    public static (float setMin, float setMax, float gapMin, float gapMax, float empty) OutskirtsSpacing(float cover) =>
        cover < 0.15f ? (3f, 12f, 4f, 16f, 0.2f) : cover < 0.3f ? (1f, 5f, 1f, 7f, 0.12f) : (1.2f, 2.5f, 0.5f, 2f, 0.06f);

    /// <summary>Building kinds the outskirts repeat: what lines ordinary streets, not a church, a stadium or a bus shelter.</summary>
    public static bool OutskirtsKind(string kind)
    {
        switch (kind)
        {
            case "yes": case "house": case "detached": case "semidetached_house": case "terrace": case "residential": case "apartments":
            case "commercial": case "retail": case "office": case "shop": case "hotel": return true;
        }
        return false;
    }

    /// <summary>A seed from a name, the same on every machine (string.GetHashCode is not promised to be).</summary>
    public static int StableSeed(string s)
    {
        uint h = 2166136261;
        foreach (char c in s ?? "") h = (h ^ c) * 16777619;
        return (int)(h & 0x7fffffff);
    }

    /// <summary>The outskirts' ground, 1 cm under the map's own where they meet; not over water.</summary>
    void EmitOutskirtsGround(Transform world, float h, WaterIndex water, Material grass, Material soil, Material paved, Material asphalt)
    {
        if (!HasOutskirts) return;
        var mb = new MeshBuilder();
        foreach (var (i, j) in _outskirts.Keys.OrderBy(k => k.Item1).ThenBy(k => k.Item2))
        {
            if (!_outskirts.ContainsKey((i + 1, j)) || !_outskirts.ContainsKey((i, j + 1)) || !_outskirts.ContainsKey((i + 1, j + 1))) continue;
            float x0 = i * OutskirtsCell, z0 = j * OutskirtsCell, x1 = x0 + OutskirtsCell, z1 = z0 + OutskirtsCell;
            // (up to the edge of the map's own ground, not over it)
            if (x0 >= -h && x1 <= h && z0 >= -h && z1 <= h) continue;
            if (z0 > -h && z1 < h) { if (x0 < h && x1 > h) x0 = h; if (x0 < -h && x1 > -h) x1 = -h; }
            if (i * OutskirtsCell > -h && (i + 1) * OutskirtsCell < h) { if (z0 < h && z1 > h) z0 = h; if (z0 < -h && z1 > -h) z1 = -h; }
            void Piece(float ax, float az, float bx, float bz)
            {
                const float y = -0.04f;
                mb.Quad(new Vector3(ax, y, az), new Vector3(ax, y, bz), new Vector3(bx, y, bz), new Vector3(bx, y, az),
                    new Vector2(ax, az) / 4f, new Vector2(ax, bz) / 4f, new Vector2(bx, bz) / 4f, new Vector2(bx, az) / 4f);
            }
            bool Wet(float x, float z) => water != null && water.Any && water.Inside(new V2(x, z));
            if (!Wet(x0, z0) && !Wet(x1, z0) && !Wet(x0, z1) && !Wet(x1, z1)) { Piece(x0, z0, x1, z1); continue; }
            // (at a shore in pieces of 1 m, up to the water: whole squares left out were holes along a canal)
            for (float x = x0; x < x1 - 0.01f; x += 1f)
                for (float z = z0; z < z1 - 0.01f; z += 1f)
                {
                    float bx = Mathf.Min(x + 1f, x1), bz = Mathf.Min(z + 1f, z1);
                    if (!Wet((x + bx) / 2f, (z + bz) / 2f)) Piece(x, z, bx, bz);
                }
        }
        Emit(world, "Ground outskirts", mb, Arid(_map.Latitude, _map.Longitude) ? soil : grass, true);
        // (on a map drawn from the national topography the roads' own surfaces are not shown, and the topography ends here)
        if (!TopographyGround) return;
        var roads = new MeshBuilder(); var pavements = new MeshBuilder(); var left = new List<V2>(); var right = new List<V2>();
        foreach (var (line, width) in _outskirtsRoads) { Geometry2D.Strip(line, width, 0f, left, right); roads.Strip(left, right, 0.011f, 4f); Geometry2D.Strip(line, width + 5f, 0f, left, right); pavements.Strip(left, right, -0.005f, 4f); }
        Emit(world, "Pavements outskirts", pavements, paved, false);
        Emit(world, "Roads outskirts", roads, asphalt, false);
    }
}
