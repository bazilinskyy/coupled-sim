using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Detail maps are multiplied by two over a surface, so 0.5 must stay 0.5: read as sRGB it is 0.21 in linear
    /// light, and pavements, lawns, walls and flat roofs lay at 43% of their colour.</summary>
    public class DetailMapTests
    {
        static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);

        static void IsFactors(Texture2D t)
        {
            Assert.IsNotNull(t);
            Assert.IsFalse(t.isDataSRGB, $"{t.name}: a detail map holds factors, not colours");
        }

        [TestCase("MacroTex")]    // the wear of the ground
        [TestCase("RoofGrain")]   // the gravel of flat roofs under the aerial photo
        public void GeneratedDetailIsNotReadAsColour(string method) =>
            IsFactors((Texture2D)Find("OsmMapGenerator").GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null));

        [Test]
        public void TheGrainOfThePhotoGroundIsNotReadAsColour() => IsFactors(Resources.Load<Texture2D>("paving_detail"));

        [Test]
        public void ThePhotosOfWallsAreNotReadAsColour()
        {
            var type = Find("MapAssets");
            var walls = (Texture2D[])type.GetField("WallDetail").GetValue(Resources.Load("MapAssets", type));
            Assert.AreEqual(5, walls.Length);
            foreach (var t in walls) IsFactors(t);
        }
    }
}
