using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using NUnit.Framework;
using UnityEngine;
using V2 = System.Numerics.Vector2;

namespace CoupledSim.Tests
{
    /// <summary>Buildings mapped as multipolygon relations: blocks with courtyards (BuildingRelations.cs).</summary>
    public class BuildingRelationTests
    {
        const double Lat = 41.387, Lon = 2.17;

        GameObject _root;
        [TearDown] public void TearDown() { BuiltMap.Free(ref _root); }

        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);
        static string Tag(string k, string v) => $"<tag k=\"{k}\" v=\"{v}\"/>";
        static string Node(int id, double x, double z) =>
            FormattableString.Invariant($"<node id=\"{id}\" lat=\"{Lat + z / 111320.0:R}\" lon=\"{Lon + x / (111320.0 * Math.Cos(Lat * Math.PI / 180.0)):R}\"/>");
        static string Way(int id, string tags, params int[] nodes) => $"<way id=\"{id}\">" + string.Concat(nodes.Select(n => $"<nd ref=\"{n}\"/>")) + tags + "</way>";
        static string Relation(string tags, params (string role, int way)[] members) =>
            "<relation id=\"7\">" + string.Concat(members.Select(m => $"<member type=\"way\" ref=\"{m.way}\" role=\"{m.role}\"/>")) + Tag("type", "multipolygon") + tags + "</relation>";

        /// <summary>A block of 60 x 60 m (nodes 1-4) with a yard of 20 x 20 m in its middle (5-8), another corner (9) and a street.</summary>
        static string Xml(string waysAndRelations) =>
            FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.001}\" minlon=\"{Lon - 0.0013}\" maxlat=\"{Lat + 0.001}\" maxlon=\"{Lon + 0.0013}\"/>") +
            Node(1, -30, -30) + Node(2, 30, -30) + Node(3, 30, 30) + Node(4, -30, 30) + Node(5, -10, -10) + Node(6, 10, -10) + Node(7, 10, 10) + Node(8, -10, 10) +
            Node(9, 0, 45) + Node(10, -90, -45) + Node(11, 90, -45) + Way(90, Tag("highway", "residential"), 10, 11) + waysAndRelations + "</osm>";
        static string Building => Tag("building", "apartments") + Tag("height", "16");

        static (OsmData data, BuildingRelations.Result result) Read(string ways)
        {
            var data = OsmData.Parse(Xml(ways));
            return (data, BuildingRelations.AddTo(data));
        }
        static List<OsmWay> Buildings(OsmData d) => d.Ways.Where(w => w.IsClosed && w.Tag("building") != null).ToList();
        static float Area(OsmData d, OsmWay w)
        {
            var proj = new GeoProjection(Lat, Lon);
            return Geometry2D.SignedArea(w.NodeIds.Take(w.NodeIds.Count - 1).Select(id => { proj.ToLocal(d.Nodes[id].Lat, d.Nodes[id].Lon, out var x, out var z); return new V2((float)x, (float)z); }).ToList());
        }

        [Test]
        public void AnOutlineOfTwoWaysIsPutTogetherEitherWayRound()
        {
            foreach (var second in new[] { new[] { 3, 4, 1 }, new[] { 1, 4, 3 } })
            {
                var (d, r) = Read(Way(20, "", 1, 2, 3) + Way(21, "", second) + Relation(Building, ("outer", 20), ("outer", 21)));
                var b = Buildings(d);
                Assert.AreEqual(1, b.Count);
                Assert.AreEqual(1, r.Added);
                Assert.AreEqual("16", b[0].Tag("height"), "the relation's tags");
                Assert.AreEqual(3600f, Area(d, b[0]), 15f);
            }
        }

        [Test]
        public void ACourtyardIsNotPartOfTheBuilding()
        {
            var (d, r) = Read(Way(20, "", 1, 2, 3, 4, 1) + Way(21, "", 5, 6, 7, 8, 5) + Relation(Building, ("outer", 20), ("inner", 21)));
            var b = Buildings(d);
            Assert.AreEqual(1, b.Count);
            Assert.AreEqual(1, r.Courtyards);
            Assert.AreEqual(3200f, Area(d, b[0]), 15f);
        }

        [Test]
        public void TwoCourtyardsAreBothCutOut()
        {
            // (the second yard touches the outline in one of its corners and the first yard in another)
            var (d, r) = Read(Way(20, "", 1, 2, 3, 4, 1) + Way(21, "", 5, 7, 8, 5) + Way(22, "", 6, 3, 7, 6) + Relation(Building, ("outer", 20), ("inner", 21), ("inner", 22)));
            Assert.AreEqual(2, r.Courtyards);
            Assert.AreEqual(3600f - 200f - 200f, Area(d, Buildings(d)[0]), 15f);
        }

        [Test]
        public void ARelationWhoseOutlineStaysOpenIsLeftOut()
        {
            var (d, r) = Read(Way(20, "", 1, 2, 3) + Way(21, "", 4, 9) + Relation(Building, ("outer", 20), ("outer", 21)));
            Assert.AreEqual(0, Buildings(d).Count);
            Assert.AreEqual(1, r.Unclosed);
            // (nor one that has an outer way the data lack)
            (d, r) = Read(Way(20, "", 1, 2, 3, 4, 1) + Relation(Building, ("outer", 20), ("outer", 99)));
            Assert.AreEqual(0, Buildings(d).Count);
            Assert.AreEqual(1, r.Unclosed);
        }

        [Test]
        public void AnOuterWayThatIsTheBuildingAlreadyIsNotBuiltTwice()
        {
            foreach (var tags in new[] { Building, "" })   // (the relation has the tags as well, or leaves them to the way)
            {
                var (d, r) = Read(Way(20, Tag("building", "yes") + Tag("height", "12"), 1, 2, 3, 4, 1) + Way(21, "", 5, 6, 7, 8, 5) + Relation(tags, ("outer", 20), ("inner", 21)));
                var b = Buildings(d);
                Assert.AreEqual(1, b.Count);
                Assert.AreEqual(20, b[0].Id, "it stays that building");
                Assert.AreEqual("12", b[0].Tag("height"));
                Assert.AreEqual((0, 1), (r.Added, r.Completed));
                Assert.AreEqual(3200f, Area(d, b[0]), 15f, "with its courtyard");
            }
        }

        [Test]
        public void OnlyBuildingsAboveTheGroundAreTaken()
        {
            Assert.AreEqual(0, Buildings(Read(Way(20, "", 1, 2, 3, 4, 1) + Relation(Tag("leisure", "park"), ("outer", 20))).data).Count);
            Assert.AreEqual(0, Buildings(Read(Way(20, "", 1, 2, 3, 4, 1) + Relation(Tag("building", "train_station") + Tag("location", "underground"), ("outer", 20))).data).Count);
        }

        [Test]
        public void TheBlockStandsRoundItsOpenCourtyard()
        {
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "YardTest"); Set("City", "YardTest"); Set("Country", "Spain"); Set("Latitude", Lat); Set("Longitude", Lon);
            var data = OsmData.Parse(Xml(Way(20, "", 1, 2, 3, 4, 1) + Way(21, "", 5, 6, 7, 8, 5) + Relation(Building, ("outer", 20), ("inner", 21))));
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("YardTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            Physics.SyncTransforms();
            float Top(float x, float z) => Physics.RaycastAll(new Vector3(x, 100f, z), Vector3.down, 200f, ~0, QueryTriggerInteraction.Ignore)
                .Where(h => h.collider.name.StartsWith("Roofs") || h.collider.name.StartsWith("Buildings")).Select(h => h.point.y).DefaultIfEmpty(0f).Max();
            foreach (var (x, z) in new[] { (-20f, 0f), (20f, 1f), (1f, -20f), (0f, 20f), (-20f, -21f), (21f, 20f) }) Assert.AreEqual(16f, Top(x, z), 0.1f, $"roof at {x}, {z}");
            foreach (var (x, z) in new[] { (0f, 0f), (-8f, 7f), (8f, -7f) }) Assert.AreEqual(0f, Top(x, z), 0.1f, $"open sky at {x}, {z}");
            // the yard's four walls face into it, and no wall runs along the cut that joins it to the outline
            foreach (var dir in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
            {
                Assert.IsTrue(Physics.Raycast(new Vector3(1f, 8f, 1f), dir, out var hit, 40f, ~0, QueryTriggerInteraction.Ignore), $"a wall to the {dir}");
                Assert.AreEqual(10f, Mathf.Abs(Vector3.Dot(hit.point, dir)), 0.1f);
            }
            var walls = _root.GetComponentsInChildren<MeshFilter>().Where(m => m.name.StartsWith("Buildings")).SelectMany(m => m.sharedMesh.vertices).ToList();
            Assert.IsNotEmpty(walls);
            Assert.IsTrue(walls.All(v => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.z)) is var m && (Mathf.Abs(m - 30f) < 1.5f || Mathf.Abs(m - 10f) < 1.5f)), "walls on the outline and round the yard alone");
        }
    }
}
