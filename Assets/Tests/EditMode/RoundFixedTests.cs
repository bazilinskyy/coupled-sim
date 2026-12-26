using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>A car whose lane runs too near a post or a wall for its width drives a little to the other side of it
    /// (TrafficCar.ShiftClear), instead of standing there for good, stopped by its last check.</summary>
    public class RoundFixedTests
    {
        readonly List<GameObject> _made = new List<GameObject>();
        [TearDown] public void TearDown() { foreach (var g in _made) UnityEngine.Object.DestroyImmediate(g); _made.Clear(); Physics.SyncTransforms(); }

        // (far from anything else in the open scene)
        static readonly Vector3 At = new Vector3(5000f, 0f, 5000f);

        void Box(string name, Vector3 at, Vector3 size)
        {
            var g = new GameObject(name); _made.Add(g);
            g.transform.position = At + at;
            g.AddComponent<BoxCollider>().size = size;
            Physics.SyncTransforms();
        }

        // (a car 4.7 m long and 2.11 m wide heading north, with the last check's 0.15 m to each side)
        static float Shift() => (float)Type.GetType("TrafficCar, Assembly-CSharp", true).GetMethod("ShiftClear")
            .Invoke(null, new object[] { At, Vector3.forward, 2.35f, 2.11f / 2f + 0.15f, 0.5f, null });

        [Test]
        public void MovesOverForAPostBesideItsLane()
        {
            Box("Pole", new Vector3(1.08f, 1.5f, 1f), new Vector3(0.08f, 3f, 0.08f));
            Assert.That(Shift(), Is.InRange(-0.25f, -0.15f));
        }

        [Test]
        public void KeepsItsLineWithRoom()
        {
            Assert.AreEqual(0f, Shift());
            Box("Pole", new Vector3(1.4f, 1.5f, 1f), new Vector3(0.08f, 3f, 0.08f));
            Assert.AreEqual(0f, Shift());
        }

        [Test]
        public void DoesNotMoveWhereItFitsNowhere()
        {
            Box("Wall", new Vector3(1.1f, 1.5f, 0f), new Vector3(0.1f, 3f, 10f));
            Box("Wall", new Vector3(-1.1f, 1.5f, 0f), new Vector3(0.1f, 3f, 10f));
            Assert.AreEqual(0f, Shift());
        }

        [Test]
        public void ACarCutsInsideItsLineInABend()
        {
            var cut = Type.GetType("TrafficCar, Assembly-CSharp", true).GetMethod("BendCut");
            float Cut(float turn) => (float)cut.Invoke(null, new object[] { 2.2f, turn });
            Assert.AreEqual(0f, Cut(0f));
            // (a corner of 8 m radius: 31.5 degrees over the car's 4.4 m)
            Assert.That(Cut(31.5f), Is.InRange(0.28f, 0.32f));
            Assert.That(Cut(-31.5f), Is.InRange(-0.32f, -0.28f));
            Assert.AreEqual(0.4f, Cut(90f), 1e-4f);
        }

        [Test]
        public void ABusKeepsToItsOwnTurns()
        {
            var m = Type.GetType("TrafficCar, Assembly-CSharp", true).GetMethod("MovesOver");
            bool Moves(float length, bool articulated) => (bool)m.Invoke(null, new object[] { length, articulated });
            Assert.IsTrue(Moves(4.7f, false)); Assert.IsTrue(Moves(6f, false));
            Assert.IsFalse(Moves(12f, false)); Assert.IsFalse(Moves(18f, true));
        }

        [Test]
        public void TheGrassBesideARoadIsNotAWall()
        {
            Box("Green areas", new Vector3(1.6f, 0.3f, 1f), new Vector3(1.2f, 0.6f, 10f));
            Assert.AreEqual(0f, Shift());
        }
    }
}
