using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Who goes first where map traffic crosses at a junction without traffic lights (TrafficCar.Conflict), by the rules of
/// the road rather than by who comes first:
/// <list type="bullet">
/// <item>a vehicle passing a give-way or stop sign (OpenStreetMap's highway=give_way and stop nodes, the Dutch sign
/// register's B6 and B7) gives way to the traffic it meets at the junction after it;</item>
/// <item>traffic entering a roundabout gives way to traffic on it;</item>
/// <item>without signs, a minor road gives way to a major one (residential and service streets to tertiary, tertiary to
/// secondary and up);</item>
/// <item>on roads of the same class, traffic from the right goes first (from the left in left-hand traffic), as the
/// Vienna Convention's rule and the US one for junctions without signs say;</item>
/// <item>with signs on both (an all-way stop), the first there goes first, as before;</item>
/// <item>outside built-up areas (a road of 60 km/h or more, or a roundabout reached from one), cyclists give way to the
/// cars they cross, at roundabouts and side roads, as Dutch roads mark it (CROW), and cars turning off do not wait for
/// the cyclists riding straight on beside them; in built-up areas the cyclists go first, as before.</item>
/// </list>
/// The roads come from the map generator's (their class, whether they are a roundabout), the signs from the TrafficSign
/// objects on the map, both indexed by 20 m cell.
/// </summary>
public static class JunctionPriority
{
    struct Seg { public Vector3 A, B; public float Half, Kmh; public int Rank; public bool Roundabout, OneWay; }
    struct SignAt { public Vector3 P, Facing; }

    static readonly Dictionary<(int, int), List<Seg>> _roads = new Dictionary<(int, int), List<Seg>>();
    static readonly Dictionary<(int, int), List<SignAt>> _signs = new Dictionary<(int, int), List<SignAt>>();
    const float Cell = 20f;

    public static bool Any => _roads.Count > 0;
    public static int Roads, GiveWaySigns;

    /// <summary>The class of a road (OpenStreetMap's highway=): 5 motorway and trunk, 4 primary, 3 secondary, 2 tertiary,
    /// 1 the rest (residential, unclassified, living streets, service roads).</summary>
    public static int Rank(string highway)
    {
        if (string.IsNullOrEmpty(highway)) return 1;
        if (highway.StartsWith("motorway") || highway.StartsWith("trunk")) return 5;
        if (highway.StartsWith("primary")) return 4;
        if (highway.StartsWith("secondary")) return 3;
        if (highway.StartsWith("tertiary")) return 2;
        return 1;
    }

    static (int, int) Key(Vector3 p) => (Mathf.FloorToInt(p.x / Cell), Mathf.FloorToInt(p.z / Cell));

    public static void Build(IEnumerable<OsmMapGenerator.Road> roads, IEnumerable<TrafficSign> signs)
    {
        _roads.Clear(); _signs.Clear(); Roads = 0; GiveWaySigns = 0;
        foreach (var r in roads)
        {
            if (r.Line == null || r.Line.Count < 2) continue;
            var line = r.Middle();
            int rank = Rank(r.Type);
            for (int i = 0; i + 1 < line.Count; i++)
            {
                var s = new Seg { A = line[i], B = line[i + 1], Half = r.Width / 2f, Kmh = r.SpeedLimitKmh, Rank = rank, Roundabout = r.Roundabout, OneWay = r.OneWay };
                var mn = Vector3.Min(s.A, s.B) - Vector3.one * (s.Half + 2f); var mx = Vector3.Max(s.A, s.B) + Vector3.one * (s.Half + 2f);
                for (int x = Mathf.FloorToInt(mn.x / Cell); x <= Mathf.FloorToInt(mx.x / Cell); x++)
                    for (int z = Mathf.FloorToInt(mn.z / Cell); z <= Mathf.FloorToInt(mx.z / Cell); z++)
                    {
                        if (!_roads.TryGetValue((x, z), out var l)) _roads[(x, z)] = l = new List<Seg>();
                        l.Add(s);
                    }
            }
            Roads++;
        }
        foreach (var sg in signs)
        {
            if (sg == null || (sg.Kind != TrafficSignKind.GiveWay && sg.Kind != TrafficSignKind.Stop)) continue;
            var f = sg.transform.forward; f.y = 0f;
            if (f.sqrMagnitude < 1e-4f) continue;
            var k = Key(sg.transform.position);
            if (!_signs.TryGetValue(k, out var l)) _signs[k] = l = new List<SignAt>();
            l.Add(new SignAt { P = sg.transform.position, Facing = f.normalized });
            GiveWaySigns++;
        }
    }

    /// <summary>The road a vehicle at <paramref name="p"/> heading <paramref name="fwd"/> is on: its class and whether it
    /// is a roundabout; false when no road runs there its way.</summary>
    public static bool RoadAt(Vector3 p, Vector3 fwd, out int rank, out bool roundabout) => RoadAt(p, fwd, out rank, out roundabout, out _);

    /// <summary>... and its speed limit (km/h; 0 when not known).</summary>
    public static bool RoadAt(Vector3 p, Vector3 fwd, out int rank, out bool roundabout, out float kmh)
    {
        rank = 1; roundabout = false; kmh = 0f;
        if (!_roads.TryGetValue(Key(p), out var l)) return false;
        fwd.y = 0f; fwd.Normalize();
        float best = float.MaxValue;
        foreach (var s in l)
        {
            var ab = s.B - s.A; ab.y = 0f; float len2 = ab.sqrMagnitude; if (len2 < 1e-4f) continue;
            float along = Vector3.Dot(fwd, ab.normalized);
            if (s.OneWay ? along < 0.6f : Mathf.Abs(along) < 0.6f) continue;
            var ap = p - s.A; ap.y = 0f;
            float t = Mathf.Clamp01(Vector3.Dot(ap, ab) / len2);
            var q = s.A + ab * t; q.y = p.y;
            float d = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(q.x, q.z)) - s.Half;
            if (d < 1.5f && d < best) { best = d; rank = s.Rank; roundabout = s.Roundabout; kmh = s.Kmh; }
        }
        return best < float.MaxValue;
    }

    /// <summary>Whether a give-way or stop sign for traffic heading <paramref name="fwd"/> stands within
    /// <paramref name="ahead"/> m in front of <paramref name="p"/> (and 9 m to either side): its distance, else -1.</summary>
    public static float SignAhead(Vector3 p, Vector3 fwd, float ahead)
    {
        fwd.y = 0f; fwd.Normalize();
        var right = new Vector3(fwd.z, 0f, -fwd.x);
        float best = -1f;
        int r = Mathf.CeilToInt(ahead / Cell);
        var (cx, cz) = Key(p);
        for (int x = cx - r; x <= cx + r; x++)
            for (int z = cz - r; z <= cz + r; z++)
            {
                if (!_signs.TryGetValue((x, z), out var l)) continue;
                foreach (var s in l)
                {
                    var d = s.P - p; d.y = 0f;
                    float along = Vector3.Dot(d, fwd), side = Vector3.Dot(d, right);
                    if (along < -2f || along > ahead || Mathf.Abs(side) > 9f || Vector3.Dot(s.Facing, fwd) > -0.6f) continue;
                    if (best < 0f || along < best) best = along;
                }
            }
        return best;
    }

    /// <summary>For a new map.</summary>
    public static void Forget() { _roads.Clear(); _signs.Clear(); Roads = 0; GiveWaySigns = 0; }
}
