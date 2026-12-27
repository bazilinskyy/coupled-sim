using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The participant's car on the autopilot goes on past its route's end along another route in the same lane
    /// (MapTraffic.CarryOn), instead of standing there for the rest of the trial.</summary>
    public class CarryOnTests
    {
        static List<Vector3> Line(params Vector3[] corners)
        {
            var l = new List<Vector3> { corners[0] };
            for (int i = 1; i < corners.Length; i++)
            {
                for (float d = 2f, len = Vector3.Distance(corners[i - 1], corners[i]); d <= len + 1e-3f; d += 2f) l.Add(Vector3.Lerp(corners[i - 1], corners[i], d / len));
                if (Vector3.Distance(l[l.Count - 1], corners[i]) > 0.5f) l.Add(corners[i]);
            }
            return l;
        }
        static Vector3 P(float x, float z) => new Vector3(x, 0f, z);

        static (List<Vector3> way, int which, float at) CarryOn(List<Vector3> way, float from, params List<Vector3>[] routes)
        {
            var args = new object[] { way, from, routes.ToList(), 0, 0f };
            var m = Type.GetType("MapTraffic, Assembly-CSharp", true).GetMethod("CarryOn");
            Assert.IsNotNull(m, "MapTraffic.CarryOn");
            return ((List<Vector3>)m.Invoke(null, args), (int)args[3], (float)args[4]);
        }

        [Test]
        public void GoesOnAlongTheRouteInTheSameLane()
        {
            var way = Line(P(0, 0), P(200, 0));
            var oncoming = Line(P(900, 3), P(0, 3));
            var across = Line(P(150, -400), P(150, 400));
            var on = Line(P(100.7f, 0.4f), P(500, 0.4f), P(500, 300));   // (its points not level with the way's, 0.4 m beside it)
            var (l, which, at) = CarryOn(way, 20f, oncoming, across, on);
            Assert.AreEqual(2, which);
            Assert.Greater(at, 180f, "its own way as far as it goes");
            Assert.AreEqual(0f, Vector3.Distance(l[l.Count - 1], P(500, 300)), 0.01f);
            for (int i = 0; i < way.Count && way[i].x <= at; i++) Assert.AreEqual(0f, Vector3.Distance(way[i], l[i]), 1e-3f, "the same up to the change");
            for (int i = 1; i < l.Count; i++) Assert.That(Vector3.Distance(l[i - 1], l[i]), Is.InRange(0.5f, 3.5f), $"point {i}");
            for (int i = 2; i < l.Count; i++) if (l[i].x < 490f) Assert.Less(Vector3.Angle(l[i] - l[i - 1], l[i - 1] - l[i - 2]), 5f, $"no kink at point {i}");
        }

        [Test]
        public void TakesTheOneThatGoesFurthest()
        {
            var way = Line(P(0, 0), P(300, 0));
            var ends = Line(P(100, 0), P(450, 0));
            var turnsOff = Line(P(0, 0), P(260, 0), P(260, 800));
            Assert.AreEqual(1, CarryOn(way, 20f, ends, turnsOff).which);
        }

        [Test]
        public void AStandingCarTakesASideStreetRightAhead()
        {
            // (Cairo: the route leaves the map 250 m on, a side street 19 m ahead leads back into the network)
            var way = Line(P(0, 0), P(250, 0)); var side = Line(P(-10, 0), P(19, 0), P(19, 900));
            var (l, _, at) = CarryOn(way, 3f, side);
            Assert.IsNotNull(l); Assert.That(at, Is.InRange(3f, 19f));
            Assert.AreEqual(0f, Vector3.Distance(l[l.Count - 1], P(19, 900)), 0.01f);
            Assert.IsNull(CarryOn(way, 20f, side).way, "past it");
        }

        [Test]
        public void StopsAtTheEndWhereNoRouteGoesOn()
        {
            var way = Line(P(0, 0), P(200, 0));
            Assert.IsNull(CarryOn(way, 20f, way, Line(P(210, 0), P(900, 0)), Line(P(150, -500), P(150, 500))).way);
            // (a route that leaves the lane before the car could change over)
            Assert.IsNull(CarryOn(way, 150f, Line(P(0, 0), P(100, 0), P(100, 900))).way);
        }

        static CoupledSim.Maps.MapRoutes.RoadLine Street(params (float x, float z)[] points) => new CoupledSim.Maps.MapRoutes.RoadLine
            { Line = points.Select(p => new System.Numerics.Vector3(p.x, 0f, p.z)).ToList(), Width = 6f, SpeedKmh = 50f };

        static List<List<Vector3>> WaysOn(List<Vector3> way, float back, params CoupledSim.Maps.MapRoutes.RoadLine[] streets)
        {
            var m = Type.GetType("MapTraffic, Assembly-CSharp", true).GetMethod("WaysOn");
            Assert.IsNotNull(m, "MapTraffic.WaysOn");
            return (List<List<Vector3>>)m.Invoke(null, new object[] { way, back, streets, false });
        }

        /// <summary>The lane of a street from 0,0 to where the car's route ends, as the routes are drawn.</summary>
        static List<Vector3> Lane(CoupledSim.Maps.MapRoutes.RoadLine street, float upToX) => CoupledSim.Maps.MapRoutes.ShortestPath(new[] { street }, System.Numerics.Vector3.Zero,
            System.Numerics.Vector3.UnitX, new System.Numerics.Vector3(9999f, 0f, 0f), false).Select(q => new Vector3(q.X, q.Y, q.Z)).Where(q => q.x <= upToX).ToList();

        [Test]
        public void GoesOnThroughTheStreetsWhereNoRouteDoes()
        {
            // (Eindhoven: the route ended in the Stationsweg, which itself goes on)
            var street = Street((0, 0), (100, 0), (200, 0), (300, 0), (400, 0), (700, 100));
            var way = Lane(street, 250f);
            Assert.IsNull(CarryOn(way, 20f, way).way, "no route goes on");
            var (l, _, at) = CarryOn(way, 20f, WaysOn(way, 60f, street).ToArray());
            Assert.IsNotNull(l, "a way through the streets");
            Assert.That(at, Is.InRange(150f, 251f), "near the end of its own");
            Assert.Greater(l[l.Count - 1].x, 600f);
            for (int i = 1; i < l.Count; i++) Assert.Less(Vector3.Distance(l[i - 1], l[i]), 4f, $"no jump at point {i}");
        }

        [Test]
        public void TurnsOffWhereTheStreetAheadEnds()
        {
            var ahead = Street((0, 0), (100, 0), (200, 0), (240, 0), (270, 0));
            var side = Street((240, 0), (240, -300), (240, -600));
            var way = Lane(ahead, 230f);
            var (l, _, _) = CarryOn(way, 20f, WaysOn(way, 60f, ahead, side).ToArray());
            Assert.IsNotNull(l);
            Assert.Less(l[l.Count - 1].z, -400f, "into the side street");
        }

        [Test]
        public void TurnsOffBeforeAStreetThatEndsInTheMap()
        {
            // (Delft: the Oude Delft ends in the map's data 97 m past the route's end; a side street 150 m before it)
            var ahead = Street((0, 0), (100, 0), (200, 0), (300, 0), (347, 0));
            var side = Street((100, 0), (100, -300), (100, -700));
            var way = Lane(ahead, 250f);
            Assert.IsNull(CarryOn(way, 20f, WaysOn(way, 60f, ahead, side).ToArray()).way, "nothing from 60 m before its end");
            var (l, _, at) = CarryOn(way, 20f, WaysOn(way, 200f, ahead, side).ToArray());
            Assert.IsNotNull(l); Assert.Less(at, 105f);
            Assert.Less(l[l.Count - 1].z, -400f, "into the side street");
        }

        [Test]
        public void StopsAtADeadEnd()
        {
            var street = Street((0, 0), (100, 0), (200, 0), (260, 0));
            var way = Lane(street, 250f);
            Assert.IsNull(CarryOn(way, 20f, WaysOn(way, 60f, street).ToArray()).way);
        }
    }
}
