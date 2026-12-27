using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The daytime's sun and sky light (Daylight): fixed by the sun's height and the weather.</summary>
    public class DaylightTests
    {
        static readonly Color Glow = new Color(0.1f, 0.11f, 0.16f), Grey = new Color(0.62f, 0.64f, 0.66f);

        static object Call(string method, params object[] args)
        {
            var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Daylight")).First(x => x != null);
            return t.GetMethod(method, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);
        }

        static float Sun(float elevation, float clouds) => (float)Call("Sun", elevation, clouds);
        static Color Sky(float elevation, float clouds, float wet = 0f) => (Color)Call("SkyLight", Glow, elevation, clouds, wet);
        static Color Haze(float elevation, float wet = 0f) => (Color)Call("OvercastGrey", Grey, elevation, wet);

        // the light on a level road (linear), as EnvironmentController sets it up
        static float Road(float elevation, float clouds, float wet = 0f)
        {
            float sun = 1.3f * Mathf.Clamp01((elevation + 4f) / 9f) * Sun(elevation, clouds) * Mathf.Max(0f, Mathf.Sin(elevation * Mathf.Deg2Rad));
            return Sky(elevation, clouds, wet).linear.grayscale + sun;
        }

        [TestCase(0f)]
        [TestCase(0.3f)]
        [TestCase(0.85f)]
        public void RisesSmoothlyWithTheSun(float clouds)
        {
            for (float e = -20f; e < 70f; e += 0.5f)
            {
                float a = Road(e, clouds), b = Road(e + 0.5f, clouds);
                Assert.GreaterOrEqual(b, a - 1e-4f, $"road at {e}");
                Assert.Less(b - a, 0.25f, $"no jump at {e}");
            }
        }

        [Test]
        public void NightAndSunsetAreUntouched()
        {
            foreach (var elevation in new[] { -30f, -6f, 0f })
            {
                Assert.AreEqual(1f, Sun(elevation, 0f), 1e-4f);
                Assert.AreEqual(0.15f, Sun(elevation, 1f), 1e-4f);
                Assert.AreEqual(Glow.g, Sky(elevation, 0f).g, 1e-3f);
                Assert.AreEqual(Grey.r, Haze(elevation).r, 1e-4f);
                Assert.AreEqual(1f, (float)Call("ClearSkyGain", elevation, 0f), 1e-4f);
            }
        }

        [Test]
        public void AnOvercastDayIsDaylight()
        {
            // an overcast afternoon: much brighter than a clear evening with the sun low, about as bright as a clear one
            Assert.Greater(Road(40f, 0.85f), Road(5f, 0f) * 1.5f);
            Assert.Less(Road(40f, 0.85f), Road(40f, 0f) * 1.4f);
            Assert.Greater(Road(40f, 0.85f), Road(40f, 0f) * 0.7f);
            Assert.Greater(Haze(40f).r, 0.8f, "a bright grey sky");
        }

        [Test]
        public void UprightFacesGetBouncedLightUnderAClearSkyOnly()
        {
            float Upright(float elevation, float clouds) => (float)Call("Upright", elevation, clouds);
            Assert.AreEqual(0.8f, Upright(-6f, 0f), 1e-4f, "night as before");
            Assert.AreEqual(0.8f, Upright(0f, 1f), 1e-4f, "sunset as before");
            Assert.Greater(Upright(40f, 0f), 1f);
            Assert.Less(Upright(40f, 1f), 0.8f);
        }

        [Test]
        public void RainIsDullerThanADryOvercastSky()
        {
            Assert.Less(Road(40f, 1f, 1f), Road(40f, 1f, 0f));
            Assert.Less(Haze(40f, 1f).r, Haze(40f, 0f).r);
        }
    }
}
