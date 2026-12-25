using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>
    /// A vehicle standing in a car's path is stopped for by its body, not by its middle (TrafficCar.BodyDist): a pickup
    /// waiting across the autopilot's lane, its nose in the lane and its middle 2.7 m beside the path, was driven into.
    /// TrafficCar is in the game's own assembly (Assembly-CSharp): called by reflection.
    /// </summary>
    public class TrafficObstacleTests
    {
        static float BodyDist(Vector3 p, Vector3 centre, Vector3 forward, float halfLength, float halfWidth) =>
            (float)Type.GetType("TrafficCar, Assembly-CSharp", true)
                .GetMethod("BodyDist", new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3), typeof(float), typeof(float) })
                .Invoke(null, new object[] { p, centre, forward, halfLength, halfWidth });

        [Test]
        public void ABodyAcrossThePathIsInTheWay()
        {
            // a car driving along +z on x = 0; a pickup (5.6 m by 2 m) facing +x with its middle 2.7 m to the right
            var centre = new Vector3(2.7f, 0f, 10f);
            const float halfLength = 2.8f, halfWidth = 1f, carHalfWidth = 0.9f;
            // its middle is further from the path than the half widths of both (the old test) ...
            Assert.Greater(Mathf.Abs(centre.x), carHalfWidth + halfWidth);
            // ... but its nose reaches over the path: the car's body (half its width and 5 cm) would touch it at z = 10
            Assert.Less(BodyDist(new Vector3(0f, 0f, 10f), centre, Vector3.right, halfLength, halfWidth), carHalfWidth + 0.05f);
            Assert.AreEqual(0f, BodyDist(new Vector3(0f, 0f, 10f), centre, Vector3.right, halfLength, halfWidth), 1e-4f, "on the path, inside its body");
            // and not before it comes level with it
            Assert.Greater(BodyDist(new Vector3(0f, 0f, 7f), centre, Vector3.right, halfLength, halfWidth), carHalfWidth + 0.05f);
        }

        [Test]
        public void ACarQueuedInTheNarrowestOncomingLaneIsPassed()
        {
            // two-way lanes 1.9 m apart (the narrowest streets): a car standing in the oncoming lane does not block this one
            var oncoming = new Vector3(-1.9f, 0f, 10f);
            Assert.GreaterOrEqual(BodyDist(new Vector3(0f, 0f, 10f), oncoming, Vector3.back, 2.25f, 0.9f), 0.9f + 0.05f);
        }

        static (float from, float to) HeadOnPart(List<(Vector3, Vector3)> own, List<(Vector3, Vector3)> theirs, float need) =>
            ((float, float))Type.GetType("TrafficCar, Assembly-CSharp", true).GetMethod("HeadOnPart").Invoke(null, new object[] { own, theirs, need });

        /// <summary>A way through the given corners as points 2 m apart, each with its direction.</summary>
        static List<(Vector3, Vector3)> Way(params Vector3[] corners)
        {
            var way = new List<(Vector3, Vector3)>();
            for (int i = 0; i + 1 < corners.Length; i++)
            {
                var d = corners[i + 1] - corners[i];
                for (float u = 0f; u < d.magnitude; u += 2f) way.Add((corners[i] + d.normalized * u, d.normalized));
            }
            return way;
        }

        [Test]
        public void OnlyAnOncomingVehiclesWayMakesAStreetNarrow()
        {
            // one street, two cars towards each other, their lanes 1.9 m apart from 10 to 20 m ahead and 3 m elsewhere
            var up = Way(Vector3.zero, new Vector3(0f, 0f, 40f));
            var down = Way(new Vector3(-3f, 0f, 40f), new Vector3(-3f, 0f, 21f), new Vector3(-1.9f, 0f, 20f), new Vector3(-1.9f, 0f, 10f), new Vector3(-3f, 0f, 9f), new Vector3(-3f, 0f, 0f));
            var (from, to) = HeadOnPart(up, down, 2.1f);
            Assert.That(from, Is.InRange(8f, 12f)); Assert.That(to, Is.InRange(18f, 22f));
            // a one-way triangle: the other comes down its far side and turns into this one's next side, both the same way there
            var mine = Way(Vector3.zero, new Vector3(0f, 0f, 16f), new Vector3(20f, 0f, 16f));
            var theirs = Way(new Vector3(-4f, 0f, 36f), new Vector3(-4f, 0f, 16f), new Vector3(20f, 0f, 16f));
            Assert.AreEqual((-1f, -1f), HeadOnPart(mine, theirs, 2.1f), "joining is not meeting");
        }

        [Test]
        public void AnArticulatedBussNoseIsWithinReach()
        {
            // a car (4.6 m) creeping towards an oncoming articulated bus (18 m): with their noses touching, their middles
            // are 11.3 m apart, and the bus has to be among the vehicles the car's last check looks at
            float reach2 = (float)Type.GetType("TrafficCar, Assembly-CSharp", true).GetMethod("Reach2").Invoke(null, new object[] { 2f, 2.3f, 9f });
            Assert.Greater(reach2, 11.3f * 11.3f, "noses touching");
            Assert.Greater(reach2, 13.3f * 13.3f, "the nose 2 m ahead, the whole reach");
        }

        // (own place across the line, the other's across, own side; where it rides: right-hand traffic is side 1)
        [TestCase(-0.4f, -0.9f, 1, 0.3f, TestName = "ARiderMovesOverForOneComingClose")]
        [TestCase(-0.4f, -1.8f, 1, -0.4f, TestName = "ARiderKeepsItsPlaceForOnePassingClear")]
        [TestCase(0f, 0f, -1, -0.9f, TestName = "ARiderMovesOverToTheLeftInLeftHandTraffic")]
        [TestCase(0f, 0.8f, 1, 0f, TestName = "ARiderDoesNotCrossOverToOneOnItsOwnSide")]
        public void RidersMeetingKeepToTheirSides(float own, float across, int side, float expected)
        {
            float place = (float)Type.GetType("TrafficCar, Assembly-CSharp", true).GetMethod("MeetingPlace").Invoke(null, new object[] { own, across, side });
            Assert.AreEqual(expected, place, 0.001f);
        }
    }
}
