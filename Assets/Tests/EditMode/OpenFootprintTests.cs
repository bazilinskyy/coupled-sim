using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using CoupledSim.Maps;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Buildings that OpenStreetMap lacks, from open footprints (OpenFootprints.cs, Tools/open_footprints.py).</summary>
    public class OpenFootprintTests
    {
        static Type Footprints => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("OpenFootprints")).First(t => t != null);
        static string Folder => Path.Combine(Application.streamingAssetsPath, "Maps");
        static IEnumerable<string> Maps() => Directory.GetFiles(Folder, "*.footprints.osm.gz").Select(f => Path.GetFileName(f).Split('.')[0]).OrderBy(n => n);

        static OsmData Read(string path)
        {
            using (var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress))
            using (var r = new StreamReader(gz)) return OsmData.Parse(r.ReadToEnd());
        }

        [Test]
        public void FootprintsJoinTheMapAndLeaveItsSquareAlone()
        {
            var map = OsmData.Parse("<osm><bounds minlat=\"1\" minlon=\"2\" maxlat=\"1.01\" maxlon=\"2.01\"/><node id=\"1\" lat=\"1.001\" lon=\"2.001\"/></osm>");
            var more = OsmData.Parse("<osm><node id=\"-1\" lat=\"1.5\" lon=\"2.5\"/><node id=\"-2\" lat=\"1.5\" lon=\"2.6\"/><node id=\"-3\" lat=\"1.6\" lon=\"2.6\"/>" +
                "<way id=\"-1000005\"><nd ref=\"-1\"/><nd ref=\"-2\"/><nd ref=\"-3\"/><nd ref=\"-1\"/><tag k=\"building\" v=\"yes\"/><tag k=\"source\" v=\"test\"/></way>" +
                "<way id=\"-1000006\"><nd ref=\"-1\"/><nd ref=\"-2\"/><tag k=\"highway\" v=\"residential\"/></way></osm>");
            Assert.AreEqual(1, Footprints.GetMethod("Join").Invoke(null, new object[] { map, more }), "buildings alone");
            Assert.AreEqual(-1000005, map.Ways.Single().Id);
            Assert.AreEqual(4, map.Nodes.Count);
            Assert.AreEqual(1.01, map.MaxLat, 1e-9);
        }

        [Test]
        public void AMapWithoutAFileGetsNone()
        {
            var map = new OsmData();
            Assert.AreEqual(0, Footprints.GetMethod("AddTo").Invoke(null, new object[] { map, "NoSuchMap" }));
            Assert.IsEmpty(map.Ways);
        }

        [TestCaseSource(nameof(Maps))]
        public void TheMapsFootprintsKeepOffItsBuildingsAndStreets(string name)
        {
            var map = Read(Path.Combine(Folder, name + ".osm.gz"));
            BuildingRelations.AddTo(map);
            var proj = new GeoProjection((map.MinLat + map.MaxLat) / 2, (map.MinLon + map.MaxLon) / 2);
            List<System.Numerics.Vector2> Line(OsmData d, OsmWay w) => w.NodeIds.Where(d.Nodes.ContainsKey).Select(id => { proj.ToLocal(d.Nodes[id].Lat, d.Nodes[id].Lon, out var x, out var z); return new System.Numerics.Vector2((float)x, (float)z); }).ToList();
            var mapped = map.Ways.Where(w => w.IsClosed && (w.Tag("building") ?? "no") != "no").Select(w => Line(map, w)).ToList();
            var streets = map.Ways.Where(w => new[] { "primary", "secondary", "tertiary", "residential", "unclassified" }.Contains(w.Tag("highway")) && w.Tag("tunnel") == null && !(w.Tag("layer") ?? "").StartsWith("-"))
                .Select(w => Line(map, w)).ToList();
            var ids = new HashSet<long>(map.Ways.Select(w => w.Id));
            var data = Read(Path.Combine(Folder, name + ".footprints.osm.gz"));
            Assert.IsNotEmpty(data.Ways);
            foreach (var w in data.Ways)
            {
                Assert.IsTrue(w.IsClosed && w.Tag("building") != null && w.Tag("source") != null, $"{w.Id}: a building with its source");
                Assert.IsTrue(w.Id < 0 && w.Id > -4000000000L && ids.Add(w.Id), $"{w.Id}: an id of its own, above the outskirts'");
                var ring = Line(data, w);
                var middle = ring.Skip(1).Aggregate(System.Numerics.Vector2.Zero, (a, p) => a + p) / (ring.Count - 1);
                if (Geometry2D.PointInPolygon(middle, ring)) Assert.IsFalse(mapped.Any(m => Geometry2D.PointInPolygon(middle, m)), $"{w.Id}: on a mapped building");
                foreach (var s in streets)
                    for (float d = 0f; d <= Geometry2D.Length(s); d += 4f)
                        Assert.IsFalse(Geometry2D.PointInPolygon(Geometry2D.PointAt(s, d).point, ring), $"{w.Id}: on a street");
            }
        }
    }
}
