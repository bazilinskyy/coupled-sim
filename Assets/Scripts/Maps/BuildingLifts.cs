using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Each building's own lift onto the terrain: one height for the whole building (the lowest ground under its walls), so
/// that <see cref="TerrainHeight.Apply"/> moves it up as one piece. Lifting every vertex of a building by the terrain
/// under that vertex bent its walls: Atlas on the TU/e campus (100 m long, on AHN ground that rises and falls by tens of
/// centimetres under it) had wavy floors and a wavy roofline. A building on a slope now stands into it on its high side,
/// as a real one does, and never floats over the ground on its low side.
/// </summary>
public sealed class BuildingLifts
{
    sealed class Entry
    {
        public Vector2 Min, Max; public float Lift; public List<(Vector2 a, Vector2 b)> Walls;
    }

    const float Cell = 20f, Reach = 0.6f;
    readonly List<Entry> _all = new List<Entry>();
    readonly Dictionary<long, List<Entry>> _cells = new Dictionary<long, List<Entry>>();

    public int Count => _all.Count;

    static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

    /// <summary>A building: the lines of its walls on the ground (x, z) and its lift.</summary>
    public void Add(List<(Vector2 a, Vector2 b)> walls, float lift)
    {
        if (walls == null || walls.Count == 0 || !float.IsFinite(lift)) return;
        var e = new Entry { Min = walls[0].a, Max = walls[0].a, Lift = lift, Walls = walls };
        foreach (var (a, b) in walls) { e.Min = Vector2.Min(e.Min, Vector2.Min(a, b)); e.Max = Vector2.Max(e.Max, Vector2.Max(a, b)); }
        _all.Add(e);
        for (int x = Mathf.FloorToInt((e.Min.x - Reach) / Cell); x <= Mathf.FloorToInt((e.Max.x + Reach) / Cell); x++)
            for (int z = Mathf.FloorToInt((e.Min.y - Reach) / Cell); z <= Mathf.FloorToInt((e.Max.y + Reach) / Cell); z++)
            {
                if (!_cells.TryGetValue(Key(x, z), out var l)) _cells[Key(x, z)] = l = new List<Entry>();
                l.Add(e);
            }
    }

    static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a; float l2 = ab.sqrMagnitude;
        float t = l2 > 1e-8f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2) : 0f;
        return (a + ab * t - p).magnitude;
    }

    /// <summary>Whether a point lies inside a building's walls (an odd number of them on one side of it).</summary>
    public bool Inside(float x, float z)
    {
        if (!_cells.TryGetValue(Key(Mathf.FloorToInt(x / Cell), Mathf.FloorToInt(z / Cell)), out var l)) return false;
        foreach (var e in l)
        {
            if (x < e.Min.x || x > e.Max.x || z < e.Min.y || z > e.Max.y) continue;
            bool odd = false;
            foreach (var (a, b) in e.Walls)
                if (a.y > z != b.y > z && x < a.x + (z - a.y) / (b.y - a.y) * (b.x - a.x)) odd = !odd;
            if (odd) return true;
        }
        return false;
    }

    /// <summary>The lift of the building a point of a building's mesh belongs to (the one whose box holds it; of several,
    /// the one with a wall nearest it, the lower where two share a wall), or null where no building was noted.</summary>
    public float? At(float x, float z)
    {
        if (!_cells.TryGetValue(Key(Mathf.FloorToInt(x / Cell), Mathf.FloorToInt(z / Cell)), out var l)) return null;
        var p = new Vector2(x, z);
        Entry only = null; int n = 0;
        foreach (var e in l)
            if (x >= e.Min.x - Reach && x <= e.Max.x + Reach && z >= e.Min.y - Reach && z <= e.Max.y + Reach) { only = e; n++; }
        if (n == 0) return null;
        if (n == 1) return only.Lift;
        float best = float.MaxValue, lift = 0f;
        foreach (var e in l)
        {
            if (x < e.Min.x - Reach || x > e.Max.x + Reach || z < e.Min.y - Reach || z > e.Max.y + Reach) continue;
            float d = float.MaxValue;
            foreach (var (a, b) in e.Walls) { d = Mathf.Min(d, SegmentDistance(p, a, b)); if (d < 0.01f) break; }
            if (d < best - 0.01f || (d < best + 0.01f && e.Lift < lift)) { if (d < best) best = d; lift = e.Lift; }
        }
        return lift;
    }
}
