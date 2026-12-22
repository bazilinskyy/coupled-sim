using System;
using System.Linq;
using NUnit.Framework;

namespace CoupledSim.Tests
{
    /// <summary>A "map" value that names no map is reported, naming the maps there are, instead of quietly building the
    /// experiment's own map (map=Amsterdam built Eindhoven).</summary>
    public class MapNameTests
    {
        static string Problem(string value)
        {
            var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("OsmMap")).First(x => x != null);
            return (string)t.GetMethod("MapProblem").Invoke(null, new object[] { value });
        }

        [Test]
        public void MapsThatCanBeBuiltAreFine()
        {
            foreach (var v in new[] { "Sydney", "sydney", "Ho Chi Minh City", "HoChiMinhCity", "town.xodr", "grid.net.xml.gz", "51.44,5.48", "51.44,5.48,600", "" })
                Assert.IsNull(Problem(v), v);
        }

        [Test]
        public void AnUnknownMapIsReportedWithTheMapsThereAre()
        {
            var why = Problem("Amsterdam");
            Assert.IsNotNull(why);
            StringAssert.Contains("\"Amsterdam\"", why);
            StringAssert.Contains("Eindhoven", why);
            StringAssert.Contains("Sydney", why);
        }
    }
}
