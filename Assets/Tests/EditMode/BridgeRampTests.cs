using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The ramps onto raised bridges lift the road or path that goes on from the bridge, and no other street
    /// (ramps straight on from footbridges lifted streets by 5-8 m in Sao Paulo and Auckland, and cars fell off the map
    /// at the steps); and vehicles are put on the surface of their own lane, not on a deck over it.</summary>
    public class BridgeRampTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root; string _terrain;
        [TearDown]
        public void TearDown()
        {
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            if (_terrain != null && File.Exists(_terrain)) File.Delete(_terrain);
        }

        const double Lat = 51.44, Lon = 5.47;
        static string Node(int id, double x, double z) => FormattableString.Invariant(
            $"<node id=\"{id}\" lat=\"{Lat + z / 111320.0:F8}\" lon=\"{Lon + x / (111320.0 * Math.Cos(Lat * Math.PI / 180)):F8}\"/>");
        static string Way(int id, int[] nodes, params string[] tags) =>
            $"<way id=\"{id}\">" + string.Concat(nodes.Select(n => $"<nd ref=\"{n}\"/>")) +
            string.Concat(tags.Select(t => t.Split('=')).Select(t => $"<tag k=\"{t[0]}\" v=\"{t[1]}\"/>")) + "</way>";
        static string Osm(string inner) => FormattableString.Invariant(
            $"<osm><bounds minlat=\"{Lat - 0.0015}\" minlon=\"{Lon - 0.0025}\" maxlat=\"{Lat + 0.0015}\" maxlon=\"{Lon + 0.0025}\"/>") + inner + "</osm>";

        /// <summary>The map on flat ground; returns the height a point of a layer is lifted by.</summary>
        Func<float, float, int, float> Build(string xml)
        {
            _terrain = Path.Combine(Path.GetTempPath(), $"ramp-test-{Guid.NewGuid():N}.height.bin.gz");
            const int n = 41; const float step = 10f;
            using (var w = new BinaryWriter(new GZipStream(File.Create(_terrain), System.IO.Compression.CompressionLevel.Fastest)))
            {
                w.Write("HGT1".ToCharArray()); w.Write(Lat); w.Write(Lon);
                w.Write(-200f); w.Write(-200f); w.Write(step); w.Write(n); w.Write(n); w.Write(0);
                for (int i = 0; i < n * n; i++) w.Write(0f);
            }
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "RampTest"); Set("City", "RampTest"); Set("Country", "Netherlands"); Set("Latitude", Lat); Set("Longitude", Lon); Set("TerrainFile", _terrain);
            var data = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == "OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("RampTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            var terrain = gen.GetType().GetProperty("Terrain").GetValue(gen);
            Assert.IsNotNull(terrain, "the test's terrain");
            var lift = terrain.GetType().GetMethod("Lift", new[] { typeof(float), typeof(float), typeof(int) });
            return (x, z, layer) => (float)lift.Invoke(terrain, new object[] { x, z, layer });
        }

        [Test]
        public void AFootbridgesRampDoesNotLiftTheNextStreet()
        {
            // a footbridge over a main street at x=0; its path goes on east and crosses another street at x=40
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, 40, -120) + Node(4, 40, 0) + Node(5, 40, 120) +
                Node(6, -60, 0) + Node(7, -15, 0) + Node(8, 15, 0) + Node(9, 70, 0) +
                Way(10, new[] { 1, 2 }, "highway=secondary") + Way(11, new[] { 3, 4, 5 }, "highway=residential") +
                Way(12, new[] { 6, 7 }, "highway=footway") + Way(13, new[] { 7, 8 }, "highway=footway", "bridge=yes", "layer=1") + Way(14, new[] { 8, 4, 9 }, "highway=footway")));
            Assert.GreaterOrEqual(lift(0f, 0f, 1), 4.9f, "the deck clears the street under it");
            for (float z = -60f; z <= 60f; z += 1f)
            {
                Assert.AreEqual(0f, lift(0f, z, 0), 1e-3f, $"the street under the bridge, z={z}");
                foreach (float x in new[] { 37.3f, 40f, 42.7f }) Assert.AreEqual(0f, lift(x, z, 0), 1e-3f, $"the next street, at ({x},{z})");
            }
        }

        [Test]
        public void ARoadClimbsOntoItsBridgeWithoutAStep()
        {
            // a street's bridge over a main street, the street turning north 30 m beyond the bridge
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -150, 0) + Node(4, -40, 0) + Node(5, 40, 0) + Node(6, 70, 0) + Node(7, 70, 120) +
                Way(10, new[] { 1, 2 }, "highway=secondary") + Way(11, new[] { 3, 4 }, "highway=residential") +
                Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6, 7 }, "highway=residential")));
            Assert.GreaterOrEqual(lift(0f, 0f, 1), 4.9f, "the deck clears the street under it");
            float before = lift(40f, 0f, 1);
            for (float d = 0f; d <= 150f; d += 1f)
            {
                float h = d <= 30f ? lift(40f + d, 0f, 0) : lift(70f, d - 30f, 0);
                Assert.Less(Mathf.Abs(h - before), 0.25f, $"{d} m beyond the bridge");
                before = h;
            }
            Assert.AreEqual(0f, before, 1e-3f, "down on the ground");
        }

        [Test]
        public void ACarUnderAFootbridgeIsPutOnItsLane()
        {
            _root = new GameObject("RampTest");
            void Slab(string name, float y)
            {
                var g = GameObject.CreatePrimitive(PrimitiveType.Cube); g.name = name; g.transform.SetParent(_root.transform);
                g.transform.position = new Vector3(500f, y - 0.1f, 500f); g.transform.localScale = new Vector3(20f, 0.2f, 20f);
            }
            Slab("Roads", 0f); Slab("Bridge decks bridge L1", 4.2f);
            Physics.SyncTransforms();
            var m = TypeNamed("MapTraffic").GetMethod("SurfaceAt", BindingFlags.Public | BindingFlags.Static);
            float At(float lane) { var args = new object[] { new Vector3(500f, lane, 500f), null }; Assert.IsTrue((bool)m.Invoke(null, args)); return ((Vector3)args[1]).y; }
            Assert.AreEqual(0f, At(0.1f), 0.01f, "the lane under the bridge");
            Assert.AreEqual(4.2f, At(4.1f), 0.01f, "the lane on it");
        }
    }
}
