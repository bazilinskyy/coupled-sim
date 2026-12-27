using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Cars and mopeds parked along the kerbs of streets about whose parking OpenStreetMap says nothing (most streets of most
/// cities: their kerbs stood empty). A rule, not data: a minor street gets a row of parked vehicles on a side only where
/// its carriageway keeps the traffic's lanes beside it (<see cref="CoupledSim.Maps.MapRoutes.ParkDepth"/>, wholly on the
/// road), and the routes of the traffic run beside that row as they do beside mapped parking (<see cref="Road.ParkLeft"/>).
/// Where OpenStreetMap says anything of a street's parking, that holds. <c>-noKerbParking</c> leaves it out.
/// </summary>
public partial class OsmMapGenerator
{
    static readonly bool _noKerbParking = Array.IndexOf(CommandLine.Args, "-noKerbParking") >= 0;

    /// <summary>Vehicles parked at the kerb by the rule: cars, and mopeds in rows.</summary>
    public int RuleParkedCars, ParkedMopedCount;
    const int MaxRuleCars = 250, MaxParkedMopeds = 400;

    /// <summary>
    /// How full the kerbs are and which part of the places holds mopeds, by country: 0 in Japan, where a car may not stand at
    /// the kerb of a street overnight and nearly none does; mostly mopeds in Vietnam and Laos; a row in four of Spain's.
    /// </summary>
    public static (float full, float mopeds) KerbParkingMix(string country)
    {
        switch (country)
        {
            case "Japan": case "Singapore": return (0f, 0f);
            case "Vietnam": return (0.7f, 0.75f);
            case "Laos": case "Cambodia": case "Thailand": case "Indonesia": return (0.5f, 0.45f);
            case "Spain": case "Italy": return (0.8f, 0.25f);
            case "Egypt": return (0.85f, 0.05f);
            case "United Kingdom": case "Netherlands": case "Belgium": case "France": case "Germany": return (0.75f, 0f);
            case "United States": case "Canada": case "Uruguay": case "Australia": case "New Zealand": return (0.7f, 0f);
            default: return (0.55f, 0.03f);
        }
    }

    /// <summary>Whether OpenStreetMap says something about the parking along a street (parking:left, parking:lane:both,
    /// parking:condition:right, ...): it is obeyed, also where it says "no" or speaks of one side alone.</summary>
    public static bool ParkingTagged(IEnumerable<string> keys) => keys.Any(k => k.StartsWith("parking:", StringComparison.Ordinal));

    /// <summary>
    /// The sides (seen along the traffic's direction, or along the way on a two-way street) on which a street of a width has
    /// room for a row of parked cars wholly on the road beside its lanes: both, else on a one-way street the kerb on the
    /// driver's near side, else none. <paramref name="lanes"/>: the lanes OpenStreetMap gives it (0: not given); a street of
    /// two and more keeps them all at 2.75 m. A one-way street keeps 3.4 m free: with 3.1 m between two rows the traffic's
    /// lanes, moved clear of the one, ran too near the other.
    /// </summary>
    public static (bool left, bool right) KerbParkingSides(float width, bool oneWay, int lanes, bool leftHandTraffic)
    {
        bool Fits(int sides) => MapRoutes.ParkDepth(width, oneWay, sides) > 2f && (!oneWay || width - 2.1f * sides > 3.39f) && (lanes < 2 || width - 2.1f * sides >= lanes * 2.75f);
        if (Fits(2)) return (true, true);
        if (oneWay && Fits(1)) return (leftHandTraffic, !leftHandTraffic);
        return (false, false);
    }

    readonly Dictionary<OsmWay, (bool left, bool right)> _ruleParking = new Dictionary<OsmWay, (bool, bool)>();

    /// <summary>Whether cars park along this side of a way (-1 left, 1 right, as seen along it): as OpenStreetMap says, else by the rule.</summary>
    bool ParkedAlong(OsmWay w, int side) => StreetParking(w, side) || ByRule(w, side);

    bool ByRule(OsmWay w, int side)
    {
        if (!_ruleParking.TryGetValue(w, out var s))
        {
            s = RuleApplies(w) ? KerbParkingSides(RoadWidth(w), IsOneWay(w), int.TryParse(w.Tag("lanes"), out var n) ? n : 0, _map.LeftHandTraffic) : (false, false);
            if (OneWayDir(w) < 0) s = (s.right, s.left);   // (the line runs against the traffic)
            _ruleParking[w] = s;
        }
        return side < 0 ? s.left : s.right;
    }

    bool RuleApplies(OsmWay w)
    {
        var hw = w.Tag("highway");
        if (_noKerbParking || KerbParkingMix(_map.Country).full <= 0f || (hw != "residential" && hw != "unclassified" && hw != "tertiary")) return false;
        // (where the national topography gives the ground, it shows the parking bays there are)
        if (TopographyGround || ParkingTagged(w.Tags.Keys) || IsBridge(w) || Layer(w) != 0 || (w.Tag("tunnel") ?? "no") != "no" || w.Tag("junction") != null || w.Tag("area") == "yes") return false;
        // (a street whose lanes are told apart by their turns or for buses has none to spare; nor one with cycle lanes)
        foreach (var k in w.Tags.Keys)
            if (k.StartsWith("turn:lanes") || k.StartsWith("bus:lanes") || k.StartsWith("psv:lanes") || k.StartsWith("busway") || k == "lanes:bus" || k == "lanes:psv") return false;
        foreach (var k in new[] { "cycleway", "cycleway:both", "cycleway:left", "cycleway:right" })
        {
            var v = w.Tag(k);
            if (v != null && v != "no" && v != "none" && v != "separate") return false;
        }
        if (w.Tag("cyclestreet") == "yes" || w.Tag("bicycle_road") == "yes" || SpeedNumber(w.Tag("maxspeed")) > 50) return false;
        var access = w.Tag("motor_vehicle") ?? w.Tag("vehicle") ?? w.Tag("access");
        if (access != null && access != "yes" && access != "permissive" && access != "destination") return false;
        return !Barred(w) && !_trackNodes.Value.Overlaps(w.NodeIds);
    }

    Lazy<HashSet<long>> _trackNodesMade;
    // (the nodes of tram and railway lines: a street a tram runs in, or crosses, keeps its kerbs free)
    Lazy<HashSet<long>> _trackNodes => _trackNodesMade ??= new Lazy<HashSet<long>>(() =>
        new HashSet<long>(_data.Ways.Where(x => x.Tag("railway") == "tram" || x.Tag("railway") == "rail" || x.Tag("railway") == "light_rail").SelectMany(x => x.NodeIds)));

    // how far a parked vehicle keeps from each node of a street, by what is there: (point, m)
    List<(V2 p, float r)> _noParking;

    /// <summary>
    /// The places at which nobody parks: 5 m (beyond the crossing road's half width) from junctions and the mouths of
    /// driveways and side roads, 6 m from crossings, 15 m from traffic lights and bus stops.
    /// </summary>
    List<(V2 p, float r)> NoParkingPlaces()
    {
        if (_noParking != null) return _noParking;
        _noParking = new List<(V2, float)>();
        var arms = new Dictionary<long, int>(); var half = new Dictionary<long, float>();
        foreach (var w in _data.Ways)
        {
            var hw = w.Tag("highway") ?? "";
            // (cycle paths and pedestrian streets that join a street count too)
            bool car = CarRoads.Contains(hw), path = hw == "cycleway" || hw == "pedestrian" || hw == "track";
            if ((!car && !path) || w.Tag("area") == "yes") continue;
            float h = car ? RoadWidth(w) / 2f : 1.5f;
            for (int i = 0; i < w.NodeIds.Count; i++)
            {
                var id = w.NodeIds[i];
                arms[id] = (arms.TryGetValue(id, out var n) ? n : 0) + (i == 0 || i == w.NodeIds.Count - 1 ? 1 : 2);
                half[id] = Math.Max(half.TryGetValue(id, out var was) ? was : 0f, h);
            }
        }
        foreach (var kv in arms) if (kv.Value >= 3 && _pos.TryGetValue(kv.Key, out var p)) _noParking.Add((p, half[kv.Key] + 5f));
        foreach (var n in _data.Nodes.Values)
        {
            if (n.Tags.Count == 0 || !_pos.TryGetValue(n.Id, out var p)) continue;
            var hw = n.Tag("highway");
            if (hw == "traffic_signals" || hw == "bus_stop" || (n.Tag("public_transport") == "platform" && n.Tag("bus") == "yes")) _noParking.Add((p, 15f));
            else if (hw == "crossing") _noParking.Add((p, 6f));
            else if (n.Tag("entrance") == "garage" || n.Tag("amenity") == "parking_entrance") _noParking.Add((p, 8f));
        }
        return _noParking;
    }

    /// <summary>A place of <see cref="ParkPlace"/> m along a kerb, taken by a car or by a row of mopeds.</summary>
    const float ParkPlace = 6f;

    /// <summary>
    /// The vehicles parked by the rule along a street: a place every 6 m, as many of them taken as the country's kerbs are
    /// full (by the place, the same each run), each facing the way the traffic beside it goes, none within reach of
    /// <see cref="NoParkingPlaces"/>. Mopeds stand in rows of seven, their front wheels to the road.
    /// </summary>
    void ParkByRule(OsmWay w, Action<V2, float> car, Action<V2, float> moped)
    {
        var (full, mopeds) = KerbParkingMix(_map.Country);
        if (!ByRule(w, -1) && !ByRule(w, 1)) return;
        var line = Line(w);
        if (line.Count < 2 || !line.Any(Inside)) return;
        float width = RoadWidth(w), total = Geometry2D.Length(line);
        // (the drawn road: shifted where OpenStreetMap's placement puts it)
        float shift = PlacementShift(w);
        if (shift != 0f) { var l = new List<V2>(); var r = new List<V2>(); Geometry2D.Strip(line, 0f, shift, l, r); line = r; }
        var mid = Geometry2D.PointAt(line, total / 2f).point;
        var keepOff = NoParkingPlaces().Where(k => V2.Distance(k.p, mid) < total / 2f + k.r + width).ToList();
        int ow = OneWayDir(w);
        foreach (int side in new[] { -1, 1 })
        {
            if (!ByRule(w, side)) continue;
            for (float d = 4f; d < total - 4f; d += ParkPlace)
            {
                var (pt, dir) = Geometry2D.PointAt(line, d);
                var n = new V2(dir.Y, -dir.X) * side;
                var p = pt + n * (width / 2f + AsphaltTo(line, d, side, width) - 1f);   // (a car's middle: MapRoutes.ParkDepth)
                float roll = ParkRoll(p, 1);
                if (roll >= full || keepOff.Any(k => V2.Distance(k.p, pt) < k.r + ParkPlace / 2f || V2.Distance(k.p, p) < k.r)) continue;
                // the way the traffic on that side goes: the street's, or on a two-way street the driver's side along the way
                bool along = ow != 0 ? ow > 0 : (side > 0) != _map.LeftHandTraffic;
                var travel = along ? dir : -dir;
                if (ParkRoll(p, 2) >= mopeds) { car(p, Yaw(travel) + (ParkRoll(p, 3) - 0.5f) * 2f); continue; }
                for (int k = 0; k < 7; k++)
                {
                    var q = p + dir * ((k - 3) * 0.78f) + n * 0.02f;
                    if (ParkRoll(q, 4) < 0.15f) continue;   // (a gap in the row)
                    moped(q, Yaw(-n) + 12f * side + (ParkRoll(q, 5) - 0.5f) * 6f);
                }
            }
        }
    }

    /// <summary>Vehicles of the rule left out because one turning at a junction or in a bend drives there.</summary>
    public int ParkedLeftOutOfTurns;

    /// <summary>
    /// Of the places of parked vehicles (their middle and heading; <paramref name="half"/> their width and length, halved)
    /// those a vehicle turning at a junction, or following a sharp bend of the street, needs taken out: its lane cuts the corner (it is rounded for what a car can
    /// steer) further than <see cref="NoParkingPlaces"/> reaches. A car parked in the bend of London's Exeter Street, 1.7 m
    /// beside the lane, held the traffic for a minute.
    /// </summary>
    void OutOfTurns(List<(V2 p, float yaw)> places, V2 half)
    {
        if (places.Count == 0) return;
        const float cell = 8f;
        (int, int) Cell(float x, float z) => (Mathf.FloorToInt(x / cell), Mathf.FloorToInt(z / cell));
        var by = new Dictionary<(int, int), List<int>>(); var near = new HashSet<(int, int)>();
        for (int i = 0; i < places.Count; i++)
        {
            var c = Cell(places[i].p.X, places[i].p.Y);
            if (!by.TryGetValue(c, out var l)) by[c] = l = new List<int>();
            l.Add(i);
            for (int x = -6; x <= 6; x++) for (int z = -6; z <= 6; z++) near.Add((c.Item1 + x, c.Item2 + z));
        }
        var lines = Roads.Where(r => !r.NoThroughTraffic).Select(r => new MapRoutes.RoadLine { Line = r.Line.Select(p => new System.Numerics.Vector3(p.x, p.y, p.z)).ToList(), Width = r.Width, OneWay = r.OneWay,
            ParkLeft = r.ParkLeft, ParkRight = r.ParkRight, BusLeft = r.BusLeft, BusRight = r.BusRight, SpeedKmh = r.SpeedLimitKmh, Lanes = r.Lanes, Shift = r.Shift, TurnLanes = r.TurnLanes }).ToList();
        var taken = new HashSet<int>();
        foreach (var lane in MapRoutes.TurningLanes(lines, _map.LeftHandTraffic, p => near.Contains(Cell(p.X, p.Z))))
            for (int i = 0; i < lane.Count; i++)
            {
                var c = Cell(lane[i].X, lane[i].Z); var at = new V2(lane[i].X, lane[i].Z);
                // (half a car and 0.1 m beside the line, up to 0.8 m more where it bends: the body sweeps wider than its middle)
                var din = lane[i] - lane[Math.Max(0, i - 3)]; var dout = lane[Math.Min(lane.Count - 1, i + 3)] - lane[i];
                float bend = Vector3.Angle(new Vector3(din.X, 0f, din.Z), new Vector3(dout.X, 0f, dout.Z));
                float clear = 1.1f + 0.8f * Mathf.Clamp01(bend / 45f);
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                        if (by.TryGetValue((c.Item1 + x, c.Item2 + z), out var l))
                            foreach (int k in l)
                            {
                                if (taken.Contains(k)) continue;
                                float a = places[k].yaw * Mathf.Deg2Rad; var fwd = new V2(Mathf.Sin(a), Mathf.Cos(a)); var d = at - places[k].p;
                                float beyond = Math.Max(0f, Math.Abs(V2.Dot(d, fwd)) - half.Y), beside = Math.Max(0f, Math.Abs(d.X * fwd.Y - d.Y * fwd.X) - half.X);
                                if (beyond * beyond + beside * beside < clear * clear) taken.Add(k);
                            }
            }
        ParkedLeftOutOfTurns += taken.Count;
        for (int i = places.Count - 1; i >= 0; i--) if (taken.Contains(i)) places.RemoveAt(i);
    }

    /// <summary>Cars parked beside a carriageway (parking tagged street_side, on_kerb or shoulder), and the places left
    /// empty on a map with the national topography because it has no parking bay there.</summary>
    public int CarsInBays, BaysNotFound;

    /// <summary>
    /// The middle of the national topography's parking bay beside a road at a point: how far from the road's line
    /// (<paramref name="from"/>, m along <paramref name="n"/>) the first stretch of parking surface at least 1.6 m deep has
    /// its middle, looking from the line out to 5 m past the road's mapped edge. The topography's carriageway is often
    /// narrower than the width OpenStreetMap's tags give, so the bay may begin inside that width.
    /// </summary>
    bool BayBeside(V2 pt, V2 n, float width, out float from)
    {
        from = 0f;
        float start = -1f;
        for (float o = 0.5f; o <= width / 2f + 5f; o += 0.2f)
        {
            bool bay = TopoKindAt(pt + n * o) == "parking";
            if (bay && start < 0f) start = o;
            if (!bay && start >= 0f)
            {
                if (o - start >= 1.6f) { from = (start + o - 0.2f) / 2f; return true; }
                start = -1f;
            }
        }
        return false;
    }

    /// <summary>How far past a road's edge the asphalt runs to the kerb of a pavement mapped beside it (<see cref="Margins"/>),
    /// along the place of a parked car (the least of three points): 0 where the road's edge is the kerb.</summary>
    float AsphaltTo(List<V2> line, float d, int side, float width)
    {
        float least = float.MaxValue;
        foreach (float at in new[] { d - 2f, d, d + 2f })
        {
            var (pt, dir) = Geometry2D.PointAt(line, at); var n = new V2(dir.Y, -dir.X) * side;
            float gap = MarginAt(pt, dir, n, width);
            if (gap < 0.5f || !OnMargin(pt + n * (width / 2f + gap / 2f))) return 0f;
            least = Math.Min(least, gap);
        }
        return least;
    }

    // a number from 0 to 1 that belongs to a place on the map (to 10 cm): the same every run
    static float ParkRoll(V2 p, int salt)
    {
        unchecked
        {
            uint h = (uint)Mathf.RoundToInt(p.X * 10f) * 73856093u ^ (uint)Mathf.RoundToInt(p.Y * 10f) * 19349663u ^ (uint)(salt + 40) * 83492791u;
            h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; h *= 3266489917u; h ^= h >> 16;
            return (h & 0xffffff) / (float)0x1000000;
        }
    }

    readonly List<GameObject> _parkedMopeds = new List<GameObject>();

    /// <summary>Parked mopeds that stand in a tree, a post or a wall are taken away (as RemoveBlockedParkedCars does cars).</summary>
    void RemoveBlockedMopeds()
    {
        int removed = 0;
        foreach (var m in _parkedMopeds)
        {
            if (m == null) continue;
            bool blocked = TreeTransforms.Any(t => t != null && new Vector2(t.position.x - m.transform.position.x, t.position.z - m.transform.position.z).sqrMagnitude < 1.2f * 1.2f);
            if (!blocked)
                foreach (var c in Physics.OverlapSphere(m.transform.position + Vector3.up * 0.75f, 0.45f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (c.transform.IsChildOf(m.transform) || c.name.StartsWith("Parked moped")) continue;
                    blocked = true; break;
                }
            if (!blocked) continue;
            if (Application.isPlaying) UnityEngine.Object.Destroy(m); else UnityEngine.Object.DestroyImmediate(m);
            removed++; ParkedMopedCount--;
        }
        if (removed > 0) Debug.Log($"OsmMap: {removed} parked mopeds taken away (in a tree, a post or a wall)");
    }
}
