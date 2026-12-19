using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace CoupledSim.Tests
{
    /// <summary>Heights of buildings OpenStreetMap gives none (OsmMapGenerator.Heights.cs).</summary>
    public class BuildingHeightTests
    {
        static Type Gen => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("OsmMapGenerator")).First(t => t != null);
        static object Call(string name, params object[] args) => Gen.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);

        [TestCase("garage", 20f, 3f)]
        [TestCase("house", 120f, 7f)]
        [TestCase("terrace", 80f, 9.5f)]
        [TestCase("warehouse", 4000f, 8f)]
        [TestCase("church", 900f, 25f)]
        [TestCase("yes", 20f, 3f)]
        public void KindSettlesTheHeight(string kind, float area, float expected)
        {
            Assert.AreEqual(expected, (float?)Call("KindHeight", kind, area));
        }

        [TestCase("yes")]
        [TestCase("apartments")]
        [TestCase("commercial")]
        [TestCase(null)]
        public void OtherKindsLeaveItOpen(string kind)
        {
            Assert.IsNull((float?)Call("KindHeight", kind, 200f));
        }

        [Test]
        public void FloorsAreWholeAndVaryByOneAtMost()
        {
            var seen = new HashSet<float>();
            for (long id = 1; id <= 300; id++)
            {
                float h = (float)Call("Floors", 13f, id);   // four floors
                Assert.AreEqual(0f, (h - 1f) % 3f, 1e-4f, "whole floors");
                Assert.That(h, Is.InRange(10f, 16f));
                seen.Add(h);
                Assert.AreEqual(h, (float)Call("Floors", 13f, id), "the same for the same building");
            }
            Assert.AreEqual(3, seen.Count, "three, four and five floors all occur");
            Assert.AreEqual(4f, (float)Call("Floors", 4f, 7L), "one floor stays one floor");
        }

        [Test]
        public void SmallFootprintsAreLower()
        {
            float small = 0, big = 0;
            for (long id = 1; id <= 300; id++) { small += (float)Call("FootprintHeight", 60f, 0.35f, 0, id); big += (float)Call("FootprintHeight", 700f, 0.35f, 0, id); }
            Assert.Less(small / 300f, 8f);
            Assert.Greater(big / 300f, 10f);
        }

        [Test]
        public void SparseTownsAreLowRise()
        {
            // a house of 150 m² where buildings cover a sixth of the ground (Luang Prabang), and in a dense centre
            float town = 0, centre = 0;
            for (long id = 1; id <= 300; id++) { town += (float)Call("FootprintHeight", 150f, 0.16f, 0, id); centre += (float)Call("FootprintHeight", 150f, 0.5f, 0, id); }
            Assert.Less(town / 300f, 7.5f, "two floors on average at most");
            Assert.Greater(centre / 300f, 11f, "about four floors");
            Assert.AreEqual(4f, (float)Call("FootprintHeight", 80f, 0.1f, 0, 7L), "a small house in a sparse town: one floor");
            // a town of 56 000 (Luang Prabang): a big building in its centre three floors at most, a smaller one two (and one more or less)
            for (long id = 1; id <= 300; id++)
            {
                Assert.LessOrEqual((float)Call("FootprintHeight", 800f, 0.4f, 56000, id), 13f);
                Assert.LessOrEqual((float)Call("FootprintHeight", 300f, 0.5f, 56000, id), 10f);
            }
        }

        [Test]
        public void LowPlainBuildingsHaveHouseWindows()
        {
            var styleType = Gen.GetNestedType("WindowStyle");
            int house = 0, ribbon = 0, glassy = 0;
            for (uint seed = 0; seed < 400; seed++)
            {
                string s = Call("StyleFor", 0, 7f, "yes", seed).ToString();
                if (s == "House") house++;
                if (s == "Ribbon" || s == "Glass") ribbon++;
                if (Call("StyleFor", 0, 7f, "office", seed).ToString() == "House") glassy++;
            }
            Assert.AreEqual(300, house, 10, "three in four low plain buildings");
            Assert.AreEqual(0, ribbon, "no window bands on a house");
            Assert.AreEqual(0, glassy, "offices keep office windows");
            Assert.AreNotEqual("House", Call("StyleFor", 0, 13f, "yes", 1u).ToString(), "four floors: a block");
            Assert.IsNotNull(Enum.Parse(styleType, "House"));
        }

        [Test]
        public void MedianOfOddAndEven()
        {
            Assert.AreEqual(7f, (float)Call("Median", new List<float> { 13f, 4f, 7f }));
            Assert.AreEqual(8.5f, (float)Call("Median", new List<float> { 10f, 4f, 7f, 30f }));
        }
    }
}
