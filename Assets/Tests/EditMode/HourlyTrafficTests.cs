using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace CoupledSim.Tests
{
    /// <summary>Traffic by the hour of a weekday (MapTraffic.HourlyFactors).</summary>
    public class HourlyTrafficTests
    {
        static Type MT => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("MapTraffic")).First(t => t != null);
        static (float cars, float cyclists, float pedestrians, float buses) At(float hour) =>
            ((float, float, float, float))MT.GetMethod("HourlyFactors", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { hour });

        [Test]
        public void PeaksAndNights()
        {
            Assert.AreEqual(1.6f, At(8.5f).cars, 1e-4f, "the morning peak");
            Assert.AreEqual(2.5f, At(8.5f).cyclists, 1e-4f, "the cyclists' morning peak");
            Assert.AreEqual(0f, At(3.5f).buses, 1e-4f, "no buses at 03:30");
            Assert.Less(At(3f).cars, 0.2f, "quiet at night");
            Assert.Greater(At(12.5f).pedestrians, At(8.5f).pedestrians, "more walking at lunchtime than at 08:30");
        }

        [Test]
        public void SmoothThroughTheDay()
        {
            for (float h = 0f; h < 24f; h += 0.1f)
            {
                var a = At(h); var b = At(h + 0.1f);
                Assert.Less(Math.Abs(a.cars - b.cars), 0.15f, $"cars jump at {h:F1}");
                Assert.Less(Math.Abs(a.cyclists - b.cyclists), 0.3f, $"cyclists jump at {h:F1}");
            }
            Assert.AreEqual(At(0.2f).cars, At(24.2f).cars, 1e-4f, "midnight wraps");
        }

        static (float cyclists, float pedestrians) Wx(string w)
        {
            var wt = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Weather")).First(t => t != null);
            return ((float, float))MT.GetMethod("WeatherFactors", BindingFlags.Public | BindingFlags.Static).Invoke(null, new[] { Enum.Parse(wt, w) });
        }

        [Test]
        public void FewerRideAndWalkInRainAndSnow()
        {
            Assert.AreEqual(1f, Wx("Clear").cyclists, 1e-4f, "a dry day");
            Assert.Less(Wx("HeavyRain").cyclists, Wx("LightRain").cyclists, "heavier rain, fewer cyclists");
            Assert.Less(Wx("LightRain").cyclists, 1f, "fewer cyclists in rain");
            Assert.Less(Wx("HeavySnow").cyclists, Wx("LightSnow").cyclists, "heavier snow, fewer cyclists");
            foreach (var w in new[] { "LightRain", "HeavyRain", "LightSnow", "HeavySnow" })
                Assert.GreaterOrEqual(Wx(w).pedestrians, Wx(w).cyclists, $"walking falls less than cycling in {w}");
        }
    }
}
