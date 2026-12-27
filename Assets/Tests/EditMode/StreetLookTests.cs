using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace CoupledSim.Tests
{
    /// <summary>The regions' table (OsmMapGenerator.Regions.cs): walls, windows and roofs by the map's country.</summary>
    public class StreetLookTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
        static Type Gen => TypeNamed("OsmMapGenerator");
        static object Look(string country) => Gen.GetMethod("LookOf").Invoke(null, new object[] { country });
        static object Get(object look, string field) => look.GetType().GetField(field).GetValue(look);
        static string Windows(object look, int year, float height, string type, uint seed) =>
            Gen.GetMethod("WindowsFor").Invoke(null, new[] { look, year, height, type, seed }).ToString();
        static IEnumerable<uint> Seeds => Enumerable.Range(1, 400).Select(i => (uint)(i * 2654435761L));

        [Test]
        public void EveryRowNamesWallsThatExist()
        {
            int kinds = (int)Gen.GetProperty("WallKindCount").GetValue(null);
            var countries = new List<string> { "", "Nowhere", "France", "Greece", "Sweden", "Germany", "Mexico", "China" };
            foreach (var map in (IEnumerable)TypeNamed("MapCatalog").GetField("Maps").GetValue(null))
                countries.Add((string)map.GetType().GetField("Country").GetValue(map));
            foreach (var c in countries)
            {
                var walls = (int[])Get(Look(c), "Walls");
                Assert.GreaterOrEqual(walls.Length, 3, c);
                Assert.IsTrue(walls.All(k => k >= 0 && k < kinds), c);
            }
        }

        [Test]
        public void CitiesThatLookDifferentHaveRowsOfTheirOwn()
        {
            var countries = new[] { "Egypt", "United Kingdom", "Canada", "United States", "South Africa", "New Zealand", "Peru", "Brazil", "Vietnam", "Kenya", "Netherlands" };
            Assert.AreEqual(countries.Length, countries.Select(c => (string)Get(Look(c), "Region")).Distinct().Count());
        }

        [Test]
        public void TowersAreNotGlassEverywhere()
        {
            int Glass(string country) => Seeds.Count(s => Windows(Look(country), 0, 45f, "yes", s) == "Glass");
            Assert.AreEqual(0, Glass("Egypt"), "blocks of flats in Cairo");
            Assert.Less(Glass("Canada"), 120, "Montreal: a fifth");
            Assert.Greater(Glass("United States"), 200, "New York as it was");
        }

        [Test]
        public void FlatsHaveBalconiesWhereTheyAreBuilt()
        {
            int Balconies(string country) => Seeds.Count(s => Windows(Look(country), 0, 20f, "yes", s) == "Balcony");
            foreach (var c in new[] { "Egypt", "Brazil", "Uruguay", "Vietnam" }) Assert.Greater(Balconies(c), 150, c);
            Assert.AreEqual(0, Balconies("United States"));
            Assert.AreEqual(0, Balconies("Netherlands"));
        }

        [Test]
        public void ChurchesHousesAndKnownYearsKeepTheirWindows()
        {
            foreach (var s in Seeds)
            {
                Assert.AreEqual("Church", Windows(Look("Egypt"), 0, 45f, "church", s));
                Assert.AreNotEqual("Balcony", Windows(Look("Brazil"), 0, 6f, "yes", s), "a low house");
                Assert.AreNotEqual("Balcony", Windows(Look("Brazil"), 1900, 20f, "yes", s), "a building from 1900");
                CollectionAssert.DoesNotContain(new[] { "Classic", "Tall" }, Windows(Look("Japan"), 0, 12f, "house", s), "no sash windows in Japan");
            }
        }
    }
}
