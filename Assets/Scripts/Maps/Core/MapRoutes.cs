using System;
using System.Collections.Generic;
using System.Numerics;

namespace CoupledSim.Maps
{

/// <summary>
/// Lane routes across a city map, made from its roads: each route enters at the map's edge, drives straight on at
/// junctions as far as the roads allow (turning where the road it is on bends or ends), keeps to its side of the road
/// (right, or left in left-hand traffic) and leaves at the edge again, so cars that reach its end can start again out
/// of sight. Used by <see cref="MapTraffic"/> for background traffic without SUMO and for the participant's autopilot.
/// </summary>
public static class MapRoutes
{
    static float Clamp(float v, float a, float b) => v < a ? a : v > b ? b : v;
    static int Round(float v) => (int)Math.Round(v);
    static float Angle(Vector3 a, Vector3 b) { float d = a.Length() * b.Length(); return d < 1e-9f ? 0f : (float)(Math.Acos(Clamp(Vector3.Dot(a, b) / d, -1f, 1f)) * 180.0 / Math.PI); }
    static Vector3 Flat(Vector3 v) => new Vector3(v.X, 0f, v.Z);

    public struct RoadLine
    {
        public List<Vector3> Line;
        public float Width;
        public bool OneWay;
        /// <summary>Cars parked along the left / right kerb (as seen along the line) on the carriageway.</summary>
        public bool ParkLeft, ParkRight;
        /// <summary>Speed limit (km/h; 0: unknown, taken as 50): the route to a destination is the quickest.</summary>
        public float SpeedKmh;
        /// <summary>Lanes (0: not known).</summary>
        public int Lanes;
        /// <summary>A bus lane along the left / right kerb (as seen along the line): the routes keep out of it (in São Paulo
        /// the participant's car on the autopilot drove in the lane marked BUS).</summary>
        public bool BusLeft, BusRight;
        /// <summary>Where the carriageway's middle lies (m, to the right along the line) from the mapped line: OSM's
        /// placement (a motorway of three lanes mapped along the edge of its first, as the two-lane piece before it).</summary>
        public float Shift;
        /// <summary>A one-way road's turn:lanes, lane by lane from the left (as left, through;right, slight_left; null: not
        /// mapped): a route takes a lane for where it turns at the road's end.</summary>
        public string[] TurnLanes;
    }

    /// <summary>The turn a route takes from a road: -1 left, 1 right (by over 35°), else 0 (straight on, or a slight
    /// turn: a fork).</summary>
    public static int TurnOf(Vector3 din, Vector3 dout)
    {
        float cross = din.Z * dout.X - din.X * dout.Z;   // (positive: to the right, as seen from above with y up and z north)
        float angle = Angle(Flat(din), Flat(dout));
        return angle <= 35f ? 0 : cross > 0f ? 1 : -1;
    }

    /// <summary>Whether a lane of turn:lanes (its value, as left;through) is for that turn (TurnOf): straight on through,
    /// none, an empty value or a slight turn; a turn by its side (left, sharp_left, slight_left for a left turn).</summary>
    public static bool LaneFor(string lane, int turn)
    {
        foreach (var raw in (lane ?? "").Split(';'))
        {
            var t = raw.Trim();
            if (turn == 0 && (t == "" || t == "none" || t == "through" || t.StartsWith("slight_"))) return true;
            if (turn < 0 && t.EndsWith("left") && !t.StartsWith("merge")) return true;
            if (turn > 0 && t.EndsWith("right") && !t.StartsWith("merge")) return true;
        }
        return false;
    }

    /// <summary>
    /// The lanes' middles of a one-way road of two lanes and more (m to the right of its line, along it), from left to right.
    /// </summary>
    public static float[] LaneMiddles(float width, int lanes, float shift)
    {
        var m = new float[Math.Max(1, lanes)];
        float w = width / m.Length;
        for (int k = 0; k < m.Length; k++) m[k] = shift + (k - (m.Length - 1) / 2f) * w;
        return m;
    }

    struct Edge { public int To, Road; }

    static long Key(Vector3 p) => ((long)Round(p.X * 2f) << 32) ^ (uint)Round(p.Z * 2f);

    /// <summary>Routes (lane centre lines, in driving order), longest first.</summary>
    /// <param name="halfSize">Half the map's size (m); the map is centred on the origin.</param>
    public static string LastStats = "";

    /// <param name="variants">Walks from each entry: the first goes straight on where it can, the others turn at a junction now and then (seeded, the same on every agent).</param>
    /// <param name="depth">For a map with corridors (<see cref="MapArea"/>): how far a point lies inside its area (m); the
    /// routes then start and end within 40 m of the area's edge (else of the square's).</param>
    public static List<List<Vector3>> Build(IList<RoadLine> roads, float halfSize, bool leftHandTraffic, int max = 60, float minLength = 150f, int variants = 1, int seed = 7,
        Func<Vector3, float> depth = null)
    {
        // the road network as a directed graph of the roads' points (shared points are junctions)
        var ids = new Dictionary<long, int>();
        var pos = new List<Vector3>();
        var outs = new List<List<Edge>>();
        int Node(Vector3 p)
        {
            var k = Key(p);
            if (!ids.TryGetValue(k, out var i)) { i = pos.Count; ids[k] = i; pos.Add(p); outs.Add(new List<Edge>()); }
            return i;
        }
        for (int r = 0; r < roads.Count; r++)
        {
            var l = roads[r].Line;
            if (l == null || l.Count < 2) continue;
            int prev = Node(l[0]);
            for (int i = 1; i < l.Count; i++)
            {
                int cur = Node(l[i]);
                if (cur == prev) continue;
                outs[prev].Add(new Edge { To = cur, Road = r });
                if (!roads[r].OneWay) outs[cur].Add(new Edge { To = prev, Road = r });
                prev = cur;
            }
        }
        bool AtEdge(Vector3 p) => depth != null ? depth(p) < 40f : Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) > halfSize * 0.85f;
        // (into the map: towards its middle, or deeper into its area)
        bool Into(Vector3 from, Vector3 to) => depth != null ? depth(to) > depth(from) : Vector3.Dot(Flat(to - from), -from) > 0f;

        var found = new List<(List<int> nodes, List<int> roadsOf, float len)>();
        var rnd = new Random(seed);
        for (int s = 0; s < pos.Count; s++)
        {
            if (!AtEdge(pos[s])) continue;
            foreach (var first in outs[s])
            for (int variant = 0; variant < variants; variant++)
            {
                var dir0 = Flat(pos[first.To] - pos[s]);
                if (!Into(pos[s], pos[first.To])) continue;   // into the map
                var nodes = new List<int> { s, first.To };
                var rs = new List<int> { first.Road };
                var seen = new HashSet<int> { s, first.To };
                float len = dir0.Length();
                int cur = first.To, from = s, road = first.Road;
                while (len < halfSize * 4f)
                {
                    // (leaving the map: at its edge and heading out; a road along a corridor's edge band goes on)
                    if (len > 60f && AtEdge(pos[cur]) && (depth == null || !Into(pos[from], pos[cur]))) break;
                    var inDir = Vector3.Normalize(Flat(pos[cur] - pos[from]));
                    Edge best = default; float bestScore = float.MaxValue; bool any = false;
                    var options = new List<Edge>();
                    foreach (var e in outs[cur])
                    {
                        if (e.To == from || seen.Contains(e.To)) continue;
                        var d = Flat(pos[e.To] - pos[cur]);
                        if (d.LengthSquared() < 1e-4f) continue;
                        float angle = Angle(inDir, d);
                        if (angle > 120f) continue;   // turns at T-junctions too, but no hairpins (cars cut them into poles and walls)
                        float score = angle + (e.Road == road ? 0f : 15f);   // straight on, and on the same road
                        if (score < bestScore) { bestScore = score; best = e; any = true; }
                        if (angle < 110f) options.Add(e);
                    }
                    if (!any) break;
                    // the variants turn off at a junction now and then
                    if (variant > 0 && options.Count > 1 && rnd.NextDouble() < 0.35) best = options[rnd.Next(options.Count)];
                    len += Vector3.Distance(pos[cur], pos[best.To]);
                    from = cur; cur = best.To; road = best.Road;
                    nodes.Add(cur); rs.Add(road); seen.Add(cur);
                }
                if (len >= minLength && AtEdge(pos[cur])) found.Add((nodes, rs, len));
            }
        }
        found.Sort((a, b) => b.len.CompareTo(a.len));
        int junctions = 0, edgeStarts = 0;
        for (int i = 0; i < pos.Count; i++) { if (outs[i].Count >= 3) junctions++; if (AtEdge(pos[i])) edgeStarts++; }
        LastStats = $"{roads.Count} roads, {pos.Count} points, {junctions} junction points, {edgeStarts} points at the edge, {found.Count} candidate routes";

        // keep routes that mostly run where no kept route (in the same direction) runs yet
        var routes = new List<List<Vector3>>();
        var used = new Dictionary<long, Vector3>();   // 5 m cells -> direction
        long Cell(Vector3 p) => ((long)Math.Floor(p.X / 5f) << 32) ^ (uint)(int)Math.Floor(p.Z / 5f);
        foreach (var (nodes, rs, len) in found)
        {
            var lane = Smooth(Offset(nodes, rs, pos, roads, leftHandTraffic));
            if (depth != null) lane = TrimToArea(lane, depth);
            if (lane.Count < 2) continue;
            int overlap = 0, total = 0;
            for (int i = 1; i < lane.Count; i++)
            {
                var d = Vector3.Normalize(Flat(lane[i] - lane[i - 1]));
                total++;
                if (used.TryGetValue(Cell(lane[i]), out var u) && Vector3.Dot(u, d) > 0.7f) overlap++;
            }
            if (total == 0 || overlap > total * 0.6f) continue;
            for (int i = 1; i < lane.Count; i++) used[Cell(lane[i])] = Vector3.Normalize(Flat(lane[i] - lane[i - 1]));
            routes.Add(lane);
            if (routes.Count >= max) break;
        }
        return routes;
    }

    /// <summary>
    /// The lanes of every way through the junctions (straight on and each turn of up to 120°) and round the bends of the
    /// roads (over 15° at a point), <paramref name="reach"/> m before and after, as <see cref="Build"/>'s routes run there: what a vehicle standing at the kerb near a corner or in a bend must
    /// leave free (the routes themselves are a choice of these, made when the traffic starts).
    /// </summary>
    /// <param name="at">Which junctions and bends (null: all).</param>
    public static IEnumerable<List<Vector3>> TurningLanes(IList<RoadLine> roads, bool leftHandTraffic, Func<Vector3, bool> at = null, float reach = 40f)
    {
        var ids = new Dictionary<long, int>(); var pos = new List<Vector3>();
        var outs = new List<List<Edge>>(); var ins = new List<List<Edge>>();   // (ins: the point each edge comes from)
        int Node(Vector3 p)
        {
            var k = Key(p);
            if (!ids.TryGetValue(k, out var i)) { i = pos.Count; ids[k] = i; pos.Add(p); outs.Add(new List<Edge>()); ins.Add(new List<Edge>()); }
            return i;
        }
        void Add(int a, int b, int r) { outs[a].Add(new Edge { To = b, Road = r }); ins[b].Add(new Edge { To = a, Road = r }); }
        for (int r = 0; r < roads.Count; r++)
        {
            var l = roads[r].Line;
            if (l == null || l.Count < 2) continue;
            int prev = Node(l[0]);
            for (int i = 1; i < l.Count; i++)
            {
                int cur = Node(l[i]);
                if (cur == prev) continue;
                Add(prev, cur, r);
                if (!roads[r].OneWay) Add(cur, prev, r);
                prev = cur;
            }
        }
        // on along the road from an edge, by the straightest way, until it is long enough
        void Along(List<List<Edge>> graph, int from, Edge e, List<int> nodes, List<int> rs)
        {
            float len = 0f; var seen = new HashSet<int> { from };
            while (true)
            {
                nodes.Add(e.To); rs.Add(e.Road); seen.Add(e.To);
                len += Vector3.Distance(pos[from], pos[e.To]);
                if (len >= reach) return;
                var d = Flat(pos[e.To] - pos[from]); float best = 60f; Edge next = default; bool any = false;
                foreach (var o in graph[e.To])
                {
                    var q = Flat(pos[o.To] - pos[e.To]);
                    if (seen.Contains(o.To) || q.LengthSquared() < 1e-4f || d.LengthSquared() < 1e-4f) continue;
                    float angle = Angle(d, q) + (o.Road == e.Road ? 0f : 15f);
                    if (angle < best) { best = angle; next = o; any = true; }
                }
                if (!any) return;
                from = e.To; e = next;
            }
        }
        for (int n = 0; n < pos.Count; n++)
        {
            var arms = new HashSet<int>(); foreach (var e in outs[n]) arms.Add(e.To); foreach (var e in ins[n]) arms.Add(e.To);
            if (at != null && !at(pos[n])) continue;
            foreach (var i in ins[n])
                foreach (var o in outs[n])
                {
                    var din = Flat(pos[n] - pos[i.To]); var dout = Flat(pos[o.To] - pos[n]);
                    if (o.To == i.To || din.LengthSquared() < 1e-4f || dout.LengthSquared() < 1e-4f || Angle(din, dout) > 120f || (arms.Count < 3 && Angle(din, dout) < 15f)) continue;
                    var before = new List<int>(); var beforeRoads = new List<int>();
                    Along(ins, n, i, before, beforeRoads);
                    before.Reverse(); beforeRoads.Reverse();
                    before.Add(n);
                    Along(outs, n, o, before, beforeRoads);
                    yield return Smooth(Offset(before, beforeRoads, pos, roads, leftHandTraffic));
                }
        }
    }

    /// <summary>How far to the driver's side of a one-way road's centre line its traffic drives: in the outer lane (of two
    /// and more), else in the middle of a narrow road and a quarter of the width over on a wide one.</summary>
    public static float OneWayLane(float width, int lanes) => lanes >= 2 ? width / 2f - width / (2f * lanes) : width >= 6.6f ? width / 4f : 0f;

    /// <summary>Why the last ShortestPath found no route (null when it found one).</summary>
    public static string Why;

    /// <summary>
    /// The quickest drivable route (by the roads' speed limits, in the driving direction of one-way roads) from a point to
    /// the reachable road point nearest to a destination, as a lane on the driver's side, as the traffic's routes: for the participant's autopilot driving to a
    /// place (destination=lat,lon). Starts on the road nearest to <paramref name="from"/> that runs within 60° of
    /// <paramref name="heading"/>. Empty when no route joins them.
    /// </summary>
    public static List<Vector3> ShortestPath(IList<RoadLine> roads, Vector3 from, Vector3 heading, Vector3 to, bool leftHandTraffic)
    {
        var ids = new Dictionary<long, int>();
        var pos = new List<Vector3>();
        var outs = new List<List<Edge>>();
        int Node(Vector3 p)
        {
            var k = Key(p);
            if (!ids.TryGetValue(k, out var i)) { i = pos.Count; ids[k] = i; pos.Add(p); outs.Add(new List<Edge>()); }
            return i;
        }
        for (int r = 0; r < roads.Count; r++)
        {
            var l = roads[r].Line;
            if (l == null || l.Count < 2) continue;
            int prev = Node(l[0]);
            for (int i = 1; i < l.Count; i++)
            {
                int cur = Node(l[i]);
                if (cur == prev) continue;
                outs[prev].Add(new Edge { To = cur, Road = r });
                if (!roads[r].OneWay) outs[cur].Add(new Edge { To = prev, Road = r });
                prev = cur;
            }
        }
        // start: the end of the nearest road segment heading this way; goal: the node nearest the destination
        var h = Vector3.Normalize(Flat(heading));
        int start = -1, startFrom = -1, startRoad = 0; float best = float.MaxValue;
        for (int a = 0; a < pos.Count; a++)
            foreach (var e in outs[a])
            {
                var d = Flat(pos[e.To] - pos[a]); float len = d.Length(); if (len < 1e-3f) continue;
                if (Vector3.Dot(d / len, h) < 0.5f) continue;
                var ap = Flat(from - pos[a]); float t = Clamp(Vector3.Dot(ap, d) / (len * len), 0f, 1f);
                float dist = (Flat(pos[a] + (pos[e.To] - pos[a]) * t) - Flat(from)).Length();
                if (dist < best) { best = dist; start = e.To; startFrom = a; startRoad = e.Road; }
            }
        if (start < 0 || best > 30f) { Why = start < 0 ? "no road heading this way" : $"the nearest road heading this way is {best:F0} m away"; return new List<Vector3>(); }
        // Dijkstra over the points (lengths in metres), no U-turns at a point
        var dist2 = new Dictionary<int, float> { [start] = 0f };
        var prevOf = new Dictionary<int, (int node, int road)> { [start] = (startFrom, startRoad) };
        var open = new SortedSet<(float d, int n)> { (0f, start) };
        while (open.Count > 0)
        {
            var (d0, n) = open.Min; open.Remove(open.Min);
            if (d0 > dist2[n]) continue;
            int back = prevOf[n].node;
            foreach (var e in outs[n])
            {
                if (e.To == back) continue;
                float v = roads[e.Road].SpeedKmh > 0f ? roads[e.Road].SpeedKmh : 50f;
                float nd = d0 + Vector3.Distance(pos[n], pos[e.To]) / v;   // (hours times 1000: the quickest)
                if (dist2.TryGetValue(e.To, out var old) && old <= nd) continue;
                if (dist2.ContainsKey(e.To)) open.Remove((old, e.To));
                dist2[e.To] = nd; prevOf[e.To] = (n, e.Road); open.Add((nd, e.To));
            }
        }
        // goal: the reachable point nearest the destination (the nearest point of all may be on the other carriageway,
        // or on a road the network does not reach)
        int goal = -1; float bg = float.MaxValue, nearestAll = float.MaxValue;
        for (int i = 0; i < pos.Count; i++)
        {
            float d = (Flat(pos[i]) - Flat(to)).Length();
            nearestAll = Math.Min(nearestAll, d);
            if (dist2.ContainsKey(i) && d < bg) { bg = d; goal = i; }
        }
        if (goal < 0 || bg > nearestAll + 150f) { Why = $"the roads reachable from here come no nearer than {bg:F0} m (the nearest road {nearestAll:F0} m)"; return new List<Vector3>(); }
        Why = null;
        var nodes = new List<int>(); var rs = new List<int>();
        for (int n = goal; ; )
        {
            nodes.Add(n); rs.Add(prevOf[n].road);
            if (n == start) { nodes.Add(startFrom); break; }
            n = prevOf[n].node;
        }
        nodes.Reverse(); rs.Reverse();
        // (Offset takes the road of each step from the second node on)
        return Smooth(Offset(nodes, rs, pos, roads, leftHandTraffic));
    }

    /// <summary>A route of a map with corridors: its longest stretch inside the area (checked every 5 m: a straight
    /// piece between two points inside can cut a bend of the corridor), where the ground is.</summary>
    static List<Vector3> TrimToArea(List<Vector3> lane, Func<Vector3, float> depth)
    {
        // every 5 m, remembering which are the route's own points
        var dense = new List<Vector3>(); var own = new List<bool>();
        for (int i = 0; i + 1 < lane.Count; i++)
        {
            float l = Vector3.Distance(lane[i], lane[i + 1]);
            int n = Math.Max(1, (int)Math.Ceiling(l / 5f));
            for (int k = 0; k < n; k++) { dense.Add(Vector3.Lerp(lane[i], lane[i + 1], k / (float)n)); own.Add(k == 0); }
        }
        if (lane.Count > 0) { dense.Add(lane[lane.Count - 1]); own.Add(true); }
        int bestStart = 0, bestLen = 0, start = -1;
        for (int i = 0; i <= dense.Count; i++)
        {
            bool inside = i < dense.Count && depth(dense[i]) >= 0f;
            if (inside && start < 0) start = i;
            if (!inside && start >= 0) { if (i - start > bestLen) { bestLen = i - start; bestStart = start; } start = -1; }
        }
        var r = new List<Vector3>();
        if (bestLen < 2) return r;
        int end = bestStart + bestLen - 1;
        for (int i = bestStart; i <= end; i++) if (i == bestStart || i == end || own[i]) r.Add(dense[i]);
        return r;
    }

    // the lane's centre: a quarter of the road's width to the driver's side of two-way roads (the middle of a
    // one-way road), points every few metres
    /// <summary>
    /// How much of the carriageway a row of parked cars takes (m), as Dutch narrow streets do: fully on the road (2.1 m)
    /// where the traffic still has its lanes beside them (2.3 m from the centre line to the parked cars per direction,
    /// 3.0 m on a one-way street: room for a car of 2.2 m with its mirrors to pass them; with 1.9 and 2.4 m the cars of a
    /// one-way street in Montreal lined with parked cars stood for good), else half on the kerb (1.0 m), else on the kerb
    /// (0.2 m). A parked car's centre is then <c>width / 2 + 1.1 - depth</c> from the road's centre line.
    /// </summary>
    public static float ParkDepth(float width, bool oneWay, int sides)
    {
        if (sides <= 0) return 0f;
        foreach (var depth in new[] { 2.1f, 1.0f })
            if (oneWay ? width - depth * sides >= 3.0f : width / 2f - depth >= 2.3f) return depth;
        return 0.2f;
    }

    /// <summary>The route at p (heading d) runs along the line's direction (not against it).</summary>
    static bool Aligned(List<Vector3> line, Vector3 p, Vector3 d)
    {
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i + 1 < line.Count; i++) { float q = Vector3.DistanceSquared((line[i] + line[i + 1]) / 2f, p); if (q < bd) { bd = q; best = i; } }
        return line.Count < 2 || Vector3.Dot(Flat(line[Math.Min(best + 1, line.Count - 1)] - line[best]), d) >= 0f;
    }

    /// <summary>Which lanes of a one-way road (from the left) are for that turn at its end, by its turn:lanes; null where
    /// that is not mapped, does not match its lanes, or no lane is for that turn.</summary>
    static bool[] TurnLanesFor(RoadLine road, int turn)
    {
        if (road.TurnLanes == null || road.TurnLanes.Length != road.Lanes) return null;
        var ok = new bool[road.Lanes]; bool any = false;
        for (int k = 0; k < road.Lanes; k++) any |= ok[k] = LaneFor(road.TurnLanes[k], turn);
        return any ? ok : null;
    }

    static List<Vector3> Offset(List<int> nodes, List<int> rs, List<Vector3> pos, IList<RoadLine> roads, bool lht)
    {
        var lane = new List<Vector3>();
        float side = lht ? -1f : 1f;
        // (the turn it takes where it leaves the road of each segment: by the directions over 15 m before and after that
        // node, so a short last piece does not decide it)
        var turnAt = new int[Math.Max(0, rs.Count)];
        for (int j = rs.Count - 1; j >= 0; j--)
        {
            if (j + 1 < rs.Count && rs[j + 1] == rs[j]) { turnAt[j] = turnAt[j + 1]; continue; }
            if (j + 2 >= nodes.Count) { turnAt[j] = 0; continue; }
            var at = pos[nodes[j + 1]];
            int k0 = j; while (k0 > 0 && Vector3.Distance(Flat(pos[nodes[k0]]), Flat(at)) < 15f) k0--;
            int k1 = j + 2; while (k1 + 1 < nodes.Count && Vector3.Distance(Flat(pos[nodes[k1]]), Flat(at)) < 15f) k1++;
            turnAt[j] = TurnOf(Flat(at - pos[nodes[k0]]), Flat(pos[nodes[k1]] - at));
        }
        for (int i = 0; i < nodes.Count; i++)
        {
            var p = pos[nodes[i]];
            var a = pos[nodes[Math.Max(0, i - 1)]]; var b = pos[nodes[Math.Min(nodes.Count - 1, i + 1)]];
            // the directions into and out of the point; at a bend the lane's point is where the lanes along both legs
            // meet (their offset lines' intersection, off / cos(half the angle) out along the bisector; not off along the
            // perpendicular of a to b, which with legs of different lengths tilts towards the longer one and at a junction
            // put the lane's corner up to a third of its offset inside the bend)
            var din = Flat(p - a); var dout = Flat(b - p);
            if (din.LengthSquared() < 1e-6f) din = dout;
            if (dout.LengthSquared() < 1e-6f) dout = din;
            if (din.LengthSquared() < 1e-6f) continue;
            din = Vector3.Normalize(din); dout = Vector3.Normalize(dout);
            var d = din + dout;
            if (d.LengthSquared() < 1e-6f) continue;
            d = Vector3.Normalize(d);
            float miter = 1f / Math.Max(0.5f, Vector3.Dot(din, d));   // (at most twice the offset: turns up to 120°)
            var right = Vector3.Cross(Vector3.UnitY, d);
            var road = roads[rs[Math.Min(i, rs.Count - 1)]];
            // (a two-way road: a quarter of its width out, 1.5 to 3.5 m, but on a narrow street no further than keeps a car's
            // body, 1.1 m to either side of the lane, on it, and at least 0.95 m, so two cars still pass: at 1.5 m on a 4 m
            // street a car drove with a wheel on the pavement, and over its corner turning into it)
            float off = road.OneWay ? OneWayLane(road.Width, road.Lanes) : Math.Max(0.95f, Math.Min(Clamp(road.Width / 4f, 1.5f, 3.5f), road.Width / 2f - 1.1f));
            if (road.ParkLeft || road.ParkRight || road.BusLeft || road.BusRight)
            {
                // parked cars take ParkDepth of the carriageway on their side: the lane runs between them and the centre
                // line (or in the middle of a one-way street's free part)
                bool along = Aligned(road.Line, p, d);
                int sides = (road.ParkLeft ? 1 : 0) + (road.ParkRight ? 1 : 0);
                float depth = sides > 0 ? ParkDepth(road.Width, road.OneWay, sides) : 0f;
                float parkR = (along ? road.ParkRight : road.ParkLeft) ? depth : 0f, parkL = (along ? road.ParkLeft : road.ParkRight) ? depth : 0f;
                // a bus lane: a lane's width (3 m, at most a third of the carriageway) kept free like parked cars
                float bus = Math.Min(3f, road.Width / 3f);
                if (along ? road.BusRight : road.BusLeft) parkR += bus;
                if (along ? road.BusLeft : road.BusRight) parkL += bus;
                float half = road.Width / 2f;
                if (road.OneWay)
                {
                    float free = road.Width - parkL - parkR, x = (parkL - parkR) / 2f + (free >= 6.6f ? free / 4f : 0f);   // to the route's right
                    off = x * side;
                }
                else
                {
                    float free = half - (lht ? parkL : parkR);   // from the centre line to the parked cars on the driver's side
                    // (at least 0.95 m from the middle, so oncoming cars pass each other even on a very narrow street)
                    off = free >= 1.9f ? Clamp(Math.Min(free / 2f + 0.2f, free - 1.0f), 0.95f, 3.5f) : 0.95f;
                }
            }
            // one way: from the carriageway's middle (OSM's placement); in two lanes and more, the lane that goes on from
            // the one it came along (straight on where a slip road joins a motorway, onto the lane added for it: all in
            // the right-hand lane, the motorway's cars and the slip road's met where they joined, gave way to each other
            // and stood, queueing back along the A270), else the one on the driver's side
            float lat = side * off;
            if (road.OneWay)
            {
                lat += road.Shift;
                // (not after a turn of over 40°: from a crossing street, the lane on the driver's side)
                if (road.Lanes >= 2 && !(road.ParkLeft || road.ParkRight || road.BusLeft || road.BusRight) && lane.Count > 0 && Vector3.Dot(din, dout) > 0.77f)
                {
                    // (where it came from, square to this road: from the last point, or where a road joins, from 30 m back
                    // along the lane, as a slip road meeting the motorway's line at a node comes from well to its side)
                    var across = Vector3.Cross(Vector3.UnitY, dout);
                    var back = lane[lane.Count - 1];
                    if (i > 0 && i - 1 < rs.Count && rs[i - 1] != rs[Math.Min(i, rs.Count - 1)])
                        for (int k = lane.Count - 1; k >= 0 && Vector3.DistanceSquared(Flat(lane[k] - p), Vector3.Zero) < 30f * 30f; k--) back = lane[k];
                    float came = Vector3.Dot(Flat(back - p), across), best = float.MaxValue;
                    var middles = LaneMiddles(road.Width, road.Lanes, road.Shift);
                    var allowed = TurnLanesFor(road, turnAt.Length > 0 ? turnAt[Math.Min(i, turnAt.Length - 1)] : 0);
                    for (int k = 0; k < middles.Length; k++)
                        if ((allowed == null || allowed[k]) && Math.Abs(middles[k] - came) < best) { best = Math.Abs(middles[k] - came); lat = middles[k]; }
                }
                // (after a turn into it: the lane for where it turns next nearest to the driver's side)
                else if (road.Lanes >= 2 && !(road.ParkLeft || road.ParkRight || road.BusLeft || road.BusRight)
                    && TurnLanesFor(road, turnAt.Length > 0 ? turnAt[Math.Min(i, turnAt.Length - 1)] : 0) is bool[] allowed)
                {
                    var middles = LaneMiddles(road.Width, road.Lanes, road.Shift);
                    float want = lat, best = float.MaxValue;
                    for (int k = 0; k < middles.Length; k++)
                        if (allowed[k] && Math.Abs(middles[k] - want) < best) { best = Math.Abs(middles[k] - want); lat = middles[k]; }
                }
            }
            var q = p + right * lat * miter;
            if (lane.Count > 0)
            {
                // fill long segments, so the route follows the road and not a spline between far points
                var last = lane[lane.Count - 1];
                float seg = Vector3.Distance(last, q);
                int steps = (int)Math.Floor(seg / 8f);
                for (int k = 1; k < steps; k++) lane.Add(Vector3.Lerp(last, q, k / (float)steps));
                if (seg < 0.5f) continue;
            }
            lane.Add(q);
        }
        return lane;
    }

    /// <summary>Spacing (m) of a smoothed lane's points.</summary>
    public const float LaneSpacing = 2f;

    /// <summary>
    /// A lane as vehicles drive it: the polyline of the roads' offset centre lines turns at a junction within a metre or
    /// two, sharper than any car can turn (a car following it at a speed fit for the bend swung out over the next lane: a
    /// right turn into the oncoming lane of the road it turned into, before it reached its own), and jumps sideways where
    /// the roads' widths change. Smoothed along the lane with a Gaussian of <paramref name="sigma"/> m (from points every
    /// metre), a 90° turn becomes a bend of at least 5 m radius (a car's tightest turning circle is 4.7 m), tangent to the
    /// lanes before and after it and inside their corner, as drivers turn; a straight lane stays where it is and a long
    /// bend moves inwards by about sigma²/(2 r) (17 cm in a 90 m bend). Points every <see cref="LaneSpacing"/> m, the
    /// first and last kept.
    /// </summary>
    public static List<Vector3> Smooth(List<Vector3> lane, float sigma = 5.5f)
    {
        if (lane == null || lane.Count < 3) return lane;
        // every metre along the lane
        var even = new List<Vector3> { lane[0] };
        float carry = 0f;
        for (int i = 1; i < lane.Count; i++)
        {
            var a = lane[i - 1]; var b = lane[i]; float seg = Vector3.Distance(a, b);
            if (seg < 1e-4f) continue;
            float t = 1f - carry;
            while (t <= seg) { even.Add(Vector3.Lerp(a, b, t / seg)); t += 1f; }
            carry = seg - (t - 1f);
        }
        if (Vector3.Distance(even[even.Count - 1], lane[lane.Count - 1]) > 0.3f) even.Add(lane[lane.Count - 1]);
        int n = even.Count, k = (int)Math.Ceiling(3f * sigma);
        var w = new float[k + 1];
        for (int j = 0; j <= k; j++) w[j] = (float)Math.Exp(-0.5 * j * j / (sigma * sigma));
        int step = Math.Max(1, Round(LaneSpacing));
        var smooth = new List<Vector3>();
        for (int i = 0; i < n; i += step)
        {
            // (near the ends a symmetric window, as wide as there are points on both sides: the ends stay where they are)
            int r = Math.Min(k, Math.Min(i, n - 1 - i));
            Vector3 sum = Vector3.Zero; float ws = 0f;
            for (int j = -r; j <= r; j++) { sum += even[i + j] * w[Math.Abs(j)]; ws += w[Math.Abs(j)]; }
            smooth.Add(sum / ws);
        }
        if ((n - 1) % step != 0) smooth.Add(even[n - 1]);
        return smooth;
    }

    public static float Length(List<Vector3> l)
    {
        float s = 0f;
        for (int i = 1; i < l.Count; i++) s += Vector3.Distance(l[i - 1], l[i]);
        return s;
    }
}
}
