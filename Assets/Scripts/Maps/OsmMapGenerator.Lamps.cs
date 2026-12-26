using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Street lamps as the map's region has them (a slim tapered post with a curved arm, its colour, height and arm from the
/// regions' table, <see cref="StreetLook"/>), and, where the cables hang over the street, utility poles of wood or
/// concrete that carry the lamp, crossarms, a transformer on some, and the wires from pole to pole. Which streets have
/// overhead wires is drawn from the street's name, so a street has them along its whole length; main roads have none
/// unless the region hangs them there too.
/// <para>A lamp on its post is one object with a collider on the post ("StreetLamp", which EnvironmentController lights and
/// the traffic keeps out of its lanes); the wires and the poles' tops are meshes of 120 m squares, without colliders or
/// shadows.</para>
/// </summary>
public partial class OsmMapGenerator
{
    public enum PoleKind { None, Wood, Concrete }

    /// <summary>Spans of overhead wire on the map, and how many poles have a transformer.</summary>
    public int WireSpans, Transformers;

    const float PoleTop = 9.6f, PoleLamp = 6.6f, LongestSpan = 46f;

    Mesh _lampPost, _lampHead, _polePost;
    readonly List<(Transform pole, long chain)> _wirePoles = new List<(Transform, long)>();

    /// <summary>Whether a street has overhead wires: by its region, its class and (a share of the streets) its name or id.</summary>
    public static bool WiredStreet(StreetLook look, string highway, string name, long id)
    {
        if (look.Poles == PoleKind.None) return false;
        bool side = highway == "residential" || highway == "tertiary" || highway == "unclassified" || highway == "living_street";
        bool main = highway == "secondary" || highway == "primary";
        if (!side && !(main && look.WiresOnMainRoads)) return false;
        uint h = 2166136261;
        foreach (char c in string.IsNullOrEmpty(name) ? id.ToString() : name) h = (h ^ c) * 16777619;
        return (h >> 8) % 1000 < look.WiredStreets * 1000f;
    }

    /// <summary>A lamp on its post, or (<paramref name="chain"/> not 0) on a utility pole of that line of poles; its arm
    /// reaches forward, over the road.</summary>
    GameObject MakeLamp(long chain, Vector3 at, float yaw, Transform parent)
    {
        var look = Look;
        bool pole = chain != 0;
        var go = new GameObject("StreetLamp");
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
        float height = pole ? PoleLamp : look.LampHeight, arm = pole ? 1.3f : look.LampArm;
        if (_lampHead == null)
        {
            // a flat head, 0.6 m long, thinner towards its end
            var mb = new MeshBuilder();
            RoundBar(mb, new[] { new Vector3(0f, 0f, -0.12f), new Vector3(0f, 0.01f, 0.1f), new Vector3(0f, 0f, 0.5f) }, new[] { 0.06f, 0.13f, 0.07f }, 8, true);
            for (int i = 0; i < mb.V.Count; i++) mb.V[i] = new Vector3(mb.V[i].x, mb.V[i].y * 0.6f, mb.V[i].z);
            _lampHead = mb.Build("Lamp head");
        }
        var post = pole ? _polePost : _lampPost;
        if (post == null)
        {
            var mb = new MeshBuilder();
            float bend = pole ? 0.5f : Mathf.Min(1.1f, arm);
            float foot = pole ? 0.16f : 0.085f, top = pole ? 0.135f : 0.05f;
            RoundBar(mb, new[] { Vector3.zero, new Vector3(0f, height - bend, 0f) }, new[] { foot, top }, 8, true);
            // the arm: a quarter of an ellipse from the post's top (on a pole: from its side) out over the road
            var line = new List<Vector3>();
            for (int i = 0; i <= 6; i++) { float a = i / 6f * Mathf.PI / 2f; line.Add(new Vector3(0f, height - bend + bend * Mathf.Sin(a), arm * (1f - Mathf.Cos(a)))); }
            RoundBar(mb, line, Enumerable.Repeat(0.035f, 7).ToArray(), 6, false);
            post = mb.Build(pole ? "Utility pole" : "Lamp post");
            if (pole) _polePost = post; else _lampPost = post;
        }
        GameObject Part(string name, Mesh mesh, Material mat, Vector3 local)
        {
            var part = new GameObject(name);
            part.transform.SetParent(go.transform, false);
            part.transform.localPosition = local;
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            part.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return part;
        }
        var postGo = Part("Post", post, pole ? PoleMaterial() : Mat("Lamp post", look.LampColour, 0.35f), Vector3.zero);
        var box = postGo.AddComponent<BoxCollider>();
        float across = pole ? 0.3f : 0.17f;
        box.center = new Vector3(0f, height / 2f, 0f); box.size = new Vector3(across, height, across);
        Part("Lamp head", _lampHead, Mat("Lamp head", new Color(0.5f, 0.51f, 0.52f), 0.4f), new Vector3(0f, height + 0.02f, arm + 0.1f));
        if (pole) _wirePoles.Add((go.transform, chain));
        return go;
    }

    Material PoleMaterial() => Look.Poles == PoleKind.Wood ? Mat("Utility pole wood", new Color(0.31f, 0.25f, 0.2f), 0.05f)
        : Mat("Utility pole concrete", new Color(0.55f, 0.54f, 0.51f), 0.08f);

    Transform _wireRoot;
    GameObject _wireWorld;
    readonly List<Mesh> _wireMeshes = new List<Mesh>();

    /// <summary>Strings the wires again after poles were moved out of a lane or taken away (MapTraffic): their crossarms and
    /// wires are meshes of their own, which had stayed where the poles were.</summary>
    public void RestringWires()
    {
        if (_wireWorld == null) return;
        // (the meshes made here, not what the objects show: Unity joins the map's static meshes when it starts, and
        // destroying that joined mesh took the roads and walls in it along)
        foreach (var mesh in _wireMeshes) if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
        _wireMeshes.Clear();
        UnityEngine.Object.DestroyImmediate(_wireWorld); _wireWorld = null;
        StringWires(_wireRoot);
    }

    /// <summary>
    /// The poles' upper parts and the wires between them, once every pole stands where it stays: along each line of poles
    /// from one to the next, and on from the end of a line to the start of the one that goes on in its direction (a street
    /// is several ways in OpenStreetMap, cut at each junction). No wire goes through a building.
    /// </summary>
    void StringWires(Transform root)
    {
        _wirePoles.RemoveAll(p => p.pole == null || !p.pole.gameObject.activeSelf);
        if (_wirePoles.Count == 0) return;
        WireSpans = Transformers = 0; _wireRoot = root;
        var look = Look;
        var world = new GameObject("Overhead wires").transform;
        _wireWorld = world.gameObject;
        world.SetParent(root, false);
        var tops = new SortedDictionary<(int, int), MeshBuilder>(); var wires = new SortedDictionary<(int, int), MeshBuilder>();
        MeshBuilder Tile(SortedDictionary<(int, int), MeshBuilder> tiles, Vector3 p)
        {
            var k = (Mathf.FloorToInt(p.x / 120f), Mathf.FloorToInt(p.z / 120f));
            if (!tiles.TryGetValue(k, out var mb)) tiles[k] = mb = new MeshBuilder();
            return mb;
        }
        foreach (var (t, _) in _wirePoles)
        {
            var p = t.position; float yaw = t.eulerAngles.y;
            var top = Tile(tops, p); var dark = Tile(wires, p);
            RoundBar(top, new[] { p + Vector3.up * (PoleLamp - 0.7f), p + Vector3.up * PoleTop }, new[] { 0.135f, 0.11f }, 8, true);
            // two crossarms towards the road, and an insulator under each wire on them
            foreach (var (y, across) in new[] { (9.2f, 2.1f), (8.4f, 1.5f) })
            {
                top.Box(p + Vector3.up * y, new Vector3(0.1f, 0.11f, across), yaw);
                foreach (var w in Wires(look))
                    if (Mathf.Abs(w.at - y - 0.25f) < 0.05f) dark.Box(p + t.forward * w.off + Vector3.up * (y + 0.1f), new Vector3(0.07f, 0.15f, 0.07f), yaw);
            }
            // one pole in six: a transformer, under the crossarms on the side away from the road
            if (Rand(p, 3) < 1f / 6f)
            {
                var c = p - t.forward * 0.42f + Vector3.up * 7.1f;
                RoundBar(dark, new[] { c, c + Vector3.up * 0.95f }, new[] { 0.27f, 0.27f }, 10, true);
                Transformers++;
            }
        }
        // lines of poles, then their ends joined
        var links = new List<(Transform a, Transform b)>();
        var ends = new List<(Transform end, Vector3 outward)>();
        foreach (var line in _wirePoles.GroupBy(x => x.chain))
        {
            var ps = line.Select(x => x.pole).ToList();
            int from = 0;
            for (int i = 0; i < ps.Count; i++)
            {
                if (i + 1 < ps.Count && Level(ps[i + 1].position - ps[i].position).magnitude <= LongestSpan) { links.Add((ps[i], ps[i + 1])); continue; }
                ends.Add((ps[i], i > from ? Level(ps[i].position - ps[i - 1].position).normalized : ps[i].right));
                ends.Add((ps[from], i > from ? Level(ps[from].position - ps[from + 1].position).normalized : -ps[i].right));
                from = i + 1;
            }
        }
        var joints = new List<(float d, int i, int j)>();
        for (int i = 0; i < ends.Count; i++)
            for (int j = i + 1; j < ends.Count; j++)
            {
                var d = Level(ends[j].end.position - ends[i].end.position); float len = d.magnitude;
                if (len < 3f || len > LongestSpan) continue;
                if (Vector3.Dot(d / len, ends[i].outward) > 0.85f && Vector3.Dot(-d / len, ends[j].outward) > 0.85f) joints.Add((len, i, j));
            }
        var used = new HashSet<int>();
        foreach (var (_, i, j) in joints.OrderBy(x => x.d).ThenBy(x => x.i).ThenBy(x => x.j))
            if (!used.Contains(i) && !used.Contains(j)) { used.Add(i); used.Add(j); links.Add((ends[i].end, ends[j].end)); }

        foreach (var (a, b) in links)
        {
            Vector3 pa = a.position, pb = b.position; float len = Level(pb - pa).magnitude;
            if (len < 1f) continue;
            bool through = false;
            for (int k = 1; k < 4 && !through; k++) { var q = Vector3.Lerp(pa, pb, k / 4f); through = OsmBuildingAt(new V2(q.x, q.z)) != null; }
            if (through) continue;
            // (the poles face the road: one on its other side faces the other way)
            float turn = Vector3.Dot(a.forward, b.forward) < 0f ? -1f : 1f;
            var mb = Tile(wires, (pa + pb) / 2f);
            int n = 0;
            foreach (var (off, at, thick, sag) in Wires(look))
            {
                float low = len * len / 900f * (sag + 0.35f * Rand(pa + pb, 11 + n++));   // (some 0.7 m over 30 m)
                const int parts = 6;
                var pts = new Vector3[parts + 1];
                Vector3 from = pa + a.forward * off + Vector3.up * at, to = pb + b.forward * off * turn + Vector3.up * at;
                for (int k = 0; k <= parts; k++) { float u = k / (float)parts; pts[k] = Vector3.Lerp(from, to, u) + Vector3.down * (4f * u * (1f - u) * low); }
                RoundBar(mb, pts, Enumerable.Repeat(thick, parts + 1).ToArray(), 3, false);
            }
            WireSpans++;
        }
        foreach (var (tiles, mat, name) in new[] { (tops, PoleMaterial(), "Utility pole tops"), (wires, Mat("Overhead wire", new Color(0.06f, 0.06f, 0.065f), 0.2f), "Overhead wires") })
            foreach (var mb in tiles.Values) Emit(world, name, mb, mat, false);
        foreach (var part in world.GetComponentsInChildren<MeshFilter>())
        {
            _wireMeshes.Add(part.sharedMesh);
            part.gameObject.isStatic = false;   // (strung again when a pole is moved)
            part.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        Debug.Log($"OsmMap: {_wirePoles.Count} utility poles ({Transformers} with a transformer), {WireSpans} spans of overhead wire, {(wires.Values.Sum(m => m.T.Count) + tops.Values.Sum(m => m.T.Count)) / 3} triangles");
    }

    static Vector3 Level(Vector3 v) => new Vector3(v.x, 0f, v.z);

    /// <summary>The wires of a span: offset towards the road, height on the pole, radius and sag. Three on the upper crossarm,
    /// two on the lower, and the region's bundles of telephone and other cables below them.</summary>
    static IEnumerable<(float off, float at, float thick, float sag)> Wires(StreetLook look)
    {
        yield return (-0.95f, 9.45f, 0.011f, 0.5f); yield return (0.35f, 9.45f, 0.011f, 0.5f); yield return (0.95f, 9.45f, 0.011f, 0.5f);
        yield return (-0.65f, 8.65f, 0.013f, 0.6f); yield return (0.65f, 8.65f, 0.013f, 0.6f);
        for (int i = 0; i < look.CableBundles; i++) yield return (i % 2 == 0 ? 0.17f : -0.17f, 7.75f - 0.22f * i, i % 3 == 0 ? 0.045f : 0.024f, 0.7f + 0.25f * (i % 3));
    }

    /// <summary>A number from 0 to 1 from a place on the map (to the decimetre) and a salt: the same in every run.</summary>
    static float Rand(Vector3 p, int salt)
    {
        uint h = (uint)(Mathf.RoundToInt(p.x * 10f) * 73856093 ^ Mathf.RoundToInt(p.z * 10f) * 19349663 ^ salt * 83492791);
        h ^= h >> 13; h *= 1274126177; h ^= h >> 16;
        return (h & 0xffff) / 65536f;
    }

    /// <summary>A round bar of <paramref name="sides"/> sides along a line, with a radius at each of its points, open or closed at its ends.</summary>
    static void RoundBar(MeshBuilder mb, IReadOnlyList<Vector3> line, IReadOnlyList<float> radius, int sides, bool closed)
    {
        var rings = new Vector3[line.Count][];
        for (int i = 0; i < line.Count; i++)
        {
            var t = (line[Math.Min(line.Count - 1, i + 1)] - line[Math.Max(0, i - 1)]).normalized;
            // (square to the bar's own plane: the arms bend in x = 0)
            var e1 = Vector3.Cross(t, Mathf.Abs(t.x) > 0.7f ? Vector3.up : Vector3.right).normalized; var e2 = Vector3.Cross(e1, t);
            rings[i] = new Vector3[sides + 1];
            for (int s = 0; s <= sides; s++)
            {
                float a = s % sides * 2f * Mathf.PI / sides;
                rings[i][s] = line[i] + (e1 * Mathf.Cos(a) + e2 * Mathf.Sin(a)) * radius[i];
            }
        }
        for (int i = 0; i + 1 < line.Count; i++)
            for (int s = 0; s < sides; s++)
                mb.Quad(rings[i][s], rings[i + 1][s], rings[i + 1][s + 1], rings[i][s + 1], Vector2.zero, Vector2.up, Vector2.one, Vector2.right);
        if (!closed) return;
        int n = line.Count - 1;
        for (int s = 0; s < sides; s++)
        {
            mb.Tri(line[n], rings[n][s + 1], rings[n][s], Vector2.zero, Vector2.up, Vector2.one);
            mb.Tri(line[0], rings[0][s], rings[0][s + 1], Vector2.zero, Vector2.up, Vector2.one);
        }
    }
}
