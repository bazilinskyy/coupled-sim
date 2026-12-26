using System.Collections.Generic;

/// <summary>
/// What a region's streets look like, in one table: the walls of its buildings, their windows, and how many of its pitched
/// roofs are metal sheet. A map takes the row of its country (<see cref="LookOf"/>); a country without a row of its own
/// takes its wider region's, and the last row is for the rest of the world. Every row was set by looking at dashcam
/// footage of a city there: towers of flats with balconies in São Paulo, Montevideo, Cairo and Ho Chi Minh City, dusty beige
/// render in Cairo, stock brick and white stucco in London, brown brick and grey stone in Montreal, painted white walls in
/// Stellenbosch and New Zealand.
/// </summary>
public partial class OsmMapGenerator
{
    /// <summary>One region's row in the table.</summary>
    public sealed class StreetLook
    {
        public string Region;
        /// <summary>The wall kinds (WallKinds) its buildings are drawn from: a building's id picks one, repeats weigh them.
        /// Buildings known to be from before 1940 are drawn from the first three.</summary>
        public int[] Walls;
        /// <summary>The windows of buildings over 30 m, null: glass and window bands as everywhere (StyleFor).</summary>
        public WindowStyle[] Towers;
        /// <summary>The windows of buildings over two floors that are not offices and whose year is not known, null: as StyleFor.</summary>
        public WindowStyle[] Blocks;
        /// <summary>Whether sash windows (Classic, Tall) are built there; elsewhere pairs and bands instead.</summary>
        public bool Sash = true;
        /// <summary>The share of pitched roofs in metal sheet where OpenStreetMap maps no material; negative: by latitude (RoofMaterial).</summary>
        public float MetalRoofs = -1f;
    }

    const WindowStyle Wc = WindowStyle.Classic, Wt = WindowStyle.Tall, Wr = WindowStyle.Ribbon, Wp = WindowStyle.Pair, Wg = WindowStyle.Glass, Wb = WindowStyle.Balcony;

    static readonly StreetLook
        LowCountries = new StreetLook { Region = "Low Countries", Walls = new[] { 0, 1, 1, 1, 2, 3 } },
        BritishIsles = new StreetLook { Region = "British Isles", Walls = new[] { 13, 6, 13, 13, 11, 0, 6, 1 }, Towers = new[] { Wr, Wg, Wp, Wg }, Blocks = new[] { Wt, Wc, Wt, Wp, Wc } },
        UnitedStates = new StreetLook { Region = "United States", Walls = new[] { 3, 4, 0, 3, 4, 1 } },
        Canadian = new StreetLook { Region = "Canada", Walls = new[] { 1, 11, 0, 1, 4, 0, 3, 11 }, Towers = new[] { Wr, Wp, Wg, Wr, Wc }, Blocks = new[] { Wc, Wt, Wp, Wc } },
        Australasia = new StreetLook { Region = "Australia and New Zealand", Walls = new[] { 6, 3, 0, 4, 6, 10, 3, 1 }, Towers = new[] { Wr, Wp, Wg, Wr, Wb }, Blocks = new[] { Wr, Wp, Wt, Wc } },
        SouthernAfrica = new StreetLook { Region = "Southern Africa", Walls = new[] { 6, 6, 3, 6, 10, 6, 0, 9 }, Blocks = new[] { Wc, Wp, Wb, Wt } },
        MediterraneanLook = new StreetLook { Region = "Mediterranean", Walls = new[] { 5, 5, 7, 9, 6, 3, 7, 4 } },
        NileValley = new StreetLook { Region = "Egypt", Walls = new[] { 10, 10, 11, 10, 9, 10, 4, 12 }, Towers = new[] { Wb, Wb, Wp, Wr }, Blocks = new[] { Wb, Wb, Wp }, Sash = false },
        WhitewashedLook = new StreetLook { Region = "North Africa and the Middle East", Walls = new[] { 6, 6, 6, 9, 3, 5, 4 } },
        NordicLook = new StreetLook { Region = "Nordic countries", Walls = new[] { 9, 7, 8, 3, 0, 6, 4, 1 } },
        CentralEuropeLook = new StreetLook { Region = "Central Europe", Walls = new[] { 3, 9, 6, 8, 4, 3, 7, 5 } },
        French = new StreetLook { Region = "France", Walls = new[] { 9, 6, 3, 3, 4, 5 } },
        Andes = new StreetLook { Region = "Andes", Walls = new[] { 6, 6, 10, 12, 6, 12, 7, 9 }, Towers = new[] { Wb, Wp, Wr }, Blocks = new[] { Wp, Wb, Wp }, Sash = false, MetalRoofs = 0.1f },
        SouthernCone = new StreetLook { Region = "Brazil and the River Plate", Walls = new[] { 11, 10, 6, 10, 4, 3, 9, 6 }, Towers = new[] { Wb, Wb, Wr, Wp, Wb, Wg }, Blocks = new[] { Wb, Wp, Wb, Wr }, Sash = false },
        LatinAmericaLook = new StreetLook { Region = "Latin America", Walls = new[] { 5, 7, 8, 9, 6, 4, 3, 7 } },
        SouthEastAsia = new StreetLook { Region = "South-East Asia", Walls = new[] { 6, 10, 9, 6, 3, 4, 10, 8 }, Towers = new[] { Wb, Wg, Wr, Wb }, Blocks = new[] { Wb, Wp, Wb }, Sash = false, MetalRoofs = 0.35f },
        EastAsiaLook = new StreetLook { Region = "East Asia", Walls = new[] { 4, 6, 3, 4, 6, 8, 4 } },
        Japanese = new StreetLook { Region = "Japan", Walls = new[] { 4, 6, 3, 10, 6, 11, 4 }, Sash = false },
        EastAfrica = new StreetLook { Region = "East Africa", Walls = new[] { 10, 3, 4, 10, 6, 3, 11 }, Towers = new[] { Wr, Wp, Wg, Wr }, Blocks = new[] { Wp, Wb, Wr }, Sash = false },
        RestOfTheWorld = new StreetLook { Region = "elsewhere", Walls = new[] { 3, 3, 4, 3, 4, 3, 6, 9 } };

    static readonly Dictionary<string, StreetLook> _looks = new Dictionary<string, StreetLook>
    {
        ["Netherlands"] = LowCountries, ["Belgium"] = LowCountries,
        ["United Kingdom"] = BritishIsles, ["Ireland"] = BritishIsles,
        ["United States"] = UnitedStates, ["Canada"] = Canadian,
        ["Australia"] = Australasia, ["New Zealand"] = Australasia,
        ["South Africa"] = SouthernAfrica, ["Namibia"] = SouthernAfrica, ["Botswana"] = SouthernAfrica,
        ["Egypt"] = NileValley, ["France"] = French,
        ["Peru"] = Andes, ["Bolivia"] = Andes, ["Ecuador"] = Andes,
        ["Brazil"] = SouthernCone, ["Uruguay"] = SouthernCone, ["Argentina"] = SouthernCone, ["Paraguay"] = SouthernCone,
        ["Vietnam"] = SouthEastAsia, ["Laos"] = SouthEastAsia, ["Thailand"] = SouthEastAsia, ["Cambodia"] = SouthEastAsia,
        ["Malaysia"] = SouthEastAsia, ["Philippines"] = SouthEastAsia, ["Indonesia"] = SouthEastAsia,
        ["Japan"] = Japanese,
        ["Kenya"] = EastAfrica, ["Uganda"] = EastAfrica, ["Tanzania"] = EastAfrica, ["Rwanda"] = EastAfrica, ["Ethiopia"] = EastAfrica,
    };

    /// <summary>The row of the table for a country ("" or an unknown one: the rest of the world's).</summary>
    public static StreetLook LookOf(string country)
    {
        country = country ?? "";
        if (_looks.TryGetValue(country, out var look)) return look;
        if (Mediterranean.Contains(country)) return MediterraneanLook;
        if (Whitewashed.Contains(country)) return WhitewashedLook;
        if (Nordic.Contains(country)) return NordicLook;
        if (CentralEurope.Contains(country)) return CentralEuropeLook;
        if (LatinAmerica.Contains(country)) return LatinAmericaLook;
        if (EastAsia.Contains(country)) return EastAsiaLook;
        return RestOfTheWorld;
    }

    /// <summary>The map's row.</summary>
    StreetLook Look => LookOf(_map.Country);

    /// <summary>
    /// A building's windows as its region builds them: <see cref="StyleFor"/>'s (by year, height and type) where the region
    /// has no windows of its own, and always for churches, houses and buildings whose year is known (towers excepted: the
    /// year does not say whether a tower is glass).
    /// </summary>
    public static WindowStyle WindowsFor(StreetLook look, int year, float height, string type, uint seed)
    {
        var usual = StyleFor(year, height, type, seed);
        if (usual == WindowStyle.Church || usual == WindowStyle.House) return usual;
        uint pick = seed >> 12;   // (StyleFor uses the seed's low bits)
        bool old = year > 0 && year < 1945;
        if (height > 30f && !old && look.Towers != null) return look.Towers[pick % (uint)look.Towers.Length];
        bool office = type == "office" || type == "commercial" || type == "retail" || type == "hotel" || type == "university";
        if (year == 0 && !office && height > 7.5f && height <= 30f && look.Blocks != null) return look.Blocks[pick % (uint)look.Blocks.Length];
        if (!look.Sash && (usual == WindowStyle.Classic || usual == WindowStyle.Tall)) return pick % 2 == 0 ? WindowStyle.Pair : WindowStyle.Ribbon;
        return usual;
    }

    /// <summary>
    /// A part of a façade with balconies (<see cref="WindowStyle.Balcony"/>): of each four bays two are one recessed balcony
    /// with a parapet or, on every other floor pair, a railing and glass doors behind it; one has a window, and one a small
    /// window with the box of an air conditioner under it on some floors.
    /// 0 wall, 1 glass, 2 frame, 3 floor slab, 4 parapet, 5 the wall at the back of the balcony, 6 railing, 7 air conditioner, 8 sill.
    /// </summary>
    static int BalconyPart(float u, float v, int bay, int floor)
    {
        bay %= FacadeBays; floor %= FacadeBays;
        if (bay < 2)
        {
            float x = bay + u;   // 0..2 over both bays
            if (x < 0.1f || x > 1.9f) return 0;
            if (v < 0.06f) return 3;
            if (v > 0.93f) return 0;
            if (v < 0.38f)
            {
                if (floor % 4 != 2) return 4;
                if (v > 0.355f || (x * 24f % 1f) < 0.22f) return 6;
            }
            if (x > 0.45f && x < 1.35f && v < 0.8f)
                return x < 0.48f || x > 1.32f || Abs(x - 0.9f) < 0.015f || v > 0.775f ? 2 : 1;
            return 5;
        }
        if (bay == 2)
        {
            if (u > 0.27f && u < 0.73f && v > 0.34f && v < 0.82f) return u < 0.3f || u > 0.7f || v < 0.37f || v > 0.79f || Abs(u - 0.5f) < 0.012f ? 2 : 1;
            return u > 0.25f && u < 0.75f && v > 0.31f && v <= 0.34f ? 8 : 0;
        }
        if (u > 0.36f && u < 0.64f && v > 0.46f && v < 0.8f) return u < 0.39f || u > 0.61f || v < 0.49f || v > 0.77f ? 2 : 1;
        return (floor == 1 || floor == 2) && u > 0.38f && u < 0.62f && v > 0.24f && v < 0.4f ? 7 : 0;
    }

    static float Abs(float x) => x < 0f ? -x : x;
}
