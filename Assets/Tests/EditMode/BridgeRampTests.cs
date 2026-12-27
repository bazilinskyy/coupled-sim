using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The ramps onto raised bridges lift the road or path that goes on from the bridge, and no other street
    /// (ramps straight on from footbridges lifted streets by 5-8 m in Sao Paulo and Auckland, and cars fell off the map
    /// at the steps); and vehicles are put on the surface of their own lane, not on a deck over it.</summary>
    public class BridgeRampTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root; string _terrain;
        [TearDown]
        public void TearDown()
        {
            BuiltMap.Free(ref _root);
            if (_terrain != null) foreach (var f in new[] { _terrain, _terrain + ".signs.csv", _terrain + ".lamps.csv" }) if (File.Exists(f)) File.Delete(f);
        }

        const double Lat = 51.44, Lon = 5.47;
        static string Node(int id, double x, double z) => FormattableString.Invariant(
            $"<node id=\"{id}\" lat=\"{Lat + z / 111320.0:F8}\" lon=\"{Lon + x / (111320.0 * Math.Cos(Lat * Math.PI / 180)):F8}\"/>");
        static string Way(int id, int[] nodes, params string[] tags) =>
            $"<way id=\"{id}\">" + string.Concat(nodes.Select(n => $"<nd ref=\"{n}\"/>")) +
            string.Concat(tags.Select(t => t.Split('=')).Select(t => $"<tag k=\"{t[0]}\" v=\"{t[1]}\"/>")) + "</way>";
        static string Osm(string inner) => FormattableString.Invariant(
            $"<osm><bounds minlat=\"{Lat - 0.0015}\" minlon=\"{Lon - 0.0025}\" maxlat=\"{Lat + 0.0015}\" maxlon=\"{Lon + 0.0025}\"/>") + inner + "</osm>";

        /// <summary>The map on flat ground (or the given one: the height at x, z); returns the height a point of a layer is lifted by.</summary>
        object _built, _gen;
        Func<float, float, int, float> Build(string xml, Func<float, float, float> ground = null, string signs = null, string lamps = null)
        {
            _terrain = Path.Combine(Path.GetTempPath(), $"ramp-test-{Guid.NewGuid():N}.height.bin.gz");
            int n = ground == null ? 41 : 201; float step = 400f / (n - 1);
            using (var w = new BinaryWriter(new GZipStream(File.Create(_terrain), System.IO.Compression.CompressionLevel.Fastest)))
            {
                w.Write("HGT1".ToCharArray()); w.Write(Lat); w.Write(Lon);
                w.Write(-200f); w.Write(-200f); w.Write(step); w.Write(n); w.Write(n); w.Write(0);
                for (int i = 0; i < n * n; i++) w.Write(ground == null ? 0f : ground(-200f + i % n * step, -200f + i / n * step));
            }
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "RampTest"); Set("City", "RampTest"); Set("Country", "Netherlands"); Set("Latitude", Lat); Set("Longitude", Lon); Set("TerrainFile", _terrain);
            // (registers of signs and lamps, as a city's: beside the terrain's file, deleted with it)
            if (signs != null || lamps != null) Set("DataPrefix", _terrain);
            if (signs != null) File.WriteAllText(_terrain + ".signs.csv", "# test\nlat,lon,bearing,code,text\n" + signs);
            if (lamps != null) File.WriteAllText(_terrain + ".lamps.csv", "# test\nlat,lon,height\n" + lamps);
            var data = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == "OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, TypeNamed("MapAssets").GetProperty("Instance").GetValue(null));
            _root = new GameObject("RampTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            var terrain = gen.GetType().GetProperty("Terrain").GetValue(gen);
            Assert.IsNotNull(terrain, "the test's terrain");
            _built = terrain; _gen = gen;
            var lift = terrain.GetType().GetMethod("Lift", new[] { typeof(float), typeof(float), typeof(int) });
            return (x, z, layer) => (float)lift.Invoke(terrain, new object[] { x, z, layer });
        }

        [Test]
        public void AFootbridgeThatEndsUpThereStaysUp()
        {
            // as Shibuya's pedestrian decks in Tokyo: one over a street from building to building, a link from its middle to
            // another building, and a third deck from that link's end over a second street, none joined to a way on the ground
            // (their free ends came down to the ground: slabs across the street)
            var lift = Build(Osm(
                Node(1, -80, 0) + Node(2, 80, 0) + Node(3, 0, -20) + Node(4, 0, 14) + Node(5, 0, 24) + Node(6, 14, 14) +
                Node(7, 60, -60) + Node(8, 60, 60) + Node(9, 74, 14) +
                Way(10, new[] { 1, 2 }, "highway=primary") + Way(11, new[] { 7, 8 }, "highway=residential") +
                Way(12, new[] { 6, 4 }, "highway=footway", "bridge=yes", "layer=1", "level=2") +
                Way(13, new[] { 3, 4, 5 }, "highway=footway", "bridge=yes", "layer=1", "level=2") +
                Way(14, new[] { 9, 6 }, "highway=footway", "bridge=yes", "layer=1", "level=2")));
            foreach (var (x, z) in new[] { (0f, -19f), (0f, 0f), (0f, 23f), (13f, 14f), (35f, 14f), (60f, 14f), (73f, 14f) })
                Assert.Greater(lift(x, z, 1), 3.9f, $"the deck's height over the ground at {x:F0}, {z:F0}");
            Assert.That(lift(13f, 14f, 1), Is.EqualTo(lift(0f, 14f, 1)).Within(0.3f), "the link lies at its deck's height");
        }

        [Test]
        public void NoLampStandsUnderADeckLowerThanItself()
        {
            // a street along x with a lamp every 25 m (at x = -74, -49, -24, 1, 26, 51, 76) and a pedestrian deck 24 m wide
            // across it at x = 0, as at Shibuya station: the lamp at x = 1 went up through the deck
            Build(Osm(Node(1, -80, 0) + Node(2, 80, 0) + Node(3, 0, -30) + Node(4, 0, 30) +
                Way(10, new[] { 1, 2 }, "highway=primary") +
                Way(13, new[] { 3, 4 }, "highway=footway", "bridge=yes", "layer=1", "level=2", "width=24")));
            int Field(string f) => (int)_gen.GetType().GetField(f).GetValue(_gen);
            Assert.GreaterOrEqual(Field("LampsUnderDecks"), 1);
            var lamps = ((IEnumerable<Transform>)_gen.GetType().GetField("LampTransforms").GetValue(_gen)).Select(t => t.position).ToList();
            Assert.IsFalse(lamps.Any(p => Mathf.Abs(p.x) < 12f), "none under the deck");
            if (lamps.Count > 0) Assert.GreaterOrEqual(lamps.Count, 5, "the street's other lamps stand");
        }

        [Test]
        public void ALampAtABridgeOnTheGroundsLevelStays()
        {
            // the same deck without a level: a plank on the ground (a footbridge over a canal), no lamp is left out for it
            Build(Osm(Node(1, -80, 0) + Node(2, 80, 0) + Node(3, 0, 6) + Node(4, 0, 30) +
                Way(10, new[] { 1, 2 }, "highway=primary") +
                Way(13, new[] { 3, 4 }, "highway=footway", "bridge=yes", "layer=1", "width=24")));
            Assert.AreEqual(0, (int)_gen.GetType().GetField("LampsUnderDecks").GetValue(_gen));
        }

        [Test]
        public void APlankWhoseFarEndIsNotMappedLiesOnTheGround()
        {
            // a footbridge over a canal to a garden, and a doorstep: no level, no road under them
            var lift = Build(Osm(
                Node(1, -80, 0) + Node(2, 80, 0) + Node(3, 0, 20) + Node(4, 0, 35) + Node(5, 40, 5) + Node(6, 40, 6.5) + Node(7, 40, 2) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 3, 4 }, "highway=footway", "bridge=yes", "layer=1") +
                Way(12, new[] { 5, 6 }, "highway=footway", "bridge=yes", "layer=1") + Way(13, new[] { 7, 5 }, "highway=footway")));
            Assert.Less(lift(0f, 34f, 1), 0.5f, "the plank"); Assert.Less(lift(40f, 6.4f, 1), 0.5f, "the doorstep");
        }

        [Test]
        public void AFootbridgeJoinedToAPathComesDownToIt()
        {
            // one end on a path on the ground, the other at an upper floor (a way on level 1)
            var lift = Build(Osm(
                Node(1, -80, 0) + Node(2, 80, 0) + Node(3, 0, -60) + Node(4, 0, 20) + Node(5, 0, -90) + Node(6, 20, 20) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 3, 4 }, "highway=footway", "bridge=yes", "layer=1") +
                Way(12, new[] { 5, 3 }, "highway=footway") + Way(13, new[] { 4, 6 }, "highway=footway", "level=1")));
            Assert.Less(lift(0f, -59.5f, 1), 1f, "the end on the path");
            Assert.Greater(lift(0f, 19.5f, 1), 3.9f, "the end at the upper floor");
            Assert.Less(lift(15f, 20f, 0), 0.1f, "no ramp under the upper floor's way");
        }

        [Test]
        public void AFootbridgesDeckIsPavedAcrossAndJoinedWhereItsWaysMeet()
        {
            // two ways of one pedestrian deck 6 m wide over a street, meeting at (0, 20) at an angle of 60 degrees
            var lift = Build(Osm(Node(1, -80, 0) + Node(2, 80, 0) + Node(3, 0, -30) + Node(4, 0, 20) + Node(5, 26, 35) +
                Way(10, new[] { 1, 2 }, "highway=primary") +
                Way(12, new[] { 3, 4 }, "highway=footway", "bridge=yes", "layer=1", "level=2", "width=6") +
                Way(13, new[] { 4, 5 }, "highway=footway", "bridge=yes", "layer=1", "level=2", "width=6")));
            var paving = _root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name.StartsWith("Pavements bridge L"))
                .SelectMany(f => f.sharedMesh.vertices.Select(v => f.transform.TransformPoint(v))).ToList();
            Assert.Greater(paving.Count, 0, "the deck's top is paving");
            // over the street the paving reaches 3.1 m to both sides of the deck's middle (it was a strip 1.8 m wide)
            var across = paving.Where(v => Mathf.Abs(v.z) < 6f).ToList();
            Assert.AreEqual(3.1f, across.Max(v => v.x), 0.15f); Assert.AreEqual(-3.1f, across.Min(v => v.x), 0.15f);
            Assert.Greater(lift(0f, 0f, 1), 3.9f, "up on the deck");
            Assert.AreEqual(2, (int)_gen.GetType().GetField("DeckJoints").GetValue(_gen), "each way's end at the joint");
            // on the outside of the bend (north-west of the joint) the slab's edge is round, 3.4 m from the joint
            var outside = new Vector2(-0.866f, 0.5f);
            Assert.IsTrue(paving.Any(v => { var d = new Vector2(v.x, v.z - 20f); return Mathf.Abs(d.magnitude - 3.4f) < 0.05f && Vector2.Angle(d, outside) < 12f; }),
                "no wedge open between the two ways' square ends");
        }

        [Test]
        public void AWideDeckGetsNoRoundEndWhereANarrowFootbridgeLeavesIt()
        {
            // a deck 20 m wide ends at (0, 20), where a footbridge 4 m wide of the same deck goes on to the north-east
            Build(Osm(Node(1, -80, 0) + Node(2, 80, 0) + Node(3, 0, -30) + Node(4, 0, 20) + Node(5, 26, 35) +
                Way(10, new[] { 1, 2 }, "highway=primary") +
                Way(12, new[] { 3, 4 }, "highway=footway", "bridge=yes", "layer=1", "level=2", "width=20") +
                Way(13, new[] { 4, 5 }, "highway=footway", "bridge=yes", "layer=1", "level=2", "width=4")));
            var paving = _root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name.StartsWith("Pavements bridge L"))
                .SelectMany(f => f.sharedMesh.vertices.Select(v => f.transform.TransformPoint(v))).ToList();
            Assert.AreEqual(10.1f, paving.Where(v => Mathf.Abs(v.z) < 6f).Max(v => v.x), 0.15f, "the wide deck's paving");
            // past the wide deck's end, west of the joint, there is only the round piece as wide as the footbridge (2.4 m)
            Assert.IsFalse(paving.Any(v => v.z > 22.6f && v.x < -1f), "the wide deck ends where it is mapped to end");
            Assert.IsTrue(paving.Any(v => v.z > 21.5f && v.x < -1.3f), "the joint's round piece");
        }

        [TestCase(6.2, TestName = "APostInAMedianCyclePathStandsInTheStripBesideIt")]
        [TestCase(6.0, TestName = "APostInACyclePathThatFillsTheMedianStandsAtItsEdge")]
        public void APostInAMedianCyclePath(double road)
        {
            // two one-way carriageways (8 m wide, 6-6.2 m to either side) with a 4 m cycle path between them, and a lamp near
            // the path's middle
            Build(Osm(
                Node(1, -road, -80) + Node(2, -road, 80) + Node(3, road, 80) + Node(4, road, -80) + Node(5, 0, -80) + Node(6, 0, 80) +
                Way(10, new[] { 1, 2 }, "highway=primary", "oneway=yes", "width=8", "sidewalk=no") + Way(11, new[] { 3, 4 }, "highway=primary", "oneway=yes", "width=8", "sidewalk=no") +
                Way(12, new[] { 5, 6 }, "highway=cycleway", "width=4")),
                lamps: FormattableString.Invariant($"{Lat:F8},{Lon + 0.4 / (111320.0 * Math.Cos(Lat * Math.PI / 180)):F8},8\n"));
            var lamp = _root.GetComponentsInChildren<Transform>().Single(t => t.name == "StreetLamp (register)");
            Assert.That(Mathf.Abs(lamp.position.x), Is.InRange(1.7f, 2.3f), "the lamp's distance from the path's middle (m)");
        }

        [Test]
        public void AShortFootbridgeBetweenBuildingsClearsTheStreet()
        {
            // (two in London, 9 m long, hung 1 m over their streets; their ends join nothing but the buildings, or the
            // pavement's line on the map, which is not lifted to them)
            var lift = Build(Osm(
                Node(1, 0, -100) + Node(2, 0, 100) + Node(3, -4.6, 0) + Node(4, 4.6, 0) + Node(5, 4.6, 60) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 3, 4 }, "highway=footway", "bridge=yes", "layer=1") +
                Way(12, new[] { 4, 5 }, "highway=footway")));
            Assert.GreaterOrEqual(lift(0f, 0f, 1), 3.9f, "the footbridge's height over the street (m)");
            Assert.Less(Mathf.Abs(lift(4.6f, 20f, 0)), 0.1f, "the pavement under its end stays on the ground");
        }

        [Test]
        public void NoParapetStandsInAStreetBesideTheBridge()
        {
            // a bridge along z=0 and a street beside it at the same height, its carriageway over the bridge's northern edge
            Build(Osm(
                Node(1, -100, 0) + Node(2, -40, 0) + Node(3, 40, 0) + Node(4, 100, 0) + Node(5, -100, 6) + Node(6, 100, 6) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 2, 3 }, "highway=residential", "bridge=yes", "layer=1") +
                Way(12, new[] { 3, 4 }, "highway=residential") + Way(13, new[] { 5, 6 }, "highway=residential")));
            Physics.SyncTransforms();
            bool Wall(float dir) => Physics.RaycastAll(new Vector3(0f, 0.7f, 0f), new Vector3(0f, 0f, dir), 8.5f)
                .Any(h => h.collider.name.StartsWith("Bridge decks") && Mathf.Abs(h.normal.y) < 0.3f);
            Assert.IsTrue(Wall(-1f), "the parapet on the side without a street");
            Assert.IsFalse(Wall(1f), "a parapet in the street's carriageway");
        }

        [TestCase(0, false, TestName = "AParapetRunsToTheEndOfABridge")]
        [TestCase(4, true, TestName = "AParapetStopsShortOfAJunctionJustPastTheBridge")]
        public void AParapetAtABridgesEnd(int junction, bool stops)
        {
            // a canal bridge 24 m long along z=0, a street along the quay 4 m past its eastern end (or none)
            Build(Osm(
                Node(1, -100, 0) + Node(2, -12, 0) + Node(3, 12, 0) + Node(4, 16, 0) + Node(5, 100, 0) + Node(6, 16, -80) + Node(7, 16, 80) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 2, 3 }, "highway=residential", "bridge=yes", "layer=1") +
                Way(12, new[] { 3, 4, 5 }, "highway=residential") + (junction > 0 ? Way(13, new[] { 6, 4, 7 }, "highway=residential") : "")));
            Physics.SyncTransforms();
            bool Wall(float x) => Physics.RaycastAll(new Vector3(x, 0.7f, 0f), Vector3.back, 8.5f)
                .Any(h => h.collider.name.StartsWith("Bridge decks") && Mathf.Abs(h.normal.y) < 0.3f);
            Assert.IsTrue(Wall(0f), "the parapet in the bridge's middle");
            Assert.AreEqual(!stops, Wall(11f), "a parapet a metre before the bridge's end");
        }

        [Test]
        public void ABusStopsShelterStandsAwayFromTheStreet()
        {
            // a street along x=0, a stop with a shelter to its left as mapped, and one without a shelter (a bench only) to its right
            string Stop(int id, double x, double z, string shelter) => Node(id, x, z).Replace("/>", ">") + $"<tag k=\"highway\" v=\"bus_stop\"/><tag k=\"bench\" v=\"yes\"/><tag k=\"shelter\" v=\"{shelter}\"/></node>";
            Build(Osm(Node(1, 0, -100) + Node(2, 0, 100) + Stop(3, -4, 0, "yes") + Stop(4, 4, 40, "no") + Way(10, new[] { 1, 2 }, "highway=residential")));
            var frames = _root.GetComponentsInChildren<MeshFilter>().Where(m => m.name.StartsWith("Bus shelter frames")).ToList();
            Assert.IsNotEmpty(frames, "the shelter");
            foreach (var m in frames) { Assert.Less(m.sharedMesh.bounds.max.x, -2.75f, "clear of the street, 5.5 m wide"); Assert.Greater(m.sharedMesh.bounds.min.x, -9f); }
        }

        [TestCase(false), TestCase(true)]
        public void APassageOnABuildingsHighSideClearsItsStreet(bool twoBuildings)
        {
            // a building 80 m long on ground rising 5 % along it (4 m), and a street through it near its high end: the building
            // stands on its low end's ground, and the passage's ceiling was 1 m over the street
            float Ground(float x) => Mathf.Clamp(x, -60f, 60f) * 0.05f;
            Build(Osm(
                Node(1, 30, -80) + Node(2, 30, -10) + Node(3, 30, 10) + Node(4, 30, 80) + Node(5, -40, -10) + Node(6, 40, -10) + Node(7, 40, 10) + Node(8, -40, 10) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 2, 3 }, "highway=residential", "tunnel=building_passage") + Way(12, new[] { 3, 4 }, "highway=residential") +
                (twoBuildings   // (a small one on the high side beside it, over the passage's second half: it stands higher)
                    ? Node(9, -40, 0) + Node(11, 40, 0) + Node(12, 20, 0) + Node(13, 20, 10) +
                      Way(13, new[] { 5, 6, 11, 9, 5 }, "building=yes", "building:levels=6") + Way(14, new[] { 12, 11, 7, 13, 12 }, "building=yes", "building:levels=6")
                    : Way(13, new[] { 5, 6, 7, 8, 5 }, "building=yes", "building:levels=6"))), (x, z) => Ground(x));
            Physics.SyncTransforms();
            Assert.IsTrue(_root.GetComponentsInChildren<MeshFilter>().Any(m => m.name.StartsWith("Building passage ceilings")), "the passage");
            foreach (float z in new[] { -9.8f, -5f, 0f, 5f, 9.8f })
                Assert.IsFalse(Physics.Raycast(new Vector3(30f, Ground(30f) + 0.5f, z), Vector3.up, out var h, 3.6f), $"{(h.collider != null ? h.collider.name : "")} {h.distance + 0.5f:F1} m over the street at z={z}");
        }

        [Test]
        public void WhatIsOnAnotherFloorIsNotOnTheStreet()
        {
            var parse = AppDomain.CurrentDomain.GetAssemblies().SelectMany(x => x.GetTypes()).First(t => t.Name == "OsmData").GetMethod("Parse");
            var data = parse.Invoke(null, new object[] { Osm(Node(1, 0, 0) + Node(2, 0, 50) +
                Way(10, new[] { 1, 2 }, "highway=service", "level=5", "tunnel=building_passage") + Way(11, new[] { 1, 2 }, "highway=service", "level=0;1") +
                Way(12, new[] { 1, 2 }, "highway=service") + Way(13, new[] { 1, 2 }, "highway=footway", "level=2", "bridge=yes") +
                Way(14, new[] { 1, 2 }, "barrier=fence", "layer=-1") + Way(15, new[] { 1, 2 }, "barrier=wall", "level=-2;-1") + Way(16, new[] { 1, 2 }, "barrier=wall") +
                // an underground car park's lanes mapped with a level and no layer, and its ramp up to the street
                Way(17, new[] { 1, 2 }, "highway=service", "service=parking_aisle", "level=-1") + Way(18, new[] { 1, 2 }, "highway=service", "level=-2;-1") +
                Way(19, new[] { 1, 2 }, "highway=service", "level=-1;0")) });
            var ways = (System.Collections.IEnumerable)(data.GetType().GetField("Ways")?.GetValue(data) ?? data.GetType().GetProperty("Ways").GetValue(data));
            var ids = ways.Cast<object>().Select(w => (long)(w.GetType().GetField("Id")?.GetValue(w) ?? w.GetType().GetProperty("Id").GetValue(w))).ToList();
            CollectionAssert.AreEquivalent(new long[] { 11, 12, 13, 16, 19 }, ids);
        }

        [Test]
        public void AFootbridgesRampDoesNotLiftTheNextStreet()
        {
            // a footbridge over a main street at x=0; its path goes on east and crosses another street at x=40
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, 40, -120) + Node(4, 40, 0) + Node(5, 40, 120) +
                Node(6, -60, 0) + Node(7, -15, 0) + Node(8, 15, 0) + Node(9, 70, 0) +
                Way(10, new[] { 1, 2 }, "highway=secondary") + Way(11, new[] { 3, 4, 5 }, "highway=residential") +
                Way(12, new[] { 6, 7 }, "highway=footway") + Way(13, new[] { 7, 8 }, "highway=footway", "bridge=yes", "layer=1") + Way(14, new[] { 8, 4, 9 }, "highway=footway")));
            Assert.GreaterOrEqual(lift(0f, 0f, 1), 4.9f, "the deck clears the street under it");
            for (float z = -60f; z <= 60f; z += 1f)
            {
                Assert.AreEqual(0f, lift(0f, z, 0), 1e-3f, $"the street under the bridge, z={z}");
                foreach (float x in new[] { 37.3f, 40f, 42.7f }) Assert.AreEqual(0f, lift(x, z, 0), 1e-3f, $"the next street, at ({x},{z})");
            }
        }

        [Test]
        public void ARoadClimbsOntoItsBridgeWithoutAStep()
        {
            // a street's bridge over a main street, the street turning north 30 m beyond the bridge
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -150, 0) + Node(4, -40, 0) + Node(5, 40, 0) + Node(6, 70, 0) + Node(7, 70, 120) +
                Way(10, new[] { 1, 2 }, "highway=secondary") + Way(11, new[] { 3, 4 }, "highway=residential") +
                Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6, 7 }, "highway=residential")));
            Assert.GreaterOrEqual(lift(0f, 0f, 1), 4.9f, "the deck clears the street under it");
            float before = lift(40f, 0f, 1);
            for (float d = 0f; d <= 150f; d += 1f)
            {
                float h = d <= 30f ? lift(40f + d, 0f, 0) : lift(70f, d - 30f, 0);
                Assert.Less(Mathf.Abs(h - before), 0.25f, $"{d} m beyond the bridge");
                before = h;
            }
            Assert.AreEqual(0f, before, 1e-3f, "down on the ground");
        }

        [Test]
        public void APointIsLiftedByTheNearestDeckAmongMany()
        {
            // (Lift looks only at the bridges in the point's 16 m cell: the same as looking at every one of them)
            var lift = Build(Osm(Node(1, 0, -120) + Node(2, 0, 120) + Way(10, new[] { 1, 2 }, "highway=residential")));
            var add = _built.GetType().GetMethod("AddBridge");
            var rng = new System.Random(5);
            float R(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
            var decks = new System.Collections.Generic.List<(Vector2 a, Vector2 b, float half, float ha, float hb, int layer, bool open)>();
            for (int i = 0; i < 250; i++)
            {
                var a = new Vector2(R(-150f, 150f), R(-150f, 150f)); var b = a + new Vector2(R(-40f, 40f), R(-40f, 40f));
                float width = R(2f, 14f), ha = R(1f, 9f), hb = R(1f, 9f); int layer = rng.Next(3); bool open = rng.Next(3) == 0;
                add.Invoke(_built, new object[] { new System.Collections.Generic.List<Vector2> { a, b }, width, layer, (float?)ha, (float?)hb, open, false });
                decks.Add((a, b, width / 2f + 1.5f, ha, hb, layer, open));
            }
            int onDeck = 0;
            for (int i = 0; i < 4000; i++)
            {
                var p = new Vector2(R(-190f, 190f), R(-190f, 190f)); int layer = rng.Next(3);
                float own = 0f, any = 0f, ownD = float.MaxValue, anyD = float.MaxValue, gap = 4f; float? edge = null;
                foreach (var d in decks)
                {
                    if (d.layer != 0 && d.layer != layer) continue;
                    var ab = d.b - d.a; float t = Vector2.Dot(p - d.a, ab) / ab.sqrMagnitude;
                    if (d.open && t > 1f && d.layer != layer) continue;
                    bool past = d.open && t > 1f;
                    t = Mathf.Clamp01(t); float d2 = (d.a + ab * t - p).sqrMagnitude;
                    // (just past its own deck's edge: at that deck's height)
                    if (d.layer == layer && layer > 0 && Mathf.Sqrt(d2) - d.half < gap) { gap = Mathf.Sqrt(d2) - d.half; edge = Mathf.Lerp(d.ha, d.hb, t); }
                    if (past || d2 >= d.half * d.half) continue;
                    if (d.layer == layer && layer > 0) { if (d2 < ownD) { ownD = d2; own = Mathf.Lerp(d.ha, d.hb, t); } }
                    else if (d2 < anyD) { anyD = d2; any = Mathf.Lerp(d.ha, d.hb, t); }
                }
                // (overlapping decks of the point's own layer, less than 1.5 m apart: from one's height to the other's)
                if (ownD < float.MaxValue)
                {
                    float sum = 0f, weights = 0f;
                    foreach (var d in decks.Where(d => d.layer == layer))
                    {
                        var ab = d.b - d.a; float t = Vector2.Dot(p - d.a, ab) / ab.sqrMagnitude;
                        if (d.open && t > 1f) continue;
                        t = Mathf.Clamp01(t); float dist = (d.a + ab * t - p).magnitude, h = Mathf.Lerp(d.ha, d.hb, t);
                        if (dist >= d.half || Mathf.Abs(h - own) >= 1.5f) continue;
                        float w = (1f - dist / d.half) * (1f - dist / d.half); sum += w * h; weights += w;
                    }
                    if (weights > 1e-6f) own = sum / weights;
                }
                float expected = ownD < float.MaxValue ? own : edge ?? any;
                if (expected > 0f) onDeck++;
                Assert.AreEqual(expected, lift(p.x, p.y, layer), 1e-3f, $"layer {layer} at {p}");
            }
            Assert.Greater(onDeck, 1000, "points on decks");
        }

        [Test]
        public void AStreetInACuttingHasNoHumpUnderABridge()
        {
            // a street 6 m down in a cutting, a bridge over it; the elevation model has the gap under the bridge filled
            // from the ground beside it (Boulcott Street under The Terrace in Wellington)
            // (and a hill far off: on nearly flat maps the roads are smoothed as a whole)
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) >= 12f || Mathf.Abs(z) < 5f ? 6f : 0f;
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -14, 0) + Node(5, 14, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 3, 4 }, "highway=residential") +
                Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            for (float z = -60f; z <= 60f; z += 1f) Assert.AreEqual(0f, lift(0f, z, 0), 0.05f, $"the street under the bridge, z={z}");
            for (float x = -14f; x <= 14f; x += 1f) Assert.AreEqual(6f, lift(x, 0f, 1), 0.1f, $"the deck stays at the streets it joins, x={x}");
            foreach (float x in new[] { -30f, -16f, 16f, 30f }) Assert.AreEqual(6f, lift(x, 0f, 0), 0.1f, $"the street onto it, x={x}");
        }

        [Test]
        public void AStreetOntoABridgeDoesNotSagIntoTheCutting()
        {
            // the elevation model slopes down to the cutting over the last 10 m before the bridge (Everton
            // Terrace in Wellington), and the road in the cutting runs too close to its west end for a ramp there
            float Ground(float x, float z) => z > 170f ? 30f : 6f * Mathf.Clamp01((Mathf.Abs(x) - 12f) / 12f);
            var lift = Build(Osm(
                Node(1, -10, -120) + Node(2, -10, 120) + Node(3, -120, 0) + Node(4, -14, 0) + Node(5, 14, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 3, 4 }, "highway=residential") +
                Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            float before = lift(-60f, 0f, 0);
            for (float x = -59f; x <= 60f; x += 1f)
            {
                float h = lift(x, 0f, Mathf.Abs(x) <= 14f ? 1 : 0);
                Assert.Less(Mathf.Abs(h - before), 0.3f, $"no step at x={x}"); Assert.Greater(h, 5f, $"no sag at x={x}");
                before = h;
            }
            for (float z = -40f; z <= 40f; z += 1f) Assert.AreEqual(0f, lift(-10f, z, 0), 0.05f, $"the street in the cutting stays down, z={z}");
        }

        [Test]
        public void ABridgeThatEndsOnAnotherTakesItsHeight()
        {
            // a bridge over a main street, raised to clear it, and another from its middle to the ground in the north
            var lift = Build(Osm(
                Node(1, -10, -120) + Node(2, -10, 120) + Node(3, -150, 0) + Node(4, -50, 0) + Node(5, 0, 0) + Node(6, 50, 0) + Node(7, 150, 0) + Node(8, 0, 90) + Node(9, 0, 130) +
                Way(9, new[] { 5, 8 }, "highway=residential", "bridge=yes", "layer=1") + Way(10, new[] { 1, 2 }, "highway=secondary") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 5, 6 }, "highway=residential", "bridge=yes", "layer=1") +
                Way(13, new[] { 6, 7 }, "highway=residential") + Way(14, new[] { 8, 9 }, "highway=residential")));
            Assert.Greater(lift(0f, 0f, 1), 4f, "the deck over the main street");
            float before = lift(0f, 0f, 1);
            for (float z = 1f; z <= 89f; z += 1f) { float h = lift(0f, z, 1); Assert.Less(Mathf.Abs(h - before), 0.3f, $"no step on the bridge joined to it, z={z}"); before = h; }
        }

        [Test]
        public void APavementMappedBesideABridgeLiesOnItsDeck()
        {
            // a street's bridge over a cutting, its pavement a footbridge of its own 6 m beside it, past a mound that the
            // footbridge alone would rise to (Everton Terrace in Wellington); another footbridge, on its own, keeps its height
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) < 12f ? 0f : z > 4f && z < 30f && x > 14f ? 9f : 6f;
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -14, 0) + Node(5, 14, 0) + Node(6, 120, 0) +
                Node(7, -60, 6) + Node(8, -14, 6) + Node(9, 14, 6) + Node(10, 60, 6) + Node(11, -14, 22) + Node(12, 14, 22) + Node(13, -60, 22) + Node(14, 60, 22) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 3, 4 }, "highway=residential") +
                Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential") +
                Way(14, new[] { 7, 8 }, "highway=footway") + Way(15, new[] { 8, 9 }, "highway=footway", "bridge=yes", "layer=1") + Way(16, new[] { 9, 10 }, "highway=footway") +
                Way(17, new[] { 13, 11 }, "highway=footway") + Way(18, new[] { 11, 12 }, "highway=footway", "bridge=yes", "layer=1") + Way(19, new[] { 12, 14 }, "highway=footway")), Ground);
            for (float x = -12f; x <= 12f; x += 1f)
                foreach (float z in new[] { 3f, 6f }) Assert.AreEqual(lift(x, 0f, 1), lift(x, z, 1), 0.1f, $"across the deck, at ({x},{z})");
            Assert.Greater(lift(10f, 22f, 1), lift(10f, 0f, 1) + 1f, "the footbridge on its own");
        }

        [Test]
        public void DecksOfOneLayerOverEachOtherStayApart()
        {
            // a street's bridge over a cutting and, on the same layer, the bridge of the street in the cutting under it
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) < 12f ? 0f : 6f;
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, -20) + Node(7, 0, 20) + Node(8, 0, 120) + Node(3, -120, 0) + Node(4, -14, 0) + Node(5, 14, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(15, new[] { 2, 7 }, "highway=residential", "bridge=yes", "layer=1") + Way(16, new[] { 7, 8 }, "highway=residential") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            // (the first of them in the file keeps the layer's number, the other gets 11)
            for (float d = -3f; d <= 3f; d += 1f)
            {
                Assert.AreEqual(0f, lift(d, 2f, 1), 0.1f, $"the lower deck, {d} m from its middle");
                Assert.AreEqual(6f, lift(1f, d, 11), 0.1f, $"the upper deck, {d} m from its middle");
            }
        }

        [Test]
        public void ADeckBesideTheEndOfALowerBridgeOfItsLayerKeepsItsHeight()
        {
            // a road along a cutting, on a bridge that ends 7 m before the middle of the street's bridge over the cutting
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(z) < 14f ? 0f : 8f;
            var lift = Build(Osm(
                Node(1, 0, -120) + Node(2, 0, -18) + Node(3, 0, 18) + Node(4, 0, 120) + Node(5, -120, 0) + Node(6, -40, 0) + Node(7, -7, 0) + Node(8, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 2, 3 }, "highway=residential", "bridge=yes", "layer=1") + Way(12, new[] { 3, 4 }, "highway=residential") +
                Way(13, new[] { 5, 6 }, "highway=residential") + Way(14, new[] { 6, 7 }, "highway=residential", "bridge=yes", "layer=1") + Way(15, new[] { 7, 8 }, "highway=residential")), Ground);
            for (float z = -3f; z <= 3f; z += 1f) Assert.AreEqual(8f, lift(-4f, z, 1), 0.2f, $"the street's bridge at its edge, {z} m along it");
        }

        [Test]
        public void TheGroundStaysUnderARoadLoweredBesideABridgesEnd()
        {
            // a street in a narrow cutting that the model fills in under a bridge, whose ends are 5 m from the street's middle
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) >= 5f ? 8f : Mathf.Abs(z) < 7f ? 5f : 0f;
            Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -5, 0) + Node(5, 5, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            Physics.SyncTransforms();
            int seen = 0;
            for (float z = -4f; z <= 4f; z += 0.5f)
                foreach (float x in new[] { -2.4f, -1.5f, 0f, 1.5f, 2.4f })
                    foreach (var hit in Physics.RaycastAll(new Vector3(x, 40f, z), Vector3.down, 60f))
                        if (hit.collider.name == "Ground" || hit.collider.name.StartsWith("Ground ")) { seen++; Assert.Less(hit.point.y, 0.05f, $"{hit.collider.name} in the street's lane at ({x},{z})"); }
            Assert.Greater(seen, 0, "ground under the street");
        }

        [Test]
        public void ARoadUnderABridgeStaysLevelWhereTheBridgesEndStandsOverItsEdge()
        {
            // a motorway in a narrow cutting: the slope up to the street's bridge begins within its lane
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) >= 4f ? 8f : Mathf.Abs(z) < 7f ? 5f : 0f;
            Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -4, 0) + Node(5, 4, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=motorway", "oneway=yes", "lanes=2") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            Physics.SyncTransforms();
            for (float z = -6f; z <= 6f; z += 0.5f)
                foreach (float x in new[] { -3f, -2f, 0f, 2f, 3f })
                {
                    var road = Physics.RaycastAll(new Vector3(x, 6.5f, z), Vector3.down, 60f).Where(h => h.collider.name == "Roads").ToList();
                    Assert.IsNotEmpty(road, $"the motorway at ({x},{z})");
                    Assert.AreEqual(0.02f, road.Max(h => h.point.y), 0.1f, $"the motorway at ({x},{z})");
                }
            Assert.AreEqual(8f, Physics.RaycastAll(new Vector3(-5f, 40f, 0f), Vector3.down, 60f).Where(h => h.point.y < 8.6f).Max(h => h.point.y), 0.3f, "the street up to its bridge");
        }

        [Test]
        public void ThePolesOfABridgesLightsEndInItsDeck()
        {
            // a bridge 8 m over a cutting, with traffic lights at a junction on it
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) < 40f ? 0f : 8f;
            Build(Osm(
                Node(1, -120, 0) + Node(2, -45, 0) + Node(3, 0, 0).Replace("/>", "><tag k=\"highway\" v=\"traffic_signals\"/></node>") + Node(4, 45, 0) + Node(5, 120, 0) + Node(6, 0, 45) + Node(7, 0, -45) +
                Way(11, new[] { 1, 2 }, "highway=secondary") + Way(12, new[] { 2, 3, 4 }, "highway=secondary", "bridge=yes", "layer=1") + Way(13, new[] { 4, 5 }, "highway=secondary") +
                Way(14, new[] { 7, 3, 6 }, "highway=secondary", "bridge=yes", "layer=1")), Ground);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            int lights = 0;
            foreach (var t in _root.GetComponentsInChildren<Transform>().Where(t => t.name.StartsWith("Signal ")))
            {
                lights++;
                float foot = t.position.y - 5f, low = t.GetComponentsInChildren<MeshRenderer>().Min(r => r.bounds.min.y), high = t.GetComponentsInChildren<MeshRenderer>().Max(r => r.bounds.max.y);
                string parts = string.Join(", ", t.GetComponentsInChildren<MeshRenderer>().Select(r => $"{r.name} {r.bounds.min.y - foot:F1}..{r.bounds.max.y - foot:F1}"));
                Assert.Greater(low, foot - 0.4f, $"{t.name}: {parts}");
                Assert.Less(low, foot + 0.1f, $"{t.name} down to its deck: {parts}");
                Assert.Greater(high, foot + 4.5f, $"{t.name}: {parts}");
            }
            Assert.Greater(lights, 0, "lights on the bridge");
        }

        [Test]
        public void ARoadAlongASlopeIsLevelAcross()
        {
            // two carriageways along a slope of 40 %, 14 m apart
            Build(Osm(Node(1, 0, -120) + Node(2, 0, 120) + Way(10, new[] { 1, 2 }, "highway=residential")), (x, z) => 40f + 0.4f * x);
            var t = _built.GetType(); var at = t.GetMethod("At", new[] { typeof(float), typeof(float) });
            float At(float x, float z) => (float)at.Invoke(_built, new object[] { x, z });
            var lines = new List<(List<Vector2>, float)>();
            foreach (float x in new[] { -7f, 7f }) lines.Add((new List<Vector2> { new Vector2(x, -100f), new Vector2(x, 100f) }, 7f));
            Assert.Greater((int)t.GetMethod("LevelAcrossRoads").Invoke(_built, new object[] { lines }), 0, "points moved");
            for (float z = -90f; z <= 90f; z += 7f)
                foreach (float x in new[] { -7f, 7f })
                    for (float side = -3.5f; side <= 3.5f; side += 0.5f)
                        Assert.AreEqual(40f + 0.4f * x, At(x + side, z), 0.45f, $"the road at x={x}, {side} m from its middle, z={z}");
            Assert.AreEqual(40f + 0.4f * 30f, At(30f, 0f), 0.05f, "the slope beside them");
        }

        [Test]
        public void TheRoadBeyondABridgesEndDoesNotSagWhereItsEdgeHangsOverTheCutting()
        {
            // a street's bridge over a cutting that crosses it slantwise: at the bridge's ends one edge of the street is over it
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x - 2f * z) < 7f ? 0f : 8f;
            Build(Osm(
                Node(1, -150, -75) + Node(2, 150, 75) + Node(3, -120, 0) + Node(4, -9, 0) + Node(5, 9, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            Physics.SyncTransforms();
            for (float x = -12f; x <= 12f; x += 0.5f)
                foreach (float z in new[] { -1.5f, 0f, 1.5f })
                    Assert.AreEqual(8f, Physics.RaycastAll(new Vector3(x, 40f, z), Vector3.down, 60f).Where(h => h.point.y < 8.5f).Select(h => h.point.y).DefaultIfEmpty(-99f).Max(), 0.3f, $"the street's surface at ({x},{z})");
        }

        [Test]
        public void TrafficLightsCrossingsAndSignsOfABridgeStandOnItsDeck()
        {
            // a street's bridge over a cutting, with traffic lights, a signalled crossing and a zebra on it, and traffic lights
            // on the street in the cutting right under it
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) < 16f ? 0f : 8f;
            string Tagged(int id, double x, double z, params string[] tags) => Node(id, x, z).Replace("/>", ">") +
                string.Concat(tags.Select(t => t.Split('=')).Select(t => $"<tag k=\"{t[0]}\" v=\"{t[1]}\"/>")) + "</node>";
            Build(Osm(
                Node(1, 0, -120) + Tagged(21, 0, 0, "highway=traffic_signals") + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -20, 0) + Node(5, 20, 0) + Node(6, 120, 0) +
                Tagged(22, -7, 0, "highway=traffic_signals") + Tagged(23, 3, 0, "highway=crossing", "crossing=traffic_signals") + Tagged(24, 11, 0, "highway=crossing", "crossing=zebra") +
                Way(10, new[] { 1, 21, 2 }, "highway=residential") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 22, 23, 24, 5 }, "highway=residential", "bridge=yes", "layer=1") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            var all = _root.GetComponentsInChildren<Transform>();
            void Stand(string name, float height, int count)
            {
                var found = all.Where(t => t.name == name || t.name.StartsWith(name + " ")).ToList();
                Assert.AreEqual(count, found.Count, name);
                foreach (var t in found) Assert.AreEqual(height, t.position.y, 0.3f, $"{name} at {t.position}");
            }
            Stand("Signal 22", 8f + 5f, 2); Stand("Signal 21", 5f, 2);
            Stand("Pedestrian signal 23", 8f + 2.7f, 2);
            Stand("Crossing 23", 8.1f, 2); Stand("Crossing 24", 8.1f, 2);
            Stand("Sign PedestrianCrossing", 8.1f, 2);
            float[] Heights(string mesh) => all.Where(t => t.name == mesh).SelectMany(t => t.GetComponent<MeshFilter>().sharedMesh.vertices).Select(v => v.y).ToArray();
            Assert.IsNotEmpty(Heights("Stop lines bridge L1")); Assert.IsNotEmpty(Heights("Stop lines")); Assert.IsNotEmpty(Heights("Zebra crossings bridge L1"));
            foreach (float y in Heights("Stop lines bridge L1").Concat(Heights("Zebra crossings bridge L1"))) Assert.AreEqual(8.05f, y, 0.06f, "paint on the deck");
            foreach (float y in Heights("Stop lines")) Assert.AreEqual(0.04f, y, 0.06f, "paint on the street under it");
            // (the stop lines were drawn face down: no map showed one)
            foreach (var t in all.Where(t => t.name.StartsWith("Stop lines") || t.name.StartsWith("Zebra crossings") || t.name.StartsWith("Road markings")))
                foreach (var n in t.GetComponent<MeshFilter>().sharedMesh.normals) Assert.Greater(n.y, 0.9f, $"{t.name} faces up");
        }

        [TestCase(false), TestCase(true)]
        public void LampsAndRegisterSignsOfABridgeStandOnItsDeck(bool registers)
        {
            // a street's bridge over a cutting with a street in it; with registers: a lamp and a sign on the bridge, and a sign
            // for the street under it, right under the bridge's edge
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) < 30f ? 0f : 8f;
            string At(float x, float z) => FormattableString.Invariant($"{Lat + z / 111320.0:F8},{Lon + x / (111320.0 * Math.Cos(Lat * Math.PI / 180)):F8}");
            Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -34, 0) + Node(5, 34, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 5 }, "highway=residential", "bridge=yes", "layer=1", "sidewalk=both") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground,
                registers ? At(15f, -5f) + ",90,A1,30\n" + At(4f, -4.5f) + ",0,A1,50\n" : null, registers ? At(-15f, 5f) + ",6\n" : null);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            var all = _root.GetComponentsInChildren<Transform>();
            var lamps = all.Where(t => t.name.StartsWith("StreetLamp") && Mathf.Abs(t.position.x) < 28f && Mathf.Abs(t.position.z) < 7f).ToList();
            Assert.GreaterOrEqual(lamps.Count(t => Mathf.Abs(t.position.y - 8.1f) < 0.3f), registers ? 1 : 2, "lamps on the deck: " + string.Join(" ", lamps.Select(t => t.position)));
            if (!registers) return;
            Assert.AreEqual(8.1f, all.Single(t => t.name.StartsWith("Sign SpeedLimit 30")).position.y, 0.3f, "the bridge's sign");
            Assert.AreEqual(0.1f, all.Single(t => t.name.StartsWith("Sign SpeedLimit 50")).position.y, 0.3f, "the sign of the street under it");
        }

        [Test]
        public void ALightHangsAsHighOverItsPolesFootOnASlope()
        {
            // a street across a slope of 15 %: its light's head, 4 m from the pole, took the height of the ground under the head
            Build(Osm(Node(1, 0, -120) + Node(21, 0, 0).Replace("/>", "><tag k=\"highway\" v=\"traffic_signals\"/></node>") + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, 120, 0) +
                Way(10, new[] { 1, 21, 2 }, "highway=residential") + Way(11, new[] { 3, 21, 4 }, "highway=residential")), (x, z) => x * 0.15f);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            Physics.SyncTransforms();
            var feet = (System.Collections.IDictionary)_gen.GetType().GetField("Feet").GetValue(_gen);
            int cars = 0;
            foreach (System.Collections.DictionaryEntry e in feet)
            {
                var t = (Transform)e.Key; if (!t.name.StartsWith("Signal ")) continue;
                var foot = (System.Numerics.Vector2)e.Value; cars++;
                float top = Physics.RaycastAll(new Vector3(foot.X, 90f, foot.Y), Vector3.down, 200f).Where(h => !h.transform.IsChildOf(t) && !h.collider.transform.root.name.StartsWith("Signal") && h.collider.GetComponentInParent(TypeNamed("CarTrafficLight")) == null).Max(h => h.point.y);
                Assert.AreEqual(5f, t.position.y - top, 0.2f, $"{t.name} over the ground at its pole");
            }
            Assert.AreEqual(4, cars);
        }

        [Test]
        public void ALightOnABridgeIsNotForTheRoadUnderIt()
        {
            var over = TypeNamed("TrafficCar").GetMethod("LightOverRoad");
            bool Over(float lens, float road) => (bool)over.Invoke(null, new object[] { lens, road });
            Assert.IsTrue(Over(5f, 0f)); Assert.IsTrue(Over(2.2f, 0f), "a low light at the kerb"); Assert.IsTrue(Over(7.5f, 0f), "down a slope");
            Assert.IsFalse(Over(5f + 5.2f, 0f), "on the bridge above"); Assert.IsFalse(Over(5f, 5.2f), "under this bridge");
        }

        [Test]
        public void NoConcreteShowsThroughARoadBridgeWithItsPavementsMappedBeside()
        {
            // a bending bridge that climbs, its two pavements mapped as bridges of their own beside it, one going on past its end
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) < 30f ? 0f : 8f + 0.03f * x + Mathf.Abs(x) * 0.01f;
            Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -34, 0) + Node(7, -8, 5) + Node(8, 14, 5) + Node(5, 34, 0) + Node(6, 120, 0) +
                Node(31, -39, -5) + Node(32, -8, -0.8) + Node(33, 14, -0.8) + Node(34, 37, -6) + Node(41, -34, 6) + Node(42, -9, 11) + Node(43, 15, 11) + Node(44, 34, 6) +
                Way(10, new[] { 1, 2 }, "highway=residential") + Way(11, new[] { 3, 4 }, "highway=residential") +
                Way(12, new[] { 4, 7, 8, 5 }, "highway=residential", "bridge=yes", "layer=1", "sidewalk=both") + Way(13, new[] { 5, 6 }, "highway=residential") +
                Way(14, new[] { 31, 32, 33, 34 }, "highway=footway", "bridge=yes", "layer=1") + Way(15, new[] { 41, 42, 43, 44 }, "highway=footway", "bridge=yes", "layer=1")), Ground);
            Assert.AreEqual(2, (int)_gen.GetType().GetField("FootwaysOnDecks").GetValue(_gen), "the pavements on the road's deck");
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            Physics.SyncTransforms();
            int seen = 0, concrete = 0; var mid = new[] { new Vector2(-34, 0), new Vector2(-8, 5), new Vector2(14, 5), new Vector2(34, 0) };
            for (int i = 0; i + 1 < mid.Length; i++)
                for (float u = 0.02f; u < 1f; u += 0.01f)
                    for (float off = -5f; off <= 5f; off += 0.25f)
                    {
                        var dir = (mid[i + 1] - mid[i]).normalized; var q = Vector2.Lerp(mid[i], mid[i + 1], u) + new Vector2(-dir.y, dir.x) * off;
                        var hits = Physics.RaycastAll(new Vector3(q.x, 60f, q.y), Vector3.down, 100f).OrderBy(h => h.distance).ToList(); if (hits.Count == 0) continue;
                        seen++; if (hits[0].collider.name.StartsWith("Bridge decks") && !hits[0].collider.name.Contains("asphalt")) concrete++;
                    }
            Assert.Greater(seen, 8000); Assert.Less(concrete, seen / 200, $"places of {seen} where concrete shows through the road or its pavements");
        }

        [Test]
        public void ASignOnABridgeWithoutPavementsStandsOnItsDeck()
        {
            // (it hung in the air 0.3 m past the deck's edge)
            float Ground(float x, float z) => z > 170f ? 30f : Mathf.Abs(x) < 30f ? 0f : 8f;
            string Zebra(int id, double x) => Node(id, x, 0).Replace("/>", "><tag k=\"highway\" v=\"crossing\"/><tag k=\"crossing\" v=\"zebra\"/></node>");
            Build(Osm(
                Node(1, 0, -120) + Node(2, 0, 120) + Node(3, -120, 0) + Node(4, -34, 0) + Zebra(9, 10) + Node(5, 34, 0) + Node(6, 120, 0) +
                Way(10, new[] { 1, 2 }, "highway=residential") +
                Way(11, new[] { 3, 4 }, "highway=residential") + Way(12, new[] { 4, 9, 5 }, "highway=residential", "bridge=yes", "layer=1", "sidewalk=no") + Way(13, new[] { 5, 6 }, "highway=residential")), Ground);
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            Physics.SyncTransforms();
            var signs = _root.GetComponentsInChildren<Transform>().Where(t => t.name.StartsWith("Sign PedestrianCrossing")).ToList();
            Assert.AreEqual(2, signs.Count);
            foreach (var t in signs)
                Assert.IsTrue(Physics.RaycastAll(t.position + Vector3.up * 3f, Vector3.down, 4f).Any(h => h.collider.name.StartsWith("Bridge decks") && Mathf.Abs(h.point.y - t.position.y) < 1.1f), $"deck under the sign at {t.position}");
        }

        [Test]
        public void AParkOnACurvedSlopeLiesOnTheGroundAndEndsWithIt()
        {
            // a park over a wavy hillside, reaching far beyond the map: the ground showed through it in stripes, and it went on in the air
            Build(Osm(
                Node(1, -100, -120) + Node(2, -100, 120) + Way(10, new[] { 1, 2 }, "highway=residential") +
                Node(3, -60, -60) + Node(4, 900, -60) + Node(5, 900, 70) + Node(6, -60, 70) + Way(11, new[] { 3, 4, 5, 6, 3 }, "leisure=park")),
                (x, z) => x * 0.2f + 3f * Mathf.Sin(x / 5f) * Mathf.Cos(z / 6f));
            _built.GetType().GetMethod("Apply").Invoke(_built, new object[] { _root.transform, _gen });
            Physics.SyncTransforms();
            int seen = 0, under = 0;
            for (float x = -55f; x <= 100f; x += 1.3f)
                for (float z = -55f; z <= 65f; z += 1.3f)
                {
                    var hits = Physics.RaycastAll(new Vector3(x, 90f, z), Vector3.down, 200f);
                    if (!hits.Any(h => h.collider.name == "Green areas")) continue;
                    seen++; if (hits.OrderBy(h => h.distance).First().collider.name.StartsWith("Ground")) under++;
                }
            Assert.Greater(seen, 5000); Assert.Less(under, seen / 100, $"places of {seen} where the ground shows through the park");
            float half = (float)_gen.GetType().GetField("HalfSize").GetValue(_gen) + 40f;
            foreach (var t in _root.GetComponentsInChildren<MeshFilter>().Where(t => t.name == "Green areas"))
                { var v = t.sharedMesh.vertices; Assert.Less(t.sharedMesh.triangles.Max(k => v[k].x), half + 3f, "the park beyond the ground"); }
        }

        [Test]
        public void ARampNeverLowersTheGroundAndForkedDecksMeet()
        {
            var lift = Build(Osm(Node(1, -100, -120) + Node(2, -100, 120) + Way(10, new[] { 1, 2 }, "highway=residential")), (x, z) => x > 50f ? 5f : 0f);
            var add = _built.GetType().GetMethod("AddBridge");
            void Add(Vector2 a, Vector2 b, int layer, float ha, float hb, bool ramp) =>
                add.Invoke(_built, new object[] { new System.Collections.Generic.List<Vector2> { a, b }, 6f, layer, (float?)ha, (float?)hb, ramp, ramp });
            Add(new Vector2(30f, 0f), new Vector2(60f, 0f), 0, 4f, 0f, true);
            Assert.AreEqual(5f, lift(56f, 0f, 0), 1e-3f, "ground higher than the ramp"); Assert.Greater(lift(36f, 0f, 0), 3f, "the ramp over lower ground");
            Add(new Vector2(0f, 50f), new Vector2(40f, 50f), 2, 3f, 3f, false); Add(new Vector2(0f, 55f), new Vector2(40f, 55f), 2, 4f, 4f, false);
            float before = lift(20f, 48f, 2);
            Assert.AreEqual(4f, lift(20f, 62f, 2), 0.01f, "a corner of the deck's surface just past its edge"); Assert.AreEqual(0f, lift(20f, 62f, 0), 0.01f, "the ground there");
            Assert.AreEqual(3f, before, 0.01f); Assert.AreEqual(4f, lift(20f, 57f, 2), 0.01f);
            for (float z = 48.25f; z <= 57f; z += 0.25f) { float h = lift(20f, z, 2); Assert.Less(Mathf.Abs(h - before), 0.15f, $"from one deck to the other, z={z}"); before = h; }
        }

        [Test]
        public void ACarUnderAFootbridgeIsPutOnItsLane()
        {
            _root = new GameObject("RampTest");
            void Slab(string name, float y)
            {
                var g = GameObject.CreatePrimitive(PrimitiveType.Cube); g.name = name; g.transform.SetParent(_root.transform);
                g.transform.position = new Vector3(500f, y - 0.1f, 500f); g.transform.localScale = new Vector3(20f, 0.2f, 20f);
            }
            Slab("Roads", 0f); Slab("Bridge decks bridge L1", 4.2f);
            Physics.SyncTransforms();
            var m = TypeNamed("MapTraffic").GetMethod("SurfaceAt", BindingFlags.Public | BindingFlags.Static);
            float At(float lane) { var args = new object[] { new Vector3(500f, lane, 500f), null }; Assert.IsTrue((bool)m.Invoke(null, args)); return ((Vector3)args[1]).y; }
            Assert.AreEqual(0f, At(0.1f), 0.01f, "the lane under the bridge");
            Assert.AreEqual(4.2f, At(4.1f), 0.01f, "the lane on it");
        }
    }
}
