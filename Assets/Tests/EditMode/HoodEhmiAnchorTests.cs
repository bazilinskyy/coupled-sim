using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// The hood eHMI anchor of every car stands on the body above the bumper: the Smart's was 3 cm in front of its
/// bumper at 0.44 m, so a "hood" light bar was drawn on the bumper (where the Bumper placement puts one, at 0.45 m).
/// Anchors are placed by EhmiAnchors (Coupled Sim/Vehicles/Place hood eHMI anchors).
/// </summary>
public class HoodEhmiAnchorTests
{
    const string Anchor = "CarLogic/ModelElements/HMI/Hood";

    static string[] CarPrefabs() => AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs/Cars" })
        .Select(AssetDatabase.GUIDToAssetPath)
        .Where(p => { var g = AssetDatabase.LoadAssetAtPath<GameObject>(p); return g != null && g.transform.Find(Anchor) != null && g.transform.Find("CarModel") != null; })
        .OrderBy(p => p).ToArray();

    [Test]
    public void ThereAreCarsWithAHoodAnchor() => Assert.Greater(CarPrefabs().Length, 10);

    [TestCaseSource(nameof(CarPrefabs))]
    public void HoodAnchorIsOnTheBodyAboveTheBumper(string path)
    {
        // (an instance: renderer bounds of a prefab asset are not computed)
        var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        try
        {
            var car = go.transform;
            car.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var rs = car.Find("CarModel").GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
            Assert.IsNotEmpty(rs, "the car's model");
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            var a = car.Find(Anchor).position;
            Assert.LessOrEqual(a.z, b.max.z + 0.02f, "the anchor is on the car, not in front of it");
            Assert.Greater(a.z, b.max.z - 1.5f, "the anchor is at the front");
            Assert.Greater(a.y - b.min.y, 0.55f, "the anchor is above the bumper eHMI (0.45 m)");
            Assert.Less(Mathf.Abs(a.x), 0.05f, "the anchor is on the car's centreline");
        }
        finally { Object.DestroyImmediate(go); }
    }
}
