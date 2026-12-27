using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Street trees beyond the registers' (OsmMapGenerator.StreetTrees.cs): the canopy map's crowns, OpenStreetMap's
    /// tree rows and the kerbside rule, on a street 200 m long with a crossroads, a crossing, a bridge and a house at the kerb.</summary>
    public class StreetTreeTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root; string _prefix;
        [TearDown] public void TearDown()
        {
            BuiltMap.Free(ref _root);
            if (_prefix != null && File.Exists(_prefix + ".trees.csv")) File.Delete(_prefix + ".trees.csv");
        }

        const double Lat = 51.44, Lon = 5.47, KyM = 111200.0;
        static readonly double KxM = 111320.0 * Math.Cos(Lat * Math.PI / 180.0);
        static string Node(int id, double x, double z, string tags = "") => FormattableString.Invariant($"<node id=\"{id}\" lat=\"{Lat + z / KyM:F7}\" lon=\"{Lon + x / KxM:F7}\">{tags}</node>");
        static string Tag(string k, string v) => $"<tag k=\"{k}\" v=\"{v}\"/>";

        // a secondary road 8 m wide along x from -100 to 100 m, a side street north at x = 0, a zebra at x = 50, a bridge from
        // x = 100 to 160 m, and a house from x = -60 to -40 m whose wall stands 1 m behind the north kerb
        static string StreetXml(string more = "") =>
            FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.002}\" minlon=\"{Lon - 0.003}\" maxlat=\"{Lat + 0.002}\" maxlon=\"{Lon + 0.003}\"/>") +
            Node(1, -100, 0) + Node(2, 0, 0) + Node(3, 50, 0, Tag("highway", "crossing") + Tag("crossing", "zebra")) + Node(4, 100, 0) + Node(5, 160, 0) + Node(6, 0, 90) +
            Node(11, -60, 5) + Node(12, -40, 5) + Node(13, -40, 15) + Node(14, -60, 15) +
            Node(21, 20, 30) + Node(22, 60, 30) +
            "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><nd ref=\"3\"/><nd ref=\"4\"/>" + Tag("highway", "secondary") + Tag("width", "8") + "</way>" +
            "<way id=\"11\"><nd ref=\"4\"/><nd ref=\"5\"/>" + Tag("highway", "secondary") + Tag("width", "8") + Tag("bridge", "yes") + Tag("layer", "1") + "</way>" +
            "<way id=\"12\"><nd ref=\"2\"/><nd ref=\"6\"/>" + Tag("highway", "residential") + "</way>" +
            "<way id=\"13\"><nd ref=\"11\"/><nd ref=\"12\"/><nd ref=\"13\"/><nd ref=\"14\"/><nd ref=\"11\"/>" + Tag("building", "yes") + Tag("height", "9") + "</way>" + more + "</osm>";

        object Build(string xml, bool byRule, string canopy = null, string country = "Netherlands")
        {
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "TreeTest"); Set("City", "TreeTest"); Set("Country", country); Set("Latitude", Lat); Set("Longitude", Lon); Set("StreetTreesByRule", byRule);
            if (canopy != null)
            {
                _prefix = Path.Combine(Path.GetTempPath(), "coupledsim-treetest-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(_prefix + ".trees.csv", "# a test\nlat,lon,height,kind,species,crown\n" + canopy);
                Set("DataPrefix", _prefix);
            }
            var dataType = TypeNamed("CoupledSim.Maps.OsmData");
            var data = dataType.GetMethod("Parse").Invoke(null, new object[] { xml });
            var assets = TypeNamed("MapAssets").GetProperty("Instance").GetValue(null);
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, assets);
            _root = new GameObject("TreeTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        static int Count(object gen, string field) => (int)gen.GetType().GetField(field).GetValue(gen);
        static List<Vector3> Trees(object gen, string list = "TreeTransforms") => ((IEnumerable)gen.GetType().GetField(list).GetValue(gen)).Cast<Transform>().Where(t => t != null).Select(t => t.position).ToList();
        static string Crown(double x, double z, double h) => FormattableString.Invariant($"{Lat + z / KyM:F7},{Lon + x / KxM:F7},{h},canopy,,\n");

        [Test]
        public void TheRulePlantsTheKerbsAndKeepsTheRoadCrossingsAndWallsClear()
        {
            var gen = Build(StreetXml(), true);
            var trees = Trees(gen, "RuleTreeTransforms");
            Assert.Greater(trees.Count, 12, "both kerbs of 200 m of street");
            Assert.IsTrue(trees.Any(t => t.z > 0) && trees.Any(t => t.z < 0), "on both sides");
            foreach (var t in trees)
            {
                Assert.That(Mathf.Abs(t.z), Is.InRange(4.4f, 5.5f), $"{t}: just behind the kerb of the main street, none along the side street");
                Assert.Greater(new Vector2(t.x, t.z).magnitude, 9f, $"{t}: at the junction");
                Assert.Greater(Mathf.Abs(t.x - 50f), 4f, $"{t}: at the crossing");
                Assert.Less(t.x, 100f, $"{t}: on the bridge");
                Assert.IsFalse(t.z > 0 && t.x > -61f && t.x < -39f, $"{t}: against the house");
            }
            for (int i = 0; i < trees.Count; i++)
                for (int k = i + 1; k < trees.Count; k++) Assert.Greater(Vector3.Distance(trees[i], trees[k]), 7f);
        }

        [Test]
        public void TheSameTreesEveryRunAndNoneWithoutTheRule()
        {
            var first = Trees(Build(StreetXml(), true)); BuiltMap.Free(ref _root);
            UnityEngine.Random.InitState(77);
            CollectionAssert.AreEqual(first, Trees(Build(StreetXml(), true))); BuiltMap.Free(ref _root);
            Assert.AreEqual(0, Count(Build(StreetXml(), false), "RuleTrees"), "only where a map asks for it");
        }

        [Test]
        public void AStreetTheDataHasTreesOnKeepsToThose()
        {
            // single trees along the south kerb, as OpenStreetMap maps them
            var mapped = string.Concat(Enumerable.Range(0, 6).Select(i => Node(40 + i, -90 + i * 35, -5.5, Tag("natural", "tree"))));
            Assert.AreEqual(0, Count(Build(StreetXml().Replace("<way id=\"10\">", mapped + "<way id=\"10\">"), true), "RuleTrees"));
        }

        [Test]
        public void ATreeRowStandsAsMapped()
        {
            var row = "<way id=\"14\"><nd ref=\"21\"/><nd ref=\"22\"/>" + Tag("natural", "tree_row") + "</way>";
            var gen = Build(StreetXml(row), false);
            Assert.AreEqual(6, Count(gen, "RowTrees"), "40 m, a tree every 8 m");
            foreach (var t in Trees(gen)) Assert.AreEqual(30f, t.z, 0.5f);
        }

        [Test]
        public void CrownsOverTheRoadStandBesideItAndNoneInAHouse()
        {
            var gen = Build(StreetXml(), false, Crown(-20, 2, 12) + Crown(-50, 10, 14) + Crown(30, 40, 9) + Crown(30.5, 40.5, 9));
            var trees = Trees(gen);
            Assert.AreEqual(2, Count(gen, "CanopyTrees"), "one beside the road, one in the garden (not a second in its trunk), none in the house");
            Assert.IsTrue(trees.Any(t => Mathf.Abs(t.x + 20f) < 1f && t.z > 4.3f && t.z < 6f), "the crown over the carriageway: its tree beside the kerb");
        }

        [Test]
        public void TreesByRuleStandBetweenTheNewKerbAndAPavementMappedBesideTheRoad()
        {
            // a pavement mapped 10 m north of the road's middle: the asphalt runs on to a kerb 1.7 m before it
            var walk = Node(31, -100, 10) + Node(32, 100, 10); var way = "<way id=\"15\"><nd ref=\"31\"/><nd ref=\"32\"/>" + Tag("highway", "footway") + Tag("footway", "sidewalk") + "</way>";
            var gen = Build(StreetXml(way).Replace("<way id=\"10\">", walk + "<way id=\"10\">"), true);
            var on = gen.GetType().GetMethod("OnMargin", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            bool Asphalt(float x, float z) => (bool)on.Invoke(gen, new object[] { new System.Numerics.Vector2(x, z) });
            Assert.IsTrue(Asphalt(25f, 6f)); Assert.IsFalse(Asphalt(25f, 8.5f), "the trees' strip");
            var north = Trees(gen, "RuleTreeTransforms").Where(t => t.z > 0).ToList();
            Assert.Greater(north.Count, 3);
            foreach (var t in north) Assert.That(t.z, Is.InRange(7.8f, 9.05f), $"{t}: behind the kerb, before the pavement");
        }

        [Test]
        public void ACrownOverTheRoadStandsBehindTheNewKerb()
        {
            var walk = Node(31, -100, 10) + Node(32, 100, 10); var way = "<way id=\"15\"><nd ref=\"31\"/><nd ref=\"32\"/>" + Tag("highway", "footway") + Tag("footway", "sidewalk") + "</way>";
            var gen = Build(StreetXml(way).Replace("<way id=\"10\">", walk + "<way id=\"10\">"), false, Crown(25, 2.5, 12));
            var on = gen.GetType().GetMethod("OnMargin", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsTrue((bool)on.Invoke(gen, new object[] { new System.Numerics.Vector2(25f, 6f) }), "the asphalt runs on past the crown");
            var t = Trees(gen).Single();
            Assert.That(t.z, Is.InRange(7.8f, 9.3f), $"{t}: behind the kerb, before the pavement");
        }

        [Test]
        public void NoCrownGrowsThroughABridge()
        {
            // the bridge runs from x = 100 to 160 m, its deck 4 m (with a pavement 6.5 m) to each side
            var gen = Build(StreetXml(), false, Crown(130, 8.5, 14) + Crown(120, -9, 14) + Crown(130, 22, 14));
            var trees = Trees(gen);
            Assert.AreEqual(1, trees.Count, "none with its crown in the bridge");
            Assert.AreEqual(22f, trees[0].z, 0.5f, "the one clear of it stands");
        }

        [Test]
        public void TheTrunkAndTheEarthOfABigTreeStayBehindTheKerb()
        {
            // the thickest models: 32 m tall, over the street and right behind its kerb
            var gen = Build(StreetXml(), false, Crown(-20, 2, 32) + Crown(20, -4.3, 32));
            Assert.AreEqual(2, Count(gen, "CanopyTrees"));
            Physics.SyncTransforms();
            foreach (Transform t in ((IEnumerable)gen.GetType().GetField("TreeTransforms").GetValue(gen)).Cast<Transform>())
            {
                float Near(Bounds b) => t.position.z > 0 ? b.min.z : -b.max.z;
                Assert.Greater(Near(t.GetComponent<CapsuleCollider>().bounds), 4.1f, $"{t.position}: the trunk, beside a carriageway 8 m wide");
                var earth = t.Find("Ground");
                if (earth != null) Assert.Greater(Mathf.Abs(earth.position.z) - earth.lossyScale.x / 2f, 3.95f, $"{t.position}: the earth round it");
            }
        }

        [Test]
        public void TheRootsStayAtTheTrunk()
        {
            var assets = TypeNamed("MapAssets").GetProperty("Instance").GetValue(null);
            var slim = TypeNamed("OsmMapGenerator").GetMethod("SlimFoot");
            foreach (var prefab in (GameObject[])assets.GetType().GetField("Trees").GetValue(assets))
            {
                var full = prefab.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh).First(m => m != null && m.subMeshCount == 2 && m.vertexCount > 6000);
                var foot = (Mesh)slim.Invoke(null, new object[] { full, 0 });
                float Reach(Mesh m) => m.GetTriangles(0).Distinct().Select(i => m.vertices[i]).Where(p => p.y < 2.5f).Max(p => new Vector2(p.x, p.z).magnitude);
                Assert.Less(Reach(foot), 0.8f, $"{prefab.name}: the roots within what TrunkReach allows them (they were {Reach(full):F1} m out)");
                Assert.AreEqual(full.bounds.max.y, foot.bounds.max.y, 0.01f);
                UnityEngine.Object.DestroyImmediate(foot);
            }
        }

        [Test]
        public void AMappedTreeAtTheKerbStandsBehindIt()
        {
            // a single tree of OpenStreetMap 0.6 m behind the kerb (its trunk is 1 m thick), and one in a garden
            var mapped = Node(41, -20, 4.6, Tag("natural", "tree") + Tag("leaf_cycle", "deciduous")) + Node(42, 30, 40, Tag("natural", "tree") + Tag("leaf_cycle", "deciduous"));
            var gen = Build(StreetXml().Replace("<way id=\"10\">", mapped + "<way id=\"10\">"), false);
            var trees = TreeObjects(gen).ToList();
            Assert.AreEqual(2, trees.Count);
            var kerb = trees.Single(t => t.position.z < 20f);
            Assert.That(kerb.position.z, Is.InRange(5.3f, 6f), "0.7 m between the kerb and its trunk");
            var earth = kerb.Find("Ground");
            if (earth != null) Assert.Greater(kerb.position.z - earth.lossyScale.x / 2f, 4f, "its earth not over the kerb");
            Assert.AreEqual(40f, trees.Single(t => t.position.z > 20f).position.z, 0.1f, "the other stays as mapped");
        }

        [Test]
        public void OneWideCrownIsNotAWoodOfTrunks()
        {
            // the canopy map's points in a garden: a crown of 20 m seen as a point every 5 m; and low trees 5 m apart
            string tall = "", low = "";
            for (int x = 0; x < 4; x++) for (int z = 0; z < 4; z++) { tall += Crown(25 + x * 5, 40 + z * 5, 19 + x * 0.1); low += Crown(-80 + x * 5, 40 + z * 5, 7); }
            var gen = Build(StreetXml(), false, tall + low);
            var trees = Trees(gen);
            var high = trees.Where(t => t.x > 0).ToList();
            Assert.That(high.Count, Is.InRange(2, 8), "of 16 points of tall crowns");
            for (int i = 0; i < high.Count; i++) for (int k = i + 1; k < high.Count; k++) Assert.Greater(Vector3.Distance(high[i], high[k]), 6.5f);
            Assert.AreEqual(16, trees.Count(t => t.x < 0), "small trees stand as close as the map has them");
        }

        [Test]
        public void LeavesHaveTheColourOfTheirKind()
        {
            Color Leaves(object gen)
            {
                var mats = TreeObjects(gen).SelectMany(t => t.GetComponentsInChildren<MeshRenderer>()).SelectMany(r => r.sharedMaterials).Where(m => m != null && m.name.Contains("leaves")).Distinct().ToList();
                Assert.Greater(mats.Count, 1, "not every tree the same shade");
                return mats.Aggregate(Color.clear, (sum, m) => sum + m.GetColor("_BaseColor") / mats.Count);
            }
            var europe = Leaves(Build(StreetXml(), true)); BuiltMap.Free(ref _root);
            var tropics = Leaves(Build(StreetXml(), true, country: "Kenya"));
            Assert.Less(tropics.g, europe.g * 0.95f, "evergreens are darker");
            foreach (var c in new[] { europe, tropics }) Assert.Greater(c.b, c.g * 1.1f, "less saturated than the models' yellow-green");
        }
        static IEnumerable<Transform> TreeObjects(object gen) => ((IEnumerable)gen.GetType().GetField("TreeTransforms").GetValue(gen)).Cast<Transform>().Where(t => t != null);

        [Test]
        public void GrassKeepsItsGapsFurtherOff()
        {
            // thin blades, each column its own alpha and height (even stripes would average to one alpha, which no
            // cut-off can split)
            var rng = new System.Random(5);
            var blades = Enumerable.Range(0, 64).Select(_ => (alpha: rng.Next(3) == 0 ? rng.Next(110, 256) : 0, height: rng.Next(10, 64))).ToArray();
            var tex = new Texture2D(64, 64, TextureFormat.RGBA32, true);
            tex.SetPixels32(Enumerable.Range(0, 64 * 64).Select(i => new Color32(80, 90, 50, (byte)(i / 64 < blades[i % 64].height ? blades[i % 64].alpha : 0))).ToArray());
            tex.Apply(true);
            float Share(int level) => tex.GetPixels32(level).Count(c => c.a > 0.4f * 255f) / (float)tex.GetPixels32(level).Length;
            float full = Share(0);
            TypeNamed("OsmMapGenerator").GetMethod("KeepCoverage").Invoke(null, new object[] { tex, 0.4f });
            for (int level = 1; level < 4; level++) Assert.AreEqual(full, Share(level), 0.1f, $"mip level {level}");
            UnityEngine.Object.DestroyImmediate(tex);
        }

        [Test]
        public void TreesFitTheClimate()
        {
            var kind = TypeNamed("OsmMapGenerator").GetMethod("ClimateTree");
            Dictionary<string, int> Mix(string country, double lat) => Enumerable.Range(0, 100).Select(i => (string)kind.Invoke(null, new object[] { country, lat, i / 100f })).GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count());
            var saigon = Mix("Vietnam", 10.8);
            Assert.That(saigon["palm"], Is.InRange(10, 30)); Assert.IsFalse(saigon.ContainsKey("deciduous"));
            Assert.AreEqual(100, Mix("United Kingdom", 51.5)["deciduous"]);
            Assert.IsFalse(Mix("Peru", -13.5).ContainsKey("palm"), "Cusco lies at 3,400 m");
        }

        [Test]
        public void TheLighterTreesAreLightAndAsBig()
        {
            var gen = Build(StreetXml(), true);
            var lods = _root.GetComponentsInChildren<LODGroup>().Where(l => l.lodCount == 3).ToList();
            Assert.Greater(lods.Count, 0);
            long Triangles(LOD l) => l.renderers.Sum(r => { var m = r.GetComponent<MeshFilter>().sharedMesh; return Enumerable.Range(0, m.subMeshCount).Sum(i => (long)m.GetIndexCount(i) / 3); });
            foreach (var g in lods.Take(8))
            {
                var l = g.GetLODs();
                Assert.Less(Triangles(l[1]), Triangles(l[0]) * 0.5f);
                Assert.Less(Triangles(l[2]), Triangles(l[0]) * 0.15f);
                Assert.AreEqual(l[0].renderers.Max(r => r.bounds.max.y), l[2].renderers.Max(r => r.bounds.max.y), g.size * 0.15f);
            }
        }
    }
}
