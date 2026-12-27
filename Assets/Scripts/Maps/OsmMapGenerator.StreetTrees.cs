using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Trees beyond the registers' and OpenStreetMap's single ones: the canopy height map's crowns (data: rows of the kind
/// "canopy" in {map}.trees.csv, Tools/canopy.py), OpenStreetMap's tree rows (data: natural=tree_row) and, only where a
/// map's data cannot tell (<see cref="MapInfo.StreetTreesByRule"/>), kerbside trees along the main streets (a rule).
/// Neither the canopy nor a row says which tree stands there: it gets a kind that grows in the place's climate
/// (<see cref="ClimateTree"/>). A place such a tree cannot have (a carriageway, crossing or junction, a wall, a building,
/// a bridge, a track) is left empty. Also the broadleaf trees' lighter meshes for the distance (<see cref="TreeLods"/>).
/// </summary>
public partial class OsmMapGenerator
{
    /// <summary>Trees by where they come from: the canopy height map, OpenStreetMap's tree rows, the rule for kerbside trees.</summary>
    public int CanopyTrees, RowTrees, RuleTrees;
    /// <summary>The kerbside trees the rule planted (they are in <see cref="TreeTransforms"/> too).</summary>
    public readonly List<Transform> RuleTreeTransforms = new List<Transform>();

    /// <summary>
    /// A tree of the kind that grows in a place's streets and gardens, for a <paramref name="roll"/> from 0 to 1: "palm",
    /// "evergreen" (broadleaved, in leaf all year) or "deciduous". The tropics' lowlands: broad evergreen crowns (rain trees,
    /// mangoes, figs) and palms, one in six; the tropics' highlands (Nairobi, Cusco): hardly a palm; the subtropics and the
    /// Mediterranean mixed; further from the equator deciduous trees.
    /// </summary>
    public static string ClimateTree(string country, double latitude, float roll)
    {
        float palms, evergreens;
        double lat = Math.Abs(latitude);
        switch (country)
        {
            case "Kenya": case "Ethiopia": case "Rwanda": case "Uganda": palms = 0.04f; evergreens = 0.94f; break;
            case "Peru": case "Bolivia": case "Ecuador": case "Colombia": palms = 0f; evergreens = 0.8f; break;
            case "Japan": case "South Korea": palms = 0f; evergreens = 0.3f; break;    // (zelkovas, ginkgos, cherries; camphors)
            case "Australia": case "New Zealand": palms = 0.05f; evergreens = 0.8f; break;
            case "Uruguay": palms = 0.08f; evergreens = 0.15f; break;                   // (Montevideo's planes)
            default:
                if (lat < 23.6) { palms = 0.16f; evergreens = 0.84f; }
                else if (lat < 36) { palms = 0.15f; evergreens = 0.6f; }
                else { palms = 0f; evergreens = lat < 43 ? 0.15f : 0f; }
                break;
        }
        return roll < palms ? "palm" : roll < palms + evergreens ? "evergreen" : "deciduous";
    }

    /// <summary>A number from 0 to 1 that belongs to a place on the map (to 10 cm), the same every run and whatever else is built.</summary>
    static float PlaceRoll(V2 p, int salt)
    {
        unchecked
        {
            uint h = (uint)Mathf.RoundToInt(p.X * 10f) * 73856093u ^ (uint)Mathf.RoundToInt(p.Y * 10f) * 19349663u ^ (uint)salt * 83492791u;
            h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; h *= 3266489917u; h ^= h >> 16;
            return (h & 0xffffff) / (float)0x1000000;
        }
    }

    // where trees may not stand: round junctions and crossings, on railway tracks, and with their crown in a raised bridge
    // (of a road, a path or a railway: the pieces of its middle line, with half its deck's width); in 20 m cells
    Dictionary<(int, int), List<(V2 p, float half, bool crossing)>> _treeKeepOff;
    Dictionary<(int, int), List<(V2 a, V2 b)>> _trackCells;
    Dictionary<(int, int), List<(V2 a, V2 b, float half)>> _raisedCells;
    Dictionary<(int, int), List<V2>> _treeSpots;
    static (int, int) TreeCell(V2 p, float size) => ((int)Math.Floor(p.X / size), (int)Math.Floor(p.Y / size));

    void TreeKeepOff()
    {
        if (_treeKeepOff != null) return;
        _treeKeepOff = new Dictionary<(int, int), List<(V2, float, bool)>>();
        _trackCells = new Dictionary<(int, int), List<(V2, V2)>>(); _raisedCells = new Dictionary<(int, int), List<(V2, V2, float)>>();
        var arms = new Dictionary<long, int>(); var half = new Dictionary<long, float>();
        foreach (var w in _data.Ways)
        {
            var rail = w.Tag("railway");
            if ((rail == "rail" || rail == "tram" || rail == "light_rail" || rail == "narrow_gauge") && Layer(w) == 0 && (w.Tag("tunnel") ?? "no") == "no")
            {
                var l = Densified(Line(w).DefaultIfEmpty().ToList(), 10f);
                for (int i = 1; i < l.Count; i++) Put(_trackCells, TreeCell((l[i - 1] + l[i]) / 2f, 20f), (l[i - 1], l[i]));
            }
            bool car = CarRoads.Contains(w.Tag("highway") ?? "");
            if ((w.Tag("bridge") ?? "no") != "no" && Layer(w) >= 1 && (w.Tag("highway") != null || rail != null))
            {
                float deck = car ? RoadWidth(w) / 2f + 2.5f : 2.5f;
                var l = Densified(Line(w).DefaultIfEmpty().ToList(), 10f);
                for (int i = 1; i < l.Count; i++) Put(_raisedCells, TreeCell((l[i - 1] + l[i]) / 2f, 20f), (l[i - 1], l[i], deck));
            }
            if (!car || w.Tag("area") == "yes") continue;
            float h = RoadWidth(w) / 2f;
            for (int i = 0; i < w.NodeIds.Count; i++)
            {
                var id = w.NodeIds[i];
                arms[id] = (arms.TryGetValue(id, out var n) ? n : 0) + (i == 0 || i == w.NodeIds.Count - 1 ? 1 : 2);
                half[id] = Math.Max(half.TryGetValue(id, out var was) ? was : 0f, h);
            }
        }
        foreach (var kv in arms)
        {
            if (!_pos.TryGetValue(kv.Key, out var p)) continue;
            bool crossing = _data.Nodes.TryGetValue(kv.Key, out var node) && IsCrossing(node);
            if (crossing || kv.Value >= 3) Put(_treeKeepOff, TreeCell(p, 20f), (p, half[kv.Key], crossing));
        }
    }

    static void Put<T>(Dictionary<(int, int), List<T>> cells, (int, int) c, T item)
    {
        if (!cells.TryGetValue(c, out var l)) cells[c] = l = new List<T>();
        l.Add(item);
    }

    static IEnumerable<T> Around<T>(Dictionary<(int, int), List<T>> cells, (int x, int y) c)
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                if (cells.TryGetValue((c.x + dx, c.y + dy), out var l))
                    foreach (var o in l) yield return o;
    }

    /// <summary>Whether one of the trees placed so far stands within <paramref name="apart"/> m (at most 10).</summary>
    bool TreeWithin(V2 p, float apart)
    {
        if (_treeSpots == null)
        {
            _treeSpots = new Dictionary<(int, int), List<V2>>();
            foreach (var t in TreeTransforms) if (t != null) { var q = new V2(t.position.x, t.position.z); Put(_treeSpots, TreeCell(q, 10f), q); }
        }
        foreach (var q in Around(_treeSpots, TreeCell(p, 10f))) if (V2.DistanceSquared(p, q) < apart * apart) return true;
        return false;
    }

    /// <summary>
    /// Whether a tree whose place is only known to a metre or two (the canopy's, a row's, the rule's) can stand at
    /// <paramref name="p"/> (already beside the carriageway): not on a road, at a crossing or in the mouth of a junction
    /// (<paramref name="corner"/> m beyond its widest road's half width, for the sight lines), on a track, on or under a
    /// raised bridge, with its crown (<paramref name="crown"/> m to each side) in one, in a building or with its trunk against anything solid but the ground (a wall, a shelter, a post;
    /// parked cars give way to trees: RemoveBlockedParkedCars).
    /// </summary>
    bool TreeCanStand(V2 p, float trunk, float crown, float apart, float corner, List<(OsmWay way, List<V2> line, float width)> roadWays, HashSet<Transform> parked)
    {
        if (!Inside(p) || TreeWithin(p, apart) || InCarriageway(p, trunk + KerbToTrunk - 0.05f, 0.9f, out _)) return false;
        TreeKeepOff();
        foreach (var (q, half, crossing) in Around(_treeKeepOff, TreeCell(p, 20f)))
            if (V2.Distance(p, q) < half + (crossing ? Math.Max(2.5f, corner) : corner)) return false;
        foreach (var (a, b) in Around(_trackCells, TreeCell(p, 20f)))
        {
            var ab = b - a; float len2 = ab.LengthSquared(); if (len2 < 1e-4f) continue;
            if (V2.Distance(p, a + ab * Mathf.Clamp01(V2.Dot(p - a, ab) / len2)) < 2.5f) return false;
        }
        foreach (var (a, b, half) in Around(_raisedCells, TreeCell(p, 20f)))
        {
            var ab = b - a; float len2 = ab.LengthSquared(); if (len2 < 1e-4f) continue;
            float u = V2.Dot(p - a, ab) / len2, over = 1f / Mathf.Sqrt(len2);   // (beside the piece, or within 1 m of its ends: beyond them the street goes on)
            if (u > -over && u < 1f + over && V2.Distance(p, a + ab * u) < half + crown) return false;
        }
        if (OnRaisedBridge(p, null, roadWays, out _, out _, out _, out _, out _)) return false;
        if (OnDrawnRoad(p) || OnMargin(p)) return false;
        foreach (var h in Physics.RaycastAll(new Vector3(p.X, 300f, p.Y), Vector3.down, 300f, ~0, QueryTriggerInteraction.Ignore))
            if (h.point.y > 2f && IsBuildingPart(h.collider.name)) return false;
        foreach (var c in Physics.OverlapSphere(new Vector3(p.X, trunk + 0.9f, p.Y), Math.Max(0.7f, trunk + 0.2f), ~0, QueryTriggerInteraction.Ignore))
            if (!OfParkedCar(c.transform, parked)) return false;
        return true;
    }

    static bool IsBuildingPart(string n) => n.StartsWith("Buildings", StringComparison.Ordinal) || n.StartsWith("Roofs", StringComparison.Ordinal) || n.StartsWith("Real buildings", StringComparison.Ordinal);

    static bool OfParkedCar(Transform t, HashSet<Transform> parked)
    {
        for (; t != null; t = t.parent) if (parked.Contains(t)) return true;
        return false;
    }

    /// <summary>A tree of a kind (<see cref="TreeKind"/>) on the map, <paramref name="height"/> m tall, its crown
    /// <paramref name="broad"/> times as wide as the model's shape makes it.</summary>
    /// <summary>Between the kerb and a trunk (m): the mirrors of a car along the kerb pass it, and a car's camera does not
    /// have the bark in its face.</summary>
    const float KerbToTrunk = 0.7f;

    /// <summary>Beyond the half width of the roads at a junction (m): cars that turn swing out over the corners.</summary>
    const float JunctionClear = 5f;

    /// <summary>How far a planted tree's trunk reaches from its place (m): the trunk of the models grows with the tree.</summary>
    float TrunkReach(string kind, float height, float broad)
    {
        return kind == "palm" || kind == "conifer" ? 0.35f : BroadleafReach(BroadleafScale(height) * broad);
    }

    // a broadleaf model's trunk at a scale of its width
    float BroadleafReach(float scale)
    {
        var c = _assets.Trees[0].GetComponent<CapsuleCollider>();
        return (c != null ? c.radius + 0.3f : 0.8f) * scale;   // (the roots flare out beyond the collider: SlimFoot)
    }

    /// <summary>
    /// A tree mapped at its place (a register's, OpenStreetMap's single ones) put with its whole trunk behind the kerb, as
    /// the canopy's are, where there is room; the road's width is an estimate, so its kerb can lie on the tree's place.
    /// </summary>
    void BehindKerb(GameObject tree, float reach)
    {
        var at = tree.transform.position; var from = new V2(at.x, at.z);
        var p = InCarriageway(from, reach + KerbToTrunk, reach + KerbToTrunk, out var edge) ? edge : from;
        p = BehindMargin(p, reach);
        if (p == from || InCarriageway(p, reach, 0f, out _) || WallWithin(p, reach)) return;
        tree.transform.position = new Vector3(p.X, at.y, p.Y);
        TreesBehindKerb++;
    }
    /// <summary>Mapped trees moved back so that their trunk clears the kerb.</summary>
    public int TreesBehindKerb;

    /// <summary>The model stands on a disc of earth 4 m wide that grows with it, over the kerb: one as wide as a tree pit.</summary>
    static void EarthOfAPit(GameObject tree, float reach)
    {
        var earth = tree.transform.Find("Ground");
        if (earth == null) return;
        float across = 2f * (reach + 0.1f);
        var by = earth.lossyScale;
        earth.localPosition = new Vector3(0f, earth.localPosition.y, 0f);
        earth.localScale = Vector3.Scale(earth.localScale, new Vector3(across / Mathf.Max(by.x, 0.01f), 1f, across / Mathf.Max(by.z, 0.01f)));
    }

    /// <summary>How far a tree's crown reaches to each side (m).</summary>
    static float CrownReach(string kind, float height, float broad) => kind == "palm" ? 0.3f * Math.Min(height, 15f) : kind == "conifer" ? 0.2f * height : 0.4f * height * broad;

    float BroadleafScale(float height) => Mathf.Clamp(height / PrefabHeight(_assets.Trees[0], 12f), 0.25f, 1.6f);

    /// <summary>
    /// The place of a tree and how broad it is, given where its crown was seen: beside the road if that is over one, as far
    /// from the kerb as its trunk is thick; a slimmer tree of the same height where the broad one has no room, else none.
    /// </summary>
    bool TreePlace(V2 at, string kind, float height, float apart, float corner, List<(OsmWay way, List<V2> line, float width)> roadWays, HashSet<Transform> parked, out V2 p, out float broad)
    {
        p = at; broad = 1f;
        // (each tree a little broader or narrower than the next: the models are four)
        foreach (var b in new[] { BroadCrown(kind) * (0.85f + 0.3f * PlaceRoll(at, 6)), 0.6f })
        {
            broad = b;
            float trunk = TrunkReach(kind, height, b);
            p = InCarriageway(at, trunk + KerbToTrunk, trunk + KerbToTrunk, out var edge) ? edge : at;
            p = BehindMargin(p, trunk);
            if (TreeCanStand(p, trunk, CrownReach(kind, height, b), apart, corner, roadWays, parked)) return true;
        }
        return false;
    }

    /// <summary>A trunk's place moved off the asphalt that runs on to a pavement mapped beside the road, to behind its kerb.</summary>
    V2 BehindMargin(V2 p, float trunk)
    {
        if (!OnMargin(p) || !InCarriageway(p, WidestMargin + 1f, 0f, out var edge) || V2.DistanceSquared(p, edge) < 1e-4f) return p;
        var outward = V2.Normalize(p - edge);
        float clear = trunk + KerbToTrunk;
        for (float d = 0f; d <= WidestMargin + clear; d += 0.1f) if (!OnMargin(p + outward * (d - clear)) && !OnMargin(p + outward * d)) return p + outward * d;
        return p;
    }

    Transform PlantTree(string kind, V2 p, float height, float broad, Transform props)
    {
        float yaw = PlaceRoll(p, 1) * 360f; int pick = (int)(PlaceRoll(p, 2) * 997f);
        GameObject go;
        // (palms of streets and gardens are 6-15 m tall; the canopy's tallest crowns are broad trees)
        if (kind == "palm" || kind == "conifer") go = MakeTree(kind, P(p, 0.1f), Mathf.Clamp(height, 5f, kind == "palm" ? 15f : 30f), yaw, props, pick);
        else
        {
            var prefab = _assets.Trees[pick % _assets.Trees.Length];
            go = UnityEngine.Object.Instantiate(prefab, P(p, 0.1f), Quaternion.Euler(0, yaw, 0), props);
            float s = BroadleafScale(height);
            go.transform.localScale = Vector3.Scale(go.transform.localScale, new Vector3(s * broad, s, s * broad));
            EarthOfAPit(go, TrunkReach(kind, height, broad));
        }
        TreeLods(go, kind);
        TreeTransforms.Add(go.transform);
        if (kind == "evergreen") EvergreenTrees.Add(go.transform);
        if (_treeSpots != null) Put(_treeSpots, TreeCell(p, 10f), p);
        return go.transform;
    }

    // the crowns of the tropics' broad street trees (rain trees, flame trees, mangoes) are nearly as wide as the tree is
    // tall; not at the tropics' edge (São Paulo, 23.5° south and 760 m up)
    float BroadCrown(string kind) => kind == "evergreen" && Math.Abs(_map.Latitude) < 20.0 ? 1.3f : 1f;

    /// <summary>
    /// How far apart two trees of the canopy map stand (m), for a tree of a height. The map gives the tallest point of
    /// every 5 m square under trees, so one wide crown comes as several "trees": each drawn with its whole crown, a street
    /// under old trees became a wood of trunks. Within 0.4 times its height (half the width of a usual crown) there is one;
    /// in the lowland tropics 0.3: their real streets show more green than the maps (Luang Prabang 31% of the view).
    /// </summary>
    public static float CanopySpacing(float height, double latitude) => Mathf.Clamp((Math.Abs(latitude) < 20.0 ? 0.3f : 0.4f) * height, 3.5f, 10f);

    /// <summary>The canopy height map's crowns as trees (data): their places and heights; the kind from the climate.</summary>
    void PlaceCanopyTrees(List<MapExtras.Record> crowns, int room, List<(OsmWay way, List<V2> line, float width)> roadWays, HashSet<Transform> parked, Transform props)
    {
        // (the tallest first: a wide crown stands for the lower points of its own that the map has round it)
        foreach (var r in crowns.Take(Math.Max(0, room)).OrderByDescending(c => c.Float("height", 10f)).ThenBy(c => c.X).ThenBy(c => c.Z))
        {
            var at = new V2(r.X, r.Z);
            if (!Inside(at)) continue;
            float height = r.Float("height", 10f) * (0.92f + 0.16f * PlaceRoll(at, 4));
            var kind = ClimateTree(_map.Country, _map.Latitude, PlaceRoll(at, 3));
            if (kind == "palm" && height > 18f) kind = "evergreen";
            // (a crown over the road belongs to a tree beside it)
            if (!TreePlace(at, kind, height, CanopySpacing(height, _map.Latitude), JunctionClear, roadWays, parked, out var p, out var broad)) continue;
            PlantTree(kind, p, height, broad, props);
            CanopyTrees++;
        }
    }

    /// <summary>OpenStreetMap's tree rows (natural=tree_row, data): a tree every 8 m, or as many as its tags say.</summary>
    void PlaceTreeRows(List<(OsmWay way, List<V2> line, float width)> roadWays, HashSet<Transform> parked, Transform props)
    {
        foreach (var w in _data.Ways)
        {
            if (w.Tag("natural") != "tree_row") continue;
            var line = w.NodeIds.Where(_pos.ContainsKey).Select(id => _pos[id]).ToList();
            if (line.Count < 2) continue;
            float len = Geometry2D.Length(line), step = ParseMetres(w.Tag("spacing"), 0f);
            if (step < 2f) step = int.TryParse(w.Tag("count"), out var count) && count > 1 ? Mathf.Max(3f, len / (count - 1)) : 8f;
            var species = w.Tag("genus") ?? w.Tag("species") ?? w.Tag("taxon") ?? w.Tag("species:en");
            bool known = species != null || w.Tag("leaf_type") != null || w.Tag("leaf_cycle") != null;
            var kind = known ? TreeKind(species, w.Tag("leaf_type"), w.Tag("leaf_cycle")) : ClimateTree(_map.Country, _map.Latitude, PlaceRoll(line[0], 3));
            float height = ParseMetres(w.Tag("height"), 10f);
            for (float d = 0f; d <= len + 0.01f; d += step)
            {
                var at = Geometry2D.PointAt(line, d).point;
                float tall = height * (0.92f + 0.16f * PlaceRoll(at, 4));
                if (!TreePlace(at, kind, tall, Mathf.Min(4.5f, step * 0.8f), JunctionClear, roadWays, parked, out var p, out var broad)) continue;
                PlantTree(kind, p, tall, broad, props);
                RowTrees++;
            }
        }
    }

    /// <summary>
    /// Kerbside trees by rule, where the map's data cannot tell (<see cref="MapInfo.StreetTreesByRule"/>): along streets of
    /// the classes that are planted (primary, secondary and tertiary, 6 m wide and more) with a pavement, on each side that
    /// has one, every 10 m, 0.6 m behind the kerb, some places empty; not at crossings, junctions and the mouths of
    /// driveways, on bridges, nor where the pavement leaves a trunk less than 1.6 m from a wall. A street on which the data
    /// has trees keeps to those.
    /// </summary>
    void PlantStreetsByRule(List<(OsmWay way, List<V2> line, float width)> roadWays, HashSet<Transform> parked, Transform props)
    {
        // (all streets judged before the first is planted: a planted one does not count as data for the next)
        var bare = roadWays.Where(r => PlantedByRule(r.way) && r.width >= 6f && !DataHasTrees(r.line, r.width)).ToList();
        foreach (var (w, line, width) in bare)
        {
            var sw = SidewalkOf(w, w.Tag("highway"));
            float len = Geometry2D.Length(line);
            foreach (int side in new[] { -1, 1 })
            {
                if ((sw == "left" && side > 0) || (sw == "right" && side < 0)) continue;
                for (float d = 5f; d < len - 3f; d += 10f)
                {
                    var (c, dir) = Geometry2D.PointAt(line, d);
                    var kind = ClimateTree(_map.Country, _map.Latitude, PlaceRoll(line[0], 3));   // (one kind along a street)
                    float tall = 8f + 3f * PlaceRoll(c, 4 + side), trunk = TrunkReach(kind, tall, BroadCrown(kind));
                    var n = new V2(dir.Y, -dir.X) * side;
                    var p = c + n * (width / 2f + Math.Max(0f, MarginAt(c, dir, n, width)) + KerbToTrunk + trunk);   // (behind the kerb of a pavement mapped beside the road)
                    if (PlaceRoll(p, 5) < 0.12f || !TreeCanStand(p, trunk, CrownReach(kind, tall, BroadCrown(kind)), 7f, JunctionClear, roadWays, parked) || WallWithin(p, 1.6f)) continue;
                    var t = PlantTree(kind, p, tall, BroadCrown(kind), props);
                    RuleTreeTransforms.Add(t); RuleTrees++;
                }
            }
        }
    }

    bool PlantedByRule(OsmWay w)
    {
        var hw = w.Tag("highway");
        if ((hw != "primary" && hw != "secondary" && hw != "tertiary") || IsBridge(w) || Layer(w) != 0 || w.Tag("junction") != null) return false;
        var sw = SidewalkOf(w, hw);
        return sw != "no" && sw != "none" && sw != "verge";
    }

    // two trees or more, and one every 80 m at least, within 4 m of the street's edges
    bool DataHasTrees(List<V2> line, float width)
    {
        float len = Geometry2D.Length(line); int n = 0;
        foreach (var t in TreeTransforms)
        {
            if (t == null) continue;
            var p = new V2(t.position.x, t.position.z);
            for (int i = 1; i < line.Count; i++)
            {
                var ab = line[i] - line[i - 1]; float len2 = ab.LengthSquared(); if (len2 < 1e-4f) continue;
                if (V2.Distance(p, line[i - 1] + ab * Mathf.Clamp01(V2.Dot(p - line[i - 1], ab) / len2)) > width / 2f + 4f) continue;
                n++; break;
            }
        }
        return n >= 2 && n >= len / 80f;
    }

    static bool WallWithin(V2 p, float reach)
    {
        foreach (var c in Physics.OverlapSphere(new Vector3(p.X, 1.8f, p.Y), reach, ~0, QueryTriggerInteraction.Ignore)) if (IsBuildingPart(c.name)) return true;
        return false;
    }

    // ---- lighter trees for the distance

    static readonly Dictionary<Mesh, Mesh[]> _lightTrees = new Dictionary<Mesh, Mesh[]>();

    /// <summary>
    /// A broadleaf tree's levels of detail: the model has some 15,000 triangles (6,000 leaf cards), drawn whole at every
    /// distance. From some 50 m on it is drawn with a quarter of its leaf cards, each twice as wide, and from 150 m on with
    /// one in fourteen, so its crown stays as full; culled where it is 2% of the picture's height, as before. Palms and
    /// conifers (some 3,000 triangles) are drawn whole. The broadleaf trees also get the foot of a street tree
    /// (<see cref="SlimFoot"/>) and the leaf colour of their kind (<see cref="LeafTint"/>) here.
    /// </summary>
    void TreeLods(GameObject go, string kind)
    {
        MeshFilter tree = null;
        foreach (var f in go.GetComponentsInChildren<MeshFilter>(true))
            if (f.sharedMesh != null && f.sharedMesh.isReadable && f.sharedMesh.subMeshCount == 2 && f.sharedMesh.vertexCount > 6000) { tree = f; break; }
        var r = tree != null ? tree.GetComponent<MeshRenderer>() : null;
        if (r == null || r.sharedMaterials.Length < 2) { CullWhenSmall(go, 0.02f); return; }
        int leaves = r.sharedMaterials[0] != null && r.sharedMaterials[0].name.IndexOf("leaves", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1;
        if (!_slimTrees.TryGetValue(tree.sharedMesh, out var slim) || slim == null)
            _slimTrees[tree.sharedMesh] = slim = SlimFoot(tree.sharedMesh, 1 - leaves);
        tree.sharedMesh = slim;
        var mats = r.sharedMaterials;
        mats[leaves] = LeafMaterial(mats[leaves], kind, (int)(PlaceRoll(new V2(go.transform.position.x, go.transform.position.z), 7) * LeafShades.Length));
        r.sharedMaterials = mats;
        if (!_lightTrees.TryGetValue(tree.sharedMesh, out var light) || light.Any(m => m == null))
        {
            _lightTrees[tree.sharedMesh] = light = new[] { LightTree(tree.sharedMesh, leaves, 4, 1.9f, 9), LightTree(tree.sharedMesh, leaves, 14, 3.3f, 3) };
        }
        if (!go.TryGetComponent<LODGroup>(out var lod)) lod = go.AddComponent<LODGroup>();
        var all = go.GetComponentsInChildren<Renderer>(true);
        var others = all.Where(x => x != r).ToArray();
        var levels = new[] { new LOD(0.6f, all), new LOD(0.2f, null), new LOD(0.02f, null) };
        for (int k = 0; k < 2; k++)
        {
            var o = new GameObject("Tree, lighter " + (k + 1)) { layer = tree.gameObject.layer };
            o.transform.SetParent(tree.transform, false);
            o.AddComponent<MeshFilter>().sharedMesh = light[k];
            var lr = o.AddComponent<MeshRenderer>();
            lr.sharedMaterials = r.sharedMaterials; lr.shadowCastingMode = r.shadowCastingMode;
            levels[k + 1].renderers = k == 0 ? others.Append(lr).ToArray() : new Renderer[] { lr };
        }
        lod.SetLODs(levels);
        lod.RecalculateBounds();
    }

    // ---- the broadleaf models as street trees

    static readonly Dictionary<Mesh, Mesh> _slimTrees = new Dictionary<Mesh, Mesh>();
    static readonly Dictionary<(Material, bool, int), Material> _leafMats = new Dictionary<(Material, bool, int), Material>();

    /// <summary>
    /// What the models' leaf colour is multiplied by (sRGB): measured against the pixels of trees in real dashcam frames of
    /// the 20 cities (Tools/realism_images.py, "How the vegetation looks"), in which leaves are less saturated and darker
    /// than the models' vivid yellow-green. The evergreen broadleaves of warm places (figs, mangoes, camphors) are darker
    /// than the deciduous trees of Europe and North America: brightness 0.30 against 0.38 in those frames.
    /// </summary>
    public static Color LeafTint(bool evergreen) => evergreen ? new Color(0.74f, 0.74f, 0.89f) : new Color(0.92f, 0.92f, 1.10f);

    // a tree's own shade: as the models, yellower, deeper green, duller
    static readonly Color[] LeafShades = { Color.white, new Color(1.10f, 1.03f, 0.95f), new Color(0.86f, 0.93f, 0.95f), new Color(0.97f, 0.92f, 1.08f) };

    /// <summary>A leaf material in the colour of a kind of tree and one of the shades trees differ by; its name still says
    /// that it is leaves, by which EnvironmentController finds those that turn and fall.</summary>
    static Material LeafMaterial(Material model, string kind, int shade)
    {
        if (model == null) return null;
        shade = Mathf.Clamp(shade, 0, LeafShades.Length - 1);
        var key = (model, kind == "evergreen", shade);
        if (_leafMats.TryGetValue(key, out var m) && m != null) return m;
        var c = LeafTint(key.Item2) * LeafShades[shade]; c.a = 1f;
        m = new Material(model) { name = $"{model.name} {(key.Item2 ? "evergreen" : "deciduous")} {shade}", hideFlags = HideFlags.DontUnloadUnusedAsset };
        m.SetColor("_BaseColor", c);
        return _leafMats[key] = m;
    }

    /// <summary>
    /// A tree's mesh without its spread of roots: the models are trees of a wood, their roots up to 2.3 m from the middle of
    /// a trunk 1 m thick, and behind a kerb those lay over it on the road. Below 2.5 m whatever of the trunk is further out
    /// than <see cref="FootRadius"/> is drawn in to a slight flare.
    /// </summary>
    public static Mesh SlimFoot(Mesh full, int barkSubMesh)
    {
        var m = UnityEngine.Object.Instantiate(full);
        m.name = full.name; m.hideFlags = HideFlags.DontUnloadUnusedAsset;
        var v = m.vertices;
        foreach (int i in m.GetTriangles(barkSubMesh).Distinct())
        {
            float out2 = v[i].x * v[i].x + v[i].z * v[i].z;
            if (v[i].y > 2.5f || out2 <= FootRadius * FootRadius) continue;
            float reach = Mathf.Sqrt(out2), to = FootRadius + (reach - FootRadius) * 0.12f;
            v[i] = new Vector3(v[i].x * to / reach, v[i].y, v[i].z * to / reach);
        }
        m.SetVertices(v);
        m.RecalculateBounds();
        return m;
    }
    const float FootRadius = 0.55f;

    /// <summary>A tree's mesh with one in <paramref name="keepOneIn"/> of its leaf cards, each <paramref name="grow"/> times
    /// as large about its middle, and the <paramref name="limbs"/> largest parts of its trunk and branches.</summary>
    public static Mesh LightTree(Mesh full, int leafSubMesh, int keepOneIn, float grow, int limbs)
    {
        var v = full.vertices; var nrm = full.normals; var tan = full.tangents; var uv = full.uv; var col = full.colors32;
        var parent = new int[v.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        int Root(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }
        var from = new List<int>(); var at = new List<Vector3>();
        var tris = new[] { new List<int>(), new List<int>() };
        for (int sub = 0; sub < 2; sub++)
        {
            var t = full.GetTriangles(sub);
            for (int i = 0; i < t.Length; i += 3) { parent[Root(t[i])] = Root(t[i + 1]); parent[Root(t[i + 1])] = Root(t[i + 2]); }
            // the pieces, in the order they come in the mesh
            var pieces = new List<List<int>>(); var of = new Dictionary<int, int>();
            for (int i = 0; i < t.Length; i += 3)
            {
                int root = Root(t[i]);
                if (!of.TryGetValue(root, out var k)) { of[root] = k = pieces.Count; pieces.Add(new List<int>()); }
                pieces[k].Add(t[i]); pieces[k].Add(t[i + 1]); pieces[k].Add(t[i + 2]);
            }
            bool leaf = sub == leafSubMesh;
            IEnumerable<List<int>> kept;
            if (leaf)
            {
                var rng = new System.Random(4099);
                kept = pieces.Where(_ => rng.Next(keepOneIn) == 0).ToList();
            }
            else
            {
                // the longest parts: the trunk and the main limbs
                float Reach(List<int> p) { var b = new Bounds(v[p[0]], Vector3.zero); foreach (var i in p) b.Encapsulate(v[i]); return b.size.magnitude + (b.min.y < 1f ? 100f : 0f); }
                kept = pieces.OrderByDescending(Reach).Take(limbs).ToList();
            }
            foreach (var p in kept)
            {
                var mid = Vector3.zero; var own = p.Distinct().ToList();
                foreach (var i in own) mid += v[i] / own.Count;
                var to = new Dictionary<int, int>();
                foreach (var i in own) { to[i] = from.Count; from.Add(i); at.Add(leaf ? mid + (v[i] - mid) * grow : v[i]); }
                foreach (var i in p) tris[sub].Add(to[i]);
            }
        }
        var m = new Mesh { name = full.name + " 1/" + keepOneIn, hideFlags = HideFlags.DontUnloadUnusedAsset };
        if (at.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.SetVertices(at);
        if (nrm.Length == v.Length) m.SetNormals(from.Select(i => nrm[i]).ToList());
        if (tan.Length == v.Length) m.SetTangents(from.Select(i => tan[i]).ToList());
        if (uv.Length == v.Length) m.SetUVs(0, from.Select(i => uv[i]).ToList());
        if (col.Length == v.Length) m.SetColors(from.Select(i => col[i]).ToList());
        m.subMeshCount = 2; m.SetTriangles(tris[0], 0); m.SetTriangles(tris[1], 1);
        m.RecalculateBounds();
        return m;
    }
}
