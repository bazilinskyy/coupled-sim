using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Shop fronts. A map has twenty of them, 6 m wide, drawn into one texture in its region's mix (<see cref="StreetLook"/>):
/// glass fronts, painted timber ones, cafés, roller shutters and open-fronted shops, each with its own colours, door,
/// signboard (stripes where its lettering would be, no text) and goods. A wall with shops is divided into fronts of about
/// 6 m, each drawn from those twenty by its place on the map and never the same as its neighbour's (one front, the same
/// shelves under the same red board, used to run along every ground floor of a street). Over them, by region, awnings or
/// a canopy along the whole wall (the verandas of New Zealand, Australia and South Africa).
/// <para>Shops stand where OpenStreetMap maps a business within 6 m; in regions where few are mapped (Ho Chi Minh City's
/// centre has five) also in a share of the buildings along the streets.</para>
/// </summary>
public partial class OsmMapGenerator
{
    public enum ShopKind { Glass, Timber, Cafe, Shutter, Open }

    const int ShopRows = 10, ShopsPerRow = 2, ShopCount = ShopRows * ShopsPerRow;
    const float ShopWidth = 6f, OnStreetWithin = 9f;

    /// <summary>Shop fronts on the map, those in buildings without a mapped business, and awnings and canopies over them.</summary>
    public int ShopFronts, ShopsFilledIn, Canopies;

    struct Shop
    {
        public ShopKind Kind;
        public Color Board, Letters, Paint, Accent;
        public float Door;        // the door's middle across the front, 0..1
        public int Inside, Seed;  // 0 shelves, 1 clothes, 2 posters in the window, 3 a plain lit room, 4 tables
    }

    /// <summary>The region's twenty shops: the same for every map of the region, in every run.</summary>
    static Shop[] ShopsOf(StreetLook look)
    {
        int seed = 17; foreach (char c in look.Region) seed = unchecked(seed * 31 + c);
        var rng = new System.Random(seed);
        var shops = new Shop[ShopCount];
        for (int i = 0; i < ShopCount; i++)
        {
            var board = look.ShopBoards[(i + rng.Next(2)) % look.ShopBoards.Length];
            var kind = look.Shops[i % look.Shops.Length];
            float light = board.r * 0.3f + board.g * 0.6f + board.b * 0.1f;
            shops[i] = new Shop
            {
                Kind = kind, Board = board, Seed = rng.Next(1 << 20),
                Letters = light > 0.45f ? new Color(0.15f, 0.15f, 0.2f) : rng.Next(3) == 0 ? new Color(0.9f, 0.78f, 0.35f) : new Color(0.9f, 0.9f, 0.87f),
                Paint = kind == ShopKind.Timber ? Color.Lerp(board, Color.gray, 0.15f) : Color.Lerp(new Color(0.72f, 0.7f, 0.66f), board, 0.1f * rng.Next(3)),
                Accent = Color.HSVToRGB((float)rng.NextDouble(), 0.45f, 0.75f),
                Door = 0.2f + 0.6f * (float)rng.NextDouble(),
                Inside = kind == ShopKind.Cafe ? 4 : rng.Next(4),
            };
        }
        // (mixed: rows of the table's order would put shutters beside shutters)
        for (int i = ShopCount - 1; i > 0; i--) { int j = rng.Next(i + 1); (shops[i], shops[j]) = (shops[j], shops[i]); }
        return shops;
    }

    /// <summary>A part of a shop front: 0 pier or surround, 1 glass, 2 frame, 3 door's glass, 4 signboard, 5 step or low wall,
    /// 6 roller shutter, 7 the open inside. <paramref name="u"/>: metres along the front (0..6), <paramref name="v"/>: 0..1 up the storey.</summary>
    static int ShopPart(in Shop s, float u, float v)
    {
        if (v > 0.965f || u < 0.2f || u > ShopWidth - 0.2f) return 0;
        if (v > 0.8f) return v < 0.815f ? 2 : 4;
        if (v < 0.025f) return 5;
        float door = Mathf.Lerp(0.8f, ShopWidth - 0.8f, s.Door);
        switch (s.Kind)
        {
            case ShopKind.Shutter:
                return u < 0.3f || u > ShopWidth - 0.3f ? 2 : 6;
            case ShopKind.Open:
                return Mathf.Abs(u - ShopWidth / 2f) < 0.07f ? 0 : 7;
            case ShopKind.Timber:
            {
                float d = Mathf.Abs(u - door);
                if (d < 0.5f) return d > 0.44f || v < 0.2f ? 2 : 3;
                if (v < 0.27f) return 5;
                float pane = Mathf.Abs((u * 0.9f) % 1f - 0.5f);
                return v < 0.29f || pane > 0.475f || Mathf.Abs(v - 0.66f) < 0.007f || v > 0.785f ? 2 : 1;
            }
            default:
            {
                float d = Mathf.Abs(u - door);
                if (d < 0.5f) return d > 0.45f || v > 0.7f && v < 0.715f ? 2 : v < 0.7f ? 3 : 1;
                if (v < (s.Kind == ShopKind.Cafe ? 0.18f : 0.06f)) return 5;
                float pane = Mathf.Abs((u / 1.87f) % 1f - 0.5f);
                return pane > 0.487f || v > 0.788f ? 2 : 1;
            }
        }
    }

    static uint Mix(int a, int b, int c)
    {
        uint h = unchecked((uint)(a * 73856093 ^ b * 19349663 ^ c * 83492791));
        h ^= h >> 13; h *= 1274126177; return h ^ (h >> 16);
    }

    /// <summary>What shows inside a shop at a point of its front, lit (by day dimmer than the street, at night the light).</summary>
    static Color InsideShop(in Shop s, float u, float v)
    {
        var warm = new Color(1f, 0.88f, 0.7f);
        if (v > 0.72f) return warm * (0.2f + 0.3f * Mathf.Exp(-Mathf.Pow((u * 0.8f % 1f - 0.5f) * 4f, 2f)));   // the ceiling and its lights
        var back = Color.Lerp(warm, s.Accent, 0.25f) * (0.16f + 0.14f * v);
        switch (s.Inside)
        {
            case 0:   // shelves of goods, in stacks of one colour
            {
                float shelf = v * 5f; int row = (int)shelf; float y = shelf - row;
                if (y < 0.07f) return warm * 0.24f;
                int slot = (int)(u / 0.3f); uint h = Mix(slot, row, s.Seed);
                if (y > 0.35f + 0.5f * (h % 100) / 100f) return back * 0.5f;
                return Color.HSVToRGB((h >> 8) % 997 / 997f, 0.4f, 1f) * (0.14f + 0.1f * ((h >> 20) % 4) / 4f);
            }
            case 1:   // clothes on a rail, and figures in the window
            {
                int slot = (int)(u / 1.1f); uint h = Mix(slot, 1, s.Seed); float x = u / 1.1f - slot - 0.5f;
                bool figure = h % 3 != 0 && (Mathf.Abs(x) < 0.13f * (v < 0.38f ? 0.8f : 1.2f - Mathf.Abs(v - 0.47f)) && v > 0.1f && v < 0.56f || (x * x + (v - 0.61f) * (v - 0.61f) * 9f) < 0.007f);
                if (figure) return (v > 0.57f ? new Color(0.8f, 0.75f, 0.7f) : Color.HSVToRGB((h >> 6) % 97 / 97f, 0.35f, 0.4f + 0.5f * (h >> 16 & 7) / 7f)) * 0.42f;
                if (v > 0.25f && v < 0.52f) { uint g = Mix((int)(u / 0.09f), 2, s.Seed); return Color.HSVToRGB(g % 97 / 97f, 0.3f, 0.3f + 0.6f * (g >> 8 & 7) / 7f) * 0.2f; }
                return back;
            }
            case 2:   // large plain posters in the window
            {
                int slot = (int)(u / 1.5f); uint h = Mix(slot, 3, s.Seed); float x = u / 1.5f - slot;
                if (h % 4 != 0 && x > 0.14f && x < 0.86f && v > 0.2f && v < 0.64f)
                    return Color.Lerp(s.Accent, Color.HSVToRGB((h >> 8) % 97 / 97f, 0.4f, 0.8f), 0.5f) * (v > 0.5f || ((h >> 4) & 1) == 0 ? 0.42f : 0.3f);
                return back;
            }
            case 4:   // tables, chairs and lamps over them
            {
                int slot = (int)(u / 1.3f); float x = u / 1.3f - slot - 0.5f;
                if (Mathf.Abs(x) < 0.27f && v > 0.25f && v < 0.265f || Mathf.Abs(x) < 0.02f && v < 0.25f) return warm * 0.08f;
                if (Mathf.Abs(Mathf.Abs(x) - 0.38f) < 0.05f && v < 0.33f) return new Color(0.1f, 0.07f, 0.05f);
                return back + new Color(0.6f, 0.45f, 0.25f) * Mathf.Exp(-(x * x * 40f + (v - 0.55f) * (v - 0.55f) * 160f));
            }
            default:  // a room with a counter
                if (v < 0.3f && u > ShopWidth * 0.35f && u < ShopWidth * 0.8f) return Color.Lerp(s.Accent, Color.gray, 0.5f) * (v > 0.28f ? 0.3f : 0.16f);
                return back;
        }
    }

    /// <summary>A shop front's colour by day.</summary>
    static Color ShopPixel(in Shop s, float u, float v, System.Random r)
    {
        switch (ShopPart(s, u, v))
        {
            case 1: case 3:
            {
                // (the street reflected in the lower part, the sky above it, a faint diagonal sheen)
                var refl = v < 0.45f ? new Color(0.09f, 0.095f, 0.1f) : new Color(0.13f, 0.15f, 0.18f) + new Color(0.05f, 0.06f, 0.08f) * v;
                float sheen = (u * 0.33f + v * 0.6f) % 1f < 0.06f ? 0.05f : 0f;
                return Noise(refl + InsideShop(s, u, v) * 0.8f + Color.white * sheen, r, 0.02f);
            }
            case 2: return s.Kind == ShopKind.Timber ? s.Paint * 0.9f : new Color(0.2f, 0.21f, 0.22f);
            case 4:
            {
                // the board, with stripes where the lettering would be
                float y = (v - 0.815f) / 0.15f, x = u - 0.7f;
                if (y > 0.32f && y < 0.72f && x > 0f && x < 2.2f + (s.Seed % 5) * 0.5f)
                {
                    int letter = (int)(x / 0.24f); uint h = Mix(letter, 5, s.Seed); float w = x / 0.24f - letter;
                    if (h % 6 != 0 && w < 0.45f + 0.3f * (h >> 8 & 3) / 3f && y < 0.55f + 0.17f * (h >> 12 & 1)) return Noise(Color.Lerp(s.Board, s.Letters, 0.75f), r, 0.04f);
                }
                return Noise(s.Board, r, 0.05f);
            }
            case 5: return v < 0.025f ? Noise(new Color(0.48f, 0.47f, 0.45f), r, 0.08f)
                : Noise(s.Kind == ShopKind.Timber ? s.Paint * (Mathf.Abs((u * 0.9f) % 1f - 0.5f) > 0.42f || v > 0.24f || v < 0.06f ? 1.05f : 0.85f) : s.Paint * 0.8f, r, 0.05f);
            case 6:
            {
                var steel = (s.Seed & 3) == 0 ? Color.Lerp(s.Board, Color.gray, 0.45f) : new Color(0.52f, 0.53f, 0.53f);
                float rib = v * 32f % 1f;
                return Noise(steel * (rib < 0.25f ? 0.72f : 0.95f) * (0.9f + 0.1f * v), r, 0.06f);
            }
            case 7: return Noise(InsideShop(s, u, v) * (0.75f + 0.5f * (1f - v)), r, 0.03f);
            default: return Noise(s.Paint, r, 0.06f);
        }
    }

    static float ShopHeight(in Shop s, float u, float v)
    {
        switch (ShopPart(s, u, v))
        {
            case 1: return -0.1f;
            case 2: return -0.05f;
            case 3: return s.Kind == ShopKind.Timber ? -0.2f : -0.12f;
            case 4: return 0.06f;
            case 5: return v < 0.025f ? 0.03f : -0.02f;
            case 6: return v * 32f % 1f < 0.25f ? -0.1f : -0.08f;
            case 7: return -0.2f;
            default: return 0f;
        }
    }

    Material _shopMat;
    readonly MeshBuilder _shopMb = new MeshBuilder();
    readonly List<(Vector3 a, Vector3 b, Vector3 n, float depth, int swatch)> _canopies = new List<(Vector3, Vector3, Vector3, float, int)>();

    Material ShopMaterial()
    {
        if (_shopMat != null) return _shopMat;
        var look = Look; var shops = ShopsOf(look);
        int w = BayPx * GroundBays, h = BayPx * ShopRows;
        // (which shop a pixel lies in, metres along its front, and up its storey)
        T At<T>(int x, int y, Func<Shop, float, float, T> f)
        {
            int half = x * ShopsPerRow / w;
            return f(shops[y / BayPx * ShopsPerRow + half], (x - half * w / ShopsPerRow + 0.5f) * ShopsPerRow * ShopWidth / w, (y % BayPx + 0.5f) / BayPx);
        }
        var tag = look.Region.Replace(' ', '_');
        var m = Mat("Shop fronts", Color.white, 0.35f, TexRect("shops_" + tag, w, h, (x, y, r) => At(x, y, (s, u, v) => ShopPixel(s, u, v, r))));
        if (_assets != null && _assets.FacadeTemplate != null && !_noRelief)
        {
            var (nrm, hgt, occ) = Relief("shops_" + tag, w, h, 3f / BayPx, (x, y) => At(x, y, (s, u, v) => ShopHeight(s, u, v)));
            m.shader = _assets.FacadeTemplate.shader;
            m.SetTexture("_BumpMap", nrm); m.SetFloat("_BumpScale", 1f); m.EnableKeyword("_NORMALMAP");
            m.SetTexture("_ParallaxMap", hgt); m.SetFloat("_Parallax", 0.02f); m.EnableKeyword("_PARALLAXMAP");
            m.SetTexture("_OcclusionMap", occ); m.SetFloat("_OcclusionStrength", 1f); m.EnableKeyword("_OCCLUSIONMAP");
        }
        // at night two in three are lit behind their glass; the shutters are down and dark
        m.SetTexture("_EmissionMap", TexRect("shop_lights_" + tag, w, h, (x, y, r) => At(x, y, (s, u, v) =>
        {
            int part = ShopPart(s, u, v);
            return s.Seed % 3 == 0 || (part != 1 && part != 3 && part != 7) ? Color.black : InsideShop(s, u, v);
        })));
        m.SetColor("_EmissionColor", Color.black);
        m.EnableKeyword("_EMISSION");
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        NightMaterials.Add(m);
        return _shopMat = m;
    }

    /// <summary>Whether shops are filled in on a building without a mapped business: a share of the region's buildings, by the
    /// building's number, not churches, houses, garages and the like.</summary>
    public static bool FillsShops(StreetLook look, string type, uint seed)
    {
        if (look.ShopShare <= 0f || (type != null && (NoShops.Contains(type) || _houseKinds.Contains(type) && type != "residential"))) return false;
        return (seed >> 9) % 1000 < look.ShopShare * 1000f;
    }

    static readonly HashSet<string> NoShops = new HashSet<string>
        { "church", "cathedral", "mosque", "temple", "religious", "school", "kindergarten", "university", "college", "hospital", "government", "museum",
          "garage", "garages", "carport", "roof", "shed", "warehouse", "industrial", "parking", "public", "civic", "train_station", "dormitory" };

    /// <summary>How far in front of a wall's point the nearest carriageway's edge is, in metres; negative when there is none
    /// within 12 m, or it lies beside or behind the wall.</summary>
    float ToCarriageway(V2 q, V2 outward)
    {
        if (!InCarriageway(q, 12f, 0f, out var edge)) return -1f;
        var d = edge - q; float len = d.Length();
        return len < 0.05f ? 0f : V2.Dot(d / len, outward) > 0.6f ? len : -1f;
    }

    /// <summary>Whether a wall from a to b, facing <paramref name="outward"/>, stands along a street.</summary>
    bool OnStreet(V2 a, V2 b, V2 outward)
    {
        float d = ToCarriageway((a + b) / 2f, outward);
        return d >= 0f && d <= OnStreetWithin;
    }

    /// <summary>
    /// The ground floor of a wall as shop fronts: its pieces (polygons in one upright plane whose outside is
    /// <paramref name="n"/>, from the ground to GroundFloorHeight) cut into fronts of about 6 m, and what hangs over them.
    /// </summary>
    void ShopWall(List<Vector3[]> pieces, Vector3 n, bool filledIn)
    {
        var along = Vector3.Cross(n, Vector3.up).normalized;   // to the right, seen from the street
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var poly in pieces) foreach (var p in poly) { float t = Vector3.Dot(p, along); lo = Mathf.Min(lo, t); hi = Mathf.Max(hi, t); }
        float width = hi - lo; if (width < 0.05f) return;
        int fronts = Mathf.Max(1, Mathf.RoundToInt(width / ShopWidth));
        float each = width / fronts;
        float scale = width < 3.5f ? 1f / ShopWidth : 1f / each;   // (a short wall: the start of a front, not one squeezed into it)
        var some = pieces[0][0]; var origin = some - along * Vector3.Dot(some, along); origin.y = 0f;
        int before = -1;
        for (int i = 0; i < fronts; i++)
        {
            float t0 = lo + i * each, t1 = t0 + each;
            var mid = origin + along * ((t0 + t1) / 2f);
            int shop = (int)(Rand(mid, 21) * ShopCount) % ShopCount;
            if (shop == before) shop = (shop + 7) % ShopCount;
            before = shop;
            int row = shop / ShopsPerRow, half = shop % ShopsPerRow; float area = 0f; int first = _shopMb.V.Count;
            foreach (var whole in pieces)
            {
                var poly = ClipAlong(ClipAlong(whole, along, t0, true), along, t1, false);
                if (poly.Count < 3) continue;
                bool turned = Vector3.Dot(Newell(poly), n) < 0f;
                area += Newell(poly).magnitude / 2f;
                int k = _shopMb.V.Count;
                foreach (var p in poly)
                {
                    _shopMb.V.Add(p);
                    float u = Mathf.Clamp((Vector3.Dot(p, along) - t0) * scale, 0.004f, 0.996f), v = Mathf.Clamp(p.y / GroundFloorHeight, 0.004f, 0.996f);
                    _shopMb.UV.Add(new Vector2((half + u) / ShopsPerRow, (row + v) / ShopRows));
                }
                for (int j = 1; j + 1 < poly.Count; j++) { _shopMb.T.Add(k); _shopMb.T.Add(turned ? k + j + 1 : k + j); _shopMb.T.Add(turned ? k + j : k + j + 1); }
            }
            if (_shopMb.V.Count > first) _fronts.Add((first, _shopMb.V.Count, row, origin + along * t0, origin + along * t1));
            if (area < 0.7f * each * GroundFloorHeight) { if (area > 0f) ShopFronts++; continue; }   // (a gap, or a low wall: nothing hangs there)
            ShopFronts++; if (filledIn) ShopsFilledIn++;
            if (each >= 2.5f) Canopy(origin + along * t0, origin + along * t1, n, shop);
        }
    }

    /// <summary>The awning or canopy over one shop front, where the pavement has room for it: 0.7 m short of the kerb, where
    /// the lamps and posts stand.</summary>
    void Canopy(Vector3 a, Vector3 b, Vector3 n, int shop)
    {
        var look = Look; var outward = new V2(n.x, n.z);
        bool veranda = look.Verandas > 0f && Rand(new Vector3(Mathf.Round(a.x / 25f), 0f, Mathf.Round(a.z / 25f)), 31) < look.Verandas;   // (a stretch of street at a time)
        if (!veranda && Rand((a + b) / 2f, 33) >= look.Awnings) return;
        float room = float.MaxValue;
        foreach (var p in new[] { a, (a + b) / 2f, b })
        {
            // (no carriageway in front: a square or a pedestrian street)
            float d = ToCarriageway(new V2(p.x, p.z), outward);
            if (d >= 0f) room = Mathf.Min(room, d);
        }
        float depth = Mathf.Min(veranda ? 2.8f : 1.2f, room - 0.7f);
        if (depth < 0.7f) return;
        _canopies.Add((a, b, n, veranda ? depth : -depth, shop % 8));
    }

    readonly List<(int from, int to, int row, Vector3 a, Vector3 b)> _fronts = new List<(int, int, int, Vector3, Vector3)>();

    /// <summary>How far the ground at a wall's piece stands above the foot of its building, which stands on the lowest ground
    /// under its walls (BuildingLifts).</summary>
    float GroundAboveFoot(Vector3 a, Vector3 b)
    {
        if (Terrain == null) return 0f;
        var mid = (a + b) / 2f;
        return Mathf.Max(Terrain.At(a.x, a.z), Terrain.At(mid.x, mid.z), Terrain.At(b.x, b.z)) - (BuildingLifts.At(mid.x, mid.z) ?? Terrain.At(mid.x, mid.z));
    }

    /// <summary>Where on its picture (0 the foot, 1 the top) a point y above a building's foot of a shop front lies, with the
    /// ground there <paramref name="rise"/> above the foot; <paramref name="plain"/>: no room for a front above the ground.</summary>
    public static float ShopV(float y, float rise, out bool plain)
    {
        rise = Mathf.Max(0f, rise); plain = GroundFloorHeight - rise < 2f;
        return Mathf.Clamp(plain ? 0.3f + 0.3f * y / GroundFloorHeight : (y - rise) / (GroundFloorHeight - rise), 0.004f, 0.996f);
    }

    /// <summary>
    /// The shop fronts in a street that climbs, once the buildings' heights are known: each from its own pavement up to its
    /// signboard, as shops step up a hill (they were sunk into the pavement on London's and Wellington's slopes, some with
    /// only the board showing). Where less than 2 m of the storey is left above the ground it is plain wall.
    /// </summary>
    void FrontsOnSlopes()
    {
        foreach (var (from, to, row, a, b) in _fronts)
        {
            float rise = GroundAboveFoot(a, b);
            if (rise < 0.1f) continue;
            bool plain = false;
            for (int i = from; i < to; i++)
            {
                float v = ShopV(_shopMb.V[i].y, rise, out plain), u = _shopMb.UV[i].x;
                // (plain: the painted wall at the front's edge)
                if (plain) { float half = Mathf.Floor(Mathf.Min(u, 0.999f) * ShopsPerRow); u = (half + 0.004f + 0.02f * (u * ShopsPerRow - half)) / ShopsPerRow; }
                _shopMb.UV[i] = new Vector2(u, (row + v) / ShopRows);
            }
            if (plain) ShopsUnderGround++;
        }
    }

    /// <summary>Shop fronts left out as the street has climbed past them.</summary>
    public int ShopsUnderGround;

    /// <summary>The awnings and canopies, once every building's height on the terrain is known: they hang at their wall's
    /// height, which the ground under their outer edge does not have.</summary>
    void EmitCanopies(Transform buildings)
    {
        if (_canopies.Count == 0) return;
        var cloth = new MeshBuilder(); var slabs = new MeshBuilder();
        foreach (var (a0, b0, n, reach, swatch) in _canopies)
        {
            Vector3 a = a0, b = b0; float depth = Mathf.Abs(reach);
            var mid = (a + b) / 2f - n * 0.05f; float lift = 0f;
            if (Terrain != null)
            {
                lift = BuildingLifts.At(mid.x, mid.z) ?? Terrain.At(mid.x, mid.z);
                // (a wall on a slope: the ground at this front so far above the building's foot that it would hang too low)
                if (GroundAboveFoot(a - n * 0.05f, b - n * 0.05f) > 0.45f) continue;
                // (a wall inside another building, whose own wall hides it: the canopy would stick out of that one)
                var before = (a + b) / 2f + n * 0.3f;
                if (BuildingLifts.Inside(before.x, before.z)) continue;
            }
            Vector3 up = Vector3.up, foot = up * lift;
            void Both(MeshBuilder mb, Vector3 p, Vector3 q, Vector3 r, Vector3 s, Vector2 up0, Vector2 uq, Vector2 ur, Vector2 us) { mb.Quad(p, q, r, s, up0, uq, ur, us); mb.Quad(s, r, q, p, us, ur, uq, up0); }
            if (reach < 0f)
            {
                var along = (b - a).normalized; a += along * 0.25f; b -= along * 0.25f;
                float u = (swatch + 0.5f) / 8f, len = (b - a).magnitude / 0.6f;
                Vector3 A = a + foot + up * 2.62f + n * 0.07f, B = b + foot + up * 2.62f + n * 0.07f, A1 = a + foot + up * 2.36f + n * depth, B1 = b + foot + up * 2.36f + n * depth;
                Both(cloth, A1, A, B, B1, new Vector2(u, 0f), new Vector2(u, 0f), new Vector2(u, len), new Vector2(u, len));
                Both(cloth, A1 - up * 0.2f, A1, B1, B1 - up * 0.2f, new Vector2(u, 0f), new Vector2(u, 0f), new Vector2(u, len), new Vector2(u, len));
            }
            else
            {
                // a flat canopy with a deep edge, level over the whole front
                Vector3 A = a + foot + up * 3.05f, B = b + foot + up * 3.05f, A1 = A + n * depth, B1 = B + n * depth, t = up * 0.32f;
                Vector2 z = Vector2.zero;
                slabs.Quad(A, A1, B1, B, z, z, z, z);                          // underside
                slabs.Quad(A1 + t, A + t, B + t, B1 + t, z, z, z, z);          // top
                slabs.Quad(A1, A1 + t, B1 + t, B1, z, z, z, z);                // edge
                slabs.Quad(A, A + t, A1 + t, A1, z, z, z, z); slabs.Quad(B1, B1 + t, B + t, B, z, z, z, z);
            }
            Canopies++;
        }
        // eight awnings: four plain, four striped (the stripes go along the wall)
        var boards = Look.ShopBoards;
        var tex = TexRect("awnings_" + Look.Region.Replace(' ', '_'), 256, 32, (x, y, r) =>
        {
            int k = x / 32; var c = Color.Lerp(boards[k % boards.Length], Color.gray, 0.12f);
            return Noise(k % 2 == 1 && y < 16 ? new Color(0.85f, 0.84f, 0.8f) : c, r, 0.05f);
        });
        Emit(buildings, ShopCanopies + " (awnings)", cloth, Mat("Awnings", Color.white, 0.05f, tex), false);
        Emit(buildings, ShopCanopies, slabs, Mat("Shop canopy", new Color(0.74f, 0.74f, 0.72f), 0.2f), false);
    }
    const string ShopCanopies = "Shop canopies";

    /// <summary>The part of a polygon beyond (or before) a place along a direction.</summary>
    static List<Vector3> ClipAlong(IReadOnlyList<Vector3> poly, Vector3 along, float at, bool beyond)
    {
        var res = new List<Vector3>();
        for (int i = 0; i < poly.Count; i++)
        {
            Vector3 p = poly[i], q = poly[(i + 1) % poly.Count];
            float dp = (Vector3.Dot(p, along) - at) * (beyond ? 1f : -1f), dq = (Vector3.Dot(q, along) - at) * (beyond ? 1f : -1f);
            if (dp >= 0f) res.Add(p);
            if (dp > 0f && dq < 0f || dp < 0f && dq > 0f) res.Add(Vector3.Lerp(p, q, dp / (dp - dq)));
        }
        return res;
    }

    /// <summary>A polygon's normal, twice its area long.</summary>
    static Vector3 Newell(IReadOnlyList<Vector3> poly)
    {
        var s = Vector3.zero;
        for (int i = 1; i + 1 < poly.Count; i++) s += Vector3.Cross(poly[i] - poly[0], poly[i + 1] - poly[0]);
        return s;
    }
}
