using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using CoupledSim.Maps;
using UnityEngine;

/// <summary>
/// The terrain of a city map (StreamingAssets/Maps/{map}.height.bin.gz from Tools/terrain_height.py: the Dutch AHN, or
/// open terrain tiles elsewhere): heights in metres relative to the ground at the map's centre. After the map is built
/// flat, <see cref="Apply"/> lifts it onto the terrain: the generated surfaces vertex by vertex (walls stay vertical,
/// as their top and bottom share a position), every placed object (trees, lamps, signs, props, parked cars) by the
/// height at its foot, the paths of traffic and pedestrians, and bridges straight between their ends instead of
/// down into the valley. <c>-flatTerrain</c> keeps maps flat.
/// </summary>
public sealed class TerrainHeight
{
    float _x0, _z0, _step;
    int _nx, _nz;
    float[] _h;
    public string Credit;
    public float Min, Max;

    public static bool Disabled => Array.IndexOf(CommandLine.Args, "-flatTerrain") >= 0;

    /// <summary>A map's terrain: by its name (StreamingAssets/Maps), or a full path to the file.</summary>
    public static TerrainHeight Load(string map, GeoProjection proj)
    {
        if (Disabled || string.IsNullOrEmpty(map)) return null;
        var path = Path.IsPathRooted(map) ? map : Path.Combine(Application.streamingAssetsPath, "Maps", map + ".height.bin.gz");
        if (!File.Exists(path)) return null;
        var t = new TerrainHeight();
        using (var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress))
        using (var r = new BinaryReader(new BufferedStream(gz)))
        {
            if (new string(r.ReadChars(4)) != "HGT1") { Debug.LogWarning("TerrainHeight: unknown file " + path); return null; }
            double lat0 = r.ReadDouble(), lon0 = r.ReadDouble();
            t._x0 = r.ReadSingle(); t._z0 = r.ReadSingle(); t._step = r.ReadSingle();
            t._nx = r.ReadInt32(); t._nz = r.ReadInt32();
            t.Credit = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
            t._h = new float[t._nx * t._nz];
            t.Min = float.MaxValue; t.Max = float.MinValue;
            for (int i = 0; i < t._h.Length; i++) { var v = r.ReadSingle(); t._h[i] = v; t.Min = Mathf.Min(t.Min, v); t.Max = Mathf.Max(t.Max, v); }
            // made for another centre: shift the grid (the maps' centres rarely change; a shift is enough over a map)
            if (Math.Abs(lat0 - proj.Lat0) > 1e-9 || Math.Abs(lon0 - proj.Lon0) > 1e-9)
            {
                proj.ToLocal(lat0, lon0, out var dx, out var dz);
                t._x0 += (float)dx; t._z0 += (float)dz;
            }
        }
        return t;
    }

    /// <summary>Takes out bumps narrower than <paramref name="width"/> m (a morphological opening: the lowest height within
    /// half that distance, then the highest of those): structures an elevation model kept, such as a paved dome several
    /// metres high beside a street in Tokyo; hills and slopes wider than that stay as they are.</summary>
    public void RemoveBumps(float width)
    {
        int k = Mathf.RoundToInt(width / 2f / _step);
        if (k < 1) return;
        var a = Filter(_h, k, true);
        _h = Filter(a, k, false);
        Min = float.MaxValue; Max = float.MinValue;
        foreach (var v in _h) { Min = Mathf.Min(Min, v); Max = Mathf.Max(Max, v); }
    }

    /// <summary>Smooths the terrain with a Gaussian of standard deviation <paramref name="sigma"/> m (along x, then z; the
    /// grid's edge repeated beyond it): after <see cref="RemoveBumps"/>, whose flat-topped result meets the slopes in kinks,
    /// so a road over a crest bends gently instead of at an edge.</summary>
    public void Smooth(float sigma)
    {
        int r = Mathf.CeilToInt(3f * sigma / _step);
        if (r < 1) return;
        var w = new float[2 * r + 1];
        for (int k = -r; k <= r; k++) w[k + r] = Mathf.Exp(-0.5f * (k * _step / sigma) * (k * _step / sigma));
        var tmp = new float[_h.Length]; var dst = new float[_h.Length];
        for (int j = 0; j < _nz; j++)
            for (int i = 0; i < _nx; i++)
            {
                float a = 0f, s = 0f;
                for (int k = -r; k <= r; k++) { int ii = Mathf.Clamp(i + k, 0, _nx - 1); a += w[k + r] * _h[j * _nx + ii]; s += w[k + r]; }
                tmp[j * _nx + i] = a / s;
            }
        for (int j = 0; j < _nz; j++)
            for (int i = 0; i < _nx; i++)
            {
                float a = 0f, s = 0f;
                for (int k = -r; k <= r; k++) { int jj = Mathf.Clamp(j + k, 0, _nz - 1); a += w[k + r] * tmp[jj * _nx + i]; s += w[k + r]; }
                dst[j * _nx + i] = a / s;
            }
        _h = dst;
        Min = float.MaxValue; Max = float.MinValue;
        foreach (var v in _h) { Min = Mathf.Min(Min, v); Max = Mathf.Max(Max, v); }
    }

    // the lowest (or highest) value within k cells, along x then z (a square window)
    float[] Filter(float[] src, int k, bool min)
    {
        var tmp = new float[src.Length]; var dst = new float[src.Length];
        for (int j = 0; j < _nz; j++)
            for (int i = 0; i < _nx; i++)
            {
                float v = src[j * _nx + i];
                for (int d = Math.Max(0, i - k); d <= Math.Min(_nx - 1, i + k); d++) { float w = src[j * _nx + d]; v = min ? Math.Min(v, w) : Math.Max(v, w); }
                tmp[j * _nx + i] = v;
            }
        for (int j = 0; j < _nz; j++)
            for (int i = 0; i < _nx; i++)
            {
                float v = tmp[j * _nx + i];
                for (int d = Math.Max(0, j - k); d <= Math.Min(_nz - 1, j + k); d++) { float w = tmp[d * _nx + i]; v = min ? Math.Min(v, w) : Math.Max(v, w); }
                dst[j * _nx + i] = v;
            }
        return dst;
    }

    /// <summary>Height (m) at a scene position; the grid's edge beyond it.</summary>
    public float At(float x, float z)
    {
        float fx = Mathf.Clamp((x - _x0) / _step, 0f, _nx - 1.001f), fz = Mathf.Clamp((z - _z0) / _step, 0f, _nz - 1.001f);
        int i = (int)fx, j = (int)fz;
        float tx = fx - i, tz = fz - j;
        float a = _h[j * _nx + i], b = _h[j * _nx + i + 1], c = _h[(j + 1) * _nx + i], d = _h[(j + 1) * _nx + i + 1];
        return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
    }

    // ---- roads: smooth profiles

    /// <summary>
    /// Smooths the terrain along the roads before the map is lifted onto it. A road's profile (the terrain every 2 m along
    /// it) loses its humps narrower than about 60 m (a morphological opening: the lowest over 30 m either side, then the
    /// highest of that): where the elevation model has no ground (under a viaduct) its gaps were filled from the
    /// embankments beside the road, which made humps on the road; slopes and dips stay. Then a gentle smoothing
    /// (8 m), and the result goes into the grid across the road and 3 m beside it, fading into the terrain within 10 m.
    /// </summary>
    public void SmoothRoads(List<(List<Vector2> line, float width)> roads, List<(List<Vector2> line, float width)> keep = null, bool perRoad = false)
    {
        // only on flat maps (less than 12 m between the lowest and highest ground): there a hump on a road is a gap in the
        // model; on hilly maps it may be a real crest, which the opening would shave off. perRoad (a map with corridors,
        // kilometres long, rising or falling slowly): each road whose own course varies by less than 12 m
        if (roads == null || roads.Count == 0 || (Max - Min >= 12f && !perRoad)) return;
        var sum = new float[_h.Length]; var wsum = new float[_h.Length]; var wmax = new float[_h.Length];
        // cells within 12 m of the lines to keep (bridges and their ramps) stay as they are
        var fixedCells = new bool[_h.Length];
        if (keep != null)
            foreach (var (line, width) in keep)
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    float d = Vector2.Distance(line[i], line[i + 1]); int n = Mathf.Max(1, Mathf.CeilToInt(d / 2f));
                    float r = width / 2f + 12f;
                    for (int k = 0; k <= n; k++)
                    {
                        var p = Vector2.Lerp(line[i], line[i + 1], k / (float)n);
                        int i0 = Mathf.Max(0, Mathf.FloorToInt((p.x - r - _x0) / _step)), i1 = Mathf.Min(_nx - 1, Mathf.CeilToInt((p.x + r - _x0) / _step));
                        int j0 = Mathf.Max(0, Mathf.FloorToInt((p.y - r - _z0) / _step)), j1 = Mathf.Min(_nz - 1, Mathf.CeilToInt((p.y + r - _z0) / _step));
                        for (int j = j0; j <= j1; j++) for (int ii = i0; ii <= i1; ii++) fixedCells[j * _nx + ii] = true;
                    }
                }
        const float ds = 2f; const int open = 15; const float sigma = 4f;   // samples: 30 m, 8 m
        var gauss = new float[9];
        for (int k = 0; k < gauss.Length; k++) gauss[k] = Mathf.Exp(-0.5f * k * k / (sigma * sigma));
        var pts = new List<Vector2>();
        foreach (var (line, width) in roads)
        {
            pts.Clear();
            for (int i = 0; i + 1 < line.Count; i++)
            {
                float d = Vector2.Distance(line[i], line[i + 1]);
                int n = Mathf.Max(1, Mathf.CeilToInt(d / ds));
                for (int k = 0; k < n; k++) pts.Add(Vector2.Lerp(line[i], line[i + 1], k / (float)n));
            }
            pts.Add(line[line.Count - 1]);
            int m = pts.Count;
            if (m < 3) continue;
            var raw = new float[m]; var ero = new float[m]; var opened = new float[m]; var prof = new float[m];
            for (int i = 0; i < m; i++) raw[i] = At(pts[i].x, pts[i].y);
            if (perRoad) { float lo = float.MaxValue, hi = float.MinValue; for (int i = 0; i < m; i++) { lo = Mathf.Min(lo, raw[i]); hi = Mathf.Max(hi, raw[i]); } if (hi - lo >= 12f) continue; }
            for (int i = 0; i < m; i++) { float v = float.MaxValue; for (int k = Mathf.Max(0, i - open); k <= Mathf.Min(m - 1, i + open); k++) v = Mathf.Min(v, raw[k]); ero[i] = v; }
            for (int i = 0; i < m; i++) { float v = float.MinValue; for (int k = Mathf.Max(0, i - open); k <= Mathf.Min(m - 1, i + open); k++) v = Mathf.Max(v, ero[k]); opened[i] = v; }
            for (int i = 0; i < m; i++)
            {
                float a = 0f, w = 0f;
                for (int k = -8; k <= 8; k++) { int j = i + k; if (j < 0 || j >= m) continue; float g = gauss[Mathf.Abs(k)]; a += g * opened[j]; w += g; }
                prof[i] = a / w;
            }
            float inner = width / 2f + 3f, outer = width / 2f + 10f;
            for (int i = 0; i < m; i++)
            {
                var p = pts[i];
                int i0 = Mathf.Max(0, Mathf.FloorToInt((p.x - outer - _x0) / _step)), i1 = Mathf.Min(_nx - 1, Mathf.CeilToInt((p.x + outer - _x0) / _step));
                int j0 = Mathf.Max(0, Mathf.FloorToInt((p.y - outer - _z0) / _step)), j1 = Mathf.Min(_nz - 1, Mathf.CeilToInt((p.y + outer - _z0) / _step));
                for (int j = j0; j <= j1; j++)
                    for (int ii = i0; ii <= i1; ii++)
                    {
                        float dx = _x0 + ii * _step - p.x, dz = _z0 + j * _step - p.y;
                        float d = Mathf.Sqrt(dx * dx + dz * dz);
                        if (d >= outer) continue;
                        float w = d <= inner ? 1f : 1f - (d - inner) / (outer - inner);
                        int c = j * _nx + ii;
                        // (the nearer samples count most)
                        float wn = w / (1f + d);
                        sum[c] += wn * prof[i]; wsum[c] += wn; wmax[c] = Mathf.Max(wmax[c], w);
                    }
            }
        }
        int changed = 0; float most = 0f;
        for (int c = 0; c < _h.Length; c++)
        {
            if (wsum[c] <= 0f || fixedCells[c]) continue;
            float v = Mathf.Lerp(_h[c], sum[c] / wsum[c], wmax[c]);
            if (Mathf.Abs(v - _h[c]) > 0.05f) { changed++; most = Mathf.Max(most, Mathf.Abs(v - _h[c])); }
            _h[c] = v;
        }
        Debug.Log($"TerrainHeight: {roads.Count} road profiles smoothed ({changed} cells moved more than 5 cm, at most {most:F1} m)");
    }

    /// <summary>
    /// Levels the ground across roads that lean too far to one side: where a road runs along a slope, the model's ground rose
    /// up to 6 m from one edge of the carriageway to the other (a parkway in New York, the trunk roads by Boulder), as
    /// <see cref="SmoothRoads"/> leaves roads on hills alone. From 10 % on (wholly from 20 %) the ground across the road
    /// comes to the height of its middle, and fades into the terrain 1 to 5 m beside it. Each point of the grid goes by the
    /// road nearest to it, so two carriageways side by side keep their own heights. Returns the points moved over 0.5 m.
    /// </summary>
    public int LevelAcrossRoads(List<(List<Vector2> line, float width)> roads)
    {
        const float ds = 2f, flat = 1f, fade = 4f;
        var edge = new float[_h.Length]; var target = new float[_h.Length]; var share = new float[_h.Length];
        for (int c = 0; c < edge.Length; c++) edge[c] = flat + fade;
        var pts = new List<Vector2>();
        foreach (var (line, width) in roads)
        {
            pts.Clear();
            for (int i = 0; i + 1 < line.Count; i++)
            {
                float d = Vector2.Distance(line[i], line[i + 1]); int n = Mathf.Max(1, Mathf.CeilToInt(d / ds));
                for (int k = 0; k < n; k++) pts.Add(Vector2.Lerp(line[i], line[i + 1], k / (float)n));
            }
            pts.Add(line[line.Count - 1]);
            int m = pts.Count; float half = width / 2f;
            var lean = new float[m];
            for (int i = 0; i < m; i++)
            {
                var dir = (pts[Mathf.Min(i + 1, m - 1)] - pts[Mathf.Max(i - 1, 0)]).normalized; var side = new Vector2(dir.y, -dir.x) * half;
                float mid = At(pts[i].x, pts[i].y), l = At(pts[i].x - side.x, pts[i].y - side.y), r = At(pts[i].x + side.x, pts[i].y + side.y);
                lean[i] = Mathf.Clamp01((Mathf.Max(Mathf.Abs(l - mid), Mathf.Abs(r - mid)) / half - 0.1f) / 0.1f);
            }
            float reach = half + flat + fade;
            for (int i = 0; i < m; i++)
            {
                // (eased in and out along the road, over 10 m)
                float s = 0f; for (int k = -5; k <= 5; k++) if (i + k >= 0 && i + k < m) s = Mathf.Max(s, lean[i + k] * (1f - Mathf.Abs(k) / 6f));
                var p = pts[i]; float mid = At(p.x, p.y);
                int i0 = Mathf.Max(0, Mathf.CeilToInt((p.x - reach - _x0) / _step)), i1 = Mathf.Min(_nx - 1, Mathf.FloorToInt((p.x + reach - _x0) / _step));
                int j0 = Mathf.Max(0, Mathf.CeilToInt((p.y - reach - _z0) / _step)), j1 = Mathf.Min(_nz - 1, Mathf.FloorToInt((p.y + reach - _z0) / _step));
                for (int j = j0; j <= j1; j++)
                    for (int ii = i0; ii <= i1; ii++)
                    {
                        float dx = _x0 + ii * _step - p.x, dz = _z0 + j * _step - p.y, d = Mathf.Sqrt(dx * dx + dz * dz) - half;
                        int c = j * _nx + ii;
                        if (d < edge[c]) { edge[c] = d; target[c] = mid; share[c] = s; }
                    }
            }
        }
        int moved = 0;
        for (int c = 0; c < edge.Length; c++)
        {
            if (share[c] <= 0f) continue;
            float v = Mathf.Lerp(_h[c], target[c], share[c] * Mathf.Clamp01(1f - (edge[c] - flat) / fade));
            if (Mathf.Abs(v - _h[c]) > 0.5f) moved++;
            _h[c] = v;
        }
        return moved;
    }

    /// <summary>Moves the ground along a line of points (about a metre apart) up, or down, to their heights: fully within
    /// <paramref name="full"/> m of the line and less over <paramref name="fade"/> m more; never where
    /// <paramref name="keep"/> says so.</summary>
    public void Shape(List<Vector2> line, List<float> heights, float full, float fade, bool up, Func<float, float, bool> keep)
    {
        float reach = full + fade;
        int i0 = Mathf.Max(0, Mathf.FloorToInt((line.Min(p => p.x) - reach - _x0) / _step)), i1 = Mathf.Min(_nx - 1, Mathf.CeilToInt((line.Max(p => p.x) + reach - _x0) / _step));
        int j0 = Mathf.Max(0, Mathf.FloorToInt((line.Min(p => p.y) - reach - _z0) / _step)), j1 = Mathf.Min(_nz - 1, Mathf.CeilToInt((line.Max(p => p.y) + reach - _z0) / _step));
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                var q = new Vector2(_x0 + i * _step, _z0 + j * _step);
                float best = reach * reach; int near = -1;
                for (int k = 0; k < line.Count; k++) { float d2 = (line[k] - q).sqrMagnitude; if (d2 < best) { best = d2; near = k; } }
                if (near < 0 || keep(q.x, q.y)) continue;
                int c = j * _nx + i;
                float h = Mathf.Lerp(heights[near], _h[c], (Mathf.Sqrt(best) - full) / fade);
                if (up ? h > _h[c] : h < _h[c]) _h[c] = h;
            }
    }

    // the middles of roads lowered under bridges, by 8 m cells, and how far from them the ground's surface stays under them
    readonly Dictionary<long, List<(Vector2 p, float reach)>> _lowered = new Dictionary<long, List<(Vector2, float)>>();
    const float LoweredCell = 8f;

    /// <summary>
    /// Keeps the ground's surface (not the terrain) under a road along these points, to one step of the terrain's grid beside
    /// it. Where a bridge ends right beside the road under it, the slope between the two grid points there stood in the
    /// road's lane, and vehicles caught on it (Boulcott Street under The Terrace in Wellington).
    /// </summary>
    public void KeepGroundUnder(IEnumerable<Vector2> middle, float half)
    {
        float reach = half + _step + 0.1f; int r = Mathf.CeilToInt(reach / LoweredCell);
        foreach (var p in middle)
            for (int x = -r; x <= r; x++)
                for (int z = -r; z <= r; z++)
                {
                    long k = CellKey(Mathf.FloorToInt(p.x / LoweredCell) + x, Mathf.FloorToInt(p.y / LoweredCell) + z);
                    if (!_lowered.TryGetValue(k, out var l)) _lowered[k] = l = new List<(Vector2, float)>();
                    l.Add((p, reach));
                }
    }

    // points of lowered roads' own surfaces (cm)
    readonly HashSet<(int, int)> _level = new HashSet<(int, int)>();
    static (int, int) Cm(float x, float z) => (Mathf.RoundToInt(x * 100f), Mathf.RoundToInt(z * 100f));

    /// <summary>
    /// Keeps a point of a lowered road's surface no higher than the road's middle there. Where a bridge ends right beside the
    /// road under it, the road's edge lay on the slope up to the bridge, and its surface rose across the lane (2.4 m on
    /// Wellington's motorway under Everton Terrace, where cars climbed up through the street above). By point, as the
    /// street above may begin over the road's edge: that one stays up.
    /// </summary>
    public void KeepLevel(Vector3 p) => _level.Add(Cm(p.x, p.z));

    /// <summary>The height of the lowered road by a place, or infinity when none is.</summary>
    float LoweredRoadAt(float x, float z)
    {
        if (!_lowered.TryGetValue(CellKey(Mathf.FloorToInt(x / LoweredCell), Mathf.FloorToInt(z / LoweredCell)), out var l)) return float.PositiveInfinity;
        float best = float.MaxValue; var near = Vector2.zero; var q = new Vector2(x, z);
        foreach (var (p, reach) in l) { float d2 = (p - q).sqrMagnitude; if (d2 < reach * reach && d2 < best) { best = d2; near = p; } }
        return best < float.MaxValue ? At(near.x, near.y) : float.PositiveInfinity;
    }

    // ---- bridges: their decks run straight from one end's ground to the other's

    struct Bridge { public Vector2 A, B; public float HalfWidth, HA, HB; public int Layer; public bool OpenEnd, Ramp; }
    readonly List<Bridge> _bridges = new List<Bridge>();
    // the pieces whose footprint may reach into each 16 m cell, in the order they were added (Lift asks for every vertex
    // of the map: over all pieces Boulder and Eindhoven, with their corridors' bridges, took minutes to be lifted)
    readonly Dictionary<long, List<int>> _bridgeCells = new Dictionary<long, List<int>>();
    const float BridgeCell = 16f;
    /// <summary>How far past its deck's edge a bridge's own surface stays at the deck's height (m): the ends of its road's
    /// surface, cut square or slanting, reach past the deck there. (Such a corner went down to the ground under the bridge
    /// and the surface tilted across the deck, 6 m on The Terrace in Wellington.)</summary>
    public const float DeckCorner = 4f;
    // (not x << 32 ^ z: a long's hash is its halves xor-ed, so x ^ z, the same for a whole diagonal of cells)
    static long CellKey(int x, int z) => x * 4000037L + z;

    void AddPiece(Bridge b)
    {
        int n = _bridges.Count;
        _bridges.Add(b);
        float r = b.HalfWidth + 0.1f + (b.Layer > 0 ? DeckCorner : 0f);
        int x0 = Mathf.FloorToInt((Mathf.Min(b.A.x, b.B.x) - r) / BridgeCell), x1 = Mathf.FloorToInt((Mathf.Max(b.A.x, b.B.x) + r) / BridgeCell);
        int z0 = Mathf.FloorToInt((Mathf.Min(b.A.y, b.B.y) - r) / BridgeCell), z1 = Mathf.FloorToInt((Mathf.Max(b.A.y, b.B.y) + r) / BridgeCell);
        for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                if (!_bridgeCells.TryGetValue(CellKey(x, z), out var l)) _bridgeCells[CellKey(x, z)] = l = new List<int>();
                l.Add(n);
            }
    }

    /// <summary>A bridge from its line; <paramref name="layer"/> 1 and up: above other roads or the ground: it lifts only the geometry
    /// of its own layer (the generator's "... bridge L{layer}" meshes and that layer's lines), not what passes under it (nor
    /// other decks stacked over or under it). Layer 0: a bridge over water or a small valley, lifting everything on it. With
    /// <paramref name="openEnd"/> it ends square at its last point, where the ground goes on (a ramp's foot: its round end, as
    /// wide as the road, held the road beyond it at the foot's height, a step up a hill). A <paramref name="ramp"/> only
    /// raises: where the ground beside its foot is higher, the ground stays (it lay 1 m under a street in Sao Paulo).</summary>
    public void AddBridge(List<Vector2> line, float width, int layer = 0, float? startHeight = null, float? endHeight = null, bool openEnd = false, bool ramp = false)
    {
        if (line.Count < 2) return;
        float ha = startHeight ?? At(line[0].x, line[0].y), hb = endHeight ?? At(line[line.Count - 1].x, line[line.Count - 1].y);
        float total = 0f; for (int i = 0; i + 1 < line.Count; i++) total += Vector2.Distance(line[i], line[i + 1]);
        float run = 0f;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            float seg = Vector2.Distance(line[i], line[i + 1]);
            AddPiece(new Bridge { A = line[i], B = line[i + 1], HalfWidth = width / 2f + 1.5f,
                HA = Mathf.Lerp(ha, hb, total > 0 ? run / total : 0), HB = Mathf.Lerp(ha, hb, total > 0 ? (run + seg) / total : 1), Layer = Mathf.Max(0, layer), OpenEnd = openEnd && i + 2 == line.Count, Ramp = ramp });
            run += seg;
        }
    }

    /// <summary>The height to lift a point by: the terrain, or a bridge deck's where one passes over it: bridges of layer 0 for
    /// every point, elevated ones only for points of their own <paramref name="layer"/> (their decks).</summary>
    public float Lift(float x, float z) => Lift(x, z, 0);

    /// <summary>How far the base ground ("Ground ...") lies under the map's surfaces (m).</summary>
    public float GroundDrop = 0.15f;

    /// <summary>Whether a piece of deck lies over a point: how far (squared) from its middle, and its height there.</summary>
    static bool Over(in Bridge b, Vector2 p, out float d2, out float h)
    {
        var ab = b.B - b.A; float l2 = ab.sqrMagnitude;
        float t = l2 > 1e-6f ? Vector2.Dot(p - b.A, ab) / l2 : 0f;
        bool beyond = b.OpenEnd && t > 1f;
        t = Mathf.Clamp01(t);
        d2 = (b.A + ab * t - p).sqrMagnitude; h = Mathf.Lerp(b.HA, b.HB, t);
        return !beyond && d2 < b.HalfWidth * b.HalfWidth;
    }

    /// <summary>The height of the lowest raised deck over a point, or up to <paramref name="beside"/> m (at most
    /// <see cref="DeckCorner"/>) beside it; null where there is none.</summary>
    public float? DeckOver(float x, float z, float beside = 0f)
    {
        if (!_bridgeCells.TryGetValue(CellKey(Mathf.FloorToInt(x / BridgeCell), Mathf.FloorToInt(z / BridgeCell)), out var near)) return null;
        var p = new Vector2(x, z); float? low = null;
        foreach (var i in near)
        {
            var b = _bridges[i];
            if (b.Layer == 0) continue;
            b.HalfWidth += beside;
            if (Over(b, p, out _, out float h) && (low == null || h < low)) low = h;
        }
        return low;
    }

    public float Lift(float x, float z, int layer)
    {
        if (!_bridgeCells.TryGetValue(CellKey(Mathf.FloorToInt(x / BridgeCell), Mathf.FloorToInt(z / BridgeCell)), out var near)) return At(x, z);
        var p = new Vector2(x, z);
        // the nearest piece of deck (a bridge is in pieces of a few metres, each with its own slope: the first whose
        // footprint holds the point gave the height at its end to points over the next piece, a metre off on a slope)
        float? own = null, any = null; float ownD = float.MaxValue, anyD = float.MaxValue; bool ramp = false;
        foreach (var i in near)
        {
            var b = _bridges[i];
            if (b.Layer != 0 && b.Layer != layer) continue;
            if (!Over(b, p, out float d2, out float h)) continue;
            if (b.Layer == layer && layer > 0) { if (d2 < ownD) { ownD = d2; own = h; } }   // the point's own deck first
            else if (d2 < anyD) { anyD = d2; any = h; ramp = b.Ramp; }
        }
        if (own.HasValue)
        {
            // (decks of one layer that overlap, side by side where a bridge forks: from one's height to the other's across
            // the overlap; vehicles stood at the 0.5 m between two slip roads' decks)
            float sum = 0f, weights = 0f;
            foreach (var i in near)
            {
                var b = _bridges[i];
                if (b.Layer != layer || !Over(b, p, out float d2, out float h) || Mathf.Abs(h - own.Value) >= 1.5f) continue;
                float w = 1f - Mathf.Sqrt(d2) / b.HalfWidth; w *= w;
                sum += w * h; weights += w;
            }
            return weights > 1e-6f ? sum / weights : own.Value;
        }
        if (layer > 0)
        {
            float gap = DeckCorner; float? edge = null;
            foreach (var i in near)
            {
                var b = _bridges[i];
                if (b.Layer != layer) continue;
                Over(b, p, out float d2, out float h); float d = Mathf.Sqrt(d2) - b.HalfWidth;
                if (d < gap) { gap = d; edge = h; }
            }
            if (edge.HasValue) return edge.Value;
        }
        if (any.HasValue) return ramp ? Mathf.Max(any.Value, At(x, z)) : any.Value;
        return At(x, z);
    }

    /// <summary>The height of the map's base ground at a point, as its two triangles a square (from corner to corner) lie on
    /// the terrain: on a slope that curves, a little off the terrain's own height there.</summary>
    public float GroundFace(float x, float z, float origin, float square)
    {
        float u = (x - origin) / square, v = (z - origin) / square;
        float x0 = origin + Mathf.Floor(u) * square, z0 = origin + Mathf.Floor(v) * square;
        u -= Mathf.Floor(u); v -= Mathf.Floor(v);
        float a = Lift(x0, z0, 0), c = Lift(x0 + square, z0 + square, 0);
        return v >= u ? a + (Lift(x0, z0 + square, 0) - a) * v + (c - Lift(x0, z0 + square, 0)) * u
                      : a + (Lift(x0 + square, z0, 0) - a) * u + (c - Lift(x0 + square, z0, 0)) * v;
    }

    const float ClearCell = 2f;

    /// <summary>Part of the map's buildings (under its "Buildings" object: walls, roofs, cornices, passages, lettering).</summary>
    static bool InBuildings(Transform t)
    {
        for (var a = t; a != null; a = a.parent) if (a.name == "Buildings") return true;
        return false;
    }

    /// <summary>
    /// Cuts the poles of an object on a bridge off at a height, in its deck: the traffic lights' poles reach 3 m into the
    /// ground (for slopes), and hung out of the bridge over the road below. Upright parts of their own only, from the top.
    /// </summary>
    static void CutPoles(Transform thing, float y)
    {
        foreach (var r in thing.GetComponentsInChildren<MeshRenderer>())
        {
            var b = r.bounds; var t = r.transform;
            if (b.min.y >= y - 0.05f || b.max.y <= y + 0.5f || t.childCount > 0 || t == thing) continue;
            var up = t.InverseTransformDirection(Vector3.up);
            int k = Mathf.Abs(up.x) > 0.99f ? 0 : Mathf.Abs(up.y) > 0.99f ? 1 : Mathf.Abs(up.z) > 0.99f ? 2 : -1;
            if (k < 0) continue;
            float top = b.max.y; var s = t.localScale;
            s[k] *= (top - y) / b.size.y; t.localScale = s;
            t.position += Vector3.up * (top - r.bounds.max.y);
        }
    }

    /// <summary>The level of the far ground (OsmMapGenerator.EmitFarGround) at a scene point: the terrain at the map's edge,
    /// going over into the lowest ground further out.</summary>
    float FarLevel(OsmMapGenerator gen, float x, float z) => Mathf.Lerp(Min - 0.5f, Lift(x, z, 0) - GroundDrop, gen.FarGroundFollow(x, z));

    /// <summary>The far ground's height at one of its corners: its level there, but past the map's edge no higher than its
    /// level anywhere on the faces around the corner (they are up to hundreds of metres long: between two corners a face
    /// cut through a dip, and rose over the outskirts' ground and roads there).</summary>
    float FarLevelUnder(OsmMapGenerator gen, float x, float z)
    {
        float y = FarLevel(gen, x, z);
        if (!gen.HasOutskirts) return y;
        var (edge, before, after) = gen.FarGroundRing(x, z);
        if (after <= 0f) return y;
        var from = new Vector2(edge.x, edge.y); var o = new Vector2(x, z) - from; float at = o.magnitude;
        o /= at;
        var along = new Vector2(-o.y, o.x);
        for (int k = 0; k <= 12; k++)
        {
            float d = Mathf.Lerp(before, after, k / 12f);
            for (int s = -2; s <= 2; s++) { var q = from + o * d + along * (6f * s); y = Mathf.Min(y, FarLevel(gen, q.x, q.y)); }
        }
        return y;
    }

    /// <summary>Lifts a map built flat onto the terrain.</summary>
    public void Apply(Transform root, OsmMapGenerator gen)
    {
        int meshes = 0, objects = 0, placed = 0, nonFinite = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long lastMs = 0, liftMs = 0, normalsMs = 0, colliderMs = 0;
        long Lap() { long t = clock.ElapsedMilliseconds, d = t - lastMs; lastMs = t; return d; }
        // the surfaces things stand on (not buildings), to set each placed object on the one under it afterwards
        var surfaces = new HashSet<Collider>();
        foreach (var go in gen.EmittedMeshes)
            if (go != null && go.TryGetComponent<Collider>(out var c) && !go.name.StartsWith("Buildings") && !go.name.StartsWith("Roofs") && go.name != "Cornices") surfaces.Add(c);
        float? SurfaceNear(Vector3 p, float expected)
        {
            float? best = null;
            foreach (var h in Physics.RaycastAll(new Vector3(p.x, expected + 3f, p.z), Vector3.down, 10f, ~0, QueryTriggerInteraction.Ignore))
                if (surfaces.Contains(h.collider) && (best == null || Mathf.Abs(h.point.y - expected) < Mathf.Abs(best.Value - expected))) best = h.point.y;
            return best;
        }
        var things = new List<(Transform t, float offset, bool onSurface)>();
        void Collect(Transform t)
        {
            if (gen.EmittedMeshes.Contains(t.gameObject)) return;
            if (t.name == "Horizon land") return;   // (at its own heights: OsmMapGenerator.EmitHorizon)
            if (t != root && t.GetComponents<Component>().Length > 1)
            {
                // how high above the surface under it the flat map placed it (on the pavement, the road, the ground)
                var p = t.position;
                // (a traffic light's head hangs metres up, and the head over the road some way from its pole: by the pole's foot)
                bool post = gen.Feet.TryGetValue(t, out var foot);
                var s0 = post ? SurfaceNear(new Vector3(foot.X, 0f, foot.Y), 0.05f) : SurfaceNear(p, p.y - 0.05f);
                things.Add((t, s0.HasValue ? p.y - s0.Value : 0f, s0.HasValue && (post || p.y - s0.Value < 1.5f)));
                return;
            }
            for (int i = 0; i < t.childCount; i++) Collect(t.GetChild(i));
        }
        Physics.SyncTransforms();
        Collect(root);
        long collectMs = Lap();
        // a map with corridors (roads cut into slopes, on embankments): near a car road the ground stays under the nearest
        // road's lower edge, so the 10 m ground tiles, straight between their corners, do not rise through the asphalt
        Dictionary<long, (float d2, float low)> clearance = null;
        if (gen.Area != null)
        {
            clearance = new Dictionary<long, (float, float)>();
            foreach (var r in gen.Roads)
            {
                if (r.Bridge || r.Line == null) continue;
                float reach = r.Width / 2f + 8f; int rc = Mathf.CeilToInt(reach / ClearCell);
                for (int i = 0; i + 1 < r.Line.Count; i++)
                {
                    var a = r.Line[i]; var b = r.Line[i + 1];
                    var dir = b - a; dir.y = 0f; float len = dir.magnitude; if (len < 0.01f) continue; dir /= len;
                    var side = new Vector3(dir.z, 0f, -dir.x) * (r.Width / 2f);
                    for (float d = 0f; d <= len; d += 2f)
                    {
                        var c = a + dir * d;
                        float low = Mathf.Min(At(c.x, c.z), Mathf.Min(At(c.x + side.x, c.z + side.z), At(c.x - side.x, c.z - side.z))) - GroundDrop;
                        int cx = Mathf.FloorToInt(c.x / ClearCell), cz = Mathf.FloorToInt(c.z / ClearCell);
                        for (int dz = -rc; dz <= rc; dz++) for (int dx = -rc; dx <= rc; dx++)
                        {
                            float d2 = (dx * dx + dz * dz) * ClearCell * ClearCell;
                            if (d2 > reach * reach) continue;
                            long k = CellKey(cx + dx, cz + dz);
                            if (!clearance.TryGetValue(k, out var e) || d2 < e.d2) clearance[k] = (d2, low);
                        }
                    }
                }
            }
        }
        int sunk = 0, flat = 0;
        void Visit(Transform t)
        {
            if (gen.EmittedMeshes.Contains(t.gameObject))
            {
                var mf = t.GetComponent<MeshFilter>();
                if (OsmMapGenerator.IsPassageLining(t.name)) return;   // (built at its final height)
                if (mf != null && mf.sharedMesh != null)
                {
                    Lap();
                    var m = mf.sharedMesh;
                    var v = m.vertices;
                    var l2w = t.localToWorldMatrix; var w2l = t.worldToLocalMatrix;
                    // the distant surroundings (a few big triangles): flat, under the lowest ground of the map
                    bool surroundings = t.name.StartsWith("Surroundings");
                    // the far ground beyond: from the height of the map's edge down to that level within 1.5 km
                    bool farGround = t.name == "Far ground";
                    bool beyondMap = t.name == "Ground beyond the map";
                    // the ground a little under the streets: its 10 m tiles cut corners on slopes the streets follow more closely
                    // (on a map with corridors also the parks and grass, just above the ground: under the roads through them)
                    bool ground = t.name == "Ground" || t.name.StartsWith("Ground ") || (clearance != null && t.name == "Green areas");
                    float extra = ground ? -GroundDrop : 0f;
                    bool outskirts = t.name == "Ground outskirts";
                    // lawns, bare earth: never under the ground they lie on (it showed through them in patches on curved slopes)
                    bool overlay = gen.GroundSquare > 0f && (t.name == "Ground lawn" || t.name == "Ground soil" || t.name.StartsWith("Ground open") || t.name == "Green areas");
                    // a building as one piece, by its own lift (BuildingLifts): by the terrain under each vertex its walls bent
                    bool building = InBuildings(t);
                    int layer = 0;
                    int bl = t.name.LastIndexOf(" bridge L", StringComparison.Ordinal);
                    if (bl >= 0) int.TryParse(t.name.Substring(bl + 9), out layer);
                    for (int i = 0; i < v.Length; i++)
                    {
                        var w = l2w.MultiplyPoint3x4(v[i]);
                        float flatY = w.y;
                        float follow = farGround ? gen.FarGroundFollow(w.x, w.z) : 0f;
                        if ((farGround || beyondMap) && gen.HorizonSink(w.x, w.z) > 1f) sunk++;
                        if (farGround || beyondMap) flat++;
                        w.y += surroundings ? Min - 0.5f
                            : farGround ? (follow > 0f ? FarLevelUnder(gen, w.x, w.z) : Min - 0.5f) - gen.HorizonSink(w.x, w.z)
                            : (building ? gen.BuildingLifts.At(w.x, w.z) : null) ?? Lift(w.x, w.z, layer) + extra - (beyondMap ? gen.HorizonSink(w.x, w.z) : 0f);
                        // (the outskirts' ground: its rim down into the far ground, or the photo of the surroundings)
                        if (outskirts) w.y = Mathf.Lerp(w.y, Mathf.Min(w.y, FarLevel(gen, w.x, w.z)) - 4f, gen.OutskirtsEdge(w.x, w.z));
                        if (overlay) w.y = Mathf.Max(w.y, l2w.MultiplyPoint3x4(v[i]).y + GroundFace(w.x, w.z, gen.GroundOrigin, gen.GroundSquare) - GroundDrop);
                        if (ground && clearance != null && clearance.TryGetValue(CellKey(Mathf.FloorToInt(w.x / ClearCell), Mathf.FloorToInt(w.z / ClearCell)), out var under))
                            w.y = Mathf.Min(w.y, under.low + (t.name == "Green areas" ? 0.006f : 0f));
                        if (layer == 0 && !ground && _level.Count > 0 && _level.Contains(Cm(w.x, w.z))) w.y = Mathf.Min(w.y, flatY + LoweredRoadAt(w.x, w.z));
                        if (ground && _lowered.Count > 0) w.y = Mathf.Min(w.y, LoweredRoadAt(w.x, w.z) - GroundDrop);
                        var lifted = w2l.MultiplyPoint3x4(w);
                        if (float.IsFinite(lifted.x) && float.IsFinite(lifted.y) && float.IsFinite(lifted.z)) v[i] = lifted;
                        else nonFinite++;
                    }
                    m.vertices = v;
                    liftMs += Lap();
                    if (t.name != "Grass blades") m.RecalculateNormals();   // (the blades keep their upward normals: lit as the lawn under them)
                    m.RecalculateBounds();
                    normalsMs += Lap();
                    var mc = t.GetComponent<MeshCollider>();
                    if (mc != null) { mc.sharedMesh = null; mc.sharedMesh = m; }
                    colliderMs += Lap();
                    meshes++;
                }
                return;
            }
            for (int i = 0; i < t.childCount; i++) Visit(t.GetChild(i));
        }
        Visit(root);
        if (gen.HorizonReach > 0f) Debug.Log($"TerrainHeight: {sunk} of {flat} vertices of the flat ground around the map under the land on the horizon");
        // placed objects (anything with more than a Transform: trees, lamps, signs, props, parked cars) moved as a whole:
        // onto the lifted surface that was under them (the ground follows the terrain in 10 m tiles, so the terrain's
        // own height at an object's foot can be off it by a fraction of a metre on slopes), else by the terrain there
        Lap();
        Physics.SyncTransforms();
        foreach (var (t, offset, onSurface) in things)
        {
            var p = t.position;
            int deck = gen.OnDecks.TryGetValue(t, out var on) ? on : 0;
            var at = gen.Feet.TryGetValue(t, out var foot) ? new Vector3(foot.X, p.y, foot.Y) : p;
            float lifted = p.y + ((InBuildings(t) ? gen.BuildingLifts.At(p.x, p.z) : null) ?? Lift(at.x, at.z, deck));
            var s1 = onSurface ? SurfaceNear(at, lifted - offset) : null;
            if (deck > 0 && s1.HasValue && Mathf.Abs(s1.Value - (lifted - offset)) > 1f) s1 = null;   // (past the deck's edge: the ground far under it)
            t.position = new Vector3(p.x, s1.HasValue ? s1.Value + offset : lifted, p.z);
            if (deck > 0) CutPoles(t, t.position.y - p.y - 0.2f);
            objects++;
            if (s1.HasValue) placed++;
        }
        long objectsMs = Lap();
        void LiftLine(List<Vector3> line, int layer) { for (int i = 0; i < line.Count; i++) { var q = line[i]; line[i] = new Vector3(q.x, q.y + Lift(q.x, q.z, layer), q.z); } }
        foreach (var r in gen.Roads) LiftLine(r.Line, r.BridgeLayer);
        foreach (var l in gen.CyclePaths) LiftLine(l, gen.BridgeLines.TryGetValue(l, out var ly) ? ly : 0);
        foreach (var l in gen.Pavements) LiftLine(l, gen.BridgeLines.TryGetValue(l, out var ly) ? ly : 0);
        if (nonFinite > 0) Debug.LogWarning($"TerrainHeight: {nonFinite} vertices not lifted (the terrain gave no number there)");
        Debug.Log($"TerrainHeight: map lifted onto the terrain ({Min:F1} .. {Max:F1} m around the centre; {meshes} surfaces, {objects} objects ({placed} set on the surface under them, {gen.OnDecks.Count} on raised bridges), {_bridges.Count} bridge segments) in {clock.Elapsed.TotalSeconds:F1} s: {Credit}");
        Debug.Log($"TerrainHeight: seconds for the objects' places {collectMs / 1000f:F1}, the surfaces' heights {liftMs / 1000f:F1}, their normals {normalsMs / 1000f:F1}, their colliders {colliderMs / 1000f:F1}, the objects set down {objectsMs / 1000f:F1}");
    }
}
