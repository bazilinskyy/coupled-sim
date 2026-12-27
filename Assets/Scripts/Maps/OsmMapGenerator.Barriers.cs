using System;
using System.Collections.Generic;
using CoupledSim.Maps;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Walls, fences and hedges that OpenStreetMap draws within a carriageway as the map draws it. A road is as wide as its
/// tags say or, mostly, as its lanes and class make likely (3.1 m a lane): often a metre wider than the street, and a
/// wall mapped at the real kerb then stood in the asphalt (the wall round a car park's ramp in Barcelona, 0.75 m inside
/// the road beside it). Posts, trees, lamps and pavements already keep off the carriageway; so do these now.
/// </summary>
public partial class OsmMapGenerator
{
    /// <summary>Points of walls, fences and hedges moved to a carriageway's edge, and pieces of them across a road left out.</summary>
    public int BarrierPointsMoved, BarrierPiecesLeftOut;

    /// <summary>
    /// A wall's line with its points in a carriageway moved to the carriageway's edge (its near face 10 cm outside it;
    /// <paramref name="halfThick"/>: half the wall's thickness), in pieces: where the line crosses a road, the piece on the
    /// road is left out. A line that keeps clear of the roads comes back as it is.
    /// </summary>
    List<List<V2>> BarrierOffCarriageways(List<V2> line, float halfThick)
    {
        var parts = new List<List<V2>>();
        if (_roadCells == null || line.Count < 2) { parts.Add(line); return parts; }
        // a point at least every 2 m, so a long straight wall follows the edge where only its middle is on the road
        var pts = new List<V2> { line[0] };
        for (int i = 1; i < line.Count; i++)
        {
            float len = V2.Distance(line[i - 1], line[i]); int n = Math.Max(1, (int)Math.Ceiling(len / 2f));
            for (int k = 1; k <= n; k++) pts.Add(V2.Lerp(line[i - 1], line[i], k / (float)n));
        }
        int moved = 0; var at = new bool[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            if (!InCarriageway(pts[i], halfThick, halfThick + 0.1f, out var edge)) continue;
            // (between two roads that are drawn into each other, a fence on a central reservation: it stays)
            if (InCarriageway(edge, -0.05f, 0f, out _)) continue;
            pts[i] = edge; at[i] = true; moved++;
        }
        if (moved == 0) { parts.Add(line); return parts; }
        BarrierPointsMoved += moved;
        var cur = new List<V2> { pts[0] };
        for (int i = 1; i < pts.Count; i++)
        {
            // (still on a road between two points at its edges: the line crosses it)
            if (at[i - 1] && at[i] && InCarriageway((pts[i - 1] + pts[i]) / 2f, -0.3f, 0f, out _))
            {
                if (cur.Count >= 2) parts.Add(cur);
                cur = new List<V2>(); BarrierPiecesLeftOut++;
            }
            // (a point in line with the two before it replaces the last: one box for a straight piece)
            while (cur.Count >= 2 && Math.Abs(Geometry2D.Cross(V2.Normalize(cur[cur.Count - 1] - cur[cur.Count - 2]), pts[i] - cur[cur.Count - 2])) < 0.03f
                   && V2.Dot(cur[cur.Count - 1] - cur[cur.Count - 2], pts[i] - cur[cur.Count - 1]) > 0f) cur.RemoveAt(cur.Count - 1);
            cur.Add(pts[i]);
        }
        if (cur.Count >= 2) parts.Add(cur);
        return parts;
    }
}
