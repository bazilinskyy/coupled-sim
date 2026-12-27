using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Vehicles parked at the kerb by rule (OsmMapGenerator.KerbParking.cs), on a one-way street 200 m long with a
    /// side street, a crossing and a bus stop.</summary>
    public class KerbParkingTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown] public void TearDown() { BuiltMap.Free(ref _root); }

        const double Lat = 51.44, Lon = 5.47, KyM = 111200.0;
        static readonly double KxM = 111320.0 * Math.Cos(Lat * Math.PI / 180.0);
        static string Node(int id, double x, double z, string tags = "") => FormattableString.Invariant($"<node id=\"{id}\" lat=\"{Lat + z / KyM:F7}\" lon=\"{Lon + x / KxM:F7}\">{tags}</node>");
        static string Tag(string k, string v) => $"<tag k=\"{k}\" v=\"{v}\"/>";

        // the street runs from x = -100 to 100 m (its traffic too), a side street north at x = 0, a crossing at 50, a bus stop at -50
        static string StreetXml(string tags) =>
            FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.002}\" minlon=\"{Lon - 0.003}\" maxlat=\"{Lat + 0.002}\" maxlon=\"{Lon + 0.003}\"/>") +
            Node(1, -100, 0) + Node(2, 0, 0) + Node(3, 50, 0, Tag("highway", "crossing")) + Node(4, 100, 0) + Node(5, 0, 90) + Node(6, -50, 0, Tag("highway", "bus_stop")) +
            "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"6\"/><nd ref=\"2\"/><nd ref=\"3\"/><nd ref=\"4\"/>" + Tag("highway", "residential") + tags + "</way>" +
            "<way id=\"11\"><nd ref=\"2\"/><nd ref=\"5\"/>" + Tag("highway", "residential") + "</way></osm>";
        static readonly string OneWay = Tag("oneway", "yes");

        object Build(string xml, string country = "Belgium", bool leftHand = false)
        {
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "ParkTest"); Set("City", "ParkTest"); Set("Country", country); Set("Latitude", Lat); Set("Longitude", Lon); Set("LeftHandTraffic", leftHand);
            var data = TypeNamed("CoupledSim.Maps.OsmData").GetMethod("Parse").Invoke(null, new object[] { xml });
            var assets = TypeNamed("MapAssets").GetProperty("Instance").GetValue(null);
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, assets);
            _root = new GameObject("ParkTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        static int Count(object gen, string field) => (int)gen.GetType().GetField(field).GetValue(gen);
        List<Transform> Parked(string name) => _root.GetComponentsInChildren<Transform>(true).Where(t => t.name == name).ToList();
        static object Road(object gen) => ((IEnumerable)gen.GetType().GetField("Roads").GetValue(gen)).Cast<object>().First(r => (bool)r.GetType().GetField("OneWay").GetValue(r));
        static bool Flag(object road, string f) => (bool)road.GetType().GetField(f).GetValue(road);

        [TestCase(false)]
        [TestCase(true)]
        public void AOneWayStreetIsParkedAtTheNearKerbAndItsPlacesAreClear(bool leftHand)
        {
            var gen = Build(StreetXml(OneWay), leftHand ? "United Kingdom" : "Belgium", leftHand);
            var cars = Parked("Parked car");
            Assert.Greater(cars.Count, 6);
            foreach (var c in cars)
            {
                var p = c.position;
                // the traffic runs along +x: its right is -z
                Assert.AreEqual(1.75f, p.z * (leftHand ? 1f : -1f), 0.4f, $"{p}: inside the kerb of a street 5.5 m wide");
                Assert.Greater(Mathf.Abs(p.x), 7f + 2.4f, $"{p}: at the junction");
                Assert.Greater(Mathf.Abs(p.x - 50f), 6f + 2.4f, $"{p}: at the crossing");
                Assert.Greater(Mathf.Abs(p.x + 50f), 15f, $"{p}: at the bus stop");
            }
            Assert.IsTrue(Flag(Road(gen), leftHand ? "ParkLeft" : "ParkRight"), "the traffic's lane runs beside the parked cars");
            Assert.IsFalse(Flag(Road(gen), leftHand ? "ParkRight" : "ParkLeft"));
        }

        [TestCase("")]
        [TestCase("<tag k=\"parking:right\" v=\"lane\"/>")]
        public void CarsStandAtTheKerbOfAPavementMappedBesideTheRoad(string tags)
        {
            // the pavement 8 m south of the road's middle: its kerb 7.1 m from there, a car's middle 1 m before that
            var walk = Node(31, -100, -8) + Node(32, 100, -8);
            Build(StreetXml(OneWay + tags).Replace("<way id=\"10\">", walk + "<way id=\"10\">").Replace("</osm>", "<way id=\"13\"><nd ref=\"31\"/><nd ref=\"32\"/>" + Tag("highway", "footway") + Tag("footway", "sidewalk") + "</way></osm>"));
            var cars = Parked("Parked car");
            Assert.Greater(cars.Count, 4);
            foreach (var c in cars) Assert.AreEqual(-6.1f, c.position.z, 0.4f, $"{c.position}: at the kerb, not out on the asphalt");
        }

        [Test]
        public void WhatOpenStreetMapSaysOfTheParkingHolds()
        {
            foreach (var tag in new[] { Tag("parking:both", "no"), Tag("parking:lane:right", "no_parking"), Tag("parking:condition:both", "no_stopping") })
            {
                var gen = Build(StreetXml(OneWay + tag));
                Assert.AreEqual(0, Count(gen, "RuleParkedCars"), tag); Assert.IsFalse(Flag(Road(gen), "ParkRight"), tag);
                BuiltMap.Free(ref _root);
            }
        }

        // parking:left=street_side: bays beside the carriageway (the traffic runs along +x, its left is +z)
        [TestCase("street_side")]
        [TestCase("on_kerb")]
        public void CarsInBaysBesideTheRoadLeaveItsLaneInTheMiddle(string where)
        {
            var gen = Build(StreetXml(OneWay + Tag("parking:left", where) + Tag("parking:right", "no")));
            var cars = Parked("Parked car");
            Assert.Greater(cars.Count, 4);
            foreach (var c in cars) Assert.AreEqual(3.85f, c.position.z, 0.4f, $"{c.position}: beside the carriageway 5.5 m wide, not on it");
            Assert.GreaterOrEqual(Count(gen, "CarsInBays"), cars.Count);
            Assert.IsFalse(Flag(Road(gen), "ParkLeft"), "the traffic keeps the whole carriageway");
            Assert.IsFalse(Flag(Road(gen), "ParkRight"));
        }

        [Test]
        public void CarsParkedOnTheRoadStillMoveItsLane()
        {
            var gen = Build(StreetXml(OneWay + Tag("parking:left", "lane") + Tag("parking:right", "no")));
            var cars = Parked("Parked car");
            Assert.Greater(cars.Count, 4);
            foreach (var c in cars) Assert.AreEqual(1.75f, c.position.z, 0.4f, $"{c.position}: on the carriageway, at its kerb");
            Assert.AreEqual(0, Count(gen, "CarsInBays"));
            Assert.IsTrue(Flag(Road(gen), "ParkLeft"));
        }

        [TestCase("lane", true, false)]
        [TestCase("half_on_kerb", true, false)]
        [TestCase("yes", true, false)]
        [TestCase("street_side", true, true)]
        [TestCase("on_kerb", true, true)]
        [TestCase("shoulder", true, true)]
        [TestCase("no", false, false)]
        [TestCase("separate", false, false)]
        [TestCase(null, false, false)]
        public void WhereAParkingTagPutsTheCars(string tag, bool parks, bool beside)
        {
            var t = TypeNamed("OsmMapGenerator");
            Assert.AreEqual(parks, (bool)t.GetMethod("ParksAlong").Invoke(null, new object[] { tag }));
            Assert.AreEqual(beside, (bool)t.GetMethod("ParksBesideRoad").Invoke(null, new object[] { tag }));
        }

        [TestCase("")]                                              // two-way, 5.5 m: no room beside two lanes
        [TestCase("<tag k=\"oneway\" v=\"yes\"/><tag k=\"cycleway:right\" v=\"lane\"/>")]
        [TestCase("<tag k=\"oneway\" v=\"yes\"/><tag k=\"lanes\" v=\"2\"/>")]   // both lanes are the traffic's
        [TestCase("<tag k=\"oneway\" v=\"yes\"/><tag k=\"bus:lanes\" v=\"yes|designated\"/><tag k=\"width\" v=\"9\"/>")]
        public void NoRoomNoParking(string tags)
        {
            Assert.AreEqual(0, Count(Build(StreetXml(tags)), "RuleParkedCars"));
        }

        // a one-way street that bends 80° to the right halfway (cars park on its right): the lane cuts the inside of the bend
        [Test]
        public void NoCarStandsInTheLaneThroughABend()
        {
            string xml = FormattableString.Invariant($"<osm><bounds minlat=\"{Lat - 0.002}\" minlon=\"{Lon - 0.003}\" maxlat=\"{Lat + 0.002}\" maxlon=\"{Lon + 0.003}\"/>") +
                Node(1, -100, 0) + Node(2, 0, 0) + Node(3, 17, -98) +
                "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><nd ref=\"3\"/>" + Tag("highway", "residential") + OneWay + "</way></osm>";
            var gen = Build(xml);
            Assert.Greater(Count(gen, "ParkedLeftOutOfTurns"), 0, "a place in the bend is left free");
            var cars = Parked("Parked car").Select(t => t.position).ToList();
            Assert.Greater(cars.Count, 10);
            var lineType = TypeNamed("CoupledSim.Maps.MapRoutes+RoadLine");
            var road = Road(gen); var pts = new List<System.Numerics.Vector3>();
            foreach (Vector3 p in (IEnumerable)road.GetType().GetField("Line").GetValue(road)) pts.Add(new System.Numerics.Vector3(p.x, p.y, p.z));
            object l = Activator.CreateInstance(lineType);
            void Set(string f, object v) => lineType.GetField(f).SetValue(l, v);
            Set("Line", pts); Set("Width", road.GetType().GetField("Width").GetValue(road)); Set("OneWay", true); Set("ParkRight", true);
            var lines = Array.CreateInstance(lineType, 1); lines.SetValue(l, 0);
            int lanes = 0;
            foreach (List<System.Numerics.Vector3> lane in (IEnumerable)TypeNamed("CoupledSim.Maps.MapRoutes").GetMethod("TurningLanes").Invoke(null, new object[] { lines, false, null, 40f }))
            {
                lanes++;
                foreach (var q in lane) foreach (var c in cars)
                    Assert.Greater(new Vector2(q.X - c.x, q.Z - c.z).magnitude, 1.95f, $"{c}: in the lane through the bend at {q}");
            }
            Assert.AreEqual(1, lanes);
        }

        [Test]
        public void MixesFitTheCountry()
        {
            Assert.AreEqual(0, Count(Build(StreetXml(OneWay), "Japan", true), "RuleParkedCars"), "no car stands at a kerb in Japan");
            BuiltMap.Free(ref _root);
            var gen = Build(StreetXml(OneWay), "Vietnam");
            Assert.Greater(Count(gen, "ParkedMopedCount"), 10); Assert.Greater(Count(gen, "ParkedMopedCount"), Count(gen, "RuleParkedCars"));
            var mopeds = Parked("Parked moped").Select(t => t.position).ToList();
            foreach (var p in mopeds) Assert.That(-p.z, Is.InRange(1.4f, 2.2f), $"{p}: in the row at the kerb");
            BuiltMap.Free(ref _root);
            Build(StreetXml(OneWay), "Vietnam");
            CollectionAssert.AreEqual(mopeds, Parked("Parked moped").Select(t => t.position).ToList(), "the same each run");
        }
    }
}
