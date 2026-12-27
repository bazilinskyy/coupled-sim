using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>
    /// How wide a vehicle a lane takes with an oncoming lane beside it (MapTraffic.RoomBesideOncoming): a lorry of 2.95 m on
    /// a lane 2.2 m from the oncoming one stood nose to nose with a car in Ho Chi Minh City for the rest of the drive.
    /// MapTraffic is in the game's own assembly (Assembly-CSharp): called by reflection.
    /// </summary>
    public class CloseLanesTests
    {
        static readonly Type Traffic = Type.GetType("MapTraffic, Assembly-CSharp", true);
        const BindingFlags Any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        /// <summary>A lane of 100 m along z at x, with a point every 2 m, northwards or southwards.</summary>
        static List<Vector3> Lane(float x, bool north)
        {
            var lane = new List<Vector3>();
            for (int i = 0; i <= 50; i++) lane.Add(new Vector3(x, 0f, north ? i * 2f : 100f - i * 2f));
            return lane;
        }

        static float HalfWidthWith(float apart, bool oncoming = true)
        {
            var lane = Lane(0f, true);
            Traffic.GetMethod("BuildOncomingIndex", Any).Invoke(null, new object[] { new List<List<Vector3>> { lane, Lane(-apart, !oncoming) } });
            try { return (float)Traffic.GetMethod("RoomBesideOncoming", Any).Invoke(null, new object[] { lane }); }
            finally { Traffic.GetField("_oncoming", Any).SetValue(null, null); }
        }

        [Test]
        public void ALaneNearTheOncomingOneTakesNoWideLorry()
        {
            float half = HalfWidthWith(2.2f);
            Assert.Less(half, 2.95f / 2f, "a lorry of 2.95 m");
            Assert.Greater(half, 2.1f / 2f, "a wide car");
        }

        [Test]
        public void LanesWellApartTakeIt() => Assert.Greater(HalfWidthWith(3f), 2.95f / 2f);

        [Test]
        public void ALaneTheSameWayDoesNotCount() => Assert.IsTrue(float.IsPositiveInfinity(HalfWidthWith(2.2f, false)));

        [Test]
        public void AStreetWhereCarsTakeTurnsDoesNotCount() => Assert.IsTrue(float.IsPositiveInfinity(HalfWidthWith(1.5f)));
    }
}
