using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Places each car's hood eHMI anchor (PlayerAvatar.HMISlots.Hood) on top of its bonnet, near the bonnet's front
/// edge, measured from the car's own body triangles: a panel there stands on the hood, above the grille and the
/// bumper (the bumper placement is measured separately, at bumper height, in PlayerSystem.SpawnDesignedEhmi).
/// Vehicles without a bonnet (cab-over trucks, buses) get it on the front, at its height, just in front of the body.
/// Menu: Coupled Sim/Vehicles/Place hood eHMI anchors; batch: -executeMethod EhmiAnchors.PlaceAll (or .Report to only log).
/// </summary>
public static class EhmiAnchors
{
    const string Folder = "Assets/Prefabs/Cars";

    [MenuItem("Coupled Sim/Vehicles/Place hood eHMI anchors")]
    public static void PlaceAll() => Run(true);

    public static void Report() => Run(false);

    static void Run(bool apply)
    {
        var sb = new StringBuilder();
        int moved = 0;
        foreach (var path in AssetDatabase.FindAssets("t:Prefab", new[] { Folder }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p))
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var av = asset != null ? asset.GetComponent<PlayerAvatar>() : null;
            if (av == null || av.HMISlots.Hood == null) continue;
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var hood = root.GetComponent<PlayerAvatar>().HMISlots.Hood;
                var before = root.transform.InverseTransformPoint(hood.position);
                var place = HoodPoint(root.transform, out string why);
                // no bonnet: on the front at the anchor's height, in front of the body (it was 5 cm behind the bumper's
                // front: inside a lorry's cab, seen through its grille)
                if (place == null) { place = OnFront(root.transform, before.y); why += "; on the front"; }
                sb.AppendLine($"{asset.name}: anchor {V(before)} -> {V(place.Value)} ({why})");
                if (apply && place != null && (place.Value - before).sqrMagnitude > 1e-6f)
                {
                    hood.position = root.transform.TransformPoint(place.Value);
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                    moved++;
                }
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
        Debug.Log($"EhmiAnchors: {(apply ? moved + " hood anchors moved" : "report")}\n{sb}");
    }

    static string V(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "({0:F2}, {1:F2}, {2:F2})", v.x, v.y, v.z);

    /// <summary>The body's triangles in the car root's space: the drawn model (CarModel), without the driver,
    /// passengers, lamps and eHMIs.</summary>
    public static List<Vector3[]> BodyTriangles(Transform root, out Bounds bounds)
    {
        var tris = new List<Vector3[]>();
        bounds = new Bounds();
        bool any = false;
        Transform model = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "CarModel");
        foreach (var mf in (model != null ? model : root).GetComponentsInChildren<MeshFilter>(true))
        {
            var r = mf.GetComponent<MeshRenderer>();
            if (r == null || !r.enabled || !mf.gameObject.activeInHierarchy || mf.sharedMesh == null) continue;
            var p = mf.transform; bool skip = false;
            for (var t = p; t != null && t != root; t = t.parent)
                if (t.name == "CarLogic" || t.name.StartsWith("DriverModel") || t.name.StartsWith("PassengerModel")) { skip = true; break; }
            if (skip) continue;
            var m = mf.sharedMesh;
            var v = m.vertices;
            var w = new Vector3[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                w[i] = root.InverseTransformPoint(p.TransformPoint(v[i]));
                if (!any) { bounds = new Bounds(w[i], Vector3.zero); any = true; } else bounds.Encapsulate(w[i]);
            }
            for (int s = 0; s < m.subMeshCount; s++)
            {
                if (m.GetTopology(s) != MeshTopology.Triangles) continue;
                var idx = m.GetTriangles(s);
                for (int i = 0; i + 2 < idx.Length; i += 3) tris.Add(new[] { w[idx[i]], w[idx[i + 1]], w[idx[i + 2]] });
            }
        }
        return tris;
    }

    /// <summary>The top of the body straight down at (x, z) in root space; NaN where nothing is.</summary>
    public static float Top(List<Vector3[]> tris, float x, float z)
    {
        float best = float.NaN;
        foreach (var t in tris)
        {
            Vector3 a = t[0], b = t[1], c = t[2];
            float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
            if (Mathf.Abs(d) < 1e-9f) continue;
            float l1 = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / d;
            float l2 = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / d;
            float l3 = 1f - l1 - l2;
            if (l1 < -1e-5f || l2 < -1e-5f || l3 < -1e-5f) continue;
            float y = l1 * a.y + l2 * b.y + l3 * c.y;
            if (float.IsNaN(best) || y > best) best = y;
        }
        return best;
    }

    /// <summary>The front of the body (largest z) at (x, y) in root space; NaN where nothing is.</summary>
    public static float Front(List<Vector3[]> tris, float x, float y)
    {
        float best = float.NaN;
        foreach (var t in tris)
        {
            Vector3 a = t[0], b = t[1], c = t[2];
            float d = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
            if (Mathf.Abs(d) < 1e-9f) continue;
            float l1 = ((b.y - c.y) * (x - c.x) + (c.x - b.x) * (y - c.y)) / d;
            float l2 = ((c.y - a.y) * (x - c.x) + (a.x - c.x) * (y - c.y)) / d;
            float l3 = 1f - l1 - l2;
            if (l1 < -1e-5f || l2 < -1e-5f || l3 < -1e-5f) continue;
            float z = l1 * a.z + l2 * b.z + l3 * c.z;
            if (float.IsNaN(best) || z > best) best = z;
        }
        return best;
    }

    /// <summary>A hood eHMI's place on a vehicle without a bonnet (root space): its bottom at height y on the centreline,
    /// just in front of the body wherever a panel of up to 1.2 x 0.25 m there would be.</summary>
    public static Vector3 OnFront(Transform root, float y)
    {
        var tris = BodyTriangles(root, out var b);
        float z = float.NegativeInfinity;
        for (float dx = -0.6f; dx <= 0.6f + 1e-4f; dx += 0.1f)
            for (float dy = 0f; dy <= 0.25f + 1e-4f; dy += 0.05f)
            {
                float f = Front(tris, dx, y + dy);
                if (!float.IsNaN(f)) z = Mathf.Max(z, f);
            }
        return new Vector3(0f, y, (float.IsInfinity(z) ? b.max.z : z) + 0.01f);
    }

    /// <summary>Where a hood eHMI stands, in root space: on the bonnet's top surface, a little behind its front
    /// edge, on the car's centreline (x = 0: models are centred on their root, though not all are symmetric). Null (with the reason) when the car has no bonnet in front of the windscreen.</summary>
    public static Vector3? HoodPoint(Transform root, out string why)
    {
        var tris = BodyTriangles(root, out var b);
        if (tris.Count == 0) { why = "no body mesh"; return null; }
        float cx = 0f, front = b.max.z, ground = b.min.y, h = b.size.y;
        var eyeT = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "CameraPositionSet");
        float eyeY = eyeT != null ? root.InverseTransformPoint(eyeT.position).y : ground + h * 0.8f;
        // the top profile along the middle (the median of three lines, so a badge or a seam does not count)
        const float step = 0.01f;
        int n = Mathf.Min(400, Mathf.CeilToInt(b.size.z / step));
        var prof = new float[n];
        for (int i = 0; i < n; i++)
        {
            float z = front - i * step;
            var ys = new[] { Top(tris, cx - 0.12f, z), Top(tris, cx, z), Top(tris, cx + 0.12f, z) }.Where(y => !float.IsNaN(y)).OrderBy(y => y).ToArray();
            prof[i] = ys.Length == 0 ? float.NaN : ys[ys.Length / 2];
        }
        // the bonnet's front edge: from the front back, the first place that
        // - is above the bumper eHMI (0.45 m), well below the driver's eyes, and the highest so far (nothing ahead hides it),
        // - rises less than 45° there (past the rounded top of the front),
        // - is followed for 30 cm by no steeper rise than 56° (else it is a bumper ledge or a step in front of the bonnet)
        //   and by nothing lower than itself (else it is a ledge in front of a recess)
        const int run = 30;
        float cap = eyeY - 0.15f, highest = float.NegativeInfinity;
        float Slope(int j) => (prof[j + 3] - prof[j]) / (3 * step);
        for (int i = 0; i + run + 3 < n; i++)
        {
            if (float.IsNaN(prof[i])) continue;
            if (prof[i] > cap) break;
            bool ok = prof[i] >= highest - 0.02f && prof[i] - ground >= 0.55f && !float.IsNaN(prof[i + 3]) && Slope(i) < 1f;
            for (int j = i; ok && j < i + run; j++)
                if (float.IsNaN(prof[j]) || float.IsNaN(prof[j + 3]) || Slope(j) > 1.5f || prof[j] < prof[i] - 0.03f) ok = false;
            highest = Mathf.Max(highest, prof[i]);
            if (!ok) continue;
            // a little behind the edge, on the surface
            int k = i + 8;
            why = string.Format(CultureInfo.InvariantCulture, "bonnet edge {0:F2} m behind the front at {1:F2} m", i * step, prof[i] - ground);
            return new Vector3(cx, prof[k] + 0.005f, front - k * step);
        }
        var sb = new StringBuilder();
        for (int i = 0; i < n; i += 10) sb.Append(float.IsNaN(prof[i]) ? " -" : string.Format(CultureInfo.InvariantCulture, " {0:F2}", prof[i] - ground));
        why = $"no bonnet below the eyes ({eyeY - ground:F2} m); top every 10 cm from the front:{sb}";
        return null;
    }
}
