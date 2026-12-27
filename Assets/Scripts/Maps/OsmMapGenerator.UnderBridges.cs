using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>The ground under raised bridges and beside their ends, where elevation models are least like it.</summary>
public partial class OsmMapGenerator
{
    /// <summary>Stretches of road under bridges taken off the hump the elevation model has there, and roads onto bridges
    /// kept from sagging into the cutting beside the bridge's end.</summary>
    public int UnderBridgesLowered, BridgeEndsLevelled;

    /// <summary>
    /// A bare-earth model has the bridges taken out and the gaps filled from around, from the ground beside the bridge as
    /// much as from the road below it. So the road below had a hump under the bridge (Boulcott Street in Wellington 5 m,
    /// under The Terrace: the bridge was then lifted 1-2 m to clear it, with no room for ramps, and vehicles stood at the
    /// step), and the road onto the bridge sagged towards the road below over its last metres (Everton Terrace 3 m).
    /// Here a road for cars under a raised bridge for cars runs straight from where it goes in to where it comes out, if
    /// the model lies higher; then a road onto such a bridge goes on to its end as it lies 12-24 m before it (at most 10 %
    /// up or down), if the model lies lower. Only the ground nearest to that road is moved.
    /// </summary>
    void LevelGroundAtBridges()
    {
        GroundWays();
        var bridges = _data.Ways.Where(w => IsBridge(w) && Layer(w) >= 1 && CarRoads.Contains(w.Tag("highway")) && w.Tag("area") != "yes" && w.NodeIds.Count >= 2 && w.NodeIds.All(_pos.ContainsKey)).ToList();
        if (bridges.Count == 0) return;

        // ---- the roads under them
        const float cell = 40f;
        var cells = new Dictionary<(int, int), List<(V2 p, V2 q, float half, int layer, long np, long nq)>>();
        IEnumerable<(int, int)> Cells(V2 a, V2 b)
        {
            for (int x = (int)Math.Floor(Math.Min(a.X, b.X) / cell); x <= (int)Math.Floor(Math.Max(a.X, b.X) / cell); x++)
                for (int z = (int)Math.Floor(Math.Min(a.Y, b.Y) / cell); z <= (int)Math.Floor(Math.Max(a.Y, b.Y) / cell); z++) yield return (x, z);
        }
        foreach (var w in bridges)
            for (int i = 1; i < w.NodeIds.Count; i++)
            {
                V2 p = _pos[w.NodeIds[i - 1]], q = _pos[w.NodeIds[i]];
                foreach (var c in Cells(p, q)) { if (!cells.TryGetValue(c, out var l)) cells[c] = l = new List<(V2, V2, float, int, long, long)>(); l.Add((p, q, RoadWidth(w) / 2f, Layer(w), w.NodeIds[i - 1], w.NodeIds[i])); }
            }
        var moves = new List<(List<V2> line, List<float> heights, float half, HashSet<OsmWay> ways)>();
        foreach (var w in _data.Ways)
        {
            if (!CarRoads.Contains(w.Tag("highway") ?? "") || w.Tag("area") == "yes" || Layer(w) < 0 || (w.Tag("bridge") ?? "no") != "no" || (w.Tag("tunnel") ?? "no") != "no") continue;
            // where it is under a bridge: along it, from 6 m before the deck's edge to 6 m beyond it
            var under = new List<(float from, float to)>();
            float run = 0f;
            var own = w.NodeIds.Where(_pos.ContainsKey).ToList();
            for (int i = 1; i < own.Count; i++)
            {
                V2 a = _pos[own[i - 1]], e = _pos[own[i]] - a; float len = e.Length();
                foreach (var (p, q, half, layer, np, nq) in Cells(a, a + e).Where(cells.ContainsKey).SelectMany(c => cells[c]).Distinct())
                {
                    // (a node of both: the road joins the bridge there, and does not pass under it)
                    if (Layer(w) >= layer || own[i - 1] == np || own[i - 1] == nq || own[i] == np || own[i] == nq) continue;
                    var r = q - p; float den = e.X * r.Y - e.Y * r.X;
                    if (Math.Abs(den) < 1e-6f) continue;
                    var ap = p - a; float u = (ap.X * r.Y - ap.Y * r.X) / den, v = (ap.X * e.Y - ap.Y * e.X) / den;
                    if (u < 0f || u > 1f || v < 0f || v > 1f) continue;
                    float reach = (half + 2f) / Math.Max(0.35f, Math.Abs(den) / (len * r.Length())) + 6f;
                    under.Add((run + u * len - reach, run + u * len + reach));
                }
                run += len;
            }
            if (under.Count == 0) continue;
            // (on over the way's ends, as long as one road goes on there)
            var ways = new HashSet<OsmWay> { w };
            var before = GoesOn(own[0], w, ways, 40f); var after = GoesOn(own[own.Count - 1], w, ways, 40f);
            before.Reverse();
            var line = EveryMetre(before.Concat(own.Select(id => _pos[id])).Concat(after).ToList(), out var along);
            float first = 0f; for (int i = 1; i <= before.Count; i++) first += V2.Distance(before[i - 1], i < before.Count ? before[i] : _pos[own[0]]);
            under.Sort();
            for (int i = 0; i < under.Count;)
            {
                float from = under[i].from, to = under[i].to;
                for (i++; i < under.Count && under[i].from <= to; i++) to = Math.Max(to, under[i].to);
                if (to - from > 90f) continue;   // (long under decks, as in a cutting built over: the model has its ground)
                int k0 = along.FindIndex(d => d >= from + first), k1 = along.FindLastIndex(d => d <= to + first);
                if (k0 < 0 || k1 - k0 < 3) continue;
                float g0 = Terrain.At(line[k0].X, line[k0].Y), g1 = Terrain.At(line[k1].X, line[k1].Y), hump = 0f;
                var part = line.GetRange(k0, k1 - k0 + 1); var heights = new List<float>();
                for (int k = k0; k <= k1; k++)
                {
                    float h = Mathf.Lerp(g0, g1, (along[k] - along[k0]) / (along[k1] - along[k0]));
                    heights.Add(h); hump = Math.Max(hump, Terrain.At(line[k].X, line[k].Y) - h);
                }
                if (hump > 0.4f) moves.Add((part, heights, RoadWidth(w) / 2f, ways));
            }
        }
        foreach (var (line, heights, half, ways) in moves)
        {
            Shape(line, heights, half, ways, false);
            Terrain.KeepGroundUnder(line.Select(q => new Vector2(q.X, q.Y)), half);
            _loweredWays.UnionWith(ways);
        }
        UnderBridgesLowered = moves.Count;
        moves.Clear();

        // ---- the roads onto them
        foreach (long node in bridges.SelectMany(b => new[] { b.NodeIds[0], b.NodeIds[b.NodeIds.Count - 1] }).Distinct())
        {
            if (!_groundWaysAt.TryGetValue(node, out var here)) continue;
            foreach (var w in here.Where(x => CarRoads.Contains(x.Tag("highway"))))
                for (int k = 0; k < w.NodeIds.Count; k++)
                {
                    if (w.NodeIds[k] != node) continue;
                    foreach (int step in new[] { 1, -1 })
                    {
                        var part = new List<V2>(); float len = 0f; long end = node;
                        for (int j = k; j >= 0 && j < w.NodeIds.Count; j += step)
                            if (_pos.TryGetValue(w.NodeIds[j], out var q)) { if (part.Count > 0) len += V2.Distance(part[part.Count - 1], q); part.Add(q); end = w.NodeIds[j]; }
                        if (part.Count < 2) continue;
                        var ways = new HashSet<OsmWay> { w };
                        if (len < 26f) part.AddRange(GoesOn(end, w, ways, 26f - len));
                        var line = EveryMetre(part, out _);
                        if (line.Count > 25) line.RemoveRange(25, line.Count - 25);
                        if (line.Count < 9) continue;
                        var g = line.Select(q => Terrain.At(q.X, q.Y)).ToList();
                        int m = Math.Min(12, line.Count - 1);
                        // (a road too short to tell its slope beyond may still go down to the bridge at 10 %)
                        float slope = line.Count >= 17 ? Mathf.Clamp((g[g.Count - 1] - g[m]) / (g.Count - 1 - m), -0.1f, 0.1f) : 0.1f;
                        if (g[m] - slope * m - g[0] <= 0.5f) continue;
                        moves.Add((line.GetRange(0, m + 1), Enumerable.Range(0, m + 1).Select(j => g[m] + slope * (j - m)).ToList(), RoadWidth(w) / 2f, ways));
                    }
                }
        }
        foreach (var (line, heights, half, ways) in moves) Shape(line, heights, half, ways, true);
        BridgeEndsLevelled = moves.Count;
        if (UnderBridgesLowered + BridgeEndsLevelled > 0)
            Debug.Log($"OsmMap: {UnderBridgesLowered} stretches of road under bridges taken off the elevation model's humps, {BridgeEndsLevelled} roads onto bridges kept from sagging beside them");
    }

    /// <summary>Street lamps left out because they stood on the ground under a raised deck lower than their own top.</summary>
    public int LampsUnderDecks;

    /// <summary>
    /// Whether a post of a height that stands on the ground at a point goes up through a raised deck: one lies over the
    /// point (its slab, to 0.5 m past the deck's width) less than the post's height above the ground there, and high
    /// enough to walk under (2.5 m: a bridge at the ground's own level, as over Delft's canals, is where its lamps
    /// stand). Lamps stand every 25 m along a street whatever is above it: under the pedestrian decks of Shibuya
    /// station, 4.7 m over the street, their posts came out through the decks.
    /// </summary>
    bool ThroughDeck(V2 q, float height)
    {
        if (Terrain == null || !(Terrain.DeckOver(q.X, q.Y, -1f) is float deck)) return false;
        float over = deck - Terrain.At(q.X, q.Y);
        return over > 2.5f && over < height + 0.3f;
    }

    /// <summary>Footways and cycleways mapped as bridges of their own beside a road's: on its deck.</summary>
    public int FootwaysOnDecks;
    readonly HashSet<OsmWay> _onRoadsDeck = new HashSet<OsmWay>();

    /// <summary>
    /// The height at a place on the deck that a footbridge or cycle bridge (its ways in order) shares with the road beside
    /// it, or null when it stands on its own. OpenStreetMap maps a bridge's pavements as ways beside its road; with a height
    /// of their own they lay up to 5 m above or below it (Everton Terrace's in Wellington 3.6 m above, and the road's edge
    /// was drawn up to it). It shares the deck when at least 80 % of it runs along car bridges of its layer, less than 3 m
    /// from their edges.
    /// </summary>
    Func<V2, float> DeckBeside(List<OsmWay> chain, List<(V2 a, V2 b, float half, int layer, float from, Func<float, float> deck)> carDecks)
    {
        var points = chain.SelectMany(w => w.NodeIds).Select(id => _pos[id]).ToList(); const float reach = 20f;
        float x0 = points.Min(p => p.X) - reach, x1 = points.Max(p => p.X) + reach, z0 = points.Min(p => p.Y) - reach, z1 = points.Max(p => p.Y) + reach;
        var near = carDecks.Where(c => c.layer == Layer(chain[0]) && Math.Max(c.a.X, c.b.X) > x0 && Math.Min(c.a.X, c.b.X) < x1 && Math.Max(c.a.Y, c.b.Y) > z0 && Math.Min(c.a.Y, c.b.Y) < z1 && V2.Distance(c.a, c.b) > 0.1f).ToList();
        if (near.Count == 0) return null;
        var shared = new HashSet<int>(); float length = 0f, along = 0f;
        foreach (var w in chain)
            for (int i = 1; i < w.NodeIds.Count; i++)
            {
                V2 a = _pos[w.NodeIds[i - 1]], e = _pos[w.NodeIds[i]] - a; float len = e.Length(); int n = Math.Max(1, (int)(len / 2f));
                for (int k = 0; k < n && len > 0.01f; k++)
                {
                    var p = a + e * ((k + 0.5f) / n); int best = -1; float gap = 3f;
                    for (int j = 0; j < near.Count; j++)
                    {
                        var c = near[j]; var r = c.b - c.a; float l = r.Length(), u = V2.Dot(p - c.a, r) / (l * l);
                        if (u < -0.02f || u > 1.02f || Math.Abs(V2.Dot(r, e)) < 0.9f * l * len) continue;
                        float d = V2.Distance(c.a + r * Mathf.Clamp01(u), p) - c.half - RoadWidth(w) / 2f;
                        if (d < gap) { gap = d; best = j; }
                    }
                    length += len / n;
                    if (best >= 0) { along += len / n; shared.Add(best); }
                }
            }
        if (length < 0.01f || along < 0.8f * length) return null;
        var decks = shared.Select(j => near[j]).ToList();
        return p =>
        {
            float best = float.MaxValue, h = 0f;
            foreach (var c in decks)
            {
                var r = c.b - c.a; float l = r.Length(), u = Mathf.Clamp01(V2.Dot(p - c.a, r) / (l * l)), d = V2.DistanceSquared(c.a + r * u, p);
                if (d < best) { best = d; h = c.deck(c.from + u * l); }
            }
            return h;
        };
    }

    /// <summary>Bridges with a number of their own, as another of their layer lies over or under them.</summary>
    public int DecksKeptApart;
    readonly Dictionary<OsmWay, int> _deckLevels = new Dictionary<OsmWay, int>();

    /// <summary>The number of an elevated bridge's deck: its layer (up to 9), and 10, 20... more where that keeps it apart from
    /// another of the same layer. Its surfaces and lines are lifted by the decks of that number.</summary>
    int DeckLevel(OsmWay w) => _deckLevels.TryGetValue(w, out int level) ? level : Math.Min(9, Math.Max(1, Layer(w)));

    /// <summary>The number of the raised deck a road's way runs on; 0 on the ground (and on a bridge of layer 0).</summary>
    int DeckUnder(OsmWay w) => Terrain != null && IsBridge(w) && Layer(w) >= 1 ? DeckLevel(w) : 0;

    /// <summary>Whether a car road's bridge is built with pavements beside the carriageway (2.5 m each).</summary>
    bool PavedDeck(OsmWay w)
    {
        var s = SidewalkOf(w, w.Tag("highway"));
        return CarRoads.Contains(w.Tag("highway")) && s != "no" && s != "none" && s != "separate" && s != "verge";
    }

    /// <summary>How far past the carriageway's edge a post stands: as given, but on a raised bridge without pavements in the
    /// parapet's middle, as the deck ends just past it (signs hung in the air beside such decks).</summary>
    float PostFromEdge(OsmWay w, float usual) => DeckUnder(w) > 0 && !PavedDeck(w) ? 0.25f : usual;

    /// <summary>Whether a place from a register (a lamp, a sign) lies on a raised bridge: over its carriageway, its pavements or
    /// its parapet, and for a sign, by the way its traffic goes, along it (one for the road under the bridge stays down there).
    /// Gives the bridge's deck, the point of its middle beside the place, its direction there, its width, and how far past the
    /// carriageway's edge a post can stand (<paramref name="past"/>).</summary>
    bool OnRaisedBridge(V2 p, V2? travel, List<(OsmWay way, List<V2> line, float width)> roadWays, out int deck, out V2 near, out V2 along, out float width, out float past)
    {
        deck = 0; near = p; along = default; width = 0f; past = 0f; float best = float.MaxValue;
        if (Terrain == null) return false;
        foreach (var (w, line, wd) in roadWays)
        {
            int d = DeckUnder(w); if (d == 0) continue;
            float room = PavedDeck(w) ? 2.5f : 0.25f;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                var a = line[i]; var ab = line[i + 1] - a; float len2 = ab.LengthSquared(); if (len2 < 1e-4f) continue;
                float u = V2.Dot(p - a, ab) / len2;
                if ((i == 0 && u < 0f) || (i + 2 == line.Count && u > 1f)) continue;   // (past the bridge's end)
                var q = a + ab * Mathf.Clamp01(u); float from = V2.Distance(p, q) - wd / 2f;
                if (from > room + 0.6f || from >= best) continue;
                var dir = ab / Mathf.Sqrt(len2);
                if (travel is V2 t && Math.Abs(V2.Dot(dir, V2.Normalize(t))) < 0.7f) continue;
                best = from; deck = d; near = q; along = dir; width = wd; past = room;
            }
        }
        return deck > 0;
    }

    /// <summary>A post's place beside a bridge's carriageway: as far from the edge as it is, but not nearer than <paramref
    /// name="margin"/> (then <paramref name="usual"/>, as beside other roads) nor past the deck (<paramref name="past"/>).</summary>
    static V2 BesideRoad(V2 p, V2 near, float width, float past, float margin, float usual)
    {
        var off = p - near; float d = off.Length(); if (d < 0.05f) return p;
        float from = d - width / 2f;
        return near + off / d * (width / 2f + Math.Min(past, from < margin ? usual : from));
    }

    /// <summary>The end of the name of a deck's meshes: TerrainHeight lifts them with that deck.</summary>
    static string DeckSuffix(int deck) => deck > 0 ? " bridge L" + deck : "";

    static MeshBuilder OfDeck(Dictionary<int, MeshBuilder> d, int deck) => d.TryGetValue(deck, out var m) ? m : d[deck] = new MeshBuilder();

    /// <summary>
    /// Bridges mapped on one layer though one passes over the other get numbers of their own: a point where both lie took the
    /// height of the nearer deck, so the road's surface on the one bent to the other (in Wellington the motorway's under
    /// Everton Terrace 5 m up to it, and The Terrace's 6 m down to a flight of steps beside it). Also where only the surface's
    /// reach past the deck comes over the other (Everton Terrace's edge went 10 m down to the motorway's bridge, which ends
    /// just before it, across its lanes). Decks less than 1.5 m apart in height and bridges that join stay together.
    /// </summary>
    void KeepDecksApart(IEnumerable<OsmWay> bridges)
    {
        const float cell = 32f, every = 2f, past = TerrainHeight.DeckCorner + 1f;
        var taken = new Dictionary<(int, int), List<(V2 p, float h, float half, int level, OsmWay way)>>();
        foreach (var w in bridges)
        {
            if (!_bridgeDecks.TryGetValue(w, out var deck)) continue;
            var line = new List<(V2 p, float h)>(); float half = RoadWidth(w) / 2f, along = 0f;
            for (int i = 1; i < w.NodeIds.Count; i++)
            {
                V2 a = _pos[w.NodeIds[i - 1]], b = _pos[w.NodeIds[i]]; float len = V2.Distance(a, b); int n = Math.Max(1, (int)Math.Ceiling(len / every));
                for (int k = i == 1 ? 0 : 1; k <= n; k++) line.Add((V2.Lerp(a, b, k / (float)n), deck(along + len * k / n)));
                along += len;
            }
            int layer = Math.Min(9, Layer(w)); var not = new HashSet<int>();
            foreach (var (p, h) in line)
                for (int x = -1; x <= 1; x++) for (int z = -1; z <= 1; z++)
                    if (taken.TryGetValue(((int)Math.Floor(p.X / cell) + x, (int)Math.Floor(p.Y / cell) + z), out var there))
                        foreach (var o in there)
                            if (o.level % 10 == layer && Math.Abs(o.h - h) >= 1.5f && V2.Distance(o.p, p) < half + o.half + past && !not.Contains(o.level) && !o.way.NodeIds.Any(w.NodeIds.Contains)) not.Add(o.level);
            int level = layer; while (not.Contains(level)) level += 10;
            if (level != layer) DecksKeptApart++;
            _deckLevels[w] = level;
            foreach (var (p, h) in line)
            {
                var c = ((int)Math.Floor(p.X / cell), (int)Math.Floor(p.Y / cell));
                if (!taken.TryGetValue(c, out var l)) taken[c] = l = new List<(V2, float, float, int, OsmWay)>();
                l.Add((p, h, half, level, w));
            }
        }
    }

    /// <summary>Ends of bridges whose slab goes on under the road.</summary>
    public int SlabsOn;

    /// <summary>
    /// Where the ground falls away beside a bridge's end, the slab goes on under the road for up to 4 m. The corners of the
    /// road's own surface, right at the bridge's end, lie on that lower ground, and the surface sagged from them (3.5 m in
    /// Everton Terrace's lane in Wellington, over the motorway's cutting). It follows the road's middle, at most 15 % up or down.
    /// </summary>
    void SlabsBeyondEnds(MeshBuilder top, OsmWay w)
    {
        if (!_bridgeDecks.TryGetValue(w, out var deck)) return;
        float length = 0f; for (int i = 1; i < w.NodeIds.Count; i++) length += V2.Distance(_pos[w.NodeIds[i - 1]], _pos[w.NodeIds[i]]);
        GroundWays();
        foreach (bool last in new[] { false, true })
        {
            long node = w.NodeIds[last ? w.NodeIds.Count - 1 : 0]; float h = deck(last ? length : 0f);
            if (!_groundWaysAt.TryGetValue(node, out var here)) continue;
            foreach (var road in here.Where(x => CarRoads.Contains(x.Tag("highway"))))
            {
                int k = road.NodeIds.IndexOf(node); if (k != 0 && k != road.NodeIds.Count - 1) continue;
                var ids = k == 0 ? road.NodeIds.ToList() : Enumerable.Reverse(road.NodeIds).ToList();
                var line = EveryMetre(ids.Where(_pos.ContainsKey).Select(id => _pos[id]).ToList(), out _);
                int n = Math.Min(4, line.Count - 1);
                if (n < 1) continue;
                line = line.GetRange(0, n + 1);
                // (over the deck's end, whose height this mesh is lifted by there)
                var up = line.Select((q, j) => j == 0 ? 0f : Mathf.Clamp(Terrain.At(q.X, q.Y) - h, -0.15f * j, 0.15f * j)).ToList();
                var l = new List<V2>(); var r = new List<V2>(); Geometry2D.Strip(line, RoadWidth(road), 0, l, r);
                if (!l.Take(2).Concat(r.Take(2)).Any(q => Terrain.At(q.X, q.Y) < h - 0.4f)) continue;
                for (int i = 0; i < n; i++)
                    top.Quad(P(l[i], up[i]), P(l[i + 1], up[i + 1]), P(r[i + 1], up[i + 1]), P(r[i], up[i]), new Vector2(l[i].X, l[i].Y) / 4f, new Vector2(l[i + 1].X, l[i + 1].Y) / 4f, new Vector2(r[i + 1].X, r[i + 1].Y) / 4f, new Vector2(r[i].X, r[i].Y) / 4f);
                SlabsOn++;
            }
        }
    }

    /// <summary>The point so many metres along a way.</summary>
    V2 PointAlong(OsmWay w, float d)
    {
        for (int i = 1; i < w.NodeIds.Count; i++)
        {
            V2 a = _pos[w.NodeIds[i - 1]], b = _pos[w.NodeIds[i]]; float len = V2.Distance(a, b);
            if (d <= len || i + 1 == w.NodeIds.Count) return len < 0.01f ? b : V2.Lerp(a, b, Mathf.Clamp01(d / len));
            d -= len;
        }
        return _pos[w.NodeIds[0]];
    }

    /// <summary>The points of the roads for cars that go on from a way's end node (not itself), one from another as long as
    /// just one does, until <paramref name="metres"/> on; the ways are added to <paramref name="ways"/>.</summary>
    List<V2> GoesOn(long node, OsmWay from, HashSet<OsmWay> ways, float metres)
    {
        var points = new List<V2>(); float len = 0f;
        if (!_pos.TryGetValue(node, out var last)) return points;
        while (len < metres && _groundWaysAt.TryGetValue(node, out var there))
        {
            var on = there.Where(x => !ways.Contains(x) && CarRoads.Contains(x.Tag("highway")) && !IsBridge(x) && (x.NodeIds[0] == node || x.NodeIds[x.NodeIds.Count - 1] == node)).ToList();
            if (on.Count != 1) break;
            var n = on[0]; ways.Add(n);
            IEnumerable<long> ids = n.NodeIds[0] == node ? n.NodeIds : Enumerable.Reverse(n.NodeIds);
            foreach (long id in ids.Skip(1)) if (_pos.TryGetValue(id, out var q)) { points.Add(q); len += V2.Distance(last, q); last = q; node = id; }
        }
        return points;
    }

    /// <summary>A line with a point about every metre, and how far along it each lies.</summary>
    static List<V2> EveryMetre(List<V2> line, out List<float> along)
    {
        var points = new List<V2> { line[0] }; along = new List<float> { 0f };
        for (int i = 1; i < line.Count; i++)
        {
            float len = V2.Distance(line[i - 1], line[i]), from = along[along.Count - 1]; int n = Math.Max(1, (int)Math.Round(len));
            for (int k = 1; k <= n; k++) { points.Add(V2.Lerp(line[i - 1], line[i], k / (float)n)); along.Add(from + len * k / n); }
        }
        return points;
    }

    /// <summary>Raises (or lowers) the ground along a road to the heights along its line, over its width and 1 m beside it, and
    /// less over 4 m more; not within 3 m of another road that is nearer.</summary>
    void Shape(List<V2> line, List<float> heights, float half, HashSet<OsmWay> ways, bool up)
    {
        bool OthersGround(float x, float z)
        {
            if (!_groundRoadCells.TryGetValue(((int)Math.Floor(x / 20f), (int)Math.Floor(z / 20f)), out var list)) return false;
            float best = 3f; bool others = false; var q = new V2(x, z);
            foreach (var (a, b, h, way) in list)
            {
                var ab = b - a; float l2 = ab.LengthSquared(), t = l2 > 1e-6f ? Mathf.Clamp01(V2.Dot(q - a, ab) / l2) : 0f, d = V2.Distance(a + ab * t, q) - h;
                if (d < best) { best = d; others = !ways.Contains(way); }
            }
            return others;
        }
        Terrain.Shape(line.Select(q => new Vector2(q.X, q.Y)).ToList(), heights, half + 1f, 4f, up, OthersGround);
    }
}
