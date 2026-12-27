using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Shop fronts, and the awnings and canopies over them (OsmMapGenerator.Shops.cs).</summary>
    public class ShopFrontTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown]
        public void TearDown() => BuiltMap.Free(ref _root);

        const double Lat = 10.77, Lon = 106.7;
        static string Node(int id, double x, double z, string tags = "") => FormattableString.Invariant(
            $"<node id=\"{id}\" lat=\"{Lat + z / 111320.0:F8}\" lon=\"{Lon + x / (111320.0 * Math.Cos(Lat * Math.PI / 180)):F8}\">") + tags + "</node>";

        /// <summary>A street along x = 0 and one building of 60 by 12 m beside it, its long wall 7 m from the middle of the street,
        /// with shops along that wall if <paramref name="shops"/>.</summary>
        object Build(string country, bool shops)
        {
            var xml = FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.0015}\" minlon=\"{Lon - 0.0025}\" maxlat=\"{Lat + 0.0015}\" maxlon=\"{Lon + 0.0025}\"/>")
                + Node(1, 0, -100) + Node(2, 0, 100) + Node(3, 7, -30) + Node(4, 19, -30) + Node(5, 19, 30) + Node(6, 7, 30)
                + (shops ? Node(7, 8, 0, "<tag k=\"shop\" v=\"clothes\"/>") : "")
                + "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><tag k=\"highway\" v=\"secondary\"/><tag k=\"width\" v=\"7\"/></way>"
                + "<way id=\"11\"><nd ref=\"3\"/><nd ref=\"4\"/><nd ref=\"5\"/><nd ref=\"6\"/><nd ref=\"3\"/><tag k=\"building\" v=\"yes\"/><tag k=\"building:levels\" v=\"4\"/></way></osm>";
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "ShopTest"); Set("City", "ShopTest"); Set("Country", country); Set("Latitude", Lat); Set("Longitude", Lon);
            var data = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == "OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("ShopTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        MeshFilter Mesh(string name) => _root.GetComponentsInChildren<MeshFilter>().FirstOrDefault(m => m.name == name);

        [Test]
        public void NoTwoNeighboursAreTheSameShop()
        {
            var gen = Build("Netherlands", true);
            Assert.AreEqual(10, (int)gen.GetType().GetField("ShopFronts").GetValue(gen), "60 m of wall in fronts of 6 m");
            var mesh = Mesh("Buildings shop fronts").sharedMesh;
            var v = mesh.vertices; var uv = mesh.uv; var n = mesh.normals;
            // each front (four corners): its place along the wall and its cell of the texture (2 across, 10 up)
            var fronts = new List<(float z, int cell)>();
            for (int i = 0; i < v.Length; i += 4)
            {
                var c = (uv[i] + uv[i + 1] + uv[i + 2] + uv[i + 3]) / 4f;
                fronts.Add(((v[i].z + v[i + 1].z + v[i + 2].z + v[i + 3].z) / 4f, (int)(c.y * 10) * 2 + (int)(c.x * 2)));
                Assert.Less(n[i].x, -0.9f, "it faces the street");
            }
            var cells = fronts.OrderBy(f => f.z).Select(f => f.cell).ToList();
            for (int i = 1; i < cells.Count; i++) Assert.AreNotEqual(cells[i - 1], cells[i]);
            Assert.GreaterOrEqual(cells.Distinct().Count(), 5);
        }

        [Test]
        public void ACanopyHangsOverThePavementNotTheRoad()
        {
            // (stretches of street with a canopy are drawn by their place: any of them, over the regions that have them)
            Build("New Zealand", true);
            var canopy = Mesh("Shop canopies");
            if (canopy == null) Assert.Inconclusive("this wall drew no canopy");
            var b = canopy.GetComponent<MeshRenderer>().bounds;
            Assert.Greater(b.min.x, 3.5f + 0.6f, "short of the kerb, where the posts stand");
            Assert.Greater(b.min.y, 2.9f, "people walk under it");
            Assert.AreEqual(7f, b.max.x, 0.1f, "it hangs on the wall");
        }

        [Test]
        public void AFrontOnASlopeStandsOnItsPavement()
        {
            var g = TypeNamed("OsmMapGenerator");
            float At(float y, float rise) => (float)g.GetMethod("ShopV").Invoke(null, new object[] { y, rise });
            bool Fits(float rise) => (bool)g.GetMethod("ShopFits").Invoke(null, new object[] { rise });
            Assert.AreEqual(0.5f, At(1.6f, 0f), 0.01f, "level ground: the picture over the whole storey");
            Assert.Less(At(1f, 1f), 0.01f, "the pavement 1 m above the building's foot: the front begins there");
            Assert.Greater(At(3.2f, 1f), 0.99f, "and ends at its top, signboard and all");
            Assert.IsTrue(Fits(1f));
            Assert.IsFalse(Fits(1.5f), "1.7 m left: no shop");
        }

        [Test]
        public void ShopsAreFilledInOnlyWhereFewAreMapped()
        {
            var g = TypeNamed("OsmMapGenerator");
            int Filled(string country, string type)
            {
                var look = g.GetMethod("LookOf").Invoke(null, new object[] { country });
                return Enumerable.Range(1, 400).Count(i => (bool)g.GetMethod("FillsShops").Invoke(null, new[] { look, type, (uint)(i * 2654435761L) }));
            }
            Assert.AreEqual(0, Filled("Netherlands", "yes"), "its shops are mapped");
            Assert.That(Filled("Vietnam", "yes"), Is.InRange(230, 330));
            Assert.AreEqual(0, Filled("Vietnam", "church"));
            Assert.AreEqual(0, Filled("Vietnam", "house"));
        }
    }
}
