using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>A rider standing for a vehicle that waits for it rides round it on the nearer side with room
    /// (TrafficCar.WayRound), instead of the two standing for good.</summary>
    public class RideRoundTests
    {
        static float WayRound(List<(Vector3, Vector3, float, float)> bodies, Func<Vector3, int, bool> open = null)
        {
            var path = new List<(Vector3, Vector3)>();
            for (int i = 0; i <= 24; i++) path.Add((new Vector3(0f, 0f, i * 0.5f), Vector3.forward));
            var m = Type.GetType("TrafficCar, Assembly-CSharp", true).GetMethod("WayRound");
            Assert.IsNotNull(m, "TrafficCar.WayRound");
            return (float)m.Invoke(null, new object[] { path, bodies, 1.5f, 9f, 0.55f, 2.2f, open });
        }
        // (a car nose to nose with the rider, its middle 5 m ahead and 0.4 m to the right of the rider's line)
        static readonly (Vector3, Vector3, float, float) Car = (new Vector3(0.4f, 0f, 5f), Vector3.back, 2.35f, 0.9f);

        [Test]
        public void RoundACarOnTheNearerSide()
        {
            float d = WayRound(new List<(Vector3, Vector3, float, float)> { Car });
            Assert.That(d, Is.InRange(-1.25f, -1.0f), "to the left: 0.9 + 0.55 - 0.4 m");
        }

        [Test]
        public void OnTheOtherSideWhereSomeoneStands()
        {
            float d = WayRound(new List<(Vector3, Vector3, float, float)> { Car, (new Vector3(-1.3f, 0f, 4f), Vector3.forward, 0.9f, 0.3f) });
            Assert.That(d, Is.InRange(1.85f, 2.05f));
            // (or off the road there)
            Assert.That(WayRound(new List<(Vector3, Vector3, float, float)> { Car }, (p, i) => p.x > -0.5f), Is.InRange(1.85f, 2.05f));
        }

        [Test]
        public void StaysWhereThereIsNoRoomOrNoNeed()
        {
            Assert.AreEqual(0f, WayRound(new List<(Vector3, Vector3, float, float)> { Car }, (p, i) => Mathf.Abs(p.x) < 0.5f));
            Assert.AreEqual(0f, WayRound(new List<(Vector3, Vector3, float, float)> { (new Vector3(3f, 0f, 5f), Vector3.back, 2.35f, 0.9f) }));
        }
    }
}
