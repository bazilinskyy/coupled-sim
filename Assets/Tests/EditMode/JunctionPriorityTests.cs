using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The rules of the road at junctions without lights (JunctionPriority): road classes and give-way signs.</summary>
    public class JunctionPriorityTests
    {
        static Type JP => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("JunctionPriority")).First(t => t != null);
        static Type SignType => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("TrafficSign")).First(t => t != null);
        static Type RoadType => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("OsmMapGenerator+Road")).First(t => t != null);
        static object Call(string name, params object[] args) => JP.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);

        GameObject _sign;

        [TearDown]
        public void TearDown() { if (_sign != null) UnityEngine.Object.DestroyImmediate(_sign); Call("Forget"); }

        [TestCase("residential", 1)]
        [TestCase("service", 1)]
        [TestCase("tertiary", 2)]
        [TestCase("secondary_link", 3)]
        [TestCase("primary", 4)]
        [TestCase("trunk", 5)]
        public void RoadClasses(string highway, int rank)
        {
            Assert.AreEqual(rank, (int)Call("Rank", highway));
        }

        [Test]
        public void AGiveWaySignCountsForTheTrafficItFaces()
        {
            // a give-way sign 20 m north of the origin facing south: for traffic heading north
            _sign = new GameObject("Sign GiveWay");
            var s = (Component)_sign.AddComponent(SignType);
            var kind = SignType.GetField("Kind");
            kind.SetValue(s, Enum.Parse(kind.FieldType, "GiveWay"));
            _sign.transform.SetPositionAndRotation(new Vector3(3f, 0f, 20f), Quaternion.LookRotation(Vector3.back));
            var roads = (IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(RoadType));
            var signs = Array.CreateInstance(SignType, 1); signs.SetValue(s, 0);
            Call("Build", roads, signs);
            Assert.AreEqual(20f, (float)Call("SignAhead", Vector3.zero, Vector3.forward, 35f), 0.01f, "heading north: the sign is for it");
            Assert.AreEqual(-1f, (float)Call("SignAhead", new Vector3(0f, 0f, 40f), Vector3.back, 35f), "heading south: its back");
            Assert.AreEqual(-1f, (float)Call("SignAhead", new Vector3(-30f, 0f, 20f), Vector3.right, 35f), "heading east, across: not for it");
        }

        [Test]
        public void TheRoadUnderAVehicle()
        {
            var roads = (IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(RoadType));
            var main = Activator.CreateInstance(RoadType);
            RoadType.GetField("Line").SetValue(main, new System.Collections.Generic.List<Vector3> { new Vector3(-50f, 0f, 0f), new Vector3(50f, 0f, 0f) });
            RoadType.GetField("Width").SetValue(main, 7f);
            RoadType.GetField("Type").SetValue(main, "secondary");
            RoadType.GetField("SpeedLimitKmh").SetValue(main, 80f);
            roads.Add(main);
            var side = Activator.CreateInstance(RoadType);
            RoadType.GetField("Line").SetValue(side, new System.Collections.Generic.List<Vector3> { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 60f) });
            RoadType.GetField("Width").SetValue(side, 5f);
            RoadType.GetField("Type").SetValue(side, "residential");
            RoadType.GetField("Roundabout").SetValue(side, false);
            roads.Add(side);
            Call("Build", roads, Array.CreateInstance(SignType, 0));
            // (the overload with the speed limit: outside a built-up area from 60 km/h)
            var roadAt = Array.Find(JP.GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.Name == "RoadAt" && m.GetParameters().Length == 5);
            var args = new object[] { new Vector3(20f, 0f, 1f), Vector3.left, 0, false, 0f };
            Assert.IsTrue((bool)roadAt.Invoke(null, args));
            Assert.AreEqual(3, (int)args[2], "on the secondary road");
            Assert.AreEqual(80f, (float)args[4], "its speed limit");
            args = new object[] { new Vector3(0.5f, 0f, 30f), Vector3.back, 0, false, 0f };
            Assert.IsTrue((bool)roadAt.Invoke(null, args));
            Assert.AreEqual(1, (int)args[2], "on the residential street");
        }
    }
}
