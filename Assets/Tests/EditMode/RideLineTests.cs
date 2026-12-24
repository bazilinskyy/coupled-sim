using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>A cyclist's line on a bridge stays between its parapets (MapTraffic.RideLine): in New York it ran out over a
    /// slip road's bridge's edge, and through a ramp's parapet from the cycle path beside it.</summary>
    public class RideLineTests
    {
        const float X = 3000f, Y = 20f;   // (away from what other tests leave)
        GameObject _root;
        [SetUp] public void SetUp() { _root = new GameObject("RideLineTest"); }
        [TearDown] public void TearDown() { if (_root != null) UnityEngine.Object.DestroyImmediate(_root); }

        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        /// <summary>A box from x0 to x1 and z0 to z1 with its top at y.</summary>
        void Box(string name, float x0, float x1, float z0, float z1, float y, float thick = 0.2f)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube); g.name = name; g.transform.SetParent(_root.transform);
            g.transform.position = new Vector3(X + (x0 + x1) / 2f, Y + y - thick / 2f, (z0 + z1) / 2f);
            g.transform.localScale = new Vector3(x1 - x0, thick, z1 - z0);
        }

        void Bridge(float z0, float z1, string surface = "Roads bridge L1", float roadHalf = 1.75f)
        {
            Box(surface, -roadHalf, roadHalf, z0, z1, 0f);
            Box("Bridge decks asphalt bridge L1", -1.85f, 1.85f, z0, z1, -0.02f);
            foreach (float s in new[] { -1f, 1f }) Box("Bridge decks bridge L1", Mathf.Min(s * 1.85f, s * 2.15f), Mathf.Max(s * 1.85f, s * 2.15f), z0, z1, 1f, 1.5f);
        }

        /// <summary>The riding line along x = 0 from z = -100 to 100 (right-hand traffic: the kerb to the right), as x by z.</summary>
        List<Vector3> Line()
        {
            Physics.SyncTransforms();
            var type = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => { try { return a.GetTypes(); } catch { return new Type[0]; } }).First(t => t.Name == "WaypointCircuit");
            var route = new GameObject("Route"); route.transform.SetParent(_root.transform); route.SetActive(false);
            var c = route.AddComponent(type);
            var items = Enumerable.Range(0, 101).Select(i => { var g = new GameObject("w" + i).transform; g.SetParent(route.transform, false); g.position = new Vector3(X, Y + 0.2f, i * 2f - 100f); return g; }).ToArray();
            var list = type.GetField("waypointList").GetValue(c);
            list.GetType().GetField("items").SetValue(list, items);
            type.GetField("open").SetValue(c, true);
            var ride = TypeNamed("MapTraffic").GetMethod("RideLine", BindingFlags.NonPublic | BindingFlags.Static);
            var line = (List<Vector3>)ride.Invoke(null, new object[] { c, 0f, 199f, 4f, false, true, float.MaxValue, 0.8f });
            return line.Select(p => new Vector3(p.x - X, p.y, p.z)).ToList();
        }

        [Test]
        public void OnABridgeOverNothingTheLineStaysOnTheDeck()
        {
            // (from z = 20 the drawn road is too narrow to count as a carriageway, as where two bridges join: the deck's asphalt
            // does, and nothing beside the deck)
            Bridge(-110f, 20f); Bridge(20f, 110f, roadHalf: 0.3f);
            var line = Line();
            Assert.Greater(line.Count, 30);
            foreach (var p in line) Assert.Less(Mathf.Abs(p.x), 1.5f, $"on the deck at z = {p.z:F0}");
        }

        [TestCase(40f, true, TestName = "ALineLeavesACyclePathBeforeTheParapetBesideIt")]
        [TestCase(110f, false, TestName = "ALineOnACyclePathPastABridgeStaysOnIt")]
        public void CyclePathBesideARamp(float pathEnds, bool leaves)
        {
            // a ramp with parapets from z = -20 (to 60 where the path goes on past it) and a cycle path 7 m to its right
            Box("Ground", -40f, 40f, -110f, 110f, -0.1f);
            Box("Roads", -1.75f, 1.75f, -110f, -20f, 0f);
            Bridge(-20f, leaves ? 110f : 60f);
            if (!leaves) Box("Roads", -1.75f, 1.75f, 60f, 110f, 0f);
            Box("Cycle paths", 5.5f, 8.5f, -110f, pathEnds, 0f);
            var line = Line();
            foreach (var p in line.Where(p => p.z < -60f)) Assert.Greater(p.x, 5.5f, $"on the cycle path at z = {p.z:F0}");
            foreach (var p in line.Where(p => p.z > -20f))
                if (leaves) Assert.Less(Mathf.Abs(p.x), 1.5f, $"on the ramp at z = {p.z:F0}");
                else Assert.Greater(p.x, 5.5f, $"still on the cycle path at z = {p.z:F0}");
        }
    }
}
