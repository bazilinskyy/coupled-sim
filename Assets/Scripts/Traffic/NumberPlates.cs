using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Country number plates on the map's cars, front and rear, in the country's own size, colours and pattern
/// (<see cref="NumberPlateStyle"/>): on the Dutch maps the yellow plate with the blue EU band, 520 x 110 mm, as coupled-carla's
/// twins have them; the car models came with California-style white plates, blank ones or none.
/// Where a plate goes is found once per model from its own meshes: rays from behind (and from in front) at 0.3-1.0 m up
/// find the flattest upright stretch, a plate wide and high, across the middle of the body, nearest to 0.55 m (rear) or
/// 0.45 m (front) up; the plate lies 8 mm proud of it. A model with no such stretch gets none there. A model that has
/// plates of its own (a blank or foreign one: thin, upright, plate-sized parts across the middle of an end, as the
/// participants' Toyota Corolla has on its boot lid) gets the country's plate in their place, and theirs are hidden.
/// </summary>
public static class NumberPlates
{
    /// <summary>The plates' style (its name) for a map's country and city, or null where there are no plates for it.</summary>
    public static string For(MapInfo map) => NumberPlateStyle.For(map.Country, map.City);

    static readonly Dictionary<(string model, string style), (Pose? rear, Pose? front)> _spots = new Dictionary<(string, string), (Pose?, Pose?)>();
    static Material _plateMat;
    static readonly Dictionary<(float, float), Mesh> _quads = new Dictionary<(float, float), Mesh>();

    /// <summary>Puts this country's plates on a car (model: its prefab's name, the key of the found spots; heading: the
    /// car's upright rotation, its forward along z, as a parked car's model may be turned upright in its prefab).</summary>
    public static void Fit(GameObject car, string model, string style, System.Random rng, Quaternion heading)
    {
        if (car == null || style == null) return;
        var st = NumberPlateStyle.Of(style);
        var frame = Matrix4x4.TRS(car.transform.position, heading, Vector3.one);
        var ownRear = Own(car, frame, true, out var hideRear); var ownFront = Own(car, frame, false, out var hideFront);
        foreach (var r in hideRear) r.enabled = false;
        foreach (var r in hideFront) r.enabled = false;
        if (!_spots.TryGetValue((model, style), out var spots))
        {
            _spots[(model, style)] = spots = (ownRear ?? Find(car, frame, true, 0.03f, st.Width, st.Height) ?? Find(car, frame, true, 0.08f, st.Width, st.Height), ownFront ?? Find(car, frame, false, 0.03f, st.Width, st.Height) ?? Find(car, frame, false, 0.08f, st.Width, st.Height));
            Debug.Log($"NumberPlates: {model}: rear {(spots.rear.HasValue ? $"{spots.rear.Value.position.y:F2} m up" : "none")}{(ownRear.HasValue ? " (on its own plate)" : "")}, front {(spots.front.HasValue ? $"{spots.front.Value.position.y:F2} m up" : "none")}{(ownFront.HasValue ? " (on its own plate)" : "")}");
        }
        string text = st.Registration(rng);
        if (spots.rear.HasValue) Add(car, frame, spots.rear.Value, st, text, true);
        if (spots.front.HasValue && !st.RearOnly) Add(car, frame, spots.front.Value, st, text, false);
    }

    /// <summary>The flattest upright stretch a plate wide at the car's back (or front), in the car's own space.</summary>
    /// <remarks>(flat: within <paramref name="flat"/> m over the plate; a curved nose or tail, flat within 8 cm, gets its
    /// plate on the stretch's most proud point, standing off the body at its edges as on a bracket: a sports car's rounded
    /// nose, flat nowhere within 3 cm, had no front plate)</remarks>
    static Pose? Find(GameObject car, Matrix4x4 frame, bool rear, float flat, float plateW, float plateH)
    {
        var toFrame = frame.inverse;
        var tris = new List<Vector3>();
        var b = new Bounds(); bool any = false;
        foreach (var mf in car.GetComponentsInChildren<MeshFilter>())
        {
            var mesh = mf.sharedMesh; var r = mf.GetComponent<Renderer>();
            if (mesh == null || r == null || !r.enabled || !mesh.isReadable) continue;   // (only readable models: in play mode, the editor too refuses the others' vertices, with an error for each)
            var v = mesh.vertices; var t = mesh.triangles;
            var m = toFrame * mf.transform.localToWorldMatrix;
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                var a = m.MultiplyPoint3x4(v[t[i]]); var c = m.MultiplyPoint3x4(v[t[i + 1]]); var d = m.MultiplyPoint3x4(v[t[i + 2]]);
                tris.Add(a); tris.Add(c); tris.Add(d);
                if (!any) { b = new Bounds(a, Vector3.zero); any = true; }
                b.Encapsulate(a); b.Encapsulate(c); b.Encapsulate(d);
            }
        }
        if (!any || b.size.z < 2f) return null;
        // (only the triangles within a metre of this end)
        var near = new List<Vector3>();
        for (int i = 0; i < tris.Count; i += 3)
        {
            float z = rear ? Mathf.Min(tris[i].z, Mathf.Min(tris[i + 1].z, tris[i + 2].z)) : Mathf.Max(tris[i].z, Mathf.Max(tris[i + 1].z, tris[i + 2].z));
            if (rear ? z < b.min.z + 1f : z > b.max.z - 1f) { near.Add(tris[i]); near.Add(tris[i + 1]); near.Add(tris[i + 2]); }
        }
        tris = near;
        float sign = rear ? 1f : -1f;   // (rays towards +z from behind, towards -z from in front)
        float startZ = rear ? b.min.z - 1f : b.max.z + 1f;
        float Hit(float x, float y)
        {
            var o = new Vector3(x, y, startZ); var dir = new Vector3(0f, 0f, sign);
            float best = float.MaxValue;
            for (int i = 0; i < tris.Count; i += 3)
                if (RayTri(o, dir, tris[i], tris[i + 1], tris[i + 2], out var dist) && dist < best) best = dist;
            return best;
        }
        float bestScore = float.MaxValue; Pose? found = null;
        float want = b.min.y + (rear ? 0.55f : 0.45f);
        // (the middle of this end of the body, not of the whole model, whose parts on one side shift it: a parked van's plate
        // stood some 15-20 cm left of its tail's middle)
        float xMin = float.MaxValue, xMax = float.MinValue;
        foreach (var q in tris) { xMin = Mathf.Min(xMin, q.x); xMax = Mathf.Max(xMax, q.x); }
        float cx = tris.Count > 0 ? (xMin + xMax) / 2f : b.center.x;
        for (float y = b.min.y + 0.3f; y <= Mathf.Min(b.min.y + 1.0f, b.max.y - 0.2f); y += 0.04f)
        {
            float m0 = Hit(cx, y);
            if (m0 > 3f) continue;
            float spread = 0f, nearest = m0;
            foreach (var (dx, dy) in new[] { (-plateW / 2f, 0f), (plateW / 2f, 0f), (0f, plateH / 2f), (0f, -plateH / 2f), (-plateW / 2f, plateH / 2f), (plateW / 2f, -plateH / 2f) })
            {
                float h = Hit(cx + dx, y + dy);
                if (h > 3f) { spread = float.MaxValue; break; }
                spread = Mathf.Max(spread, Mathf.Abs(h - m0));
                nearest = Mathf.Min(nearest, h);
            }
            if (spread > flat) continue;
            // (not set back deep in the body: the plate's place is on its back, within 0.35 m of its rearmost point)
            if (m0 - 1f > 0.35f) continue;
            float score = Mathf.Abs(y - want) + spread * 4f;
            if (score < bestScore)
            {
                bestScore = score;
                var at = new Vector3(cx, y, startZ + sign * (nearest - 0.008f));
                found = new Pose(at, Quaternion.LookRotation(new Vector3(0f, 0f, sign), Vector3.up));
            }
        }
        return found;
    }

    /// <summary>The model's own plate at its back (or front), in the car's own space: the parts that are thin (under 6 cm
    /// along the car), upright, 0.28-0.7 m wide and 0.08-0.25 m high, centred across the body within 0.15 m, their outer
    /// face within 0.4 m of that end of the body (its largest part: the prefab's other parts, its driver's rig or
    /// cameras, reach past it); the new plate lies 5 mm proud of it, tilted as it is (null where the model has none).</summary>
    static Pose? Own(GameObject car, Matrix4x4 frame, bool rear, out List<Renderer> parts)
    {
        parts = new List<Renderer>();
        var toFrame = frame.inverse;
        var each = new List<(Renderer r, Bounds b, Matrix4x4 m, Bounds local)>();
        Bounds body = new Bounds(); float bodyVol = -1f;
        foreach (var mf in car.GetComponentsInChildren<MeshFilter>())
        {
            var mesh = mf.sharedMesh; var r = mf.GetComponent<Renderer>();
            if (mesh == null || r == null || !r.enabled || mf.name.StartsWith("Number plate")) continue;
            var m = toFrame * mf.transform.localToWorldMatrix; var mb = mesh.bounds;
            var b = new Bounds(m.MultiplyPoint3x4(mb.min), Vector3.zero);
            for (int i = 0; i < 8; i++)
                b.Encapsulate(m.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? mb.min.x : mb.max.x, (i & 2) == 0 ? mb.min.y : mb.max.y, (i & 4) == 0 ? mb.min.z : mb.max.z)));
            each.Add((r, b, m, mb));
            float vol = b.size.x * b.size.y * b.size.z;
            if (vol > bodyVol) { bodyVol = vol; body = b; }
        }
        if (bodyVol < 0f || body.size.z < 2f) return null;
        int best = -1; float bestArea = 0f;
        for (int i = 0; i < each.Count; i++)
        {
            var b = each[i].b;
            if (b.size.z > 0.06f || b.size.x < 0.28f || b.size.x > 0.7f || b.size.y < 0.08f || b.size.y > 0.25f) continue;
            if (Mathf.Abs(b.center.x - body.center.x) > 0.15f) continue;
            if (rear ? b.min.z > body.min.z + 0.4f : b.max.z < body.max.z - 0.4f) continue;
            if (b.center.y < body.min.y + 0.2f || b.center.y > body.min.y + 1.2f) continue;
            if (best >= 0 && Vector3.Distance(b.center, each[best].b.center) > 0.15f)
            {
                // (two plates at this end: the one furthest out)
                if (rear ? b.min.z >= each[best].b.min.z : b.max.z <= each[best].b.max.z) continue;
                parts.Clear(); best = -1; bestArea = 0f;
            }
            parts.Add(each[i].r);
            if (b.size.x * b.size.y > bestArea) { bestArea = b.size.x * b.size.y; best = i; }
        }
        if (best < 0) return null;
        // (its face: the mesh's thinnest axis, turned outwards; the plate 5 mm beyond its outer face)
        var (_, _, pm, lb) = each[best];
        int k = lb.size.x <= lb.size.y && lb.size.x <= lb.size.z ? 0 : lb.size.y <= lb.size.z ? 1 : 2;
        var axis = Vector3.zero; axis[k] = lb.extents[k];
        var half = pm.MultiplyVector(axis);
        var n = half.normalized;
        float sign = rear ? 1f : -1f;
        if (n.z * sign > 0f) { n = -n; }
        var at = pm.MultiplyPoint3x4(lb.center) + n * (half.magnitude + 0.005f);
        return new Pose(at, Quaternion.LookRotation(-n, Vector3.up));
    }

    static bool RayTri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0f;
        var e1 = b - a; var e2 = c - a; var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (Mathf.Abs(det) < 1e-9f) return false;
        float inv = 1f / det; var s = o - a;
        float u = Vector3.Dot(s, p) * inv; if (u < 0f || u > 1f) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv; if (v < 0f || u + v > 1f) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 0f;
    }

    static void Add(GameObject car, Matrix4x4 frame, Pose spot, NumberPlateStyle st, string text, bool rear)
    {
        if (!_quads.TryGetValue((st.Width, st.Height), out var quad) || quad == null)
        {
            float w = st.Width / 2f, h = st.Height / 2f;
            _quads[(st.Width, st.Height)] = quad = new Mesh { name = "Number plate" };
            quad.vertices = new[] { new Vector3(-w, -h, 0f), new Vector3(w, -h, 0f), new Vector3(w, h, 0f), new Vector3(-w, h, 0f) };
            quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            quad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            quad.RecalculateNormals(); quad.RecalculateBounds();
        }
        var go = new GameObject(rear ? "Number plate rear" : "Number plate front");
        go.transform.SetParent(car.transform, false);
        // (the spot looks into the car, along the rays that found it; the quad faces -z of its own frame: out of the car,
        // its text read the right way round by someone looking at it)
        go.transform.SetPositionAndRotation(frame.MultiplyPoint3x4(spot.position), frame.rotation * spot.rotation);
        go.transform.localScale = new Vector3(1f / Mathf.Max(1e-4f, car.transform.lossyScale.x), 1f / Mathf.Max(1e-4f, car.transform.lossyScale.y), 1f / Mathf.Max(1e-4f, car.transform.lossyScale.z));
        go.AddComponent<MeshFilter>().sharedMesh = quad;
        var mr = go.AddComponent<MeshRenderer>();
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (_plateMat == null)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _plateMat = new Material(shader) { name = "Number plate" };
        }
        var mat = new Material(_plateMat);
        var px = st.Face(text, rear, out int pw, out int ph);
        var tex = new Texture2D(pw, ph, TextureFormat.RGBA32, true) { name = "Number plate " + text, wrapMode = TextureWrapMode.Clamp, anisoLevel = 4 };
        tex.SetPixels32(px); tex.Apply(true, true);
        mat.mainTexture = tex;
        if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.35f);
        mr.sharedMaterial = mat;
    }
}
