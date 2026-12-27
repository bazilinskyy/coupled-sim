using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Walls mapped in a carriageway as the map draws it stand at its edge (OsmMapGenerator.Barriers.cs, by
    /// reflection): a one-way road of three lanes along x, drawn 9.3 m wide, so its edges are at z = 4.65 and -4.65.</summary>
    public class BarrierTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown] public void TearDown() { BuiltMap.Free(ref _root); }

        const double Lat = 41.39, Lon = 2.17, KyM = 111200.0;
        static readonly double KxM = 111320.0 * Math.Cos(Lat * Math.PI / 180.0);
        static string Node(int id, double x, double z) => FormattableString.Invariant($"<node id=\"{id}\" lat=\"{Lat + z / KyM:F7}\" lon=\"{Lon + x / KxM:F7}\"/>");
        static string Tag(string k, string v) => $"<tag k=\"{k}\" v=\"{v}\"/>";

        object Build(string walls)
        {
            string xml = FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.002}\" minlon=\"{Lon - 0.003}\" maxlat=\"{Lat + 0.002}\" maxlon=\"{Lon + 0.003}\"/>") +
                Node(1, -100, 0) + Node(2, 100, 0) + walls.Replace("<way", "\n<way").Split('\n')[0] +
                "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/>" + Tag("highway", "secondary") + Tag("oneway", "yes") + Tag("lanes", "3") + "</way>" +
                string.Concat(walls.Replace("<way", "\n<way").Split('\n').Skip(1)) + "</osm>";
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "WallTest"); Set("City", "WallTest"); Set("Country", "Spain"); Set("Latitude", Lat); Set("Longitude", Lon);
            var data = TypeNamed("CoupledSim.Maps.OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("WallTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        // a wall from (x0, z0) to (x1, z1): its two nodes, then its way
        static string Wall(int id, double x0, double z0, double x1, double z1, string kind = "wall") =>
            Node(id * 10, x0, z0) + Node(id * 10 + 1, x1, z1) + $"<way id=\"{id}\"><nd ref=\"{id * 10}\"/><nd ref=\"{id * 10 + 1}\"/>" + Tag("barrier", kind) + "</way>";

        List<Vector3> Walls() => _root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name == "Walls")
            .SelectMany(f => f.sharedMesh.vertices.Select(v => f.transform.TransformPoint(v))).ToList();
        static int Count(object gen, string field) => (int)gen.GetType().GetField(field).GetValue(gen);

        [Test]
        public void AWallMappedInsideTheRoadsEdgeStandsAtIt()
        {
            // 3.9 m from the road's middle, as the wall round the car park's ramp in Barcelona: 0.75 m inside the asphalt
            var gen = Build(Wall(20, -60, 3.9, -10, 3.9, "retaining_wall"));
            var v = Walls();
            Assert.Greater(v.Count, 7);
            Assert.Greater(v.Min(p => p.z), 4.65f, "no part of the wall in the carriageway");
            Assert.Less(v.Max(p => p.z), 5.2f, "at the edge, not farther");
            Assert.AreEqual(-60f, v.Min(p => p.x), 0.3f); Assert.AreEqual(-10f, v.Max(p => p.x), 0.3f);
            Assert.Greater(Count(gen, "BarrierPointsMoved"), 20);
        }

        [Test]
        public void AWallAcrossTheRoadIsLeftOutOnIt()
        {
            var gen = Build(Wall(21, 20, -20, 20, 20));
            var v = Walls();
            Assert.IsFalse(v.Any(p => Mathf.Abs(p.z) < 4.6f), "nothing stands on the road");
            Assert.AreEqual(20f, v.Max(p => p.z), 0.3f); Assert.AreEqual(-20f, v.Min(p => p.z), 0.3f);
            Assert.GreaterOrEqual(Count(gen, "BarrierPiecesLeftOut"), 1);
        }

        [Test]
        public void AWallClearOfTheRoadStaysAsMapped()
        {
            var gen = Build(Wall(22, 40, 8, 90, 8));
            var v = Walls();
            Assert.AreEqual(7.85f, v.Min(p => p.z), 0.02f); Assert.AreEqual(8.15f, v.Max(p => p.z), 0.02f);
            Assert.AreEqual(0, Count(gen, "BarrierPointsMoved"));
        }
    }
}
