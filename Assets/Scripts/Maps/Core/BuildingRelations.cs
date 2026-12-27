using System;
using System.Collections.Generic;
using System.Linq;

namespace CoupledSim.Maps
{
    /// <summary>An OpenStreetMap multipolygon: an area whose outline (outer) and holes (inner) are ways of their own.</summary>
    public sealed class OsmRelation
    {
        public long Id;
        public readonly List<(long way, bool inner)> Members = new List<(long, bool)>();
        public Dictionary<string, string> Tags = new Dictionary<string, string>();
        public string Tag(string k) => Tags.TryGetValue(k, out var v) ? v : null;
    }

    /// <summary>
    /// Buildings mapped as multipolygon relations, as OpenStreetMap has every block round a courtyard: turned into closed
    /// ways, which is all the map builder knows. A courtyard is joined to the outline by a cut of no width, there and back
    /// between two of their nodes: one ring runs round the walls outside and inside, and the area, "inside or outside", the
    /// roof's triangles and the walls (all facing away from the building) come out right without knowing of holes. Only the
    /// cut itself is no wall (<see cref="Cuts"/>).
    /// </summary>
    public static class BuildingRelations
    {
        /// <summary>Ids of the ways made from relations start here (OpenStreetMap numbers ways and relations separately).</summary>
        public const long FirstId = 1000000000000L;
        const int OutlinesPerRelation = 1000;

        public struct Result
        {
            /// <summary>Buildings and parts of buildings (building:part, which are not built by themselves) added, outer ways that were buildings already and got their courtyards, courtyards cut out,
            /// courtyards left built over (their way is not in the data, or no cut reaches them), and relations left out.</summary>
            public int Added, Parts, Completed, Courtyards, CourtyardsMissing, Unclosed;
        }

        /// <summary>Adds the buildings (building=*, and building:part=*) of the data's relations to its ways.</summary>
        public static Result AddTo(OsmData data)
        {
            var r = new Result();
            var ways = new Dictionary<long, OsmWay>();
            foreach (var w in data.Ways) ways[w.Id] = w;
            foreach (var rel in data.Relations)
            {
                var outer = new List<OsmWay>(); var inner = new List<OsmWay>();
                bool outerMissing = false; int innerMissing = 0;
                foreach (var (id, isInner) in rel.Members)
                    if (ways.TryGetValue(id, out var w) && w.NodeIds.All(data.Nodes.ContainsKey)) (isInner ? inner : outer).Add(w);
                    else if (isInner) innerMissing++;
                    else outerMissing = true;
                var tags = TagsOf(rel, outer);
                if (tags == null) continue;
                var outlines = outerMissing ? null : Rings(outer);
                var yards = Rings(inner);
                if (outlines == null || outlines.Count == 0 || yards == null) { r.Unclosed++; continue; }
                r.CourtyardsMissing += innerMissing;

                var points = outlines.Select(o => Points(data, o)).ToList();
                var yardsOf = outlines.Select(_ => new List<List<long>>()).ToList();
                foreach (var y in yards)
                {
                    // (the outline round it: the one that holds most of its corners, as a corner may lie on the outline)
                    var p = Points(data, y);
                    int best = -1, most = 0;
                    for (int i = 0; i < points.Count; i++)
                    {
                        int n = p.Count(q => Inside(q, points[i]));
                        if (n > most) { most = n; best = i; }
                    }
                    if (best >= 0) yardsOf[best].Add(y); else r.CourtyardsMissing++;
                }
                for (int i = 0; i < outlines.Count; i++)
                {
                    var ring = WithYards(data, outlines[i], yardsOf[i], out int cut);
                    r.Courtyards += cut; r.CourtyardsMissing += yardsOf[i].Count - cut;
                    // an outline that is a building by itself stays that building (its id, its tags) and gets its courtyards
                    var own = outer.FirstOrDefault(w => w.IsClosed && IsBuilding(w.Tags) && new HashSet<long>(w.NodeIds).SetEquals(outlines[i]));
                    if (own != null)
                    {
                        foreach (var kv in tags) if (!own.Tags.ContainsKey(kv.Key)) own.Tags[kv.Key] = kv.Value;
                        own.NodeIds = ring; own.Courtyards = cut;
                        r.Completed++;
                        continue;
                    }
                    data.Ways.Add(new OsmWay { Id = FirstId + rel.Id * OutlinesPerRelation + i, NodeIds = ring, Tags = new Dictionary<string, string>(tags), Courtyards = cut });
                    if (tags.TryGetValue("building", out var kind) && kind != "no") r.Added++; else r.Parts++;
                }
            }
            return r;
        }

        static bool IsBuilding(Dictionary<string, string> t) =>
            t.TryGetValue("building", out var b) && b != "no" || t.TryGetValue("building:part", out var p) && p != "no";

        /// <summary>A building relation's tags, with those of its outer ways that it has not itself; null when it is no
        /// building, or one under the ground. (A relation without any tags is an old way of mapping: the outer way has them.)</summary>
        static Dictionary<string, string> TagsOf(OsmRelation rel, List<OsmWay> outer)
        {
            var tags = new Dictionary<string, string>(rel.Tags);
            tags.Remove("type");
            if (!IsBuilding(tags) && tags.Count > 0) return null;
            foreach (var w in outer) foreach (var kv in w.Tags) if (!tags.ContainsKey(kv.Key)) tags[kv.Key] = kv.Value;
            if (!IsBuilding(tags) || tags.TryGetValue("location", out var at) && at == "underground") return null;
            return tags;
        }

        /// <summary>Closed rings (first node = last) from ways joined end to end, each either way round; null when one stays open.</summary>
        public static List<List<long>> Rings(IEnumerable<OsmWay> ways)
        {
            var parts = ways.Where(w => w.NodeIds.Count > 1).Select(w => new List<long>(w.NodeIds)).ToList();
            var rings = new List<List<long>>();
            while (parts.Count > 0)
            {
                var ring = parts[0]; parts.RemoveAt(0);
                while (ring[0] != ring[ring.Count - 1])
                {
                    long end = ring[ring.Count - 1];
                    int k = parts.FindIndex(p => p[0] != p[p.Count - 1] && (p[0] == end || p[p.Count - 1] == end));
                    if (k < 0) return null;
                    var next = parts[k]; parts.RemoveAt(k);
                    if (next[0] != end) next.Reverse();
                    ring.AddRange(next.Skip(1));
                }
                if (ring.Count < 4) return null;
                rings.Add(ring);
            }
            return rings;
        }

        /// <summary>The outline (counter-clockwise) with its courtyards (clockwise) joined to it; <paramref name="cut"/>: how
        /// many of them.</summary>
        static List<long> WithYards(OsmData data, List<long> outline, List<List<long>> yards, out int cut)
        {
            cut = 0;
            var ring = Open(data, outline, true);
            var left = yards.Select(y => Open(data, y, false)).ToList();
            while (left.Count > 0)
            {
                // the shortest cut from the ring to a yard that crosses no wall: of the ring, or of any yard not yet joined
                var walls = new List<((double x, double y) a, (double x, double y) b)>();
                foreach (var l in left.Append(ring))
                    for (int i = 0; i < l.Count; i++) walls.Add((At(data, l[i]), At(data, l[(i + 1) % l.Count])));
                var cuts = new List<(double d, int yard, int i, int j)>();
                for (int y = 0; y < left.Count; y++)
                    for (int i = 0; i < ring.Count; i++)
                        for (int j = 0; j < left[y].Count; j++)
                        {
                            var a = At(data, ring[i]); var b = At(data, left[y][j]);
                            cuts.Add(((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y), y, i, j));
                        }
                cuts.Sort();
                int found = cuts.FindIndex(c =>
                {
                    var a = At(data, ring[c.i]); var b = At(data, left[c.yard][c.j]);
                    return c.d == 0 || InCorner(data, ring, c.i, b) && InCorner(data, left[c.yard], c.j, a) && !walls.Any(w => Crosses(a, b, w.a, w.b));
                });
                if (found < 0) break;
                var (dist, at, from, to) = cuts[found];
                var yard = left[at]; left.RemoveAt(at);
                // ... from, to, (round the yard), to, from, ...; where the yard touches the outline in a node there is no cut
                var round = Enumerable.Range(0, yard.Count + 1).Select(k => yard[(to + k) % yard.Count]).ToList();
                if (dist > 0) round.Add(ring[from]); else round.RemoveAt(0);
                ring.InsertRange(from + 1, round);
                cut++;
            }
            ring.Add(ring[0]);
            return ring;
        }

        /// <summary>For each edge of a building's ring (from point i to the next, the last to the first) whether it is a cut to
        /// a courtyard, not a wall: the ring runs back along it.</summary>
        public static bool[] Cuts(IList<System.Numerics.Vector2> ring)
        {
            const float same = 0.01f * 0.01f;
            var cuts = new bool[ring.Count];
            for (int i = 0; i < ring.Count; i++)
                for (int j = i + 1; j < ring.Count && !cuts[i]; j++)
                    if (System.Numerics.Vector2.DistanceSquared(ring[i], ring[(j + 1) % ring.Count]) < same
                        && System.Numerics.Vector2.DistanceSquared(ring[(i + 1) % ring.Count], ring[j]) < same) cuts[i] = cuts[j] = true;
            return cuts;
        }

        static List<long> Open(OsmData data, List<long> closed, bool counterClockwise)
        {
            var ring = closed.Take(closed.Count - 1).ToList();
            double area = 0;
            for (int i = 0; i < ring.Count; i++) area += Cross(At(data, ring[i]), At(data, ring[(i + 1) % ring.Count]));
            if (area > 0 != counterClockwise) ring.Reverse();
            return ring;
        }

        // (metres enough for comparing distances: a building is small)
        static (double x, double y) At(OsmData data, long node)
        {
            var n = data.Nodes[node]; double lat0 = data.MinLat, lon0 = data.MinLon;
            return ((n.Lon - lon0) * 111320.0 * Math.Cos(lat0 * Math.PI / 180.0), (n.Lat - lat0) * 111320.0);
        }
        static List<(double x, double y)> Points(OsmData data, List<long> closed) => closed.Take(closed.Count - 1).Select(id => At(data, id)).ToList();

        static double Cross((double x, double y) a, (double x, double y) b) => a.x * b.y - a.y * b.x;
        static double Side((double x, double y) a, (double x, double y) b, (double x, double y) p) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);

        static bool Inside((double x, double y) p, List<(double x, double y)> ring)
        {
            bool inside = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if (ring[i].y > p.y != ring[j].y > p.y && p.x < (ring[j].x - ring[i].x) * (p.y - ring[i].y) / (ring[j].y - ring[i].y) + ring[i].x) inside = !inside;
            return inside;
        }

        /// <summary>Whether the way from corner i of a ring to a point starts out on the building's side of the ring (its left).</summary>
        static bool InCorner(OsmData data, List<long> ring, int i, (double x, double y) to)
        {
            var p = At(data, ring[i]); var before = At(data, ring[(i + ring.Count - 1) % ring.Count]); var after = At(data, ring[(i + 1) % ring.Count]);
            bool leftOfIn = Side(before, p, to) > 0, leftOfOut = Side(p, after, to) > 0;
            return Side(before, p, after) >= 0 ? leftOfIn && leftOfOut : leftOfIn || leftOfOut;
        }

        /// <summary>Whether two segments meet, other than in an end they share.</summary>
        static bool Crosses((double x, double y) a, (double x, double y) b, (double x, double y) c, (double x, double y) d)
        {
            if (a == c || a == d || b == c || b == d) return false;
            double s1 = Side(a, b, c), s2 = Side(a, b, d), s3 = Side(c, d, a), s4 = Side(c, d, b);
            return s1 * s2 <= 0 && s3 * s4 <= 0 && !(s1 == 0 && s2 == 0 && s3 == 0 && s4 == 0 && !Overlap(a, b, c, d));
        }
        static bool Overlap((double x, double y) a, (double x, double y) b, (double x, double y) c, (double x, double y) d) =>
            Math.Max(Math.Min(a.x, b.x), Math.Min(c.x, d.x)) <= Math.Min(Math.Max(a.x, b.x), Math.Max(c.x, d.x)) &&
            Math.Max(Math.Min(a.y, b.y), Math.Min(c.y, d.y)) <= Math.Min(Math.Max(a.y, b.y), Math.Max(c.y, d.y));
    }
}
