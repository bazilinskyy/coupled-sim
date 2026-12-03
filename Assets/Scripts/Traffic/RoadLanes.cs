using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The lanes of the city map's one-way roads of two lanes and more (a motorway's or a dual carriageway's side) at a point:
/// which lane a point is in and how many there are, for the traffic's lane changes (overtaking and keeping right).
/// </summary>
public static class RoadLanes
{
    struct Seg { public Vector3 a, b; public int road, lanes; public float width, shift; }
    static readonly Dictionary<long, List<Seg>> _cells = new Dictionary<long, List<Seg>>();
    const float Cell = 20f;
    public static bool Any => _cells.Count > 0;

    /// <summary>A point's lane: Index 0 is the leftmost in the driving direction; Width is one lane's.</summary>
    public struct Lane { public int Road, Index, Count; public float Width; }

    public static void Build(IList<OsmMapGenerator.Road> roads)
    {
        _cells.Clear();
        for (int r = 0; r < roads.Count; r++)
        {
            var road = roads[r];
            // (not with parked cars or a bus lane: the lanes the traffic drives in are not the mapped ones there)
            if (!road.OneWay || road.Lanes < 2 || road.Line == null || road.NoThroughTraffic || road.ParkLeft || road.ParkRight || road.BusLeft || road.BusRight) continue;
            for (int i = 0; i + 1 < road.Line.Count; i++)
            {
                var s = new Seg { a = road.Line[i], b = road.Line[i + 1], road = r, lanes = road.Lanes, width = road.Width, shift = road.Shift };
                float reach = road.Width / 2f + Mathf.Abs(road.Shift) + 1f;
                int x0 = Mathf.FloorToInt((Mathf.Min(s.a.x, s.b.x) - reach) / Cell), x1 = Mathf.FloorToInt((Mathf.Max(s.a.x, s.b.x) + reach) / Cell);
                int z0 = Mathf.FloorToInt((Mathf.Min(s.a.z, s.b.z) - reach) / Cell), z1 = Mathf.FloorToInt((Mathf.Max(s.a.z, s.b.z) + reach) / Cell);
                for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++)
                {
                    long k = ((long)x << 32) ^ (uint)z;
                    if (!_cells.TryGetValue(k, out var l)) _cells[k] = l = new List<Seg>();
                    l.Add(s);
                }
            }
        }
    }

    /// <summary>The lane at p of such a road running along <paramref name="dir"/> (within 35°, 2.5 m in height, and on its
    /// carriageway, or within 0.5 m of it); false where there is none.</summary>
    public static bool At(Vector3 p, Vector3 dir, out Lane lane)
    {
        lane = default;
        if (!_cells.TryGetValue(((long)Mathf.FloorToInt(p.x / Cell) << 32) ^ (uint)Mathf.FloorToInt(p.z / Cell), out var segs)) return false;
        dir.y = 0f; if (dir.sqrMagnitude < 1e-6f) return false; dir.Normalize();
        float best = float.MaxValue; bool found = false;
        foreach (var s in segs)
        {
            var ab = s.b - s.a; ab.y = 0f; float len = ab.magnitude;
            if (len < 1e-3f) continue;
            var u = ab / len;
            if (Vector3.Dot(u, dir) < 0.82f) continue;
            var ap = p - s.a; ap.y = 0f;
            float t = Mathf.Clamp(Vector3.Dot(ap, u), 0f, len);
            var q = s.a + (s.b - s.a) * (t / len);
            if (Mathf.Abs(q.y - p.y) > 2.5f) continue;
            // (across from the mapped line, to the right in the driving direction; the carriageway's middle is Shift over)
            float across = Vector3.Dot(ap, Vector3.Cross(Vector3.up, u)) - s.shift;
            float along = Vector3.Dot(ap, u), beyond = along < 0f ? -along : along > len ? along - len : 0f;
            if (Mathf.Abs(across) > s.width / 2f + 0.5f || beyond > 1f) continue;
            float d = Mathf.Abs(across) + beyond;
            if (d >= best) continue;
            best = d; found = true;
            float w = s.width / s.lanes;
            lane = new Lane { Road = s.road, Count = s.lanes, Width = w, Index = Mathf.Clamp(Mathf.RoundToInt((across + s.width / 2f) / w - 0.5f), 0, s.lanes - 1) };
        }
        return found;
    }
}
