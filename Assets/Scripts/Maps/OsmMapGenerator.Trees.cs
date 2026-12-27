using System;
using System.Collections.Generic;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Conifers and palms, made from code (no third-party models): the trees of the cities' registers and OpenStreetMap
/// that are pines, spruces, firs, cedars, cypresses, ... (needle-leaved) or palms get their own shapes instead of the
/// broadleaf models. A conifer: a tapering trunk and whorls of drooping branches, each a pair of crossed cards with a
/// cut-out spray of needles (alpha-tested, as the broadleaf trees' leaves), shorter towards the top; a palm: a slender,
/// slightly bent, ringed trunk and a crown of pinnate fronds arching out and down (solid geometry, both sides of the
/// fronds). Three variants of each; one unit tall, scaled to the tree's height.
/// </summary>
public partial class OsmMapGenerator
{
    static Mesh[] _coniferMeshes, _palmMeshes;
    Material _barkMat, _needleMat, _palmBarkMat, _frondMat;

    static readonly string[] Conifers = { "pinus", "picea", "abies", "taxus", "thuja", "larix", "pseudotsuga", "metasequoia", "taxodium",
        "chamaecyparis", "cupressus", "juniperus", "cedrus", "sequoia", "sequoiadendron", "tsuga", "cryptomeria", "araucaria", "cupressocyparis", "xcupressocyparis" };
    static readonly string[] Palms = { "phoenix", "washingtonia", "trachycarpus", "chamaerops", "livistona", "syagrus", "butia", "archontophoenix", "howea", "cocos", "roystonea", "sabal", "arecaceae",
        "cordyline" };   // (a cabbage tree: a tuft of long leaves on a bare stem, as a palm)
    /// <summary>Broadleaved trees that keep their leaves through the winter (genus, or genus and species): the street trees
    /// of mild climates (Sydney's brush boxes and figs, Wellington's pōhutukawa, the Mediterranean's holm oaks and olives),
    /// which stood bare in June with the deciduous ones.</summary>
    static readonly string[] EvergreenBroadleaves = { "eucalyptus", "corymbia", "angophora", "lophostemon", "tristaniopsis", "waterhousea",
        "syzygium", "acmena", "melaleuca", "callistemon", "flindersia", "cupaniopsis", "elaeocarpus", "banksia", "grevillea robusta",
        "brachychiton", "harpephyllum", "ficus", "metrosideros", "myoporum", "pseudopanax", "pittosporum", "corynocarpus", "vitex lucens",
        "knightia", "alectryon", "quercus ilex", "quercus suber", "quercus virginiana", "quercus agrifolia", "magnolia grandiflora",
        "ligustrum lucidum", "olea", "laurus", "ceratonia", "schinus", "cinnamomum", "camphora", "arbutus", "ilex", "prunus laurocerasus",
        "eriobotrya", "citrus", "nerium", "casuarina", "allocasuarina", "acacia", "agonis", "lagunaria", "photinia" };
    static readonly System.Text.RegularExpressions.Regex PalmWordRegex = new System.Text.RegularExpressions.Regex(@"\bpalms?\b", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>"conifer", "palm", "evergreen" (broadleaved, in leaf all year) or "deciduous" from a species name or OSM tags.</summary>
    public static string TreeKind(string species, string leafType = null, string leafCycle = null)
    {
        if (leafType == "needleleaved") return "conifer";
        if (string.IsNullOrEmpty(species)) return leafCycle == "evergreen" ? "evergreen" : "deciduous";
        var s = species.ToLowerInvariant();
        // the genus (the first word) or a common name with the word palm (not "Acer palmatum")
        foreach (var g in Palms) if (s.StartsWith(g) || s.Contains(" " + g)) return "palm";
        if (PalmWordRegex.IsMatch(s)) return "palm";
        foreach (var g in Conifers) if (s.StartsWith(g) || s.Contains("(" + g)) return "conifer";
        foreach (var g in EvergreenBroadleaves) if (s.StartsWith(g) || s.Contains("(" + g)) return "evergreen";
        return leafCycle == "evergreen" ? "evergreen" : "deciduous";
    }

    void TreeMaterials()
    {
        if (_barkMat != null) return;
        _barkMat = Mat("Tree bark", Color.white, 0.05f, Tex("bark", 128, (x, y, r) =>
        {
            float v = 0.75f + 0.25f * Mathf.PerlinNoise(x * 0.35f, y * 0.04f) + ((float)r.NextDouble() - 0.5f) * 0.1f;
            return new Color(0.33f, 0.24f, 0.18f) * v;
        }));
        _needleMat = NeedleSprayMat();
        _palmBarkMat = Mat("Palm trunk", Color.white, 0.05f, Tex("palm_trunk", 128, (x, y, r) =>
        {
            float ring = (y % 16) < 3 ? 0.7f : 1f;   // the leaf scars, ring after ring
            return new Color(0.48f, 0.42f, 0.34f) * ring * (0.85f + 0.15f * (float)r.NextDouble());
        }));
        _frondMat = Mat("Palm fronds", Color.white, 0.15f, Tex("fronds", 64, (x, y, r) =>
            new Color(0.25f, 0.33f, 0.18f) * (0.8f + 0.25f * (float)r.NextDouble())));
    }

    /// <summary>A conifer or palm standing at <paramref name="pos"/>, <paramref name="height"/> metres tall.</summary>
    GameObject MakeTree(string kind, Vector3 pos, float height, float yaw, Transform parent, int variant)
    {
        TreeMaterials();
        bool palm = kind == "palm";
        if (palm && _palmMeshes == null) _palmMeshes = new[] { PalmMesh(1), PalmMesh(2), PalmMesh(3) };
        if (!palm && _coniferMeshes == null) _coniferMeshes = new[] { ConiferMesh(1), ConiferMesh(2), ConiferMesh(3) };
        var go = new GameObject(palm ? "Palm" : "Conifer");
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
        go.transform.localScale = Vector3.one * height;
        go.AddComponent<MeshFilter>().sharedMesh = (palm ? _palmMeshes : _coniferMeshes)[Math.Abs(variant) % 3];
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = palm ? new[] { _palmBarkMat, _frondMat } : new[] { _barkMat, _needleMat };
        // its trunk solid (people and vehicles keep clear of it, as of the other trees), 0.25 m round, 3 m up
        var trunk = go.AddComponent<CapsuleCollider>();
        trunk.radius = 0.25f / height; trunk.height = 3f / height; trunk.center = new Vector3(0f, 1.5f / height, 0f);
        // on paving, a pit of soil round its foot, 1.4 m across, as the street trees have (a pine stood straight out of the
        // paving of a pedestrian street in Boulder)
        bool onPaving = true;
        if (Physics.Raycast(new Vector3(pos.x, pos.y + 20f, pos.z), Vector3.down, out var hit, 40f, ~0, QueryTriggerInteraction.Ignore))
        {
            var n = hit.collider.name;
            onPaving = !(n.StartsWith("Green") || n.StartsWith("BGT green") || n.Contains("lawn") || n.Contains("grass") || n.StartsWith("Water"));
        }
        if (onPaving)
        {
            var pit = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pit.name = "Tree pit";
            UnityEngine.Object.DestroyImmediate(pit.GetComponent<Collider>());
            pit.transform.SetParent(parent, false);
            pit.transform.SetPositionAndRotation(new Vector3(pos.x, pos.y - 0.08f, pos.z), Quaternion.identity);
            pit.transform.localScale = new Vector3(1.4f, 0.015f, 1.4f);
            pit.GetComponent<MeshRenderer>().sharedMaterial = _pitMat ??= Mat("Tree pit", new Color(0.26f, 0.21f, 0.16f), 0.05f);
        }
        return go;
    }
    Material _pitMat;

    // ---- meshes (one unit tall; sub-mesh 0 the trunk, 1 the foliage)

    sealed class TwoPart
    {
        public readonly List<Vector3> V = new List<Vector3>();
        public readonly List<Vector2> UV = new List<Vector2>();
        public readonly List<int> A = new List<int>(), B = new List<int>();
        /// <summary>Normals set by hand (by vertex index), over the computed ones.</summary>
        public readonly Dictionary<int, Vector3> N = new Dictionary<int, Vector3>();
        public int Add(Vector3 v, Vector2 uv) { V.Add(v); UV.Add(uv); return V.Count - 1; }
        public void Tri(List<int> t, int a, int b, int c) { t.Add(a); t.Add(b); t.Add(c); }
        public Mesh Build(string name)
        {
            var m = new Mesh { name = name };
            m.SetVertices(V); m.SetUVs(0, UV);
            m.subMeshCount = 2; m.SetTriangles(A, 0); m.SetTriangles(B, 1);
            m.RecalculateNormals(); m.RecalculateBounds();
            if (N.Count > 0)
            {
                var nn = m.normals;
                foreach (var kv in N) nn[kv.Key] = kv.Value;
                m.normals = nn;
            }
            return m;
        }
    }

    // a tapering tube along a path (rings of n vertices), outward faces
    static void Tube(TwoPart mb, List<int> tris, IList<Vector3> path, IList<float> radii, int n, float uvV)
    {
        int start = mb.V.Count;
        for (int i = 0; i < path.Count; i++)
        {
            var fwd = (i + 1 < path.Count ? path[i + 1] - path[i] : path[i] - path[i - 1]).normalized;
            var side = Vector3.Cross(fwd, Vector3.forward).sqrMagnitude > 1e-4f ? Vector3.Cross(fwd, Vector3.forward).normalized : Vector3.right;
            var up2 = Vector3.Cross(side, fwd);
            for (int k = 0; k <= n; k++)
            {
                float a = k * Mathf.PI * 2f / n;
                mb.Add(path[i] + (side * Mathf.Cos(a) + up2 * Mathf.Sin(a)) * radii[i], new Vector2(k / (float)n, i * uvV));
            }
        }
        for (int i = 0; i + 1 < path.Count; i++)
            for (int k = 0; k < n; k++)
            {
                int a = start + i * (n + 1) + k, b = a + 1, c = a + n + 1, d = c + 1;
                mb.Tri(tris, a, c, b); mb.Tri(tris, b, c, d);
            }
    }

    /// <summary>
    /// The needle spray on a conifer's branch cards: a twig along the middle (u: from the trunk, 0, to the tip, 1), side
    /// twigs angled towards the tip and dense short needles on all of them, tapering to the tip and the base; cut out
    /// (alpha 0 between the needles), dark green, a little lighter at the new growth near the tips. The smaller mip
    /// levels keep their needles (averaged they fell under the cut-off and the trees thinned out a few metres away).
    /// Before, the branches were solid cones, tier on tier: from the street they looked like stacked green lampshades.
    /// </summary>
    Material NeedleSprayMat()
    {
        if (_mats.TryGetValue("Conifer needle sprays", out var m)) return m;
        const int S = 256;
        var px = new Color32[S * S];
        var rng = new System.Random(4211);
        void Dot(float x, float y, Color c, float rad)
        {
            int x0 = Mathf.FloorToInt(x - rad), x1 = Mathf.CeilToInt(x + rad), y0 = Mathf.FloorToInt(y - rad), y1 = Mathf.CeilToInt(y + rad);
            for (int yy = Math.Max(0, y0); yy <= Math.Min(S - 1, y1); yy++)
                for (int xx = Math.Max(0, x0); xx <= Math.Min(S - 1, x1); xx++)
                    if ((xx - x) * (xx - x) + (yy - y) * (yy - y) <= rad * rad) px[yy * S + xx] = c;
        }
        void Line(Vector2 a, Vector2 b, Color c, float rad)
        {
            int n = Mathf.CeilToInt(Vector2.Distance(a, b) / 0.7f) + 1;
            for (int i = 0; i <= n; i++) { var q = Vector2.Lerp(a, b, i / (float)n); Dot(q.x, q.y, c, rad); }
        }
        // (the spray's half width at u: narrow at the trunk, widest past the middle, to a point at the tip)
        float Half(float u) => S * 0.40f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * 0.92f + 0.04f)) * Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(u * 2.2f));
        Color Needle(float u)
        {
            float v = 0.75f + 0.35f * (float)rng.NextDouble();
            var c = Color.Lerp(new Color(0.09f, 0.19f, 0.10f), new Color(0.17f, 0.30f, 0.13f), Mathf.Clamp01((u - 0.6f) * 2f) * (float)rng.NextDouble());
            return new Color(c.r * v, c.g * v, c.b * v, 1f);
        }
        void Needles(Vector2 a, Vector2 b, float len, float u0, float u1)
        {
            var d = (b - a); float L = d.magnitude; if (L < 1f) return; d /= L;
            var n = new Vector2(-d.y, d.x);
            for (float t = 0f; t < L; t += 2.3f)
            {
                var p = a + d * t;
                float u = Mathf.Lerp(u0, u1, t / L);
                foreach (float sgn in new[] { -1f, 1f })
                {
                    float l = len * (0.7f + 0.5f * (float)rng.NextDouble());
                    var dir = (d * 0.55f + n * sgn).normalized;
                    var tip = p + dir * l;
                    if (Mathf.Abs(tip.y - S / 2f) > Half(tip.x / S)) continue;
                    Line(p, tip, Needle(u), 0.6f);
                }
            }
        }
        var twig = new Color(0.20f, 0.15f, 0.10f, 1f);
        var a0 = new Vector2(0f, S / 2f); var a1 = new Vector2(S - 4f, S / 2f);
        for (float x = 12f; x < S - 24f; x += 22f + (float)rng.NextDouble() * 8f)
        {
            float u = x / S;
            foreach (float sgn in new[] { -1f, 1f })
            {
                float reach = Half(u + 0.08f) * (0.85f + 0.15f * (float)rng.NextDouble());
                var from = new Vector2(x, S / 2f);
                var to = from + new Vector2(reach * 0.75f, sgn * reach * 0.9f);
                Line(from, to, twig, 0.6f);
                Needles(from, to, 6.5f, u, Mathf.Min(1f, u + 0.15f));
            }
        }
        Line(a0, a1, twig, 1.4f);
        Needles(a0, a1, 8f, 0f, 1f);
        var tex = new Texture2D(S, S, TextureFormat.RGBA32, true) { name = "conifer_needle_spray", wrapMode = TextureWrapMode.Clamp, anisoLevel = 4 };
        tex.SetPixels32(px);
        tex.Apply(true);
        for (int level = 1; level < tex.mipmapCount; level++)
        {
            var mp = tex.GetPixels32(level);
            float k = 1f + 0.8f * level;
            for (int i = 0; i < mp.Length; i++) mp[i].a = (byte)Mathf.Min(255, mp[i].a * k);
            tex.SetPixels32(mp, level);
        }
        tex.Apply(false, true);
        m = Mat("Conifer needle sprays", Color.white, 0.08f, tex);
        m.SetFloat("_AlphaClip", 1f); m.SetFloat("_Cutoff", 0.45f); m.EnableKeyword("_ALPHATEST_ON");
        m.SetFloat("_Cull", 0f);   // both sides
        m.SetOverrideTag("RenderType", "TransparentCutout");
        m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
        return m;
    }

    static Mesh ConiferMesh(int seed)
    {
        var rng = new System.Random(seed * 7919);
        float R() => (float)rng.NextDouble();
        var mb = new TwoPart();
        Tube(mb, mb.A, new[] { Vector3.zero, Vector3.up * 0.5f, Vector3.up * 0.97f }, new[] { 0.022f, 0.013f, 0.003f }, 7, 4f);
        // whorls of branches from the crown's foot to the top, the lower ones longer and drooping more: a narrow cone
        // (a spruce or fir, some 0.4 of its height across), a little ragged
        float bottom = 0.10f + 0.06f * R(), maxR = 0.19f + 0.04f * R();
        int whorls = 20 + rng.Next(4);
        for (int w = 0; w < whorls; w++)
        {
            float f = w / (float)(whorls - 1);
            float y = Mathf.Lerp(bottom, 0.95f, f) + (R() - 0.5f) * 0.015f;
            float reach = maxR * Mathf.Pow(1f - f * 0.97f, 0.85f) * (0.85f + 0.3f * R());
            int n = 6 + rng.Next(3);
            float az0 = R() * Mathf.PI * 2f;
            for (int b = 0; b < n; b++)
            {
                float az = az0 + b * Mathf.PI * 2f / n + (R() - 0.5f) * 0.5f;
                float len = reach * (0.8f + 0.35f * R());
                float droop = 0.02f + 0.45f * len * (0.7f + 0.6f * R());
                float rise = 0.12f * len;   // (out and a little up from the trunk, then down under the weight)
                var outward = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                var side = new Vector3(-outward.z, 0f, outward.x);
                var start = new Vector3(0f, y, 0f) + outward * 0.008f;
                float width = Mathf.Clamp(len * 0.5f, 0.015f, 0.09f);
                // a flat spray, tilted a little about the branch, and a narrower one across it (from the side the flat
                // ones alone were thin lines)
                Branch(mb, start, outward, side, Vector3.up, len, rise, droop, width, (R() - 0.5f) * 0.6f);
                Branch(mb, start, outward, side, Vector3.up, len * 0.9f, rise, droop, width * 0.7f, Mathf.PI / 2f + (R() - 0.5f) * 0.4f);
                // (and a side branch from its middle, angled forward: a branch is a fan of sprays, not one leaf)
                var mid = start + outward * (len * 0.4f) + Vector3.up * (rise * 0.4f - (rise + droop) * 0.16f);
                float sa = (R() < 0.5f ? -1f : 1f) * (0.5f + 0.3f * R());
                var o2 = (outward * Mathf.Cos(sa) + side * Mathf.Sin(sa)).normalized;
                Branch(mb, mid, o2, new Vector3(-o2.z, 0f, o2.x), Vector3.up, len * 0.55f, rise * 0.5f, droop * 0.6f, width * 0.8f, (R() - 0.5f) * 0.8f);
            }
        }
        // the leader at the top: two crossed sprays pointing up
        for (int k = 0; k < 2; k++)
        {
            var sd = k == 0 ? Vector3.right : Vector3.forward;
            int a = mb.Add(new Vector3(0f, 0.9f, 0f) - sd * 0.012f, new Vector2(0.02f, 0.3f)), b = mb.Add(new Vector3(0f, 0.9f, 0f) + sd * 0.012f, new Vector2(0.02f, 0.7f));
            int c = mb.Add(new Vector3(0f, 1.0f, 0f) + sd * 0.004f, new Vector2(0.98f, 0.55f)), d = mb.Add(new Vector3(0f, 1.0f, 0f) - sd * 0.004f, new Vector2(0.98f, 0.45f));
            mb.Tri(mb.B, a, b, c); mb.Tri(mb.B, a, c, d);
            foreach (var i in new[] { a, b, c, d }) mb.N[i] = Vector3.up;
        }
        return mb.Build("Conifer " + seed);
    }

    /// <summary>One branch card of a conifer: from <paramref name="start"/> outwards, out and a little up, then down by
    /// droop at its tip (a parabola, 4 segments), turned by roll about its length; u along it, v across. Its normals point
    /// out of the crown (from the trunk, and up), so that the crown is lit as one rounded mass rather than card by card.</summary>
    static void Branch(TwoPart mb, Vector3 start, Vector3 outward, Vector3 side, Vector3 up, float len, float rise, float droop, float width, float roll)
    {
        const int Segs = 4;
        int first = mb.V.Count;
        for (int s = 0; s <= Segs; s++)
        {
            float f = s / (float)Segs;
            var c = start + outward * (len * f) + up * (rise * f - (rise + droop) * f * f);
            // (the card's direction across: the side turned by roll about the branch)
            var along = (outward * len + up * (rise - 2f * (rise + droop) * f)).normalized;
            var across = Quaternion.AngleAxis(roll * Mathf.Rad2Deg, along) * side;
            float half = width * 0.5f * Mathf.Lerp(0.45f, 1f, Mathf.Clamp01(f * 1.6f));
            mb.Add(c - across * half, new Vector2(f, 0f));
            mb.Add(c + across * half, new Vector2(f, 1f));
            var nrm = (new Vector3(c.x, 0f, c.z).normalized * 0.75f + Vector3.up * 0.65f).normalized;
            mb.N[first + s * 2] = nrm; mb.N[first + s * 2 + 1] = nrm;
        }
        for (int s = 0; s < Segs; s++)
        {
            int a = first + s * 2, b = a + 1, c = a + 2, d = a + 3;
            mb.Tri(mb.B, a, c, b); mb.Tri(mb.B, b, c, d);
        }
    }

    static Mesh PalmMesh(int seed)
    {
        var rng = new System.Random(seed * 104729);
        var mb = new TwoPart();
        // the trunk, slightly bent, a little thicker at the foot
        var bend = new Vector3((float)rng.NextDouble() - 0.5f, 0, (float)rng.NextDouble() - 0.5f).normalized * (0.03f + 0.04f * (float)rng.NextDouble());
        var path = new List<Vector3>(); var radii = new List<float>();
        for (int i = 0; i <= 8; i++)
        {
            float f = i / 8f;
            path.Add(new Vector3(0, f * 0.86f, 0) + bend * f * f);
            radii.Add(Mathf.Lerp(0.03f, 0.022f, f) * (i == 0 ? 1.3f : 1f));
        }
        Tube(mb, mb.A, path, radii, 8, 14f);
        var crown = path[path.Count - 1];
        // fronds: a rachis arching out and down, about half the tree's height long, with dense narrow leaflets on both
        // sides (each leaflet a thin triangle, both faces)
        int fronds = 14 + rng.Next(6);
        for (int fi = 0; fi < fronds; fi++)
        {
            float az = fi * Mathf.PI * 2f / fronds + (float)rng.NextDouble() * 0.3f;
            float rise = Mathf.Lerp(1.1f, -0.2f, (float)rng.NextDouble());   // young fronds up, old ones hanging
            float len = 0.42f + 0.12f * (float)rng.NextDouble();
            var outward = new Vector3(Mathf.Cos(az), 0, Mathf.Sin(az));
            var sideDir = Vector3.Cross(Vector3.up, outward).normalized;
            const int segs = 14;
            var pts = new Vector3[segs + 1];
            for (int s = 0; s <= segs; s++)
            {
                float f = s / (float)segs;
                // a parabola: out along the frond, up at first, then down under its weight
                pts[s] = crown + outward * (len * f) + Vector3.up * (len * (rise * f - 1.0f * f * f));
            }
            for (int s = 1; s <= segs; s++)
            {
                float f = s / (float)segs;
                float leaf = 0.11f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(f * 1.05f)) + 0.012f;   // leaflets longest mid-frond
                for (int half = 0; half < 2; half++)
                {
                    var b0 = Vector3.Lerp(pts[s - 1], pts[s], half * 0.5f);
                    var b1 = Vector3.Lerp(pts[s - 1], pts[s], half * 0.5f + 0.5f);
                    var dir = (b1 - b0).normalized;
                    foreach (var sd in new[] { -1f, 1f })
                    {
                        var tip = b0 + sideDir * sd * leaf + dir * leaf * 0.6f + Vector3.down * leaf * 0.45f;
                        var b0w = b0 - dir * 0.004f; var b1w = b0 + dir * 0.012f;   // a narrow base
                        // both faces, each with its own vertices (shared ones would average the normals away)
                        int a = mb.Add(b0w, new Vector2(0, 0)), b = mb.Add(b1w, new Vector2(1, 0)), c = mb.Add(tip, new Vector2(0.5f, 1));
                        mb.Tri(mb.B, a, b, c);
                        int a2 = mb.Add(b0w, new Vector2(0, 0)), b2 = mb.Add(b1w, new Vector2(1, 0)), c2 = mb.Add(tip, new Vector2(0.5f, 1));
                        mb.Tri(mb.B, a2, c2, b2);
                    }
                }
                // the rachis itself
                {
                    var w = sideDir * 0.006f;
                    int a = mb.Add(pts[s - 1] - w, Vector2.zero), b = mb.Add(pts[s] - w, Vector2.right), c = mb.Add(pts[s] + w, Vector2.one), d = mb.Add(pts[s - 1] + w, Vector2.up);
                    mb.Tri(mb.B, a, b, c); mb.Tri(mb.B, a, c, d);
                    int a2 = mb.Add(pts[s - 1] - w, Vector2.zero), b2 = mb.Add(pts[s] - w, Vector2.right), c2 = mb.Add(pts[s] + w, Vector2.one), d2 = mb.Add(pts[s - 1] + w, Vector2.up);
                    mb.Tri(mb.B, a2, c2, b2); mb.Tri(mb.B, a2, d2, c2);
                }
            }
        }
        return mb.Build("Palm " + seed);
    }
}
