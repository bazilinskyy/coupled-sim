using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

// The live instrument cluster (InCarDisplay, Kind.Cluster) takes the place and size of each car's "Dashboard" canvas, 1.2 cm in
// front of it towards the driver. That canvas must lie on the car model's own instrument panel: in the DAF XF95 it floated
// about 20 cm in front of the modelled dials (at the steering wheel's hub, the truck's dials showing above it), in the
// articulated bus 19 cm in front of and above them (in mid-air over the steering wheel).
public class DashboardPlacementTests
{
    [TestCase("ToyotaCorolla")]
    [TestCase("DafXF95")]
    [TestCase("ArticulatedBus")]
    [TestCase("LandRoverDefender")]
    public void TheDashboardCanvasLiesOnTheModelsInstrumentPanel(string car)
    {
        var root = PrefabUtility.LoadPrefabContents($"Assets/Prefabs/Cars/Vehicles/Drivable{car}.prefab");
        try
        {
            var dash = root.GetComponentsInChildren<RectTransform>(true).FirstOrDefault(t => t.name == "Dashboard" && t.GetComponent<Canvas>() != null);
            Assert.IsNotNull(dash, "a Dashboard canvas");
            var eyeCam = root.GetComponentsInChildren<Camera>(true).FirstOrDefault(c => c.transform.parent != null && c.transform.parent.name == "CameraCounter");
            Assert.IsNotNull(eyeCam, "the driver's camera");
            // from the driver's eye through a grid of points on the canvas: the first surface of the car model (its own
            // meshes, not the canvas's old speedometer quad or the people) is behind the live panel and at most 6 cm behind
            // the canvas, on at least half of them; on none is it further (the panel floating in front of the dashboard or
            // the windscreen). Nearer surfaces (the steering wheel, a hood over the dials) may hide parts of it.
            var eye = dash.InverseTransformPoint(eyeCam.transform.position);
            var tris = new List<Vector3>();
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || r.transform.IsChildOf(dash)) continue;
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var m = dash.worldToLocalMatrix * r.transform.localToWorldMatrix;
                var v = mf.sharedMesh.vertices.Select(p => m.MultiplyPoint3x4(p)).ToArray();
                foreach (var i in mf.sharedMesh.triangles) tris.Add(v[i]);
            }
            var rect = dash.rect;
            int on = 0, samples = 0;
            foreach (var fy in new[] { 0.2f, 0.5f, 0.8f })
                foreach (var fx in new[] { 0.1f, 0.3f, 0.5f, 0.7f, 0.9f })
                {
                    var target = new Vector3(rect.xMin + rect.width * fx, rect.yMin + rect.height * fy, 0f);
                    var dir = (target - eye).normalized;
                    float best = float.MaxValue;
                    for (int i = 0; i < tris.Count; i += 3)
                    {
                        float d = Hit(eye, dir, tris[i], tris[i + 1], tris[i + 2]);
                        if (d > 0.05f && d < best) best = d;
                    }
                    samples++;
                    Assert.Less(best, 5f, $"{car}: the ray through ({fx}, {fy}) of the dashboard canvas hits the car model");
                    float depth = (eye + dir * best).z;   // behind the canvas plane (+z: away from the driver)
                    Assert.Less(depth, 0.06f, $"{car}: at ({fx}, {fy}) of the dashboard canvas the first surface behind it is {depth * 100f:F1} cm away: the panel floats in front of it");
                    if (depth > -0.012f) on++;
                }
            Assert.GreaterOrEqual(on, samples / 2, $"{car}: the live panel is hidden on {samples - on} of {samples} points of the dashboard canvas");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    // Moller-Trumbore, both faces: the distance along dir, or -1
    static float Hit(Vector3 o, Vector3 dir, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, p);
        if (Mathf.Abs(det) < 1e-10f) return -1f;
        float inv = 1f / det;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0f || u > 1f) return -1f;
        Vector3 q = Vector3.Cross(s, e1);
        float w = Vector3.Dot(dir, q) * inv;
        if (w < 0f || u + w > 1f) return -1f;
        return Vector3.Dot(e2, q) * inv;
    }
}
