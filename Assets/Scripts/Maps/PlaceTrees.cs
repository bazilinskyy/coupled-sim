using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEngine;

/// <summary>
/// Trees for a map of any place (<c>location=lat,lon[,radius]</c>), from Meta and WRI's global 1 m canopy height map
/// (Tolan et al. 2024), as <c>Tools/canopy.py</c> does for the catalogue's maps: the tallest pixel of every 5 m square
/// where the canopy reaches 3 m is a crown, and a tree stands there unless a building covers it or a tree (OpenStreetMap's,
/// or a taller crown's) stands within 6 m; its height 6 m + 1.1 × the canopy's, at most 30 m (calibrated on Eindhoven's
/// register). OpenStreetMap maps few of a place's trees (gardens, parks, courtyards and campuses come out bare).
/// The map is a set of cloud-optimised GeoTIFFs (BigTIFF, uint8 metres, deflate strips, Web Mercator) on AWS open data,
/// one per zoom-9 quadkey; only the strips over the place are read (HTTP range requests, a few MB, some seconds). The
/// trees are cached as <c>{prefix}.trees.csv</c> next to the place's OpenStreetMap data, where the map builder reads them
/// as a tree register (<see cref="MapExtras"/>).
/// </summary>
public static class PlaceTrees
{
    const string Url = "https://dataforgood-fb-data.s3.amazonaws.com/forests/v1/alsgedi_global_v6_float/chm/{0}.tif";
    public const string Credit = "Canopy height map, Meta and World Resources Institute (Tolan et al. 2024, CC BY 4.0)";
    const double R = 6378137.0, Half = Math.PI * R;
    const int Zoom = 9;
    const float SeenM = 3f, BlockM = 5f, ApartM = 6f, MaxM = 30f;
    const long BudgetBytes = 150L << 20;

    /// <summary>The data prefix of the place (its trees in <c>{prefix}.trees.csv</c>), or null when the canopy could not be read.</summary>
    public static string Write(double lat, double lon, float radius, string cacheDir, Func<string> osmXml)
    {
        var prefix = Path.Combine(cacheDir, string.Format(CultureInfo.InvariantCulture, "{0:F5}_{1:F5}_{2:F0}", lat, lon, radius));
        var file = prefix + ".trees.csv";
        if (File.Exists(file)) return prefix;
        var t0 = DateTime.Now;
        try
        {
            double half = radius + 30.0, dLat = half / 111200.0, dLon = half / (111200.0 * Math.Cos(lat * Math.PI / 180.0));
            var crowns = Crowns(lat - dLat, lon - dLon, lat + dLat, lon + dLon);
            if (crowns == null) return null;
            var osm = osmXml?.Invoke();
            var data = osm != null ? CoupledSim.Maps.OsmData.Parse(osm) : null;
            var kept = Keep(crowns, data, lat);
            var sb = new StringBuilder();
            sb.Append("# ").Append(Credit).Append('\n').Append("lat,lon,height,kind,species,crown\n");
            foreach (var (la, lo, h) in kept)
                sb.Append(la.ToString("F7", CultureInfo.InvariantCulture)).Append(',').Append(lo.ToString("F7", CultureInfo.InvariantCulture)).Append(',')
                  .Append(Height(h).ToString("F1", CultureInfo.InvariantCulture)).Append(",deciduous,,\n");
            Directory.CreateDirectory(cacheDir);
            File.WriteAllText(file, sb.ToString());
            Debug.Log($"PlaceTrees: {kept.Count} trees from the canopy height map ({crowns.Count} crowns, the rest under buildings or near other trees) in {(DateTime.Now - t0).TotalMilliseconds:F0} ms");
            return prefix;
        }
        catch (Exception e) { Debug.LogWarning("PlaceTrees: the canopy height map not read: " + e.Message); return null; }
    }

    /// <summary>A crown's tree height (m) from the canopy's height there.</summary>
    public static float Height(float canopyM) => Mathf.Min(MaxM, 6f + 1.1f * canopyM);

    public static (double x, double y) Mercator(double lat, double lon) =>
        (R * lon * Math.PI / 180.0, R * Math.Log(Math.Tan(Math.PI / 4 + lat * Math.PI / 360.0)));

    public static (double lat, double lon) LatLon(double x, double y) =>
        ((2 * Math.Atan(Math.Exp(y / R)) - Math.PI / 2) * 180.0 / Math.PI, x / R * 180.0 / Math.PI);

    /// <summary>The zoom-9 quadkey (the canopy map's file) of a point.</summary>
    public static string Quadkey(double lat, double lon, int z = Zoom)
    {
        var (x, y) = Mercator(lat, lon);
        long n = 1L << z;
        long tx = Math.Min(n - 1, (long)Math.Floor((x + Half) / (2 * Half) * n)), ty = Math.Min(n - 1, (long)Math.Floor((Half - y) / (2 * Half) * n));
        var sb = new StringBuilder();
        for (int i = z; i > 0; i--)
        {
            long m = 1L << (i - 1);
            sb.Append((char)('0' + ((tx & m) != 0 ? 1 : 0) + ((ty & m) != 0 ? 2 : 0)));
        }
        return sb.ToString();
    }

    /// <summary>The crowns in the box, tallest first: (lat, lon, canopy m); null when the map could not be read.</summary>
    static List<(double lat, double lon, float h)> Crowns(double s, double w, double n, double e)
    {
        var (x0, y0) = Mercator(s, w); var (x1, y1) = Mercator(n, e);
        var keys = new SortedSet<string> { Quadkey(s, w), Quadkey(s, e), Quadkey(n, w), Quadkey(n, e) };
        var outList = new List<(double, double, float)>();
        double k = 1.0 / Math.Cos((s + n) / 2 * Math.PI / 180.0);
        foreach (var qk in keys)
        {
            var win = Window(string.Format(Url, qk), x0, y0, x1, y1);
            if (win == null) continue;
            var (z, cols, rows, left, top, res) = win.Value;
            int b = Math.Max(1, (int)Math.Round(BlockM * k / res));
            for (int r0 = 0; r0 < rows; r0 += b)
                for (int c0 = 0; c0 < cols; c0 += b)
                {
                    int best = -1, br = 0, bc = 0;
                    for (int r = r0; r < Math.Min(rows, r0 + b); r++)
                        for (int c = c0; c < Math.Min(cols, c0 + b); c++)
                            if (z[r * cols + c] > best) { best = z[r * cols + c]; br = r; bc = c; }
                    if (best < SeenM) continue;
                    var (la, lo) = LatLon(left + (bc + 0.5) * res, top - (br + 0.5) * res);
                    if (la >= s && la <= n && lo >= w && lo <= e) outList.Add((la, lo, best));
                }
        }
        outList.Sort((a, c) => c.Item3.CompareTo(a.Item3));
        return outList;
    }

    /// <summary>The crowns no building covers and no tree within 6 m (OpenStreetMap's, or a taller crown's) stands by.</summary>
    static List<(double lat, double lon, float h)> Keep(List<(double lat, double lon, float h)> crowns, CoupledSim.Maps.OsmData data, double lat0)
    {
        double ky = 111200.0, kx = 111200.0 * Math.Cos(lat0 * Math.PI / 180.0);
        var taken = new Dictionary<(int, int), List<(double, double)>>();
        (int, int) Cell(double la, double lo) => ((int)Math.Floor(la * ky / ApartM), (int)Math.Floor(lo * kx / ApartM));
        void Take(double la, double lo) { var c = Cell(la, lo); if (!taken.TryGetValue(c, out var l)) taken[c] = l = new List<(double, double)>(); l.Add((la, lo)); }
        bool Near(double la, double lo)
        {
            var (a, b) = Cell(la, lo);
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                    if (taken.TryGetValue((a + i, b + j), out var l))
                        foreach (var (pa, po) in l) { double dy = (pa - la) * ky, dx = (po - lo) * kx; if (dx * dx + dy * dy < ApartM * ApartM) return true; }
            return false;
        }
        // buildings: their outlines in cells of about 50 m
        var buildings = new Dictionary<(int, int), List<double[]>>();
        const double cellDeg = 0.0005;
        if (data != null)
        {
            foreach (var nd in data.Nodes.Values) if (nd.Tag("natural") == "tree") Take(nd.Lat, nd.Lon);
            foreach (var w in data.Ways)
            {
                if (!w.IsClosed || w.Tag("building") == null) continue;
                var pts = new List<double>();
                foreach (var id in w.NodeIds) if (data.Nodes.TryGetValue(id, out var nd)) { pts.Add(nd.Lat); pts.Add(nd.Lon); }
                if (pts.Count < 8) continue;
                var poly = pts.ToArray();
                double minA = double.MaxValue, maxA = double.MinValue, minO = double.MaxValue, maxO = double.MinValue;
                for (int i = 0; i < poly.Length; i += 2) { minA = Math.Min(minA, poly[i]); maxA = Math.Max(maxA, poly[i]); minO = Math.Min(minO, poly[i + 1]); maxO = Math.Max(maxO, poly[i + 1]); }
                for (int a = (int)Math.Floor(minA / cellDeg); a <= (int)Math.Floor(maxA / cellDeg); a++)
                    for (int o = (int)Math.Floor(minO / cellDeg); o <= (int)Math.Floor(maxO / cellDeg); o++)
                    {
                        if (!buildings.TryGetValue((a, o), out var l)) buildings[(a, o)] = l = new List<double[]>();
                        l.Add(poly);
                    }
            }
        }
        bool InBuilding(double la, double lo)
        {
            if (!buildings.TryGetValue(((int)Math.Floor(la / cellDeg), (int)Math.Floor(lo / cellDeg)), out var l)) return false;
            foreach (var poly in l) if (Inside(poly, la, lo)) return true;
            return false;
        }
        var kept = new List<(double, double, float)>();
        foreach (var c in crowns)
        {
            if (Near(c.lat, c.lon) || InBuilding(c.lat, c.lon)) continue;
            kept.Add(c); Take(c.lat, c.lon);
        }
        return kept;
    }

    /// <summary>Whether a point lies in a polygon given as lat, lon, lat, lon, ... (even-odd rule).</summary>
    public static bool Inside(double[] poly, double la, double lo)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 2; i < poly.Length; j = i, i += 2)
        {
            double ai = poly[i], oi = poly[i + 1], aj = poly[j], oj = poly[j + 1];
            if ((ai > la) != (aj > la) && lo < (oj - oi) * (la - ai) / (aj - ai) + oi) inside = !inside;
        }
        return inside;
    }

    // ---------------------------------------------------------------- the GeoTIFF

    /// <summary>The canopy heights of one file inside the Mercator box: (heights row by row, columns, rows, left, top, metres a pixel), or null outside it.</summary>
    static (byte[] z, int cols, int rows, double left, double top, double res)? Window(string url, double x0, double y0, double x1, double y1)
    {
        using (var http = PlaceData.Http(120))
        {
            var t = Tags(http, url);
            long width = t[256][0], height = t[257][0];
            if (t.ContainsKey(322)) throw new IOException("a tiled file: not handled");
            double res = BitConverter.Int64BitsToDouble(t[33550][0]);
            double left = BitConverter.Int64BitsToDouble(t[33922][3]), top = BitConverter.Int64BitsToDouble(t[33922][4]);
            long rps = t.TryGetValue(278, out var rr) ? rr[0] : height;
            long predictor = t.TryGetValue(317, out var pr) ? pr[0] : 1;
            var offsets = t[273]; var counts = t[279];
            long c0 = Math.Max(0, (long)((x0 - left) / res)), c1 = Math.Min(width, (long)Math.Ceiling((x1 - left) / res));
            long r0 = Math.Max(0, (long)((top - y1) / res)), r1 = Math.Min(height, (long)Math.Ceiling((top - y0) / res));
            if (c1 <= c0 || r1 <= r0) return null;
            long s0 = r0 / rps, s1 = (r1 - 1) / rps + 1;
            long total = 0; for (long i = s0; i < s1; i++) total += counts[i];
            if (total > BudgetBytes) throw new IOException($"{total >> 20} MB to read");
            int cols = (int)(c1 - c0), rows = (int)(r1 - r0);
            var z = new byte[cols * rows];
            var raw = new byte[width * rps];
            for (long i = s0; i < s1;)
            {
                // neighbouring strips in one request (8 MB at most)
                long j = i, a = offsets[i];
                while (j + 1 < s1 && offsets[j + 1] == offsets[j] + counts[j] && offsets[j + 1] - a < (8 << 20)) j++;
                var blob = PlaceData.Range(http, url, a, offsets[j] + counts[j] - a);
                for (long s = i; s <= j; s++)
                {
                    int o = (int)(offsets[s] - a);
                    long stripRows = Math.Min(rps, height - s * rps);
                    using (var d = new DeflateStream(new MemoryStream(blob, o + 2, (int)counts[s] - 2), CompressionMode.Decompress))
                    {
                        int got = 0, want = (int)(width * stripRows);
                        while (got < want) { int m = d.Read(raw, got, want - got); if (m <= 0) break; got += m; }
                    }
                    for (long r = 0; r < stripRows; r++)
                    {
                        long row = s * rps + r;
                        if (row < r0 || row >= r1) continue;
                        long baseI = r * width;
                        if (predictor == 2) for (long c = 1; c < width; c++) raw[baseI + c] = (byte)(raw[baseI + c] + raw[baseI + c - 1]);
                        Buffer.BlockCopy(raw, (int)(baseI + c0), z, (int)((row - r0) * cols), cols);
                    }
                }
                i = j + 1;
            }
            return (z, cols, rows, left + c0 * res, top - r0 * res, res);
        }
    }

    /// <summary>The first image's tags of a (Big)TIFF, little-endian: tag → values (doubles as their bits).</summary>
    static Dictionary<int, long[]> Tags(System.Net.Http.HttpClient http, string url)
    {
        var head = PlaceData.Range(http, url, 0, 1 << 16);
        if (head[0] != (byte)'I') throw new IOException("a big-endian TIFF: not handled");
        bool big = BitConverter.ToUInt16(head, 2) == 43;
        byte[] Read(long at, int n) => at + n <= head.Length ? head.Skip((int)at).Take(n).ToArray() : PlaceData.Range(http, url, at, n);
        long off = big ? BitConverter.ToInt64(head, 8) : BitConverter.ToUInt32(head, 4);
        long count = big ? BitConverter.ToInt64(Read(off, 8), 0) : BitConverter.ToUInt16(Read(off, 2), 0);
        int entry = big ? 20 : 12;
        var ifd = Read(off + (big ? 8 : 2), (int)(count * entry));
        var tags = new Dictionary<int, long[]>();
        for (int k = 0; k < count; k++)
        {
            int p = k * entry;
            int tag = BitConverter.ToUInt16(ifd, p), type = BitConverter.ToUInt16(ifd, p + 2);
            long n = big ? BitConverter.ToInt64(ifd, p + 4) : BitConverter.ToUInt32(ifd, p + 4);
            int size = type == 3 ? 2 : type == 4 || type == 11 ? 4 : type == 16 || type == 17 || type == 12 || type == 5 ? 8 : 1;
            if (tag != 256 && tag != 257 && tag != 273 && tag != 278 && tag != 279 && tag != 317 && tag != 322 && tag != 33550 && tag != 33922) continue;
            long bytes = size * n; int inline = big ? 8 : 4;
            var data = bytes <= inline ? ifd.Skip(p + (big ? 12 : 8)).Take((int)bytes).ToArray()
                : Read(big ? BitConverter.ToInt64(ifd, p + 12) : BitConverter.ToUInt32(ifd, p + 8), (int)bytes);
            var vals = new long[n];
            for (long i = 0; i < n; i++)
                vals[i] = size == 2 ? BitConverter.ToUInt16(data, (int)(i * 2)) : size == 4 ? BitConverter.ToUInt32(data, (int)(i * 4))
                        : size == 8 ? BitConverter.ToInt64(data, (int)(i * 8)) : data[i];
            tags[tag] = vals;
        }
        return tags;
    }
}
