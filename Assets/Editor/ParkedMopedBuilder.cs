using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// The mopeds parked along city maps' streets (OsmMapGenerator.KerbParking.cs): the rideable moped (Assets/Prefabs/
/// TwoWheelers/Moped.prefab) without its rider, made light enough to stand there by the hundred. Its 100,000 triangles in
/// some 40 parts become one mesh of three materials (paint, dark parts, metal) whose points are gathered in cells of 2.2 cm
/// close by and 7 cm further off. One prefab per paint, all with the same meshes.
/// </summary>
public static class ParkedMopedBuilder
{
    const string Source = "Assets/Prefabs/TwoWheelers/Moped.prefab";
    static readonly Color[] Paints = { new Color(0.55f, 0.05f, 0.05f), new Color(0.8f, 0.8f, 0.78f), new Color(0.06f, 0.06f, 0.07f), new Color(0.12f, 0.2f, 0.42f), new Color(0.4f, 0.42f, 0.44f) };

    [MenuItem("Coupled Sim/Maps/Build parked mopeds")]
    public static void Build()
    {
        var assets = AssetDatabase.LoadAssetAtPath<MapAssets>("Assets/Resources/MapAssets.asset");
        assets.ParkedMopeds = Build(MapPropBuilder.Folder);
        EditorUtility.SetDirty(assets);
        AssetDatabase.SaveAssets();
        Debug.Log($"ParkedMopedBuilder: {assets.ParkedMopeds.Length} parked mopeds");
    }

    public static GameObject[] Build(string folder)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Source);
        var go = Object.Instantiate(prefab, Vector3.zero, Quaternion.identity);
        var parts = new[] { new List<CombineInstance>(), new List<CombineInstance>(), new List<CombineInstance>() };
        foreach (var f in go.GetComponentsInChildren<MeshFilter>())
        {
            var r = f.GetComponent<MeshRenderer>();
            if (r == null || f.sharedMesh == null || f.GetComponentsInParent<Transform>().Any(t => t.name == "Rider")) continue;
            for (int s = 0; s < f.sharedMesh.subMeshCount; s++)
                parts[Kind(r.sharedMaterials[Mathf.Min(s, r.sharedMaterials.Length - 1)])].Add(new CombineInstance { mesh = f.sharedMesh, subMeshIndex = s, transform = f.transform.localToWorldMatrix });
        }
        Object.DestroyImmediate(go);
        var near = Light(parts, 0.022f, "ParkedMoped"); var far = Light(parts, 0.07f, "ParkedMoped far");
        near = Save(near, $"{folder}/ParkedMoped_mesh.asset"); far = Save(far, $"{folder}/ParkedMoped_mesh_far.asset");
        var dark = Lit($"{folder}/ParkedMoped_dark.mat", new Color(0.03f, 0.03f, 0.032f), 0.4f, 0f);
        var metal = Lit($"{folder}/ParkedMoped_metal.mat", new Color(0.5f, 0.5f, 0.5f), 0.7f, 0.9f);
        var result = new List<GameObject>();
        for (int i = 0; i < Paints.Length; i++)
        {
            var mats = new[] { Lit($"{folder}/ParkedMoped_paint_{i}.mat", Paints[i], 0.8f, 0.1f), dark, metal };
            var root = new GameObject("ParkedMoped " + i);
            try
            {
                // (on its side stand: leaning a little)
                var lean = new GameObject("Lean").transform; lean.SetParent(root.transform, false); lean.localRotation = Quaternion.Euler(0f, 0f, 6f);
                Renderer Part(string name, Mesh m)
                {
                    var o = new GameObject(name); o.transform.SetParent(lean, false);
                    o.AddComponent<MeshFilter>().sharedMesh = m;
                    var mr = o.AddComponent<MeshRenderer>(); mr.sharedMaterials = mats; return mr;
                }
                var a = Part("Moped", near); var b = Part("Moped, lighter", far);
                var lod = root.AddComponent<LODGroup>();
                lod.SetLODs(new[] { new LOD(0.16f, new[] { a }), new LOD(0.015f, new[] { b }) });
                lod.RecalculateBounds();
                var box = root.AddComponent<BoxCollider>();
                box.center = new Vector3(0f, near.bounds.center.y, near.bounds.center.z);
                box.size = new Vector3(0.5f, near.bounds.size.y * 0.95f, near.bounds.size.z * 0.95f);
                result.Add(PrefabUtility.SaveAsPrefabAsset(root, $"{folder}/ParkedMoped_{i}.prefab"));
            }
            finally { Object.DestroyImmediate(root); }
        }
        Debug.Log($"ParkedMopedBuilder: {near.triangles.Length / 3} triangles close by, {far.triangles.Length / 3} further off, bounds {near.bounds}");
        AssetDatabase.SaveAssets();
        return result.ToArray();
    }

    // 0 paint, 1 dark (tyres, seat, plastic), 2 metal and lamps
    static int Kind(Material m)
    {
        if (m == null) return 1;
        var c = m.HasProperty("baseColorFactor") ? m.GetColor("baseColorFactor") : m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.color;
        float max = Mathf.Max(c.r, c.g, c.b), min = Mathf.Min(c.r, c.g, c.b);
        return max < 0.12f ? 1 : max - min > 0.15f && c.b > c.r ? 0 : m.name.Contains("Paint") ? 0 : 2;
    }

    /// <summary>The parts as one mesh with a sub-mesh each, their points gathered in cells: triangles that shrink to a line go.</summary>
    static Mesh Light(List<CombineInstance>[] parts, float cell, string name)
    {
        var v = new List<Vector3>(); var tris = new List<int>[parts.Length];
        for (int k = 0; k < parts.Length; k++)
        {
            tris[k] = new List<int>();
            // (by the way a surface faces as well as by place, so that a thin panel keeps both its faces)
            var at = new Dictionary<(int, int, int, int), int>(); var n = new List<int>(); int first = v.Count;
            var seen = new HashSet<(int, int, int)>();
            foreach (var c in parts[k])
            {
                var pts = c.mesh.vertices; var nrm = c.mesh.normals; var t = c.mesh.GetTriangles(c.subMeshIndex);
                int Point(int i)
                {
                    var p = c.transform.MultiplyPoint3x4(pts[i]); var d = nrm.Length > i ? c.transform.MultiplyVector(nrm[i]) : Vector3.up;
                    int face = Mathf.Abs(d.x) > Mathf.Abs(d.y) && Mathf.Abs(d.x) > Mathf.Abs(d.z) ? (d.x > 0f ? 0 : 1) : Mathf.Abs(d.y) > Mathf.Abs(d.z) ? (d.y > 0f ? 2 : 3) : d.z > 0f ? 4 : 5;
                    var key = (Mathf.RoundToInt(p.x / cell), Mathf.RoundToInt(p.y / cell), Mathf.RoundToInt(p.z / cell), cell > 0.05f ? 0 : face / 2 == 0 ? face : 2);
                    if (!at.TryGetValue(key, out var o)) { at[key] = o = v.Count; v.Add(Vector3.zero); n.Add(0); }
                    v[o] += p; n[o - first]++;
                    return o;
                }
                for (int i = 0; i < t.Length; i += 3)
                {
                    int a = Point(t[i]), b = Point(t[i + 1]), d = Point(t[i + 2]);
                    if (a == b || b == d || a == d) continue;
                    int lo = Mathf.Min(a, Mathf.Min(b, d)), hi = Mathf.Max(a, Mathf.Max(b, d));
                    if (!seen.Add((lo, a + b + d - lo - hi, hi))) continue;
                    tris[k].Add(a); tris[k].Add(b); tris[k].Add(d);
                }
            }
            for (int i = 0; i < n.Count; i++) v[first + i] /= Mathf.Max(1, n[i]);
        }
        var m = new Mesh { name = name };
        if (v.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.SetVertices(v);
        m.subMeshCount = parts.Length;
        for (int k = 0; k < parts.Length; k++) m.SetTriangles(tris[k], k);
        m.RecalculateNormals(); m.RecalculateBounds(); m.Optimize();
        return m;
    }

    static Mesh Save(Mesh m, string path)
    {
        var old = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (old == null) { AssetDatabase.CreateAsset(m, path); return m; }
        EditorUtility.CopySerialized(m, old);
        return old;
    }

    static Material Lit(string path, Color c, float smooth, float metal)
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(Shader.Find("Universal Render Pipeline/Lit")); AssetDatabase.CreateAsset(m, path); }
        m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", smooth); m.SetFloat("_Metallic", metal); m.enableInstancing = true;
        EditorUtility.SetDirty(m);
        return m;
    }
}
