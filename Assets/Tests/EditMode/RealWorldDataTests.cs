using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>
    /// Real-world data on the city maps: Dutch sign codes (NDW) to drawn signs, historical weather (Open-Meteo) to the
    /// simulator's weather, and the terrain's sampling and bridges.
    /// </summary>
    public class RealWorldDataTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        [TestCase("A1", "30", "SpeedLimit", 30)]
        [TestCase("A1", "", "SpeedLimit", 50)]
        [TestCase("A2", "30", "EndSpeedLimit", 30)]
        [TestCase("B6", "", "GiveWay", 0)]
        [TestCase("C2", "", "NoEntry", 0)]
        [TestCase("G11", "", "CyclePath", 0)]
        [TestCase("G12a", "", "MopedCyclePath", 0)]
        [TestCase("E4", "", "Parking", 0)]
        [TestCase("D2", "LO", "KeepLeftDown", 0)]
        [TestCase("D2", "RO", "KeepRightDown", 0)]
        [TestCase("L8", "", "DeadEnd", 0)]
        public void DutchSignCodes(string code, string text, string kind, int limit)
        {
            var gen = TypeNamed("OsmMapGenerator");
            var args = new object[] { code, text, null, null };
            Assert.IsTrue((bool)gen.GetMethod("RvvKind").Invoke(null, args), code);
            Assert.AreEqual(kind, args[2].ToString());
            Assert.AreEqual(limit, (int)args[3]);
        }

        [Test]
        public void UnknownSignCodesAreLeftOut()
        {
            var args = new object[] { "Z99", "", null, null };
            Assert.IsFalse((bool)TypeNamed("OsmMapGenerator").GetMethod("RvvKind").Invoke(null, args));
        }

        static string WeatherOf(int code, float precipitation, float cloud, float visibility, out float rain, out float fog)
        {
            var rw = TypeNamed("RealWeather");
            var hourType = rw.GetNestedType("Hour");
            var h = Activator.CreateInstance(hourType);
            hourType.GetField("Code").SetValue(h, code);
            hourType.GetField("Precipitation").SetValue(h, precipitation);
            hourType.GetField("Cloud").SetValue(h, cloud);
            hourType.GetField("Visibility").SetValue(h, visibility);
            var args = new object[] { h, 0f, 0f };
            var w = rw.GetMethod("WeatherOf").Invoke(null, args).ToString();
            rain = (float)args[1]; fog = (float)args[2];
            return w;
        }

        [Test]
        public void HistoricalWeatherBecomesTheSimulatorsWeather()
        {
            Assert.AreEqual("Clear", WeatherOf(0, 0f, 5f, 30000f, out _, out _));
            Assert.AreEqual("PartlyCloudy", WeatherOf(2, 0f, 45f, 30000f, out _, out _));
            Assert.AreEqual("Overcast", WeatherOf(3, 0f, 100f, 30000f, out _, out _));
            Assert.AreEqual("LightRain", WeatherOf(61, 0.6f, 100f, 20000f, out var rain, out _));
            Assert.That(rain, Is.InRange(0.15f, 0.5f));
            // a heavy shower by the amount, whatever the code said
            Assert.AreEqual("HeavyRain", WeatherOf(61, 4f, 100f, 8000f, out rain, out _));
            Assert.AreEqual(1f, rain, 0.01f);
            // fog from the visibility: 5% contrast left at that distance
            Assert.AreEqual("Fog", WeatherOf(3, 0f, 100f, 400f, out _, out var fog));
            Assert.AreEqual(3f / 400f, fog, 1e-5f);
            Assert.AreEqual("Fog", WeatherOf(45, 0f, 100f, -1f, out _, out _));
        }

        static object Hour(int code, float snowfall, float depth)
        {
            var hourType = TypeNamed("RealWeather").GetNestedType("Hour");
            var h = Activator.CreateInstance(hourType);
            hourType.GetField("Code").SetValue(h, code);
            hourType.GetField("Cloud").SetValue(h, 100f);
            hourType.GetField("Snowfall").SetValue(h, snowfall);
            hourType.GetField("SnowDepth").SetValue(h, depth);
            return h;
        }

        [Test]
        public void SnowFallsAndCoversTheGround()
        {
            var rw = TypeNamed("RealWeather");
            string W(object h) { var a = new object[] { h, 0f, 0f }; return rw.GetMethod("WeatherOf").Invoke(null, a).ToString(); }
            float Cover(object h) => (float)rw.GetMethod("SnowCoverOf").Invoke(null, new[] { h });
            Assert.AreEqual("LightSnow", W(Hour(71, 0.3f, 0.02f)));
            Assert.AreEqual("HeavySnow", W(Hour(73, 1.5f, 0.1f)), "by the amount");
            Assert.AreEqual("HeavySnow", W(Hour(75, 0.2f, -1f)), "by the code");
            Assert.AreEqual(0.4f, Cover(Hour(71, 0.3f, 0.02f)), 1e-4f, "2 cm of 5");
            Assert.AreEqual(1f, Cover(Hour(3, 0f, 0.2f)), 1e-4f, "old snow, no snowfall");
            Assert.AreEqual(0.5f, Cover(Hour(71, 0.3f, -1f)), 1e-4f, "snowing, depth unknown");
            Assert.AreEqual(0f, Cover(Hour(61, 0f, -1f)));
        }

        [Test]
        public void TreesLeanMoreInStrongerWind()
        {
            var lean = TypeNamed("TreeSway").GetMethod("Lean");
            float L(float v) => (float)lean.Invoke(null, new object[] { v });
            Assert.Less(L(3f), 0.2f);
            Assert.AreEqual(1.2f, L(10f), 0.01f);
            Assert.AreEqual(6f, L(40f), 0.01f, "at most 6°");
        }

        [Test]
        public void OpenMeteoAnswersAreRead()
        {
            const string json = "{\"latitude\":52.0,\"hourly\":{\"time\":[\"2025-06-01T00:00\",\"2025-06-01T01:00\"]," +
                                "\"temperature_2m\":[11.5,12.0],\"precipitation\":[0.0,1.2],\"cloud_cover\":[20,95]," +
                                "\"weather_code\":[1,63],\"wind_speed_10m\":[10.0,14.5],\"visibility\":[null,6000.0]," +
                                "\"snowfall\":[0.0,0.7],\"snow_depth\":[0.03,null],\"wind_direction_10m\":[200,315]}}";
            var rw = TypeNamed("RealWeather");
            var h = rw.GetMethod("Parse").Invoke(null, new object[] { json, 1 });
            var t = h.GetType();
            Assert.AreEqual(63, t.GetField("Code").GetValue(h));
            Assert.AreEqual(1.2f, (float)t.GetField("Precipitation").GetValue(h), 1e-4f);
            Assert.AreEqual(95f, (float)t.GetField("Cloud").GetValue(h), 1e-4f);
            Assert.AreEqual(6000f, (float)t.GetField("Visibility").GetValue(h), 1e-4f);
            var h0 = rw.GetMethod("Parse").Invoke(null, new object[] { json, 0 });
            Assert.AreEqual(-1f, (float)t.GetField("Visibility").GetValue(h0), 1e-4f, "missing visibility");
            Assert.AreEqual(0.7f, (float)t.GetField("Snowfall").GetValue(h), 1e-4f);
            Assert.AreEqual(-1f, (float)t.GetField("SnowDepth").GetValue(h), 1e-4f, "missing snow depth");
            Assert.AreEqual(0.03f, (float)t.GetField("SnowDepth").GetValue(h0), 1e-4f);
            Assert.AreEqual(315f, (float)t.GetField("WindDirection").GetValue(h), 1e-4f);
        }

        static object Terrain(float[] h, int n, float step)
        {
            var type = TypeNamed("TerrainHeight");
            var t = Activator.CreateInstance(type, true);
            void Set(string f, object v) => type.GetField(f, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(t, v);
            Set("_x0", 0f); Set("_z0", 0f); Set("_step", step); Set("_nx", n); Set("_nz", n); Set("_h", h);
            return t;
        }

        [Test]
        public void PlaceTerrainFileLoadsBack()
        {
            // a map of any place: its terrain made by PlaceData (gaps filled, smoothed), written and read back as a terrain file
            var pd = TypeNamed("PlaceData");
            int n = 21; float step = 4f;
            var h = new float[n * n];
            for (int k = 0; k < n; k++) for (int i = 0; i < n; i++) h[k * n + i] = 0.5f * i * step;   // rising 0.5 m per metre east
            h[5 * n + 5] = float.NaN; h[5 * n + 6] = float.NaN;
            pd.GetMethod("FillGaps").Invoke(null, new object[] { h, n });
            Assert.AreEqual(0.5f * 5 * step, h[5 * n + 5], 1f, "a gap filled from its neighbours' average");
            Assert.IsFalse(h.Any(float.IsNaN), "no gaps left");
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "coupled-sim-test.height.bin.gz");
            pd.GetMethod("Write").Invoke(null, new object[] { path, 51.44, 5.48, -40f, -40f, step, n, n, "test", h });
            var proj = Activator.CreateInstance(TypeNamed("CoupledSim.Maps.GeoProjection"), 51.44, 5.48);
            var t = TypeNamed("TerrainHeight").GetMethod("Load").Invoke(null, new[] { path, proj });
            System.IO.File.Delete(path);
            Assert.IsNotNull(t, "loads from a full path");
            var at = t.GetType().GetMethod("At", new[] { typeof(float), typeof(float) });
            Assert.AreEqual(0.5f * 40f, (float)at.Invoke(t, new object[] { 0f, 0f }), 0.01f, "the centre");
            Assert.AreEqual(0.5f * 50f, (float)at.Invoke(t, new object[] { 10f, 0f }), 0.01f, "10 m east");
        }

        [Test]
        public void OpeningTakesOffNarrowBumps()
        {
            // a building 8 m wide on a slope in a surface model: gone after an opening of 60 m; the slope stays
            var pd = TypeNamed("PlaceData");
            int n = 41;
            var h = new float[n * n];
            for (int k = 0; k < n; k++) for (int i = 0; i < n; i++) h[k * n + i] = 0.1f * i;
            for (int k = 19; k <= 21; k++) for (int i = 19; i <= 21; i++) h[k * n + i] += 15f;
            pd.GetMethod("Opening").Invoke(null, new object[] { h, n, 15 });
            Assert.AreEqual(2.0f, h[20 * n + 20], 0.8f, "the bump is gone");
            Assert.AreEqual(3.5f, h[20 * n + 35], 0.8f, "the slope stays");
        }

        // the canopy map's files: the same quadkeys as Tools/canopy.py
        [TestCase(51.4793, 5.6570, "120203020")]
        [TestCase(-33.044, -71.623, "210231012")]
        [TestCase(40.0150, -105.2705, "023101012")]
        public void PlaceTreesQuadkey(double lat, double lon, string expected)
        {
            Assert.AreEqual(expected, (string)TypeNamed("PlaceTrees").GetMethod("Quadkey").Invoke(null, new object[] { lat, lon, 9 }));
        }

        [Test]
        public void PlaceTreesMercatorRoundTripAndHeights()
        {
            var t = TypeNamed("PlaceTrees");
            var xy = ((double x, double y))t.GetMethod("Mercator").Invoke(null, new object[] { 51.4479, 5.4904 });
            var ll = ((double lat, double lon))t.GetMethod("LatLon").Invoke(null, new object[] { xy.x, xy.y });
            Assert.AreEqual(51.4479, ll.lat, 1e-9); Assert.AreEqual(5.4904, ll.lon, 1e-9);
            Assert.AreEqual(17f, (float)t.GetMethod("Height").Invoke(null, new object[] { 10f }), 1e-4f);
            Assert.AreEqual(30f, (float)t.GetMethod("Height").Invoke(null, new object[] { 40f }), 1e-4f);
            var square = new double[] { 0, 0, 0, 1, 1, 1, 1, 0, 0, 0 };
            Assert.IsTrue((bool)t.GetMethod("Inside").Invoke(null, new object[] { square, 0.5, 0.5 }));
            Assert.IsFalse((bool)t.GetMethod("Inside").Invoke(null, new object[] { square, 1.5, 0.5 }));
        }

        [TestCase("GB", true)]
        [TestCase("JP", true)]
        [TestCase("NL", false)]
        [TestCase("US", false)]
        [TestCase(null, false)]
        public void PlaceSideOfTheRoad(string code, bool left)
        {
            Assert.AreEqual(left, (bool)TypeNamed("PlaceData").GetMethod("DrivesOnLeft").Invoke(null, new object[] { code }));
        }

        [TestCase("NL", 51.44, 5.48, 2f)]
        [TestCase("ES", 41.39, 2.17, 2f)]
        [TestCase("US", 40.75, -73.99, -4f)]
        [TestCase("US", 34.05, -118.24, -7f)]
        [TestCase("AU", -33.87, 151.21, 10f)]
        [TestCase("", 0.0, 30.0, 2f)]
        public void PlaceClock(string code, double lat, double lon, float june)
        {
            Assert.AreEqual(june, (float)TypeNamed("PlaceData").GetMethod("UtcOffsetJune").Invoke(null, new object[] { code, lat, lon }), 1e-3f);
        }

        [Test]
        public void TerrainIsSampledBetweenItsPoints()
        {
            // a plane rising 1 m per metre to the east: height = x
            int n = 5; float step = 10f;
            var h = new float[n * n];
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) h[j * n + i] = i * step;
            var t = Terrain(h, n, step);
            var at = t.GetType().GetMethod("At");
            Assert.AreEqual(15f, (float)at.Invoke(t, new object[] { 15f, 22f }), 1e-3f);
            Assert.AreEqual(0f, (float)at.Invoke(t, new object[] { -50f, 0f }), 1e-3f, "beyond the grid: its edge");
        }

        [Test]
        public void BridgesRunStraightOverValleys()
        {
            // a valley 20 m deep in the middle of the grid; a bridge from x=0 to x=40 at z=20 stays at the ends' height
            int n = 5; float step = 10f;
            var h = new float[n * n];
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) h[j * n + i] = i == 2 ? -20f : 0f;
            var t = Terrain(h, n, step);
            var type = t.GetType();
            var lift = type.GetMethod("Lift", new[] { typeof(float), typeof(float), typeof(int) });
            float Lift(float x, float z, int layer) => (float)lift.Invoke(t, new object[] { x, z, layer });
            Assert.AreEqual(-20f, Lift(20f, 20f, 0), 1e-3f, "no bridge: the valley");
            type.GetMethod("AddBridge").Invoke(t, new object[] { new System.Collections.Generic.List<Vector2> { new Vector2(0f, 20f), new Vector2(40f, 20f) }, 8f, 0, null, null, false, false });
            Assert.AreEqual(0f, Lift(20f, 20f, 0), 1e-3f, "on the bridge: straight between its ends");
            Assert.AreEqual(-20f, Lift(20f, 40f, 0), 1e-3f, "beside it: the valley");
        }

        [Test]
        public void BridgeInPiecesTakesTheNearestPiece()
        {
            // a deck in two pieces rising to a crest of 10 m at x=20: 4 m past the crest, within the first piece's footprint
            // beyond its end, the height is the second piece's (8 m), not the first's end (10 m)
            int n = 5; float step = 10f;
            var t = Terrain(new float[n * n], n, step);
            var type = t.GetType();
            var lift = type.GetMethod("Lift", new[] { typeof(float), typeof(float), typeof(int) });
            var add = type.GetMethod("AddBridge");
            add.Invoke(t, new object[] { new System.Collections.Generic.List<Vector2> { new Vector2(0f, 20f), new Vector2(20f, 20f) }, 8f, 1, 0f, 10f, false, false });
            add.Invoke(t, new object[] { new System.Collections.Generic.List<Vector2> { new Vector2(20f, 20f), new Vector2(40f, 20f) }, 8f, 1, 10f, 0f, false, false });
            Assert.AreEqual(8f, (float)lift.Invoke(t, new object[] { 24f, 20f, 1 }), 1e-3f, "over the second piece");
            Assert.AreEqual(8f, (float)lift.Invoke(t, new object[] { 16f, 21f, 1 }), 1e-3f, "over the first piece");
        }

        [Test]
        public void ARampEndsSquareAtItsFoot()
        {
            // a ramp from 4 m at x=0 down to the ground at x=20 on a slope rising to the east beyond it: past its foot the
            // slope, not the foot's height as wide round it as the road
            int n = 5; float step = 10f;
            var h = new float[n * n];
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) h[j * n + i] = Mathf.Max(0, i - 2) * step * 0.2f;
            var t = Terrain(h, n, step);
            var type = t.GetType();
            var lift = type.GetMethod("Lift", new[] { typeof(float), typeof(float), typeof(int) });
            type.GetMethod("AddBridge").Invoke(t, new object[] { new System.Collections.Generic.List<Vector2> { new Vector2(0f, 20f), new Vector2(20f, 20f) }, 12f, 0, 4f, 0f, true, true });
            Assert.AreEqual(2f, (float)lift.Invoke(t, new object[] { 10f, 20f, 0 }), 1e-3f, "on the ramp");
            Assert.AreEqual(1f, (float)lift.Invoke(t, new object[] { 25f, 20f, 0 }), 1e-3f, "beyond its foot: the slope");
        }

        [Test]
        public void ElevatedBridgesLiftOnlyThemselves()
        {
            // an overpass (layer 1) over a road in the valley: the overpass's own deck is straight, the road under it stays down
            int n = 5; float step = 10f;
            var h = new float[n * n];
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) h[j * n + i] = i == 2 ? -20f : 0f;
            var t = Terrain(h, n, step);
            var type = t.GetType();
            var lift = type.GetMethod("Lift", new[] { typeof(float), typeof(float), typeof(int) });
            type.GetMethod("AddBridge").Invoke(t, new object[] { new System.Collections.Generic.List<Vector2> { new Vector2(0f, 20f), new Vector2(40f, 20f) }, 8f, 1, null, null, false, false });
            Assert.AreEqual(0f, (float)lift.Invoke(t, new object[] { 20f, 20f, 1 }), 1e-3f, "the overpass");
            Assert.AreEqual(-20f, (float)lift.Invoke(t, new object[] { 20f, 20f, 0 }), 1e-3f, "the road under it");
            // a second deck over the first (layer 2), from x=20 down to the valley's middle: each layer its own deck
            type.GetMethod("AddBridge").Invoke(t, new object[] { new System.Collections.Generic.List<Vector2> { new Vector2(20f, 0f), new Vector2(20f, 40f) }, 8f, 2, null, null, false, false });
            Assert.AreEqual(0f, (float)lift.Invoke(t, new object[] { 20f, 20f, 1 }), 1e-3f, "layer 1 keeps its own deck under layer 2");
            Assert.AreEqual(-20f, (float)lift.Invoke(t, new object[] { 20f, 20f, 2 }), 1e-3f, "layer 2 follows its own ends (both in the valley)");
        }

        // a building of the city models (Bag3dBuildings.Building): vertices, wall and roof triangles
        static object Building(Vector3[] v, int[] walls, int[] roofs, byte roofKind)
        {
            var t = TypeNamed("Bag3dBuildings+Building");
            var b = Activator.CreateInstance(t);
            t.GetField("V").SetValue(b, v); t.GetField("Walls").SetValue(b, walls); t.GetField("Roofs").SetValue(b, roofs);
            t.GetField("RoofKind").SetValue(b, roofKind);
            TypeNamed("Bag3dBuildings").GetMethod("SlopingFacades").Invoke(null, new[] { b });
            return b;
        }

        static int Count(object b, string field) => ((int[])b.GetType().GetField(field).GetValue(b)).Length / 3;

        [TestCase("Wellington"), TestCase("Auckland"), TestCase("London"), TestCase("Ghent")]
        public void ScannedRoofsReachTheirWalls(string map)
        {
            // (Tools/scan_buildings.py) triangles along the walls were missing, 4 to 8 % of the roofs: saw-toothed edges
            var path = System.IO.Path.Combine(Application.streamingAssetsPath, "Maps", map + ".buildings.bin.gz");
            using (var gz = new System.IO.Compression.GZipStream(System.IO.File.OpenRead(path), System.IO.Compression.CompressionMode.Decompress))
            using (var r = new System.IO.BinaryReader(new System.IO.BufferedStream(gz)))
            {
                r.ReadBytes(20); int n = r.ReadInt32(), holed = 0;
                for (int b = 0; b < n; b++)
                {
                    r.ReadBytes(3); var v = new Vector3[r.ReadInt32()];
                    for (int i = 0; i < v.Length; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    double foot = 0, roof = 0;
                    double Cross(Vector3 p, Vector3 q) => (double)p.x * q.y - (double)q.x * p.y;
                    var walls = new int[3 * r.ReadInt32()]; for (int i = 0; i < walls.Length; i++) walls[i] = r.ReadInt32();
                    for (int i = 0; i < walls.Length; i++)
                    {
                        Vector3 p = v[walls[i]], q = v[walls[i - i % 3 + (i + 1) % 3]];
                        if (p.z == 0f && q.z == 0f) foot += Cross(p, q) / 2;
                    }
                    var roofs = new int[3 * r.ReadInt32()]; for (int i = 0; i < roofs.Length; i++) roofs[i] = r.ReadInt32();
                    for (int i = 0; i < roofs.Length; i += 3) roof += Math.Abs(Cross(v[roofs[i + 1]] - v[roofs[i]], v[roofs[i + 2]] - v[roofs[i]])) / 2;
                    if (roof < 0.95 * Math.Abs(foot)) holed++;
                }
                Assert.Greater(n, 300); Assert.AreEqual(0, holed, $"of {n} buildings with holes in their roof");
            }
        }

        [Test]
        public void TowersSlopingFacadeIsAWall()
        {
            // a 150 m tower whose face slopes back from 20 m up (labelled a roof by the city model), with a flat top
            var v = new[] { new Vector3(0, 20, 0), new Vector3(30, 20, 0), new Vector3(30, 150, 20), new Vector3(0, 150, 20),
                            new Vector3(0, 150, 30), new Vector3(30, 150, 30) };
            var b = Building(v, new int[0], new[] { 0, 2, 1, 0, 3, 2, 3, 4, 5, 3, 5, 2 }, 1);
            Assert.AreEqual(2, Count(b, "Walls"), "the sloping face becomes a wall");
            Assert.AreEqual(2, Count(b, "Roofs"), "the flat top stays a roof");
            Assert.AreEqual(0, (byte)b.GetType().GetField("RoofKind").GetValue(b), "no tiled roof on the tower");
        }

        [Test]
        public void SpireStaysARoof()
        {
            // a church tower 108 m high: the spire's steep faces start at 60 m (more than a third of its height)
            var v = new[] { new Vector3(0, 60, 0), new Vector3(8, 60, 0), new Vector3(4, 108, 4) };
            var b = Building(v, new int[0], new[] { 0, 2, 1 }, 1);
            Assert.AreEqual(0, Count(b, "Walls"));
            Assert.AreEqual(1, Count(b, "Roofs"));
        }

        [Test]
        public void LowBuildingsKeepSteepRoofs()
        {
            // a house with a steep roof: under 100 m, nothing changes
            var v = new[] { new Vector3(0, 6, 0), new Vector3(8, 6, 0), new Vector3(4, 12, 1) };
            var b = Building(v, new int[0], new[] { 0, 2, 1 }, 1);
            Assert.AreEqual(1, Count(b, "Roofs"));
        }
    }
}
