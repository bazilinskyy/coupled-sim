using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The city map's bus stops (highway=bus_stop: the pole beside the road), for the buses in its traffic: a bus pulls up
/// at each stop on its kerb side along its route, waits there, and drives on.
/// </summary>
public static class BusStops
{
    static readonly Dictionary<long, List<Vector3>> _cells = new Dictionary<long, List<Vector3>>();
    const float Cell = 25f;
    public static bool Any => _cells.Count > 0;
    public static int Count { get; private set; }

    static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

    public static void Build(IEnumerable<Vector3> stops)
    {
        _cells.Clear();
        Count = 0;
        if (stops == null) return;
        foreach (var p in stops)
        {
            var k = Key(Mathf.FloorToInt(p.x / Cell), Mathf.FloorToInt(p.z / Cell));
            if (!_cells.TryGetValue(k, out var l)) _cells[k] = l = new List<Vector3>();
            l.Add(p);
            Count++;
        }
    }

    /// <summary>The stops within <paramref name="r"/> (at most a cell, 25 m) of p, added to <paramref name="into"/>.</summary>
    public static void Near(Vector3 p, float r, List<Vector3> into)
    {
        int x0 = Mathf.FloorToInt((p.x - r) / Cell), x1 = Mathf.FloorToInt((p.x + r) / Cell);
        int z0 = Mathf.FloorToInt((p.z - r) / Cell), z1 = Mathf.FloorToInt((p.z + r) / Cell);
        for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
                if (_cells.TryGetValue(Key(x, z), out var l))
                    foreach (var s in l)
                    {
                        float dx = s.x - p.x, dz = s.z - p.z;
                        if (dx * dx + dz * dz <= r * r) into.Add(s);
                    }
    }
}
