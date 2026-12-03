using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Pitched roofs on OpenStreetMap's buildings (OsmMapGenerator.Roofs.cs).</summary>
    public class RoofShapeTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown] public void TearDown() { if (_root != null) UnityEngine.Object.DestroyImmediate(_root); }

        // a building 0.00009° of latitude deep (10 m) and 0.00018° of longitude long (15.3 m) in Boulder
        static string HouseXml(string tags, double dLat = 0.00009, double dLon = 0.00018) =>
            "<osm><bounds minlat=\"40.0145\" minlon=\"-105.2715\" maxlat=\"40.0165\" maxlon=\"-105.2685\"/>" +
            $"<node id=\"1\" lat=\"40.0155\" lon=\"-105.270\"/><node id=\"2\" lat=\"40.0155\" lon=\"{-105.270 + dLon}\"/>" +
            $"<node id=\"3\" lat=\"{40.0155 + dLat}\" lon=\"{-105.270 + dLon}\"/><node id=\"4\" lat=\"{40.0155 + dLat}\" lon=\"-105.270\"/>" +
            $"<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><nd ref=\"3\"/><nd ref=\"4\"/><nd ref=\"1\"/>{tags}</way></osm>";

        object Build(string xml)
        {
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "RoofTest"); Set("City", "RoofTest"); Set("Country", "United States"); Set("Latitude", 40.0155); Set("Longitude", -105.27);
            var dataType = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == "OsmData");
            var data = dataType.GetMethod("Parse").Invoke(null, new object[] { xml });
            var assets = TypeNamed("MapAssets").GetProperty("Instance").GetValue(null);
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, assets);
            _root = new GameObject("RoofTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        static int Field(object o, string name) => (int)o.GetType().GetField(name).GetValue(o);

        Bounds TileRoofs()
        {
            var parts = _root.GetComponentsInChildren<MeshFilter>().Where(f => f.name.StartsWith("Roofs Roof tiles") && f.sharedMesh != null && f.sharedMesh.vertexCount > 0).ToList();
            Assert.IsNotEmpty(parts, "a tiled roof");
            var b = parts[0].GetComponent<MeshRenderer>().bounds;
            foreach (var p in parts.Skip(1)) b.Encapsulate(p.GetComponent<MeshRenderer>().bounds);
            return b;
        }

        [Test]
        public void HouseGetsAGabledRoofOnTopOfItsWalls()
        {
            var gen = Build(HouseXml("<tag k=\"building\" v=\"house\"/><tag k=\"building:levels\" v=\"2\"/>"));
            Assert.AreEqual(1, Field(gen, "PitchedRoofs"));
            Assert.AreEqual(0, Field(gen, "PitchedRoofsTagged"));
            var b = TileRoofs();
            // two floors: walls 7 m (3 m a floor and 1 m), the ridge 40° over half the depth (5 m): 4.2 m higher
            Assert.AreEqual(7f, b.min.y, 0.3f, "the eaves on the walls");
            Assert.AreEqual(7f + 5f * Mathf.Tan(40f * Mathf.Deg2Rad), b.max.y, 0.4f, "the ridge");
            // the ridge runs along the longer sides (east-west): the roof spans the footprint
            Assert.Greater(b.size.x, 14f);
        }

        [Test]
        public void MappedHeightIsTheRidgesAndHippedRoofsHaveNoGables()
        {
            var gen = Build(HouseXml("<tag k=\"building\" v=\"yes\"/><tag k=\"height\" v=\"9\"/><tag k=\"roof:shape\" v=\"hipped\"/><tag k=\"roof:height\" v=\"3\"/>"));
            Assert.AreEqual(1, Field(gen, "PitchedRoofsTagged"));
            var b = TileRoofs();
            Assert.AreEqual(6f, b.min.y, 0.3f, "the eaves 3 m under the mapped height");
            Assert.AreEqual(9f, b.max.y, 0.3f);
        }

        [Test]
        public void BlocksAndWideBuildingsKeepFlatRoofs()
        {
            var gen = Build(HouseXml("<tag k=\"building\" v=\"apartments\"/><tag k=\"building:levels\" v=\"5\"/>"));
            Assert.AreEqual(0, Field(gen, "PitchedRoofs"));
            UnityEngine.Object.DestroyImmediate(_root);
            gen = Build(HouseXml("<tag k=\"building\" v=\"house\"/>", 0.0003, 0.0004));   // (33 m deep)
            Assert.AreEqual(0, Field(gen, "PitchedRoofs"), "a 'house' 33 m deep is no house");
        }
    }
}
