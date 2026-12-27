using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Bare earth beside the streets of countries where most have no kerbed pavements, but pavements in a
    /// business district (OsmMapGenerator.SidewalkOf, by reflection): an unclassified street 200 m long in Kenya.</summary>
    public class VergeTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown] public void TearDown() { BuiltMap.Free(ref _root); }

        const double Lat = -1.287, Lon = 36.819, KyM = 110600.0;
        static readonly double KxM = 111320.0 * Math.Cos(Lat * Math.PI / 180.0);
        static string Node(int id, double x, double z) => FormattableString.Invariant($"<node id=\"{id}\" lat=\"{Lat + z / KyM:F7}\" lon=\"{Lon + x / KxM:F7}\"/>");
        static string Tag(string k, string v) => $"<tag k=\"{k}\" v=\"{v}\"/>";

        // the area: a square of 300 m around the street, or one 300 m north of it
        static string Area(string landuse, double z0) =>
            Node(11, -150, z0) + Node(12, 150, z0) + Node(13, 150, z0 + 300) + Node(14, -150, z0 + 300) +
            "<way id=\"20\"><nd ref=\"11\"/><nd ref=\"12\"/><nd ref=\"13\"/><nd ref=\"14\"/><nd ref=\"11\"/>" + Tag("landuse", landuse) + "</way>";

        object Build(string country, string area)
        {
            string xml = FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.004}\" minlon=\"{Lon - 0.004}\" maxlat=\"{Lat + 0.004}\" maxlon=\"{Lon + 0.004}\"/>") +
                Node(1, -100, 0) + Node(2, 100, 0) + area.Substring(0, area.IndexOf("<way", StringComparison.Ordinal) < 0 ? 0 : area.IndexOf("<way", StringComparison.Ordinal)) +
                "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/>" + Tag("highway", "unclassified") + "</way>" +
                (area.Length > 0 ? area.Substring(area.IndexOf("<way", StringComparison.Ordinal)) : "") + "</osm>";
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "VergeTest"); Set("City", "VergeTest"); Set("Country", country); Set("Latitude", Lat); Set("Longitude", Lon); Set("LeftHandTraffic", true);
            var data = TypeNamed("CoupledSim.Maps.OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("VergeTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        static int Count(object gen, string field) => (int)gen.GetType().GetField(field).GetValue(gen);
        int Vertices(string mesh) => _root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name == mesh).Sum(f => f.sharedMesh.vertexCount);

        [Test]
        public void AStreetInKenyaHasBareEarthBesideIt()
        {
            var gen = Build("Kenya", "");
            Assert.Greater(Count(gen, "Verges"), 0);
            Assert.Greater(Vertices("Pavements dirt verges"), 0);
            Assert.AreEqual(0, Vertices("Kerbs"));
        }

        [TestCase("commercial")]
        [TestCase("retail")]
        public void InABusinessDistrictItHasKerbsAndPavements(string landuse)
        {
            var gen = Build("Kenya", Area(landuse, -150));
            Assert.AreEqual(0, Count(gen, "Verges"), "no bare earth between the asphalt and the paving before the shops");
            Assert.AreEqual(0, Vertices("Pavements dirt verges"));
            Assert.Greater(Vertices("Pavements"), 0); Assert.Greater(Vertices("Kerbs"), 0);
            Assert.AreEqual(1, Count(gen, "StreetsInBusinessDistricts"));
        }

        [Test]
        public void OtherLandAndADistrictElsewhereChangeNothing()
        {
            Assert.Greater(Count(Build("Kenya", Area("residential", -150)), "Verges"), 0);
            BuiltMap.Free(ref _root);
            Assert.Greater(Count(Build("Kenya", Area("commercial", 40)), "Verges"), 0, "the district lies north of the street");
        }
    }
}
