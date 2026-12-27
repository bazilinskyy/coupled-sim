using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using V2 = System.Numerics.Vector2;

namespace CoupledSim.Tests
{
    /// <summary>A road's own surface stops at the edge of the road of another surface that it ends on
    /// (OsmMapGenerator.SurfaceEndsAtRoadEdge, by reflection): a main road 6 m wide along x and a side street from its
    /// middle to the north.</summary>
    public class SurfaceEndTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown] public void TearDown() { BuiltMap.Free(ref _root); }

        const double Lat = 51.05, Lon = 3.72, KyM = 111200.0;
        static readonly double KxM = 111320.0 * Math.Cos(Lat * Math.PI / 180.0);
        static string Node(int id, double x, double z) => FormattableString.Invariant($"<node id=\"{id}\" lat=\"{Lat + z / KyM:F7}\" lon=\"{Lon + x / KxM:F7}\"/>");
        static string Tag(string k, string v) => $"<tag k=\"{k}\" v=\"{v}\"/>";
        static string Way(int id, string nodes, string tags) =>
            $"<way id=\"{id}\">" + string.Concat(nodes.Split(' ').Select(n => $"<nd ref=\"{n}\"/>")) + Tag("highway", "residential") + Tag("width", "6") + tags + "</way>";

        // the side street leaves the main road's middle at (0, 0) towards (sideX, 80)
        static string Xml(string mainTags, string sideTags, double sideX = 0, string more = "") =>
            FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.002}\" minlon=\"{Lon - 0.003}\" maxlat=\"{Lat + 0.002}\" maxlon=\"{Lon + 0.003}\"/>") +
            Node(1, -100, 0) + Node(2, 0, 0) + Node(3, 100, 0) + Node(4, sideX, 80) + Node(5, 0, -80) +
            Way(10, "1 2 3", mainTags) + Way(11, "2 4", sideTags) + more + "</osm>";

        object Build(string xml)
        {
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "SurfaceTest"); Set("City", "SurfaceTest"); Set("Country", "Belgium"); Set("Latitude", Lat); Set("Longitude", Lon);
            var data = TypeNamed("CoupledSim.Maps.OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("SurfaceTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        List<Vector3> Vertices(string mesh) => _root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name == mesh)
            .SelectMany(f => f.sharedMesh.vertices.Select(v => f.transform.TransformPoint(v))).ToList();
        static int Cut(object gen) => (int)gen.GetType().GetField("SurfaceEndsCut").GetValue(gen);

        [Test]
        public void ASideStreetOfSettsStopsAtTheAsphaltRoadsEdge()
        {
            var gen = Build(Xml(Tag("surface", "asphalt"), Tag("surface", "sett")));
            var setts = Vertices("Roads cobblestones");
            Assert.Greater(setts.Count, 3);
            Assert.AreEqual(3f, setts.Min(v => v.z), 0.05f, "the setts begin at the edge of the road 6 m wide, not on its middle");
            Assert.AreEqual(1, Cut(gen));
            Assert.AreEqual(3f, Vertices("Roads").Max(v => Mathf.Abs(v.z)), 0.05f, "the asphalt road keeps its width");
        }

        [Test]
        public void AnAsphaltSideStreetStopsAtTheEdgeOfARoadOfSetts()
        {
            Build(Xml(Tag("surface", "sett"), ""));
            Assert.AreEqual(3f, Vertices("Roads").Min(v => v.z), 0.05f);
            Assert.AreEqual(-3f, Vertices("Roads cobblestones").Min(v => v.z), 0.05f);
        }

        [Test]
        public void ItsEndFollowsTheEdgeWhereItJoinsAtAnAngle()
        {
            // (45 degrees: cut square at the middle's crossing of the edge, one corner lay 3 m inside the asphalt)
            Build(Xml("", Tag("surface", "sett"), 80));
            var setts = Vertices("Roads cobblestones");
            Assert.AreEqual(3f, setts.Min(v => v.z), 0.05f);
            var end = setts.Where(v => Mathf.Abs(v.z - 3f) < 0.05f).ToList();
            Assert.Greater(end.Max(v => v.x) - end.Min(v => v.x), 8f, "both corners of its end lie on the edge, 8.5 m apart");
        }

        [Test]
        public void ASurfaceThatGoesOnAsAnotherIsNotCut()
        {
            // (the street's surface changes at a node: nothing goes through there)
            var gen = Build(FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.002}\" minlon=\"{Lon - 0.003}\" maxlat=\"{Lat + 0.002}\" maxlon=\"{Lon + 0.003}\"/>") +
                Node(1, -100, 0) + Node(2, 0, 0) + Node(3, 100, 0) + Way(10, "1 2", "") + Way(11, "2 3", Tag("surface", "sett")) + "</osm>");
            Assert.AreEqual(0, Cut(gen));
            Assert.AreEqual(0f, Vertices("Roads cobblestones").Min(v => v.x), 0.05f);
        }

        [Test]
        public void WhereTwoSurfacesCrossTheAsphaltGoesThrough()
        {
            // (the street of setts goes on south of the main road as a way of its own)
            var gen = Build(Xml("", Tag("surface", "sett"), 0, Way(12, "2 5", Tag("surface", "sett"))));
            Assert.AreEqual(2, Cut(gen));
            Assert.AreEqual(3f, Vertices("Roads cobblestones").Min(v => Mathf.Abs(v.z)), 0.05f);
        }

        [Test]
        public void AnEdgeIsCutWhereItLeavesTheOtherRoad()
        {
            var cut = TypeNamed("OsmMapGenerator").GetMethod("CutEnd", BindingFlags.Static | BindingFlags.Public);
            // a strip 4 m wide from (0, 0) north, points every 2 m, and a road 6 m wide along x through (0, 0)
            var left = Enumerable.Range(0, 6).Select(k => new V2(-2f, 2f * k)).ToList();
            var right = Enumerable.Range(0, 6).Select(k => new V2(2f, 2f * k)).ToList();
            Assert.IsTrue((bool)cut.Invoke(null, new object[] { left, right, true, V2.Zero, new V2(1f, 0f), 3f }));
            Assert.AreEqual(new V2(-2f, 3f), left[0]); Assert.AreEqual(new V2(2f, 3f), right[0]);
            Assert.AreEqual(new V2(-2f, 4f), left[1]); Assert.AreEqual(5, left.Count); Assert.AreEqual(5, right.Count);
            // its far end on another such road through (0, 10)
            Assert.IsTrue((bool)cut.Invoke(null, new object[] { left, right, false, new V2(0f, 10f), new V2(1f, 0f), 3f }));
            Assert.AreEqual(new V2(-2f, 7f), left[left.Count - 1]); Assert.AreEqual(new V2(-2f, 6f), left[left.Count - 2]);
            // a strip that begins outside the road is left alone
            var l2 = new List<V2> { new V2(-2f, 5f), new V2(-2f, 9f) }; var r2 = new List<V2> { new V2(2f, 5f), new V2(2f, 9f) };
            Assert.IsFalse((bool)cut.Invoke(null, new object[] { l2, r2, true, V2.Zero, new V2(1f, 0f), 3f }));
            Assert.AreEqual(2, l2.Count);
        }
    }
}
