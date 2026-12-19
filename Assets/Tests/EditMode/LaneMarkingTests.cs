using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace CoupledSim.Tests
{
    /// <summary>Lanes per direction from OpenStreetMap's lane tags (OsmMapGenerator.LaneCounts).</summary>
    public class LaneMarkingTests
    {
        static object Way(string tags)
        {
            var xml = "<osm><node id=\"1\" lat=\"51.44\" lon=\"5.47\"/><node id=\"2\" lat=\"51.441\" lon=\"5.47\"/><way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/>" +
                      string.Concat(tags.Split(';').Where(t => t.Length > 0).Select(t => { var kv = t.Split('='); return $"<tag k=\"{kv[0]}\" v=\"{kv[1]}\"/>"; })) +
                      "<tag k=\"highway\" v=\"secondary\"/></way></osm>";
            return CoupledSim.Maps.OsmData.Parse(xml).Ways[0];
        }

        static Type Gen => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("OsmMapGenerator")).First(t => t != null);

        static (int fwd, int bwd) Lanes(string tags, float width)
        {
            var args = new object[] { Way(tags), width, 0, 0 };
            Gen.GetMethod("LaneCounts", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args);
            return ((int)args[2], (int)args[3]);
        }

        static (bool right, bool left) Sides(string method, string tags, bool lht)
        {
            var args = new object[] { Way(tags), lht, false, false };
            Gen.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args);
            return ((bool)args[2], (bool)args[3]);
        }

        [TestCase("", 7f, 1, 1)]
        [TestCase("lanes=4", 13f, 2, 2)]
        [TestCase("lanes=3;lanes:forward=2", 10f, 2, 1)]
        [TestCase("lanes=3;lanes:backward=2", 10f, 1, 2)]
        [TestCase("lanes=3;oneway=yes", 10f, 3, 0)]
        [TestCase("lanes=2;oneway=-1", 7f, 0, 2)]
        [TestCase("oneway=yes", 6.6f, 2, 0)]
        [TestCase("oneway=yes", 5.5f, 1, 0)]
        public void LanesPerDirection(string tags, float width, int fwd, int bwd)
        {
            var (f, b) = Lanes(tags, width);
            Assert.AreEqual(fwd, f, "forward");
            Assert.AreEqual(bwd, b, "backward");
        }

        // cycle and bus lanes: on the side of the kerb of a one-way road's traffic (right in right-hand traffic, left in
        // left-hand traffic, the other way round for oneway=-1), per-lane bus tags from the driver's left
        [TestCase("CycleLanes", "cycleway=lane;oneway=yes", false, true, false)]
        [TestCase("CycleLanes", "cycleway=lane;oneway=yes", true, false, true)]
        [TestCase("CycleLanes", "cycleway=lane;oneway=-1", false, false, true)]
        [TestCase("CycleLanes", "cycleway=opposite_lane;oneway=yes", false, false, true)]
        [TestCase("CycleLanes", "cycleway=lane", true, true, true)]
        [TestCase("CycleLanes", "cycleway:right=lane;oneway=yes", true, true, false)]
        [TestCase("BusLanes", "busway=lane;oneway=yes", true, false, true)]
        [TestCase("BusLanes", "lanes=4;bus:lanes:forward=designated|yes", true, false, true)]
        [TestCase("BusLanes", "lanes=4;bus:lanes:forward=yes|designated", false, true, false)]
        [TestCase("BusLanes", "lanes=4;bus:lanes:backward=yes|designated", false, false, true)]
        [TestCase("BusLanes", "lanes=4;bus:lanes:backward=designated|yes", true, true, false)]
        [TestCase("BusLanes", "lanes=4;bus:lanes=designated|yes|yes|designated", false, true, true)]
        [TestCase("BusLanes", "lanes=2;oneway=-1;bus:lanes=designated|yes", false, true, false)]
        public void LaneSides(string method, string tags, bool lht, bool right, bool left)
        {
            var (r, l) = Sides(method, tags, lht);
            Assert.AreEqual(right, r, "right");
            Assert.AreEqual(left, l, "left");
        }

        [TestCase(30.04, 31.24, true)]     // Cairo
        [TestCase(-12.05, -77.04, true)]   // Lima
        [TestCase(19.89, 102.13, false)]   // Luang Prabang
        [TestCase(-1.28, 36.82, false)]    // Nairobi
        [TestCase(-33.93, 18.86, false)]   // Stellenbosch
        public void AridPlaces(double lat, double lon, bool arid)
        {
            Assert.AreEqual(arid, Gen.GetMethod("Arid").Invoke(null, new object[] { lat, lon }));
        }

        [TestCase("parking", null, null, true)]
        [TestCase("parking", null, "underground", false)]
        [TestCase(null, "industrial", null, true)]
        [TestCase(null, "residential", null, false)]
        public void PavedAreas(string amenity, string landuse, string parking, bool paved)
        {
            Assert.AreEqual(paved, Gen.GetMethod("PavedArea").Invoke(null, new object[] { amenity, landuse, parking }));
        }

        [TestCase("residential", "Netherlands", false)]
        [TestCase("residential", "United States", false)]
        [TestCase("residential", "Japan", true)]
        [TestCase("tertiary", "Netherlands", true)]
        [TestCase("unclassified", "Laos", false)]
        [TestCase("primary", "Laos", true)]
        public void EdgeLinesWhereRoadsHaveThem(string highway, string country, bool edges)
        {
            Assert.AreEqual(edges, Gen.GetMethod("EdgeLines").Invoke(null, new object[] { highway, country }));
        }

        [TestCase("Laos", true)]
        [TestCase("Kenya", true)]
        [TestCase("South Africa", false)]
        [TestCase("Peru", false)]
        [TestCase("Netherlands", false)]
        public void StreetsWithoutKerbs(string country, bool kerbless)
        {
            Assert.AreEqual(kerbless, Gen.GetMethod("KerblessStreets").Invoke(null, new object[] { country }));
        }

        [TestCase("paving_stones", "Netherlands", "Bricks")]
        [TestCase("paving_stones", "Peru", "Cobblestones")]
        [TestCase("bricks", "Peru", "Bricks")]
        [TestCase("sett", "Belgium", "Cobblestones")]
        [TestCase(null, "Peru", "Asphalt")]
        public void RoadSurfaces(string surface, string country, string expected)
        {
            Assert.AreEqual(expected, Gen.GetMethod("Surface").Invoke(null, new object[] { surface, country }).ToString());
        }

        [TestCase("Acer palmatum", "deciduous")]
        [TestCase("Phoenix canariensis", "palm")]
        [TestCase("Cabbage palm", "palm")]
        [TestCase("Pinus nigra", "conifer")]
        [TestCase("Platanus x hispanica", "deciduous")]
        [TestCase("Lophostemon confertus", "evergreen")]
        [TestCase("Ficus microcarpa var hillii", "evergreen")]
        [TestCase("Metrosideros excelsa", "evergreen")]
        [TestCase("Quercus ilex", "evergreen")]
        [TestCase("Quercus robur", "deciduous")]
        [TestCase("Cordyline australis", "palm")]
        public void TreeKinds(string species, string kind)
        {
            Assert.AreEqual(kind, Gen.GetMethod("TreeKind").Invoke(null, new object[] { species, null, null }));
        }

        [TestCase(null, "evergreen", "evergreen")]
        [TestCase(null, null, "deciduous")]
        [TestCase("Quercus robur", "evergreen", "evergreen")]
        public void TreeKindsByLeafCycle(string species, string leafCycle, string kind)
        {
            Assert.AreEqual(kind, Gen.GetMethod("TreeKind").Invoke(null, new object[] { species, "broadleaved", leafCycle }));
        }

        [TestCase("", false)]
        [TestCase("oneway=no", false)]
        [TestCase("oneway=yes", true)]
        [TestCase("oneway=1", true)]
        [TestCase("oneway=true", true)]
        [TestCase("oneway=-1", true)]
        [TestCase("oneway=reverse", true)]
        public void IsOneWayRecognisesReverseAndNumericTags(string tags, bool expected)
        {
            bool actual = (bool)Gen.GetMethod("IsOneWay", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new[] { Way(tags) });
            Assert.AreEqual(expected, actual, tags);
        }

        [TestCase("oneway=yes&turn:lanes=left|through", ":forward", true, false, true)]
        [TestCase("oneway=yes&turn:lanes:forward=left|through", ":forward", true, false, true)]
        [TestCase("oneway=-1&turn:lanes=left|through", ":backward", true, false, true)]
        [TestCase("oneway=-1&turn:lanes:backward=left|through", ":backward", true, false, true)]
        [TestCase("oneway=yes&turn:lanes=left;through|through", ":forward", true, false, false)]
        [TestCase("oneway=yes&turn:lanes:forward=through|right", ":forward", true, true, true)]
        public void SignalTurnLaneChecksDirectionalAndFallbackTags(string tags, string dir, bool oneWay, bool lht, bool expected)
        {
            var xml = "<osm><node id=\"1\" lat=\"51.44\" lon=\"5.47\"/><node id=\"2\" lat=\"51.441\" lon=\"5.47\"/><way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/>" +
                      string.Concat(tags.Split('&').Where(t => t.Length > 0).Select(t => { var kv = t.Split('='); return $"<tag k=\"{kv[0]}\" v=\"{kv[1]}\"/>"; })) +
                      "<tag k=\"highway\" v=\"secondary\"/></way></osm>";
            var way = CoupledSim.Maps.OsmData.Parse(xml).Ways[0];
            bool actual = (bool)Gen.GetMethod("HasTurnLane", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { way, dir, oneWay, lht });
            Assert.AreEqual(expected, actual, tags);
        }

        [TestCase("United States", true, true)]
        [TestCase("Canada", true, true)]
        [TestCase("Brazil", true, true)]
        [TestCase("Norway", true, false)]
        [TestCase("Netherlands", false, false)]
        [TestCase("United Kingdom", false, false)]
        [TestCase(null, false, false)]
        public void YellowLinesByCountry(string country, bool centre, bool leftEdge)
        {
            var args = new object[] { country, false };
            Assert.AreEqual(centre, (bool)Gen.GetMethod("YellowCentreLine", BindingFlags.Public | BindingFlags.Static).Invoke(null, args), country);
            Assert.AreEqual(leftEdge, (bool)args[1], country);
        }
    }
}
