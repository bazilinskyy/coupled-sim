using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace CoupledSim.Tests
{
    /// <summary>Direction signs on the gantries before motorway exits (OsmMapGenerator.Gantries.cs).</summary>
    public class GantryTests
    {
        static Type Gen => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("OsmMapGenerator")).First(t => t != null);
        static object Call(string name, params object[] args) => Gen.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);

        [Test]
        public void PanelLinesFromTheTags()
        {
            var lines = (List<string>)Call("PanelLines", "31", "A67;A2", "Venlo;Maastricht;Eindhoven-Centrum;Geldrop");
            CollectionAssert.AreEqual(new[] { "exit 31", "A67  A2", "Venlo", "Maastricht", "Eindhoven-Centrum" }, lines);
        }

        [Test]
        public void NoPlacesNoPanel()
        {
            Assert.AreEqual(0, ((List<string>)Call("PanelLines", "31", null, null)).Count, "an exit number alone is no sign");
            CollectionAssert.AreEqual(new[] { "Helmond" }, (List<string>)Call("PanelLines", null, " ", "Helmond;Helmond"));
        }

        [TestCase("Netherlands", false)]
        [TestCase("Germany", false)]
        [TestCase("United Kingdom", false)]
        [TestCase("United States", true)]
        [TestCase("Italy", true)]
        [TestCase("Japan", true)]
        public void SignColourByCountry(string country, bool green)
        {
            Assert.AreEqual(green, (bool)Call("GreenMotorwaySigns", country));
        }
    }
}
