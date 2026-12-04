using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Regional wall kinds and mapped wall colours (OsmMapGenerator.Walls.cs).</summary>
    public class WallPaletteTests
    {
        static Type Gen => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("OsmMapGenerator")).First(t => t != null);
        static object Call(string name, params object[] args) => Gen.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);

        [TestCase("Netherlands", 0)]   // red brick
        [TestCase("Spain", 5)]         // ochre plaster
        [TestCase("Greece", 6)]        // whitewash
        [TestCase("Sweden", 9)]        // pale yellow plaster
        [TestCase("Peru", 7)]          // terracotta plaster
        [TestCase("Japan", 4)]         // concrete
        public void EachRegionHasItsWalls(string country, int kind)
        {
            CollectionAssert.Contains((int[])Call("WallPalette", country), kind);
        }

        [Test]
        public void NoBrickWhereItIsNotBuilt()
        {
            foreach (var country in new[] { "Spain", "Greece", "Peru", "Japan", "Germany" })
                Assert.IsFalse(((int[])Call("WallPalette", country)).Any(k => k == 2), $"{country}: no yellow brick");
        }

        [Test]
        public void ColoursFromTheTags()
        {
            Assert.AreEqual(new Color(1f, 0f, 0f), (Color?)Call("ParseColour", "#ff0000"));
            Assert.AreEqual(new Color(1f, 1f, 1f), (Color?)Call("ParseColour", "#FFF"));
            Assert.IsNotNull(Call("ParseColour", "Beige"));
            Assert.IsNull(Call("ParseColour", "sort of greenish"));
            Assert.IsNull(Call("ParseColour", new object[] { null }));
        }
    }
}
