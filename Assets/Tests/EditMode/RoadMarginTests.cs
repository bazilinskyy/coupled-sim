using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

// The asphalt between a road and the pavement mapped beside it (OsmMapGenerator.KerbToKerb, by reflection)
public class RoadMarginTests
{
    static readonly MethodInfo Even = Type.GetType("OsmMapGenerator, Assembly-CSharp", true).GetMethod("EvenMargins", BindingFlags.Static | BindingFlags.NonPublic);

    static float[] Run(float[] at, out bool[] measured)
    {
        measured = new bool[at.Length];
        return (float[])Even.Invoke(null, new object[] { at, measured });
    }

    static float[] Row(params (int n, float gap)[] parts) => parts.SelectMany(p => Enumerable.Repeat(p.gap, p.n)).ToArray();

    [Test]
    public void AsphaltRunsPastASideStreetWithoutAKerb()
    {
        var g = Run(Row((10, 3f), (6, -1f), (10, 4f)), out var measured);
        Assert.IsTrue(g.All(v => v >= 2.9f && v <= 4.1f), "a hole of 12 m is filled between the margins on both sides of it");
        Assert.IsFalse(measured.Skip(10).Take(6).Any(m => m), "no kerb across the side street");
    }

    [Test]
    public void NoAsphaltWhereThePavementIsGone()
    {
        var g = Run(Row((10, 3f), (30, -1f), (10, 3f)), out _);
        Assert.IsTrue(g.Skip(10).Take(30).All(v => v < 0f));
    }

    [Test]
    public void AStrayPieceIsLeftOut() => Assert.IsTrue(Run(Row((20, -1f), (2, 3f), (20, -1f)), out _).All(v => v < 0f));

    [Test]
    public void AnOddPointIsEvenedOut()
    {
        var at = Row((21, 3f)); at[10] = 6.5f;
        Assert.AreEqual(3f, Run(at, out _)[10], 1e-4f);
    }

    [Test]
    public void ARoadWithoutPavementsHasNone() => Assert.IsTrue(Run(Row((25, -1f)), out _).All(v => v < 0f));

    // (a ray from above finds the lawn under the margin, which has no collider: grass stood on the asphalt)
    [Test]
    public void AMarginIsKnownToWhatIsPlacedOnTheGround()
    {
        Type T(string n) => AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == n);
        const double lat = 40.0155, lon = -105.27, north = 1.0 / 111320, east = 1.0 / 85270;
        string Node(int id, double x, double z) => FormattableString.Invariant($"<node id=\"{id}\" lat=\"{lat + z * north}\" lon=\"{lon + x * east}\"/>");
        var xml = "<osm>" + FormattableString.Invariant($"<bounds minlat=\"{lat - 100 * north}\" minlon=\"{lon - 100 * east}\" maxlat=\"{lat + 100 * north}\" maxlon=\"{lon + 100 * east}\"/>")
            + Node(1, -60, 0) + Node(2, 60, 0) + Node(3, -60, 8) + Node(4, 60, 8)
            + "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><tag k=\"highway\" v=\"residential\"/><tag k=\"width\" v=\"6\"/></way>"
            + "<way id=\"11\"><nd ref=\"3\"/><nd ref=\"4\"/><tag k=\"highway\" v=\"footway\"/><tag k=\"footway\" v=\"sidewalk\"/></way></osm>";
        var info = Activator.CreateInstance(T("MapInfo"));
        foreach (var (f, v) in new (string, object)[] { ("Name", "MarginTest"), ("City", "MarginTest"), ("Country", "United States"), ("Latitude", lat), ("Longitude", lon) }) info.GetType().GetField(f).SetValue(info, v);
        var gen = Activator.CreateInstance(T("OsmMapGenerator"), info, T("OsmData").GetMethod("Parse").Invoke(null, new object[] { xml }), T("MapAssets").GetProperty("Instance").GetValue(null));
        var root = new UnityEngine.GameObject("MarginTest");
        try
        {
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { root.transform });
            bool On(float x, float z) => (bool)gen.GetType().GetMethod("OnMargin", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(gen, new object[] { new System.Numerics.Vector2(x, z) });
            Assert.IsTrue(On(0f, 5f), "between the road and the pavement");
            Assert.IsFalse(On(0f, 8f), "on the pavement");
            Assert.IsFalse(On(0f, -5f), "beside the road's other edge, without a pavement");
        }
        finally { CoupledSim.Tests.BuiltMap.Free(ref root); }
    }
}
