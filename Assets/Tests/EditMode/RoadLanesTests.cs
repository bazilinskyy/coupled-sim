using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The lanes of one-way roads of two lanes and more that the traffic changes lanes on (RoadLanes.cs).</summary>
    public class RoadLanesTests
    {
        static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
        static Type RoadType => Find("OsmMapGenerator+Road");
        static Type Lanes => Find("RoadLanes");

        static object Road(float width, int lanes, float shift, bool oneWay, params Vector3[] line)
        {
            var r = Activator.CreateInstance(RoadType);
            RoadType.GetField("Line").SetValue(r, line.ToList());
            RoadType.GetField("Width").SetValue(r, width);
            RoadType.GetField("Lanes").SetValue(r, lanes);
            RoadType.GetField("Shift").SetValue(r, shift);
            RoadType.GetField("OneWay").SetValue(r, oneWay);
            return r;
        }

        static void Build(params object[] roads)
        {
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(RoadType));
            foreach (var r in roads) list.Add(r);
            Lanes.GetMethod("Build").Invoke(null, new object[] { list });
        }

        /// <summary>The lane (index from the left, count) at p heading along dir; (-1, 0) where there is none.</summary>
        static (int index, int count) At(Vector3 p, Vector3 dir)
        {
            var args = new object[] { p, dir, null };
            if (!(bool)Lanes.GetMethod("At").Invoke(null, args)) return (-1, 0);
            var lane = args[2]; var t = lane.GetType();
            return ((int)t.GetField("Index").GetValue(lane), (int)t.GetField("Count").GetValue(lane));
        }

        [Test]
        public void LanesCountFromTheLeftInTheDrivingDirection()
        {
            // (three lanes heading east: the right in the driving direction is south, -z)
            Build(Road(10.5f, 3, 0f, true, new Vector3(0, 0, 0), new Vector3(100, 0, 0)));
            Assert.AreEqual((2, 3), At(new Vector3(50, 0, -3.5f), Vector3.right), "the right lane");
            Assert.AreEqual((1, 3), At(new Vector3(50, 0, 0f), Vector3.right), "the middle lane");
            Assert.AreEqual((0, 3), At(new Vector3(50, 0, 3.4f), Vector3.right), "the left lane");
            Assert.AreEqual((-1, 0), At(new Vector3(50, 0, 6.5f), Vector3.right), "off the carriageway");
            Assert.AreEqual((-1, 0), At(new Vector3(50, 0, 0f), Vector3.left), "the other way");
            Assert.AreEqual((-1, 0), At(new Vector3(50, 5, 0f), Vector3.right), "a road over it");
        }

        [Test]
        public void PlacementShiftsTheCarriageway()
        {
            // (two lanes whose mapped line is the left lane's right edge: the carriageway's middle is 1.75 m to its right)
            Build(Road(7f, 2, 1.75f, true, new Vector3(0, 0, 0), new Vector3(0, 0, 100)));
            // (heading north, the right is east, +x)
            Assert.AreEqual((0, 2), At(new Vector3(0f, 0, 50), Vector3.forward));
            Assert.AreEqual((1, 2), At(new Vector3(3.5f, 0, 50), Vector3.forward));
        }

        [Test]
        public void OneLaneAndTwoWayRoadsHaveNone()
        {
            Build(Road(3.5f, 1, 0f, true, new Vector3(0, 0, 0), new Vector3(100, 0, 0)),
                  Road(14f, 4, 0f, false, new Vector3(0, 0, 50), new Vector3(100, 0, 50)));
            Assert.AreEqual((-1, 0), At(new Vector3(50, 0, 0), Vector3.right));
            Assert.AreEqual((-1, 0), At(new Vector3(50, 0, 47), Vector3.right));
        }
    }
}
