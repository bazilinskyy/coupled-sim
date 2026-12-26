using System;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Pedestrians wait for a crossing off the carriageway and walk to a place off it (AIPedestrian.KerbPlaces),
    /// where a crossing's own kerbs lie on the road beside it.</summary>
    public class KerbPlacesTests
    {
        // (a road along z: its carriageway from x = 0 to 7 m, one lane's line at 1.75 m, the other's at 5.25 m)
        static bool OnRoad(Vector3 p) => p.x > 0f && p.x < 7f;
        static float Lane(Vector3 p) => Mathf.Min(Mathf.Abs(p.x - 1.75f), Mathf.Abs(p.x - 5.25f));

        static (bool ok, Vector3 from, Vector3 to) Places(float from, float to)
        {
            var args = new object[] { new Vector3(from, 0f, 0f), new Vector3(to, 0f, 0f), (Func<Vector3, bool>)OnRoad, (Func<Vector3, float>)Lane };
            var m = Type.GetType("AIPedestrian, Assembly-CSharp", true).GetMethod("KerbPlaces");
            Assert.IsNotNull(m, "AIPedestrian.KerbPlaces");
            bool ok = (bool)m.Invoke(null, args);
            return (ok, (Vector3)args[0], (Vector3)args[1]);
        }

        [Test]
        public void WaitsWhereTheyAreOnThePavement()
        {
            var (ok, from, to) = Places(-0.6f, 7.6f);
            Assert.IsTrue(ok);
            Assert.AreEqual(-0.6f, from.x, 1e-3f);
            Assert.AreEqual(7.6f, to.x, 1e-3f);
        }

        [Test]
        public void StepsBackOffTheRoad()
        {
            var (ok, from, _) = Places(2.2f, 7.6f);
            Assert.IsTrue(ok);
            Assert.That(from.x, Is.InRange(-0.3f, 0f));
        }

        [Test]
        public void DoesNotWaitInTheMiddleOfTheRoad() => Assert.IsFalse(Places(4f, 7.6f).ok);

        [Test]
        public void WalksOnToTheFarSideOfTheRoadBeside()
        {
            // (the crossing of the lane from 0 to 3.5 m: its far kerb is on the other lane)
            var (ok, _, to) = Places(-0.6f, 4.1f);
            Assert.IsTrue(ok);
            Assert.That(to.x, Is.InRange(7f, 7.9f));
        }

        [Test]
        public void OverTheRoadShortOfTheFarKerbsPoint()
        {
            var m = Type.GetType("AIPedestrian, Assembly-CSharp", true).GetMethod("OverTheRoad");
            Assert.IsNotNull(m, "AIPedestrian.OverTheRoad");
            bool Over(float x) => (bool)m.Invoke(null, new object[] { new Vector3(x, 0f, 0.5f), new Vector3(-0.6f, 0f, 0f), new Vector3(8.5f, 0f, 0f), OnRoad(new Vector3(x, 0f, 0f)) });
            Assert.IsTrue(Over(7.3f), "on the far pavement, a post before the point");
            Assert.IsFalse(Over(6f), "still on the road");
            Assert.IsFalse(Over(-0.2f), "at the near kerb");
        }

        [Test]
        public void WalksRoundAParkedCar()
        {
            // (a car 4.6 m long across their way, its side 0.4 m before them)
            Func<Vector3, bool> blocked = p => p.x > 0.2f && p.x < 2.4f && p.z > -3.2f && p.z < 1.4f;
            var m = Type.GetType("AIPedestrian, Assembly-CSharp", true).GetMethod("Detour");
            Assert.IsNotNull(m, "AIPedestrian.Detour");
            var here = Vector3.zero; var goal = new Vector3(5f, 0f, 0f); int side = 0; float walked = 0f;
            while (here.x < 4f && walked < 20f)
            {
                var d = (Vector3)m.Invoke(null, new object[] { here, goal - here, side, blocked });
                Assert.AreNotEqual(Vector3.zero, d);
                if (side == 0) side = Vector3.SignedAngle(goal - here, d, Vector3.up) >= 0f ? 1 : -1;
                here += d * 0.1f; walked += 0.1f;
                Assert.IsFalse(blocked(here));
            }
            Assert.Less(walked, 9f, "round it and on");
        }
    }
}
