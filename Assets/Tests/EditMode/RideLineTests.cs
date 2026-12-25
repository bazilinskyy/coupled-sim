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
        public void ACarsLaneSeesParapetsAndSteepBanksButNotTheRoadItself()
        {
            // (parapets at 1.85 m to either side; a bank of the ground, upright, at 3 m to the right from z = 40)
            Bridge(-60f, 20f); Box("Roads", -5f, 5f, 20f, 110f, 0f); Box("Ground 1", -20f, 3f, 20f, 110f, -0.1f); Box("Ground 2", 3f, 20f, 40f, 110f, 1.5f, 3f);
            Physics.SyncTransforms();
            var see = TypeNamed("MapTraffic").GetMethods(BindingFlags.NonPublic | BindingFlags.Static).First(m => m.Name == "FixedBeside" && m.GetParameters().Length == 3);
            bool Fixed(float x, float z, float clearance) => (bool)see.Invoke(null, new object[] { new Vector3(X + x, Y, z), Vector3.forward, clearance });
            Assert.IsFalse(Fixed(0f, 0f, 0.3f), "between the parapets, 0.95 m from each");
            Assert.IsTrue(Fixed(1.1f, 0f, 0.3f), "against a parapet");
            Assert.IsFalse(Fixed(0f, 70f, 0.3f), "on the road beside the bank");
            Assert.IsTrue(Fixed(2.2f, 70f, 0.3f), "against the bank");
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

        [Test]
        public void ALineCuttingABendOfAPathOnABankIsMovedOntoIt()
        {
            // a cycle path 3 m wide, 1 m above the grass, north and then west round a square corner; the line cuts the corner
            Box("Ground", -40f, 40f, -40f, 40f, -1f);
            Box("Cycle paths", -1.5f, 1.5f, -30f, 1.5f, 0f, 0.9f); Box("Cycle paths", -30f, -1.5f, -1.5f, 1.5f, 0f, 0.9f);
            Physics.SyncTransforms();
            var line = new List<Vector3>();
            for (float z = -28f; z <= -8f; z += 4f) line.Add(new Vector3(X, Y, z));
            line.Add(new Vector3(X - 1.2f, Y, -4.5f)); line.Add(new Vector3(X - 4.5f, Y, -1.2f));
            for (float x = -8f; x >= -28f; x -= 4f) line.Add(new Vector3(X + x, Y, 0f));
            bool Off(Vector3 p) { float x = p.x - X; return !(Mathf.Abs(x) < 1.5f && p.z < 1.5f) && !(Mathf.Abs(p.z) < 1.5f && x < 1.5f); }
            int OffPoints() { int n = 0; for (int i = 0; i + 1 < line.Count; i++) for (int k = 0; k < 8; k++) if (Off(Vector3.Lerp(line[i], line[i + 1], k / 8f))) n++; return n; }
            int before = OffPoints();
            TypeNamed("MapTraffic").GetMethod("KeepOnBanks", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { line });
            Assert.Greater(before, 2, "the line cuts the corner"); Assert.AreEqual(0, OffPoints(), string.Join(" ", line.Select(p => $"({p.x - X:F1},{p.z:F1})")));
        }

        [TestCase("10'0\"", 3.048f), TestCase("12'", 3.6576f), TestCase("7'8\"", 2.3368f), TestCase("6 m", 6f), TestCase("2.5", 2.5f), TestCase("wide", 9f), TestCase("x'2", 9f)]
        public void WidthsAreReadInMetresAndInFeet(string tag, float metres)
        {
            var m = TypeNamed("OsmMapGenerator").GetMethod("ParseMetres", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.AreEqual(metres, (float)m.Invoke(null, new object[] { tag, 9f }), 0.001f);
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
