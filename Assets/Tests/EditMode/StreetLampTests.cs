using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Street lamps and overhead wires by region (OsmMapGenerator.Lamps.cs).</summary>
    public class StreetLampTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown]
        public void TearDown() => BuiltMap.Free(ref _root);

        const double Lat = 10.77, Lon = 106.7;
        static string Node(int id, double x, double z) => FormattableString.Invariant(
            $"<node id=\"{id}\" lat=\"{Lat + z / 111320.0:F8}\" lon=\"{Lon + x / (111320.0 * Math.Cos(Lat * Math.PI / 180)):F8}\"/>");

        /// <summary>One street of 200 m in two ways that meet in its middle, in the given country.</summary>
        object Build(string country)
        {
            var xml = FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.0015}\" minlon=\"{Lon - 0.0025}\" maxlat=\"{Lat + 0.0015}\" maxlon=\"{Lon + 0.0025}\"/>")
                + Node(1, 0, -100) + Node(2, 0, 0) + Node(3, 0, 100)
                + "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><tag k=\"highway\" v=\"secondary\"/><tag k=\"width\" v=\"7\"/></way>"
                + "<way id=\"11\"><nd ref=\"2\"/><nd ref=\"3\"/><tag k=\"highway\" v=\"secondary\"/><tag k=\"width\" v=\"7\"/></way></osm>";
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "LampTest"); Set("City", "LampTest"); Set("Country", country); Set("Latitude", Lat); Set("Longitude", Lon);
            var data = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == "OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("LampTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        Transform[] Lamps => _root.GetComponentsInChildren<Transform>().Where(t => t.name.StartsWith("StreetLamp", StringComparison.Ordinal)).ToArray();

        [TestCase("Netherlands")]
        [TestCase("Vietnam")]
        public void TheHeadIsTheLampsHighestPartAndOnlyThePostIsSolid(string country)
        {
            Build(country);
            Assert.Greater(Lamps.Length, 4);
            foreach (var lamp in Lamps)
            {
                // (EnvironmentController hangs the light under the highest renderer)
                var top = lamp.GetComponentsInChildren<MeshRenderer>().OrderByDescending(r => r.bounds.max.y).ToArray();
                Assert.AreEqual("Lamp head", top[0].name);
                Assert.Greater(top[0].bounds.max.y, top[1].bounds.max.y + 0.01f);
                var solid = lamp.GetComponentsInChildren<Collider>().Where(c => c.enabled).ToArray();
                Assert.AreEqual(1, solid.Length);
                Assert.Less(solid[0].bounds.min.y, lamp.position.y + 0.1f, "the post, down to the ground");
                // its head over the road (the street runs along x = 0)
                Assert.Less(Mathf.Abs(top[0].bounds.center.x), Mathf.Abs(lamp.position.x) - 0.5f);
            }
        }

        [Test]
        public void WiresHangFromPoleToPole()
        {
            var gen = Build("Vietnam");
            // (one line of poles: joined over the junction in the middle, where the street is two ways)
            Assert.AreEqual(Lamps.Length - 1, (int)gen.GetType().GetField("WireSpans").GetValue(gen));
            var wires = _root.GetComponentsInChildren<MeshRenderer>().Where(r => r.name.StartsWith("Overhead wires")).ToArray();
            Assert.IsNotEmpty(wires);
            foreach (var r in wires)
            {
                Assert.Greater(r.bounds.min.y, 4.7f, "clear of a bus or a truck");
                Assert.IsNull(r.GetComponent<Collider>());
            }
        }

        [Test]
        public void WiresFollowAPoleThatWasMoved()
        {
            var gen = Build("Vietnam");
            var restring = gen.GetType().GetMethod("RestringWires");
            Bounds Tops() { var b = _root.GetComponentsInChildren<MeshRenderer>().Where(r => r.name.StartsWith("Utility pole tops")).Select(r => r.bounds).ToArray(); var all = b[0]; foreach (var x in b) all.Encapsulate(x); return all; }
            var before = Tops();
            // (every pole 2 m further from the road, as out of a lane)
            foreach (var lamp in Lamps) lamp.position -= lamp.forward * 2f;
            // (and a mesh of the wires joined with the rest of the map, as Unity does with static ones when it starts)
            var joined = new Mesh { name = "joined" };
            foreach (var f in _root.GetComponentsInChildren<MeshFilter>().Where(f => f.name.StartsWith("Overhead wires")))
            {
                Assert.IsFalse(f.gameObject.isStatic);
                f.sharedMesh = joined;
            }
            restring.Invoke(gen, null);
            Assert.IsTrue(joined != null, "what is joined with the roads and walls stays");
            UnityEngine.Object.DestroyImmediate(joined);
            Assert.AreEqual(2f, Mathf.Abs(Tops().center.x - before.center.x), 0.05f, "the crossarms are on their poles");
            Assert.AreEqual(1, _root.GetComponentsInChildren<Transform>().Count(t => t.name == "Overhead wires" && t.GetComponent<MeshFilter>() == null), "the old ones are gone");
            int spans = (int)gen.GetType().GetField("WireSpans").GetValue(gen), poles = Lamps.Length;
            Assert.AreEqual(poles - 1, spans);
            // and one taken away
            Lamps.OrderBy(l => l.position.z).First().gameObject.SetActive(false);
            restring.Invoke(gen, null);
            Assert.AreEqual(poles - 2, (int)gen.GetType().GetField("WireSpans").GetValue(gen));
        }

        [Test]
        public void NoWiresWhereTheCablesAreInTheGround()
        {
            var gen = Build("Netherlands");
            Assert.AreEqual(0, (int)gen.GetType().GetField("WireSpans").GetValue(gen));
            Assert.IsFalse(_root.GetComponentsInChildren<Transform>().Any(t => t.name.StartsWith("Overhead wires")));
        }

        [Test]
        public void AStreetHasWiresAlongItsWholeLength()
        {
            var g = TypeNamed("OsmMapGenerator");
            var look = g.GetMethod("LookOf").Invoke(null, new object[] { "Brazil" });
            bool Wired(string highway, string name, long id) => (bool)g.GetMethod("WiredStreet").Invoke(null, new[] { look, highway, name, id });
            int wired = 0;
            for (int i = 0; i < 400; i++)
            {
                bool a = Wired("residential", "Rua " + i, i);
                Assert.AreEqual(a, Wired("residential", "Rua " + i, 5000 + i), "another way of the same street");
                Assert.IsFalse(Wired("primary", "Rua " + i, i), "an avenue");
                if (a) wired++;
            }
            Assert.That(wired, Is.InRange(260, 340), "three streets in four");
        }
    }
}
