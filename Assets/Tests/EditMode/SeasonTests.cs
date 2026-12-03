using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace CoupledSim.Tests
{
    /// <summary>The deciduous trees through the year (EnvironmentController.LeafSeason).</summary>
    public class SeasonTests
    {
        static (float autumn, bool bare) Season(int day, float latitude)
        {
            var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("EnvironmentController")).First(x => x != null);
            var m = t.GetMethod("LeafSeason", BindingFlags.Public | BindingFlags.Static);
            var args = new object[] { day, latitude, 0f, false };
            m.Invoke(null, args);
            return ((float)args[2], (bool)args[3]);
        }

        [TestCase(172, 51.4f, 0f, false)]    // Eindhoven in June: green
        [TestCase(280, 51.4f, 0.17f, false)] // early October: turning
        [TestCase(310, 51.4f, 1f, false)]    // early November: in full colour
        [TestCase(337, 51.4f, 0f, true)]     // early December: bare
        [TestCase(45, 51.4f, 0f, true)]      // February: bare
        [TestCase(120, 51.4f, 0f, false)]    // end of April: in leaf
        [TestCase(172, -33.9f, 0f, true)]    // Cape Town in June: winter
        [TestCase(337, -33.9f, 0f, false)]   // and in December: summer
        [TestCase(337, 4.6f, 0f, false)]     // the tropics: always in leaf
        public void LeavesFollowTheDateAndHemisphere(int day, float latitude, float autumn, bool bare)
        {
            var (a, b) = Season(day, latitude);
            Assert.AreEqual(bare, b, "bare");
            Assert.AreEqual(autumn, a, 0.01f, "autumn colour");
        }
    }
}
