using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// What a map of any place (trial parameter <c>location=lat,lon[,radius]</c>) needs besides its OpenStreetMap data, so it
/// is built like the catalogue's maps: its terrain and its country. Both are downloaded the first time and cached beside
/// the place's OpenStreetMap data in the simulator's data folder; without internet the place is flat, and its country
/// comes from the addresses in its OpenStreetMap data.
/// <list type="bullet">
/// <item>Terrain: GEDTM30 (OpenGeoHub, 30 m, bare earth: no buildings or trees in it, CC BY 4.0), read in pieces from one
/// global cloud-optimised file; where that fails, the Terrain Tiles (AWS Open Data: SRTM and national models, partly
/// surface models in cities, so bumps narrower than a block are taken out), as Tools/terrain_height.py does for the
/// catalogue's maps.</item>
/// <item>Country: the OpenStreetMap Nominatim service's answer for the point (its English name and ISO code), else the
/// most common <c>addr:country</c> of the place's addresses. From it: left-hand traffic, the hours ahead of UTC in June,
/// and everything the map builder chooses by country (signs, traffic lights, number plates, cycle paths).</item>
/// </list>
/// </summary>
public static class PlaceData
{
    public const string UserAgent = "coupled-sim/1.0 (open-source driving simulator; github.com/bazilinskyy/coupled-sim)";

    // ------------------------------------------------------------------ country

    /// <summary>Countries that drive on the left (ISO 3166-1 alpha-2).</summary>
    static readonly HashSet<string> LeftHand = new HashSet<string>(
        ("GB IE IM JE GG MT CY JP AU NZ ZA IN PK BD LK NP BT MV MY SG BN ID TH TL HK MO KE UG TZ ZM ZW MW MZ BW NA LS SZ MU SC " +
         "JM BS BB TT GY SR AG DM GD KN LC VC VI FJ PG SB TO WS KI TV NR FK KY BM VG AI MS TC CK NU").Split(' '));

    /// <summary>English names of countries, as the map builder and Nominatim spell them (for the offline fallback).</summary>
    static readonly Dictionary<string, string> Names = new Dictionary<string, string>
    {
        { "NL", "Netherlands" }, { "BE", "Belgium" }, { "DE", "Germany" }, { "FR", "France" }, { "ES", "Spain" }, { "PT", "Portugal" },
        { "IT", "Italy" }, { "AT", "Austria" }, { "CH", "Switzerland" }, { "PL", "Poland" }, { "CZ", "Czechia" }, { "DK", "Denmark" },
        { "SE", "Sweden" }, { "NO", "Norway" }, { "FI", "Finland" }, { "GB", "United Kingdom" }, { "IE", "Ireland" }, { "GR", "Greece" },
        { "US", "United States" }, { "CA", "Canada" }, { "MX", "Mexico" }, { "BR", "Brazil" }, { "AR", "Argentina" }, { "CL", "Chile" },
        { "UY", "Uruguay" }, { "PE", "Peru" }, { "CO", "Colombia" }, { "JP", "Japan" }, { "KR", "South Korea" }, { "CN", "China" },
        { "IN", "India" }, { "VN", "Vietnam" }, { "LA", "Laos" }, { "TH", "Thailand" }, { "SG", "Singapore" }, { "MY", "Malaysia" },
        { "ID", "Indonesia" }, { "AU", "Australia" }, { "NZ", "New Zealand" }, { "ZA", "South Africa" }, { "KE", "Kenya" },
        { "EG", "Egypt" }, { "MA", "Morocco" }, { "NG", "Nigeria" }, { "TR", "Turkey" },
    };

    /// <summary>Hours ahead of UTC in June by country (summer time in the north); countries with several zones by longitude.</summary>
    public static float UtcOffsetJune(string code, double lat, double lon)
    {
        switch (code)
        {
            case "GB": case "IE": case "PT": case "MA": return 1f;
            case "NL": case "BE": case "DE": case "FR": case "ES": case "IT": case "AT": case "CH": case "PL": case "CZ": case "DK":
            case "SE": case "NO": case "ZA": return 2f;
            case "FI": case "GR": case "TR": case "EG": case "KE": return 3f;
            case "IN": return 5.5f;
            case "VN": case "LA": case "TH": return 7f;
            case "CN": case "SG": case "MY": return 8f;
            case "JP": case "KR": return 9f;
            case "NZ": return 12f;
            case "BR": case "AR": case "UY": return -3f;
            case "CL": return -4f;
            case "PE": case "CO": return -5f;
            case "ID": return lon < 115 ? 7f : lon < 125 ? 8f : 9f;
            case "AU": return lon < 129 ? 8f : lon < 141 ? 9.5f : 10f;   // (June: no summer time in the south)
            case "US": case "CA": return lon > -87 ? -4f : lon > -102 ? -5f : lon > -115 ? -6f : lon > -141 ? -7f : -8f;
            case "MX": return -6f;
        }
        return Mathf.Round((float)lon / 15f);
    }

    public static bool DrivesOnLeft(string code) => code != null && LeftHand.Contains(code);

    /// <summary>The country at a point: English name and ISO code (upper case), or false.</summary>
    public static bool Country(double lat, double lon, Func<string> osmXml, string cacheDir, out string name, out string code)
    {
        name = code = null;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var cache = Path.Combine(cacheDir, string.Format(ci, "{0:F3}_{1:F3}.country.txt", lat, lon));
        try
        {
            if (File.Exists(cache))
            {
                var parts = File.ReadAllText(cache).Trim().Split('\t');
                if (parts.Length == 2) { code = parts[0]; name = parts[1]; return true; }
            }
            var url = string.Format(ci, "https://nominatim.openstreetmap.org/reverse?format=jsonv2&lat={0:F5}&lon={1:F5}&zoom=3&accept-language=en", lat, lon);
            using (var http = Http(20))
            {
                var json = http.GetStringAsync(url).Result;
                var n = Regex.Match(json, "\"country\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                var c = Regex.Match(json, "\"country_code\"\\s*:\\s*\"([a-zA-Z]{2})\"");
                if (c.Success)
                {
                    code = c.Groups[1].Value.ToUpperInvariant();
                    name = Names.TryGetValue(code, out var known) ? known : n.Success ? Regex.Unescape(n.Groups[1].Value) : code;
                    File.WriteAllText(cache, code + "\t" + name);
                    return true;
                }
            }
        }
        catch (Exception e) { Debug.LogWarning($"PlaceData: no answer from Nominatim for the country ({e.GetBaseException().Message}); from the map's addresses"); }
        // offline: the most common addr:country of the place's addresses
        var xml = osmXml?.Invoke();
        if (xml != null)
        {
            var best = Regex.Matches(xml, "k=\"addr:country\"\\s+v=\"([A-Za-z]{2})\"").Cast<Match>()
                .GroupBy(m => m.Groups[1].Value.ToUpperInvariant()).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (best != null)
            {
                code = best.Key;
                name = Names.TryGetValue(code, out var known) ? known : code;
                return true;
            }
        }
        return false;
    }

    // ------------------------------------------------------------------ terrain

    const string GedtmUrl = "https://s3.opengeohub.org/global/dtm/v1.2/gedtm_rf_m_30m_s_20060101_20151231_go_epsg.4326.3855_v1.2.tif";
    // from the file's directory (v1.2): where the pixel scale and tie point, the tile offsets and byte counts are; size, tile size
    const long GedtmTail = 432407644324, GedtmOffsets = 432406307428, GedtmCounts = 432405638980;
    const int GedtmWidth = 1296009, GedtmTile = 2048;
    const string GedtmCredit = "GEDTM30 v1.2 global digital terrain model (OpenGeoHub, Ho et al. 2025), CC BY 4.0";
    const string TerrariumCredit = "Terrain Tiles (Mapzen/Tilezen, AWS Open Data): includes SRTM and GMTED2010 courtesy of the U.S. Geological Survey, " +
        "3DEP, EU-DEM (Copernicus, funded by the European Union), Geoscience Australia, Open Government Licence - Canada, " +
        "and Environment Agency (UK) data; see github.com/tilezen/joerd/blob/master/docs/attribution.md";

    /// <summary>
    /// The terrain file of a place (a <see cref="TerrainHeight"/> file, "HGT1"), made the first time: a grid of 4 m over the
    /// place and 200 m around it, smoothed (15 m), relative to the ground at the centre. Null when no heights could be had.
    /// </summary>
    public static string Terrain(double lat, double lon, float radius, string cacheDir)
    {
        if (TerrainHeight.Disabled) return null;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var path = Path.Combine(cacheDir, string.Format(ci, "{0:F5}_{1:F5}_{2:F0}.height.bin.gz", lat, lon, radius));
        if (File.Exists(path)) return path;
        const float step = 4f;
        float half = radius + 200f;
        int n = Mathf.CeilToInt(2f * half / step) + 1;
        var lats = new double[n * n]; var lons = new double[n * n];
        double mLat = 111320.0, mLon = 111320.0 * Math.Cos(lat * Math.PI / 180);
        for (int k = 0; k < n; k++)
            for (int i = 0; i < n; i++)
            {
                lats[k * n + i] = lat + (-half + k * step) / mLat;
                lons[k * n + i] = lon + (-half + i * step) / mLon;
            }
        float[] h = null; string credit = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { h = Gedtm(lats, lons); credit = GedtmCredit; }
        catch (Exception e) { Debug.LogWarning($"PlaceData: GEDTM30 not read ({e.GetBaseException().Message}); the Terrain Tiles instead"); }
        if (h == null || Missing(h) > 0.5f)
        {
            try
            {
                h = Terrarium(lats, lons);
                for (int i = 0; i < h.Length; i++) h[i] = Mathf.Max(0f, h[i]);   // the tiles give the seabed: sea level
                // partly surface models in cities: bumps narrower than a block of buildings taken out, the land's slopes kept
                Opening(h, n, (int)(60f / step) | 1);
                credit = TerrariumCredit;
            }
            catch (Exception e) { Debug.LogWarning($"PlaceData: no terrain for {lat:F5}, {lon:F5} ({e.GetBaseException().Message}): the place stays flat"); return null; }
        }
        if (Missing(h) > 0.5f) { Debug.LogWarning($"PlaceData: most of {lat:F5}, {lon:F5} without heights: the place stays flat"); return null; }
        FillGaps(h, n);
        Blur(h, n, 15f / step);
        float c = h[(n / 2) * n + n / 2];
        float min = float.MaxValue, max = float.MinValue;
        for (int i = 0; i < h.Length; i++) { h[i] -= c; min = Mathf.Min(min, h[i]); max = Mathf.Max(max, h[i]); }
        Write(path, lat, lon, -half, -half, step, n, n, credit, h);
        Debug.Log($"PlaceData: terrain of {lat:F5}, {lon:F5} ({n} x {n} points, {min:F1} .. {max:F1} m around the centre) in {sw.ElapsedMilliseconds} ms from {(credit == GedtmCredit ? "GEDTM30" : "the Terrain Tiles")}");
        return path;
    }

    static float Missing(float[] h) => h.Count(float.IsNaN) / (float)Math.Max(1, h.Length);

    internal static HttpClient Http(int seconds)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(seconds) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }

    internal static byte[] Range(HttpClient http, string url, long from, long count)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Range = new RangeHeaderValue(from, from + count - 1);
                var res = http.SendAsync(req).Result;
                res.EnsureSuccessStatusCode();
                var b = res.Content.ReadAsByteArrayAsync().Result;
                if (b.Length != count) throw new IOException($"{b.Length} bytes instead of {count}");
                return b;
            }
            catch when (attempt < 3) { System.Threading.Thread.Sleep(1000 * (attempt + 1)); }
        }
    }

    /// <summary>GEDTM30 at the points (bilinear; NaN where it has no data).</summary>
    static float[] Gedtm(double[] lats, double[] lons)
    {
        using (var http = Http(180))
        {
            var tail = Range(http, GedtmUrl, GedtmTail, 72);
            double sx = BitConverter.ToDouble(tail, 0), sy = BitConverter.ToDouble(tail, 8);
            double x0 = BitConverter.ToDouble(tail, 24 + 3 * 8), y0 = BitConverter.ToDouble(tail, 24 + 4 * 8);
            int ntx = (GedtmWidth + GedtmTile - 1) / GedtmTile;
            var tiles = new Dictionary<long, float[]>();
            float[] TileOf(long ti)
            {
                if (tiles.TryGetValue(ti, out var t)) return t;
                long off = BitConverter.ToInt64(Range(http, GedtmUrl, GedtmOffsets + 8 * ti, 8), 0);
                long cnt = BitConverter.ToUInt32(Range(http, GedtmUrl, GedtmCounts + 4 * ti, 4), 0);
                var z = Range(http, GedtmUrl, off, cnt);
                var raw = new byte[GedtmTile * GedtmTile * 4];
                // zlib: a 2-byte header, then deflate
                using (var d = new DeflateStream(new MemoryStream(z, 2, z.Length - 2), CompressionMode.Decompress))
                {
                    int got = 0, r;
                    while (got < raw.Length && (r = d.Read(raw, got, raw.Length - got)) > 0) got += r;
                }
                t = new float[GedtmTile * GedtmTile];
                for (int row = 0; row < GedtmTile; row++)
                {
                    uint acc = 0;   // horizontal predictor on 32-bit words
                    for (int col = 0; col < GedtmTile; col++)
                    {
                        int i = row * GedtmTile + col;
                        acc += BitConverter.ToUInt32(raw, i * 4);
                        float v = BitConverter.Int32BitsToSingle((int)acc);
                        t[i] = v < -1000f || v > 9000f ? float.NaN : v;
                    }
                }
                return tiles[ti] = t;
            }
            float At(long col, long row)
            {
                var t = TileOf((row / GedtmTile) * ntx + col / GedtmTile);
                return t[(row % GedtmTile) * GedtmTile + col % GedtmTile];
            }
            var h = new float[lats.Length];
            for (int i = 0; i < h.Length; i++)
            {
                double c = (lons[i] - x0) / sx - 0.5, r = (y0 - lats[i]) / sy - 0.5;
                h[i] = Bilinear(At, c, r);
            }
            return h;
        }
    }

    /// <summary>The Terrain Tiles (zoom 15) at the points (bilinear).</summary>
    static float[] Terrarium(double[] lats, double[] lons)
    {
        const int z = 15; double n = 1 << z;
        var tiles = new Dictionary<(int, int), float[]>();
        using (var http = Http(60))
        {
            float[] TileOf(int tx, int ty)
            {
                if (tiles.TryGetValue((tx, ty), out var t)) return t;
                var png = http.GetByteArrayAsync($"https://s3.amazonaws.com/elevation-tiles-prod/terrarium/{z}/{tx}/{ty}.png").Result;
                var tex = new Texture2D(2, 2, TextureFormat.RGB24, false);
                try
                {
                    if (!tex.LoadImage(png)) throw new IOException("not a PNG");
                    var px = tex.GetPixels32();
                    t = new float[256 * 256];
                    for (int y = 0; y < 256; y++)
                        for (int x = 0; x < 256; x++)
                        {
                            var p = px[(255 - y) * 256 + x];   // (a texture's rows from the bottom)
                            t[y * 256 + x] = p.r * 256f + p.g + p.b / 256f - 32768f;
                        }
                }
                finally { UnityEngine.Object.DestroyImmediate(tex); }
                return tiles[(tx, ty)] = t;
            }
            float At(long x, long y) => TileOf((int)(x / 256), (int)(y / 256))[(y % 256) * 256 + x % 256];
            var h = new float[lats.Length];
            for (int i = 0; i < h.Length; i++)
            {
                double fx = (lons[i] + 180) / 360 * n;
                double fy = (1 - Math.Log(Math.Tan(lats[i] * Math.PI / 180) + 1 / Math.Cos(lats[i] * Math.PI / 180)) / Math.PI) / 2 * n;
                h[i] = Bilinear(At, fx * 256 - 0.5, fy * 256 - 0.5);
            }
            return h;
        }
    }

    static float Bilinear(Func<long, long, float> at, double c, double r)
    {
        long c0 = (long)Math.Floor(c), r0 = (long)Math.Floor(r);
        float tc = (float)(c - c0), tr = (float)(r - r0);
        float sum = 0f, w = 0f;
        void Add(long cc, long rr, float ww)
        {
            if (ww <= 0f) return;
            float v = at(cc, rr);
            if (float.IsNaN(v)) return;
            sum += v * ww; w += ww;
        }
        Add(c0, r0, (1 - tc) * (1 - tr)); Add(c0 + 1, r0, tc * (1 - tr)); Add(c0, r0 + 1, (1 - tc) * tr); Add(c0 + 1, r0 + 1, tc * tr);
        return w > 0.5f ? sum / w : float.NaN;
    }

    /// <summary>A grey opening (the lowest height within the window, then the highest of those), in place.</summary>
    public static void Opening(float[] h, int n, int size)
    {
        int r = size / 2;
        void Pass(Func<float, float, float> f, float start)
        {
            var tmp = new float[h.Length];
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    float v = start;
                    for (int d = -r; d <= r; d++) v = f(v, h[k * n + Mathf.Clamp(i + d, 0, n - 1)]);
                    tmp[k * n + i] = v;
                }
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    float v = start;
                    for (int d = -r; d <= r; d++) v = f(v, tmp[Mathf.Clamp(k + d, 0, n - 1) * n + i]);
                    h[k * n + i] = v;
                }
        }
        Pass(Mathf.Min, float.MaxValue);
        Pass(Mathf.Max, float.MinValue);
    }

    /// <summary>Points without heights filled from their neighbours, by repeated averaging (as Tools/terrain_height.py).</summary>
    public static void FillGaps(float[] h, int n)
    {
        for (int pass = 0; pass < 400; pass++)
        {
            var fill = new List<(int, float)>();
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    int j = k * n + i;
                    if (!float.IsNaN(h[j])) continue;
                    float s = 0f; int m = 0;
                    if (i > 0 && !float.IsNaN(h[j - 1])) { s += h[j - 1]; m++; }
                    if (i < n - 1 && !float.IsNaN(h[j + 1])) { s += h[j + 1]; m++; }
                    if (k > 0 && !float.IsNaN(h[j - n])) { s += h[j - n]; m++; }
                    if (k < n - 1 && !float.IsNaN(h[j + n])) { s += h[j + n]; m++; }
                    if (m > 0) fill.Add((j, s / m));
                }
            if (fill.Count == 0) break;
            foreach (var (j, v) in fill) h[j] = v;
        }
        for (int j = 0; j < h.Length; j++) if (float.IsNaN(h[j])) h[j] = 0f;
    }

    /// <summary>A Gaussian blur of <paramref name="sigma"/> grid steps, in place (edges repeated).</summary>
    public static void Blur(float[] h, int n, float sigma)
    {
        int r = Mathf.CeilToInt(sigma * 2.5f);
        var k = new float[2 * r + 1]; float sum = 0f;
        for (int d = -r; d <= r; d++) sum += k[d + r] = Mathf.Exp(-0.5f * d * d / (sigma * sigma));
        for (int d = 0; d < k.Length; d++) k[d] /= sum;
        var tmp = new float[h.Length];
        for (int row = 0; row < n; row++)
            for (int i = 0; i < n; i++)
            {
                float v = 0f;
                for (int d = -r; d <= r; d++) v += k[d + r] * h[row * n + Mathf.Clamp(i + d, 0, n - 1)];
                tmp[row * n + i] = v;
            }
        for (int row = 0; row < n; row++)
            for (int i = 0; i < n; i++)
            {
                float v = 0f;
                for (int d = -r; d <= r; d++) v += k[d + r] * tmp[Mathf.Clamp(row + d, 0, n - 1) * n + i];
                h[row * n + i] = v;
            }
    }

    /// <summary>A <see cref="TerrainHeight"/> file ("HGT1"; the format of Tools/terrain_height.py).</summary>
    public static void Write(string path, double lat0, double lon0, float x0, float z0, float step, int nx, int nz, string credit, float[] h)
    {
        var tmp = path + ".tmp";
        using (var gz = new GZipStream(File.Create(tmp), System.IO.Compression.CompressionLevel.Optimal))
        using (var w = new BinaryWriter(gz))
        {
            w.Write(Encoding.ASCII.GetBytes("HGT1"));
            w.Write(lat0); w.Write(lon0); w.Write(x0); w.Write(z0); w.Write(step); w.Write(nx); w.Write(nz);
            var c = Encoding.UTF8.GetBytes(credit ?? ""); w.Write(c.Length); w.Write(c);
            foreach (var v in h) w.Write(v);
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }
}
