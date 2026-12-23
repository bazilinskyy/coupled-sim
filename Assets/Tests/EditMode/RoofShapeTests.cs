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
        [TearDown] public void TearDown() { BuiltMap.Free(ref _root); }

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
            BuiltMap.Free(ref _root);
            gen = Build(HouseXml("<tag k=\"building\" v=\"house\"/>", 0.0003, 0.0004));   // (33 m deep)
            Assert.AreEqual(0, Field(gen, "PitchedRoofs"), "a 'house' 33 m deep is no house");
        }

        [Test]
        public void AFreedMapLeavesNothingInMemory()
        {
            // (the test run built up the meshes and textures of every map until it ran out of memory)
            const string house = "<tag k=\"building\" v=\"house\"/><tag k=\"building:levels\" v=\"2\"/>";
            int Left<T>() where T : UnityEngine.Object => Resources.FindObjectsOfTypeAll<T>().Length;
            Build(HouseXml(house)); BuiltMap.Free(ref _root);   // (fills the textures shared by all maps, which stay)
            int meshes = Left<Mesh>(), textures = Left<Texture2D>(), materials = Left<Material>();
            Build(HouseXml(house));
            Assert.Greater(Left<Mesh>(), meshes, "the map has meshes of its own");
            BuiltMap.Free(ref _root);
            Assert.LessOrEqual(Left<Mesh>(), meshes, "meshes left behind");
            Assert.LessOrEqual(Left<Texture2D>(), textures, "textures left behind");
            Assert.LessOrEqual(Left<Material>(), materials, "materials left behind");
        }

        [Test]
        public void PlainLowBuildingGetsAPitchedRoof()
        {
            // building=yes, one floor, 150 m² in Boulder (way 10: one of the four in five that get one)
            var gen = Build(HouseXml("<tag k=\"building\" v=\"yes\"/><tag k=\"building:levels\" v=\"1\"/>"));
            Assert.AreEqual(1, Field(gen, "PitchedRoofs"));
            Assert.AreEqual(1, Field(gen, "PitchedRoofsPlain"));
            Assert.AreEqual(4f, TileRoofs().min.y, 0.3f, "the eaves on the walls");
        }

        static readonly Type Gen = TypeNamed("OsmMapGenerator");
        static object Call(string name, params object[] args) => Gen.GetMethod(name).Invoke(null, args);

        [Test]
        public void WhichPlainBuildingsArePitched()
        {
            int Count(string kind, float wallTop, float area, bool arid)
            {
                int n = 0;
                for (long id = 1; id <= 500; id++) if ((bool)Call("PlainPitched", kind, wallTop, area, arid, id)) n++;
                return n;
            }
            Assert.AreEqual(400f, Count("yes", 7f, 150f, false), 30f, "four in five two-floor houses");
            Assert.AreEqual(0, Count("yes", 10f, 150f, false), "three floors: flat");
            Assert.AreEqual(0, Count("yes", 7f, 600f, false), "a big footprint: flat");
            Assert.AreEqual(0, Count("yes", 7f, 150f, true), "in a desert: flat");
            Assert.AreEqual(0, Count("commercial", 7f, 150f, false), "a commercial building: flat");
        }

        [Test]
        public void MetalRoofsInTheTropics()
        {
            int Metal(double lat, double lon)
            {
                int n = 0;
                for (long id = 1; id <= 600; id++) if ((int)Call("RoofMaterial", id, null, null, lat, lon) >= 2) n++;
                return n;
            }
            Assert.Greater(Metal(19.9, 102.1), 300, "Luang Prabang: most of them");
            Assert.Greater(Metal(-1.3, 36.8), 300, "Nairobi: most of them");
            Assert.Less(Metal(-13.5, -72.0), 250, "Cusco: tiles mostly");
            Assert.AreEqual(0, Metal(40.0, -105.3), "Boulder: none");
            Assert.AreEqual(2, (int)Call("RoofMaterial", 5L, "metal", null, 52.0, 4.0), "mapped metal");
            Assert.AreEqual(1, (int)Call("RoofMaterial", 5L, null, "grey", 19.9, 102.1), "a mapped grey colour: anthracite tiles");
        }

        // a footprint in metres (x east, z north) from the same corner in Boulder
        static string FootprintXml(string tags, params (float x, float z)[] pts)
        {
            const double lat0 = 40.0155, lon0 = -105.270, perLat = 1.0 / 111320.0, perLon = 1.0 / (111320.0 * 0.76604444);
            var sb = new System.Text.StringBuilder("<osm><bounds minlat=\"40.0145\" minlon=\"-105.2715\" maxlat=\"40.0165\" maxlon=\"-105.2685\"/>");
            for (int i = 0; i < pts.Length; i++)
                sb.Append(FormattableString.Invariant($"<node id=\"{i + 1}\" lat=\"{lat0 + pts[i].z * perLat}\" lon=\"{lon0 + pts[i].x * perLon}\"/>"));
            sb.Append("<way id=\"10\">");
            for (int i = 0; i < pts.Length; i++) sb.Append($"<nd ref=\"{i + 1}\"/>");
            sb.Append($"<nd ref=\"1\"/>{tags}</way></osm>");
            return sb.ToString();
        }

        [Test]
        public void LShapedHouseGetsCrossingGabledRoofs()
        {
            // 16 m along the south, 8 m deep, and a wing 8 m wide 16 m up the west side
            var gen = Build(FootprintXml("<tag k=\"building\" v=\"house\"/><tag k=\"building:levels\" v=\"1\"/>",
                (0f, 0f), (16f, 0f), (16f, 8f), (8f, 8f), (8f, 16f), (0f, 16f)));
            Assert.AreEqual(1, Field(gen, "PitchedRoofs"), "a pitched roof on the L");
            var b = TileRoofs();
            Assert.Greater(b.size.x, 15f, "over the whole south part");
            Assert.Greater(b.size.z, 15f, "and the whole wing");
            // one floor: walls 4 m; each part 8 m deep, its ridge 40 degrees over 4 m higher
            Assert.AreEqual(4f, b.min.y, 0.3f, "the eaves on the walls");
            Assert.AreEqual(4f + 4f * Mathf.Tan(40f * Mathf.Deg2Rad), b.max.y, 0.4f, "both ridges as high");
        }

        [Test]
        public void StepTooNarrowForARoofKeepsItFlat()
        {
            // a 1.5 m step out of a 10 by 8 m house: a part too narrow for a roof of its own
            var gen = Build(FootprintXml("<tag k=\"building\" v=\"house\"/>",
                (0f, 0f), (10f, 0f), (10f, 8f), (5f, 8f), (5f, 9.5f), (0f, 9.5f)));
            Assert.AreEqual(0, Field(gen, "PitchedRoofs"));
        }
    }
}
