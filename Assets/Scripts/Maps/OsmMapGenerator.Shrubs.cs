using System;
using System.Collections.Generic;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Shrubs on the grass along a map's corridors (the highways out of its centre): clumps of low bushes, 0.5-2.5 m tall,
/// beyond the mown verges, from 8 m off a road's edge out to 90 m, in patches (a noise of some 40 m) as they grow on
/// fields, embankments and along ditches. The canopy map the trees come from (PlaceTrees, Tools/canopy.py) has only what
/// reaches 3 m: below that the land was bare, and the drive along Boulder's US 36 ran between flat green fields with
/// nothing on them. Each shrub: crossed cards, tilted out, with a cut-out clump of leaves (alpha-tested, both sides),
/// lit as one rounded mass (normals out from its middle); in chunks of 80 m, drawn within some 250 m of the view. In the
/// dry interior West of North America (the plains and the Front Range) most are sage, olive and yellowish (sagebrush,
/// rabbitbrush, yucca), elsewhere green. <c>-noShrubs</c> leaves them out.
/// </summary>
public partial class OsmMapGenerator
{
    static readonly bool _noShrubs = Array.IndexOf(CommandLine.Args, "-noShrubs") >= 0;
    /// <summary>At most this many shrubs on a map.</summary>
    public static int ShrubBudget = 30000;
    const float ShrubChunk = 80f, ShrubNear = 8f, ShrubFar = 90f;
    public int ShrubCount;

    void EmitShrubs(Transform parent)
    {
        if (_noShrubs || MapExtras.Disabled || Area == null) return;
        // the car roads' and other ways' segments in 20 m cells, with their half widths (for the distance from a road's edge)
        const float Cell = 20f;
        var cells = new Dictionary<long, List<(V2 a, V2 b, float half)>>();
        long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
        void AddLine(List<Vector3> l, float half)
        {
            if (l == null) return;
            for (int i = 0; i + 1 < l.Count; i++)
            {
                var a = new V2(l[i].x, l[i].z); var b = new V2(l[i + 1].x, l[i + 1].z);
                float m = half + ShrubNear;
                int x0 = Mathf.FloorToInt((Math.Min(a.X, b.X) - m) / Cell), x1 = Mathf.FloorToInt((Math.Max(a.X, b.X) + m) / Cell);
                int z0 = Mathf.FloorToInt((Math.Min(a.Y, b.Y) - m) / Cell), z1 = Mathf.FloorToInt((Math.Max(a.Y, b.Y) + m) / Cell);
                for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++)
                {
                    if (!cells.TryGetValue(Key(x, z), out var list)) cells[Key(x, z)] = list = new List<(V2, V2, float)>();
                    list.Add((a, b, half));
                }
            }
        }
        foreach (var r in Roads) AddLine(r.Middle(), r.Width / 2f);
        foreach (var l in Pavements) AddLine(l, 1f - ShrubNear + 2.5f);   // (2.5 m clear of a footway)
        foreach (var l in CyclePaths) AddLine(l, 1.5f - ShrubNear + 2.5f);
        // how far beyond the edge of the nearest way a point lies (within ShrubNear of one: negative or small)
        bool Clear(V2 q)
        {
            if (!cells.TryGetValue(Key(Mathf.FloorToInt(q.X / Cell), Mathf.FloorToInt(q.Y / Cell)), out var list)) return true;
            foreach (var (a, b, half) in list)
            {
                var ab = b - a; float l2 = ab.LengthSquared();
                float t = l2 < 1e-6f ? 0f : Math.Max(0f, Math.Min(1f, V2.Dot(q - a, ab) / l2));
                float m = half + ShrubNear;
                if (V2.DistanceSquared(q, a + ab * t) < m * m) return false;
            }
            return true;
        }
        // the trees' feet in 10 m cells (a shrub keeps 3 m from a trunk)
        var trees = new HashSet<long>();
        foreach (var t in TreeTransforms) if (t != null) trees.Add(Key(Mathf.FloorToInt(t.position.x / 3f), Mathf.FloorToInt(t.position.z / 3f)));
        bool NearTree(V2 q)
        {
            int cx = Mathf.FloorToInt(q.X / 3f), cz = Mathf.FloorToInt(q.Y / 3f);
            for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++) if (trees.Contains(Key(cx + dx, cz + dz))) return true;
            return false;
        }
        bool dryWest = _map.Longitude < -100.0 && _map.Longitude > -125.0 && _map.Latitude > 30.0 && _map.Latitude < 52.0;
        // the share of each of the texture's four kinds: deep green, olive, sage grey-green, yellowish
        float[] kinds = dryWest ? new[] { 0.12f, 0.33f, 0.35f, 0.20f } : new[] { 0.55f, 0.35f, 0.07f, 0.03f };
        var rng = new System.Random(_map.Name != null ? _map.Name.GetHashCode() ^ 0x5b7 : 7);
        float R() => (float)rng.NextDouble();
        float ox = R() * 1000f, oz = R() * 1000f;
        var chunks = new Dictionary<long, (MeshBuilder mb, List<Vector3> n)>();
        var taken = new HashSet<long>();   // (one shrub a 1.5 m cell)
        Physics.SyncTransforms();
        float centre = Aerial != null ? Aerial.HalfSize : 500f;
        int tried = 0, offPatch = 0, nearWay = 0, notGrass = 0;
        var hitNames = new Dictionary<string, int>();
        // along each car road in the corridors (beyond the aerial photo's square, the city's centre: HalfSize is the whole
        // map's, corridors and all), every 2 m on both sides, three tries at a random
        // distance beyond the verge; the patches' noise decides
        foreach (var road in Roads)
        {
            if (ShrubCount >= ShrubBudget) break;
            if (road.Bridge || road.Width < 4f) continue;
            var line = road.Middle();
            if (line == null || line.Count < 2) continue;
            for (int i = 0; i + 1 < line.Count && ShrubCount < ShrubBudget; i++)
            {
                var a = new V2(line[i].x, line[i].z); var b = new V2(line[i + 1].x, line[i + 1].z);
                float len = V2.Distance(a, b); if (len < 0.1f) continue;
                var dir = (b - a) / len; var right = new V2(dir.Y, -dir.X);
                for (float s = R() * 2f; s < len; s += 2f)
                {
                    var on = a + dir * s;
                    if (Math.Max(Math.Abs(on.X), Math.Abs(on.Y)) < centre || Area.Depth(on) < 0f) continue;
                    for (int side = -1; side <= 1; side += 2)
                    for (int tryAt = 0; tryAt < 3; tryAt++)
                    {
                        // nearer the road more often (the land beside a highway is seen from it)
                        float d = road.Width / 2f + ShrubNear + (ShrubFar - ShrubNear) * R() * R();
                        var q = on + right * (side * d) + dir * ((R() - 0.5f) * 2f);
                        tried++;
                        float patch = Mathf.PerlinNoise(ox + q.X / 40f, oz + q.Y / 40f) * 0.75f + Mathf.PerlinNoise(ox + q.X / 9f, oz + q.Y / 9f) * 0.25f;
                        if (R() > Mathf.Clamp01((patch - 0.38f) / 0.25f) * 0.7f) { offPatch++; continue; }
                        long cell = Key(Mathf.FloorToInt(q.X / 1.5f), Mathf.FloorToInt(q.Y / 1.5f));
                        if (taken.Contains(cell) || !Clear(q) || NearTree(q)) { nearWay++; continue; }
                        // on grass (not paving, water, a building, a bridge deck, a car park)
                        if (!Physics.Raycast(new Vector3(q.X, 60f, q.Y), Vector3.down, out var hit, 120f, ~0, QueryTriggerInteraction.Ignore)) { notGrass++; hitNames["(nothing)"] = hitNames.TryGetValue("(nothing)", out var c0) ? c0 + 1 : 1; continue; }
                        var nm = hit.collider.name;
                        if (!(nm == "Ground grass" || nm == "Ground lawn" || nm == "Ground open land" || nm == "Green areas" || nm == "BGT green areas")) { notGrass++; hitNames[nm] = hitNames.TryGetValue(nm, out var c1) ? c1 + 1 : 1; continue; }
                        taken.Add(cell);
                        float pick = R(); int kind = 0;
                        for (float acc = kinds[0]; kind < 3 && pick > acc; acc += kinds[++kind]) { }
                        // most low, a few taller (a lognormal-ish spread: 0.5-2.5 m)
                        float h = Mathf.Clamp(0.6f + 2.0f * R() * R() * (patch + 0.3f), 0.5f, 2.5f);
                        var p = new Vector3(q.X, hit.point.y, q.Y);
                        long ck = Key(Mathf.FloorToInt(q.X / ShrubChunk), Mathf.FloorToInt(q.Y / ShrubChunk));
                        if (!chunks.TryGetValue(ck, out var chunk)) chunks[ck] = chunk = (new MeshBuilder(), new List<Vector3>());
                        Shrub(chunk.mb, chunk.n, p, h, kind, rng);
                        ShrubCount++;
                    }
                }
            }
        }
        string why = $"{tried} places tried, {offPatch} off the patches, {nearWay} near a way or tree, {notGrass} not on grass ({string.Join(", ", System.Linq.Enumerable.Take(System.Linq.Enumerable.OrderByDescending(hitNames, kv => kv.Value), 4))})";
        if (chunks.Count == 0) { Debug.Log($"OsmMap: no shrubs along the corridors ({why})"); return; }
        var mat = ShrubMaterial();
        var root = new GameObject("Shrubs").transform;
        root.SetParent(parent, false);
        foreach (var kv in chunks)
        {
            var go = Emit(root, "Shrubs", kv.Value.mb, mat, false);
            if (go == null) continue;
            var mesh = go.GetComponent<MeshFilter>().sharedMesh;
            if (mesh.vertexCount == kv.Value.n.Count) mesh.normals = kv.Value.n.ToArray();
            var r = go.GetComponent<MeshRenderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            // an 80 m chunk drawn until it fills less than 25 % of the screen's height: some 250 m off
            var lod = go.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(0.25f, new Renderer[] { r }) });
            lod.RecalculateBounds();
        }
        Debug.Log($"OsmMap: {ShrubCount} shrubs along the corridors in {chunks.Count} chunks ({why}{(dryWest ? "; the dry West's kinds" : "")})");
    }

    /// <summary>One shrub at <paramref name="p"/> (its foot, on the ground), <paramref name="h"/> m tall: five cards
    /// standing round its middle, tilted out, and two lying across its top; the texture's column <paramref name="kind"/>.</summary>
    static void Shrub(MeshBuilder mb, List<Vector3> normals, Vector3 p, float h, int kind, System.Random rng)
    {
        float R() => (float)rng.NextDouble();
        float w = h * (0.75f + 0.5f * R());   // (wider than tall, mostly)
        var mid = p + Vector3.up * (h * 0.4f);
        float u0 = kind / 4f, u1 = u0 + 0.25f;
        void Card(Vector3 centre, Vector3 across, Vector3 up, float halfW, float height, float v0)
        {
            var bl = centre - across * halfW; var br = centre + across * halfW;
            var tl = bl + up * height; var tr = br + up * height;
            // (a little inside the texture's column: mip levels bleed into the next kind's leaves)
            mb.Quad(bl, tl, tr, br, new Vector2(u0 + 0.005f, v0), new Vector2(u0 + 0.005f, 1f), new Vector2(u1 - 0.005f, 1f), new Vector2(u1 - 0.005f, v0));
            foreach (var v in new[] { bl, tl, tr, br }) normals.Add(((v - mid).normalized + Vector3.up * 0.6f).normalized);
        }
        float yaw0 = R() * Mathf.PI;
        for (int k = 0; k < 5; k++)
        {
            float yaw = yaw0 + k * Mathf.PI / 5f + (R() - 0.5f) * 0.3f;
            var across = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
            var outward = new Vector3(-across.z, 0f, across.x) * (R() < 0.5f ? -1f : 1f);
            // off the middle by up to a fifth of the width, leaning out by 5-20°
            var foot = p + outward * (w * 0.12f * R()) - Vector3.up * 0.05f;
            float lean = 0.08f + 0.27f * R();
            var up = (Vector3.up + outward * lean).normalized;
            Card(foot, across, up, w * (0.42f + 0.1f * R()), h * (0.9f + 0.15f * R()), 0f);
        }
        // the top: two cards lying 50-65° from upright, crossed (from above and from afar a shrub is not a fan of cards)
        for (int k = 0; k < 2; k++)
        {
            float yaw = yaw0 + k * Mathf.PI / 2f + 0.4f;
            var across = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
            var flat = new Vector3(-across.z, 0f, across.x);
            float tilt = 0.9f + 0.25f * R();
            var up = (Vector3.up * Mathf.Cos(tilt) + flat * Mathf.Sin(tilt)).normalized;
            var start = p + Vector3.up * (h * 0.55f) - up * (w * 0.4f);
            Card(start, across, up, w * 0.38f, w * 0.8f, 0.15f);
        }
    }

    /// <summary>The shrubs' leaves: four clumps side by side (deep green, olive, sage grey-green, yellowish), each a
    /// rounded mass of small leaves, darker inside and below, transparent round it.</summary>
    Material ShrubMaterial()
    {
        if (_mats.TryGetValue("Shrubs", out var m)) return m;
        const int W = 512, H = 128, Q = 128;
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, true) { name = "shrub_leaves", wrapMode = TextureWrapMode.Clamp, anisoLevel = 4 };
        var px = new Color32[W * H];
        var rng = new System.Random(5309);
        float R() => (float)rng.NextDouble();
        var bases = new[] { new Color(0.15f, 0.26f, 0.09f), new Color(0.27f, 0.30f, 0.13f), new Color(0.38f, 0.42f, 0.32f), new Color(0.46f, 0.43f, 0.19f) };
        for (int k = 0; k < 4; k++)
        {
            float cx = k * Q + Q / 2f;
            // the clump's outline: a dome, flat at the bottom, ragged (each leaf inside it drawn whole)
            bool Inside(float x, float y)
            {
                float dx = (x - cx) / (Q * 0.47f), dy = (y - Q * 0.42f) / (Q * 0.55f);
                if (y < 3f) return false;
                return dx * dx + (dy > 0f ? dy * dy : dy * dy * 0.25f) < 1f;
            }
            for (int n = 0; n < 2600; n++)
            {
                float x = cx + (R() - 0.5f) * Q, y = R() * Q;
                if (!Inside(x, y)) continue;
                float depth = Mathf.Clamp01(1f - Mathf.Sqrt(((x - cx) / (Q * 0.47f)) * ((x - cx) / (Q * 0.47f)) + ((y - Q * 0.42f) / (Q * 0.55f)) * ((y - Q * 0.42f) / (Q * 0.55f))));
                // lighter at the top and the rim (sunlit leaves), darker deep inside and below; each leaf its own shade
                float light = 0.62f + 0.55f * (y / Q) - 0.25f * depth + (R() - 0.5f) * 0.35f;
                var c = bases[k] * light;
                if (k >= 2 && R() < 0.12f) c = Color.Lerp(c, new Color(0.55f, 0.52f, 0.36f), 0.5f);   // (sage and rabbitbrush: paler stems and flowers)
                float rad = 1.4f + 1.8f * R(), ang = R() * Mathf.PI, el = 1.6f + 0.8f * R();
                int x0 = Mathf.FloorToInt(x - rad * el), x1 = Mathf.CeilToInt(x + rad * el), y0 = Mathf.FloorToInt(y - rad * el), y1 = Mathf.CeilToInt(y + rad * el);
                float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
                for (int yy = Math.Max(0, y0); yy <= Math.Min(H - 1, y1); yy++)
                    for (int xx = Math.Max(k * Q + 1, x0); xx <= Math.Min(k * Q + Q - 2, x1); xx++)
                    {
                        float lx = (xx - x) * ca + (yy - y) * sa, ly = -(xx - x) * sa + (yy - y) * ca;
                        if ((lx / el) * (lx / el) + ly * ly > rad * rad) continue;
                        px[yy * W + xx] = new Color32((byte)(Mathf.Clamp01(c.r) * 255), (byte)(Mathf.Clamp01(c.g) * 255), (byte)(Mathf.Clamp01(c.b) * 255), 255);
                    }
            }
            // a few twigs at the foot, under the leaves
            for (int n = 0; n < 6; n++)
            {
                float x = cx + (R() - 0.5f) * Q * 0.5f;
                for (int y = 2; y < 18; y++)
                {
                    int xx = Mathf.RoundToInt(x + (y - 2) * (R() - 0.5f) * 0.6f);
                    int i = y * W + Mathf.Clamp(xx, k * Q + 1, k * Q + Q - 2);
                    if (px[i].a == 0) px[i] = new Color32(70, 56, 40, 255);
                }
            }
        }
        tex.SetPixels32(px); tex.Apply(true);
        // the smaller mip levels: the clump's alpha kept up (averaged over its gaps it fell under the cut-off and the
        // shrubs thinned out to nothing some 30 m away)
        for (int level = 1; level < tex.mipmapCount; level++)
        {
            var mp = tex.GetPixels32(level);
            float k = 1f + 0.5f * level;
            for (int i = 0; i < mp.Length; i++) mp[i].a = (byte)Mathf.Min(255, mp[i].a * k);
            tex.SetPixels32(mp, level);
        }
        tex.Apply(false);
        m = Mat("Shrubs", Color.white, 0.08f, tex);
        m.SetFloat("_AlphaClip", 1f); m.SetFloat("_Cutoff", 0.45f); m.EnableKeyword("_ALPHATEST_ON");
        m.SetFloat("_Cull", 0f);   // both sides
        m.SetOverrideTag("RenderType", "TransparentCutout");
        m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
        return m;
    }
}
