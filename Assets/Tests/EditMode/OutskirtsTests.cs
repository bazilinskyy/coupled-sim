using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The roads that run on beyond a map's data have ground beside them, and houses and trees along them
    /// (OsmMapGenerator.Outskirts): in Luang Prabang a drive left the town after a few seconds and went on over a bare plain,
    /// with people walking across it.</summary>
    public class OutskirtsTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root; string _terrain;
        [TearDown]
        public void TearDown()
        {
            BuiltMap.Free(ref _root);
            if (_terrain != null && File.Exists(_terrain)) File.Delete(_terrain);
        }

        const double Lat = 19.89, Lon = 102.13;
        static readonly double Half = 0.0015 * 111320;   // (the data: a square of about 167 m to each side)

        static string Map(bool dense)
        {
            var s = new StringBuilder(FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.0015}\" minlon=\"{Lon - 0.0015 / Math.Cos(Lat * Math.PI / 180)}\" maxlat=\"{Lat + 0.0015}\" maxlon=\"{Lon + 0.0015 / Math.Cos(Lat * Math.PI / 180)}\"/>"));
            int id = 0;
            int Node(double x, double z)
            {
                s.Append(FormattableString.Invariant($"<node id=\"{++id}\" lat=\"{Lat + z / 111320.0:F8}\" lon=\"{Lon + x / (111320.0 * Math.Cos(Lat * Math.PI / 180)):F8}\"/>"));
                return id;
            }
            var ways = new StringBuilder(); int way = 1000;
            void Way(int[] nodes, string k, string v) =>
                ways.Append($"<way id=\"{++way}\">" + string.Concat(nodes.Select(n => $"<nd ref=\"{n}\"/>")) + $"<tag k=\"{k}\" v=\"{v}\"/></way>");
            // a street through the map, 500 m on past its last house, and twelve houses along it
            Way(new[] { Node(-150, 0), Node(0, 0), Node(150, 0), Node(650, 0) }, "highway", "residential");
            for (int i = 0; i < 12; i++)
            {
                double x = -140 + i / 2 * 45, z = i % 2 == 0 ? 10 : -20;
                int a = Node(x, z), b = Node(x + 12, z), c = Node(x + 12, z + 9), d = Node(x, z + 9);
                Way(new[] { a, b, c, d, a }, "building", "yes");
            }
            // (a dense city: rows of houses close together over the whole square)
            for (int x = -150; dense && x < 140; x += 14)
                for (int z = 40; z < 150; z += 12)
                    foreach (int side in new[] { -1, 1 })
                    {
                        int a = Node(x, side * z), b = Node(x + 12, side * z), c = Node(x + 12, side * (z + 10)), d = Node(x, side * (z + 10));
                        Way(new[] { a, b, c, d, a }, "building", "yes");
                    }
            return s.ToString() + ways + "</osm>";
        }

        object Build(bool dense = false)
        {
            _terrain = Path.Combine(Path.GetTempPath(), $"outskirts-test-{Guid.NewGuid():N}.height.bin.gz");
            const int n = 121; const float step = 5f;   // (300 m to each side, rising 4 % to the east)
            using (var w = new BinaryWriter(new GZipStream(File.Create(_terrain), System.IO.Compression.CompressionLevel.Fastest)))
            {
                w.Write("HGT1".ToCharArray()); w.Write(Lat); w.Write(Lon);
                w.Write(-300f); w.Write(-300f); w.Write(step); w.Write(n); w.Write(n); w.Write(0);
                for (int i = 0; i < n * n; i++) w.Write((-300f + i % n * step) * 0.04f);
            }
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "OutskirtsTest"); Set("City", "OutskirtsTest"); Set("Country", "Laos"); Set("Latitude", Lat); Set("Longitude", Lon); Set("TerrainFile", _terrain);
            var data = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => { try { return a.GetTypes(); } catch { return new Type[0]; } }).First(t => t.Name == "OsmData").GetMethod("Parse").Invoke(null, new object[] { Map(dense) });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("OutskirtsTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            var terrain = gen.GetType().GetProperty("Terrain").GetValue(gen);
            terrain.GetType().GetMethod("Apply").Invoke(terrain, new object[] { _root.transform, gen });
            Physics.SyncTransforms();
            return gen;
        }

        static List<RaycastHit> Under(float x, float z) =>
            Physics.RaycastAll(new Vector3(x, 100f, z), Vector3.down, 200f, ~0, QueryTriggerInteraction.Ignore).OrderByDescending(h => h.point.y).ToList();

        [TestCase(false, TestName = "TheRoadsBeyondAVillagesDataHaveGroundAndHousesBesideThem")]
        [TestCase(true, TestName = "TheRoadsBeyondADenseCitysDataHaveGroundAndHousesBesideThem")]
        public void TheRoadsBeyondTheMapsDataHaveGroundAndHousesBesideThem(bool dense)
        {
            Build(dense);
            // the ground beside the road, all the way out, at the road's height (a little under it)
            for (float x = (float)Half + 60f; x <= 640f; x += 20f)
            {
                var road = Under(x, 0f).Where(h => h.collider.name.StartsWith("Roads")).ToList();
                Assert.IsNotEmpty(road, $"the road at {x:F0} m");
                foreach (float z in new[] { -35f, 35f })
                {
                    var ground = Under(x, z).Where(h => h.collider.name.StartsWith("Ground")).ToList();
                    Assert.IsNotEmpty(ground, $"ground {z:F0} m beside the road at {x:F0} m");
                    Assert.That(ground[0].point.y - road[0].point.y, Is.InRange(-0.6f, 0.05f), $"the ground {z:F0} m beside the road at {x:F0} m, over the road");
                }
            }
            // houses on both sides, none of them on the road
            foreach (int side in new[] { -1, 1 })
            {
                int built = 0, all = 0;
                for (float x = (float)Half + 10f; x <= 640f; x += 2f)
                {
                    all++;
                    for (float z = 5f; z < 45f; z += 2f)
                        if (Under(x, side * z).Any(h => h.collider.name.StartsWith("Roofs") || h.collider.name.StartsWith("Buildings"))) { built++; break; }
                }
                Assert.Greater(built, dense ? all / 2 : all / 5, $"metres of the road's {(side < 0 ? "south" : "north")} side with a house (every 2 m)");
            }
            for (float x = (float)Half; x <= 640f; x += 2f)
                foreach (float z in new[] { -2.5f, 0f, 2.5f })
                    Assert.IsFalse(Under(x, z).Any(h => h.collider.name.StartsWith("Roofs") || h.collider.name.StartsWith("Buildings")), $"a house on the road at {x:F0}, {z:F1}");
        }

        [Test]
        public void TheOutskirtsAreTheSameOnEveryRun()
        {
            string Places() => string.Join(" ", _root.GetComponentsInChildren<MeshFilter>().Where(m => m.name.StartsWith("Roofs"))
                .SelectMany(m => m.sharedMesh.vertices).Select(v => $"{v.x:F1},{v.y:F1},{v.z:F1}"));
            Build(); var first = Places();
            BuiltMap.Free(ref _root); File.Delete(_terrain);
            Build();
            Assert.Greater(first.Length, 0);
            Assert.AreEqual(first, Places());
        }
    }
}
