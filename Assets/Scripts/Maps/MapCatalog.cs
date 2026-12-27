using System;
using System.Collections.Generic;

/// <summary>A real-world map: an area of a city built from OpenStreetMap data at load time.</summary>
[Serializable]
public struct MapInfo
{
    public string Name;
    public string City;
    public string Country;
    public string Continent;
    /// <summary>Population of the city (approximate, city proper), to choose between small and large cities.</summary>
    public int Population;
    /// <summary>Centre of the map (degrees); the scene origin.</summary>
    public double Latitude, Longitude;
    /// <summary>Hours ahead of UTC in June (for the sun position at a given clock time).</summary>
    public float UtcOffsetJune;
    public bool LeftHandTraffic;
    public string Area;
    /// <summary>Bumps in the elevation data narrower than this (m) taken out of the terrain: structures the elevation
    /// model kept (0: none; Tokyo's has a paved dome several metres high beside a street near Shibuya crossing).</summary>
    public float TerrainBumps;
    /// <summary>The terrain smoothed over this distance (m, a Gaussian's standard deviation) after the bumps are taken out
    /// (0: not): a coarse global model in a city of towers (GEDTM30, 30 m, round Avenida Paulista in São Paulo) leaves the
    /// blocks' remains as humps 10-17 m high with 20-35% slopes between them, and cars went over the crests airborne.</summary>
    public float TerrainSmooth;
    /// <summary>The signals' cycle (s) where the city runs them on fixed time, coordinated along its streets, as most dense
    /// downtowns do (Manhattan about 90 s, Barcelona's Eixample 90 s, Tokyo 100-120 s); 0: vehicle-actuated, as in the
    /// Netherlands, Belgium, the UK (SCOOT), Australia and New Zealand (SCATS) and suburban North America.</summary>
    public float SignalCycle;
    /// <summary>Kerbside trees by rule along the main streets that the data has none on (OsmMapGenerator.StreetTrees.cs):
    /// where the data cannot tell. Tokyo: its register holds the metropolitan roads alone, and the canopy height map misses
    /// its street trees (2 m or more at 1 of the 76 known ones, against 61% in London). A place whose canopy could not be read.</summary>
    public bool StreetTreesByRule;
    /// <summary>The terrain file when it is not StreamingAssets/Maps/{Name}.height.bin.gz (a map of any place: <see cref="PlaceData"/>).</summary>
    public string TerrainFile;
    /// <summary>A map of any place: where its real-world data files lie ({prefix}.trees.csv, ...), else StreamingAssets/Maps/{Name}.</summary>
    public string DataPrefix;

    /// <summary>
    /// Hours ahead of UTC on a day of the year: <see cref="UtcOffsetJune"/> with the country's summer time (the
    /// European Union and the United Kingdom from the last Sunday of March to the last of October, the United States
    /// and Canada from the second Sunday of March to the first of November, Egypt from the last Friday of April to the
    /// last Thursday of October; south of the equator Australia's south-east from the first Sunday of October to the
    /// first of April and New Zealand from the last Sunday of September to the first of April), to the nearest days
    /// of a typical year. A June offset is summer time in the north and standard time in the south.
    /// </summary>
    public float UtcOffsetOn(int dayOfYear)
    {
        bool north = (Country == "Netherlands" || Country == "United Kingdom" || Country == "Spain" || Country == "Belgium"
            || Country == "Germany" || Country == "France" || Country == "Italy");
        if (north) return dayOfYear >= 87 && dayOfYear < 300 ? UtcOffsetJune : UtcOffsetJune - 1f;
        if (Country == "United States" || Country == "Canada") return dayOfYear >= 70 && dayOfYear < 307 ? UtcOffsetJune : UtcOffsetJune - 1f;
        if (Country == "Egypt") return dayOfYear >= 116 && dayOfYear < 302 ? UtcOffsetJune : UtcOffsetJune - 1f;
        if (Country == "Australia" && Longitude > 140.0 && Latitude < -28.0) return dayOfYear < 95 || dayOfYear >= 276 ? UtcOffsetJune + 1f : UtcOffsetJune;
        if (Country == "New Zealand") return dayOfYear < 95 || dayOfYear >= 268 ? UtcOffsetJune + 1f : UtcOffsetJune;
        return UtcOffsetJune;
    }

    public override string ToString() => $"{City} ({Country})";
}

/// <summary>
/// The maps that can be chosen for experiments, like CARLA's towns: the hand-built town
/// (MainScene) plus city centres from OpenStreetMap on every continent, from small towns to
/// megacities. Map data © OpenStreetMap contributors (ODbL), in StreamingAssets/Maps/{Name}.osm.gz.
/// </summary>
public static class MapCatalog
{
    public static readonly MapInfo[] Maps =
    {
        // the Netherlands
        new MapInfo { Name = "Eindhoven", City = "Eindhoven", Country = "Netherlands", Continent = "Europe", Population = 240000, Latitude = 51.441, Longitude = 5.4775, UtcOffsetJune = 2, Area = "city centre: station, 18 Septemberplein, Markt" },
        new MapInfo { Name = "Delft", City = "Delft", Country = "Netherlands", Continent = "Europe", Population = 105000, Latitude = 52.01125, Longitude = 4.359, UtcOffsetJune = 2, Area = "historic centre: Markt, canals" },
        // Europe
        new MapInfo { Name = "London", City = "London", Country = "United Kingdom", Continent = "Europe", Population = 8900000, Latitude = 51.5114, Longitude = -0.1235, UtcOffsetJune = 1, LeftHandTraffic = true, Area = "Covent Garden, Strand" },
        new MapInfo { Name = "Barcelona", City = "Barcelona", Country = "Spain", Continent = "Europe", Population = 1600000, Latitude = 41.3870, Longitude = 2.1700, UtcOffsetJune = 2, Area = "Plaça de Catalunya, Eixample", SignalCycle = 90f },
        new MapInfo { Name = "Ghent", City = "Ghent", Country = "Belgium", Continent = "Europe", Population = 265000, Latitude = 51.0543, Longitude = 3.7210, UtcOffsetJune = 2, Area = "historic centre" },
        // Asia
        new MapInfo { Name = "Tokyo", City = "Tokyo", Country = "Japan", Continent = "Asia", Population = 14000000, Latitude = 35.6595, Longitude = 139.7005, UtcOffsetJune = 9, LeftHandTraffic = true, Area = "Shibuya crossing", StreetTreesByRule = true, TerrainBumps = 50f, SignalCycle = 100f },
        // (Ho Chi Minh City: District 1 lies within a few metres of the river's level, but GEDTM30 kept its blocks as humps and its
        // roads rose up to 24%; opened at 300 m and smoothed over 45 m they rise 0.5% in the median and 3% at most)
        new MapInfo { Name = "HoChiMinhCity", City = "Ho Chi Minh City", Country = "Vietnam", Continent = "Asia", Population = 9000000, Latitude = 10.7730, Longitude = 106.7000, UtcOffsetJune = 7, Area = "District 1", TerrainBumps = 300f, TerrainSmooth = 45f, SignalCycle = 90f },
        new MapInfo { Name = "LuangPrabang", City = "Luang Prabang", Country = "Laos", Continent = "Asia", Population = 56000, Latitude = 19.8890, Longitude = 102.1360, UtcOffsetJune = 7, Area = "old town" },
        // Africa
        // (Cairo: downtown on the Nile's floodplain, GEDTM30 left its blocks as humps up to 45 m apart, 12% of the ground
        // steeper than 20%; opened at 300 m and smoothed over 45 m, none is and 0.4% is steeper than 8%)
        new MapInfo { Name = "Cairo", City = "Cairo", Country = "Egypt", Continent = "Africa", Population = 10000000, Latitude = 30.0444, Longitude = 31.2357, UtcOffsetJune = 3, Area = "Tahrir Square, downtown", TerrainBumps = 300f, TerrainSmooth = 45f, SignalCycle = 90f },
        // (Nairobi: roads up to 14% where its centre is nearly level; 8% at most at these)
        new MapInfo { Name = "Nairobi", City = "Nairobi", Country = "Kenya", Continent = "Africa", Population = 4400000, Latitude = -1.2864, Longitude = 36.8172, UtcOffsetJune = 3, LeftHandTraffic = true, Area = "central business district", TerrainBumps = 200f, TerrainSmooth = 30f },
        new MapInfo { Name = "Stellenbosch", City = "Stellenbosch", Country = "South Africa", Continent = "Africa", Population = 175000, Latitude = -33.9360, Longitude = 18.8610, UtcOffsetJune = 2, LeftHandTraffic = true, Area = "town centre" },
        // North America
        new MapInfo { Name = "NewYork", City = "New York", Country = "United States", Continent = "North America", Population = 8300000, Latitude = 40.7580, Longitude = -73.9855, UtcOffsetJune = -4, Area = "Midtown Manhattan, Times Square", SignalCycle = 90f },
        new MapInfo { Name = "Montreal", City = "Montreal", Country = "Canada", Continent = "North America", Population = 1800000, Latitude = 45.5017, Longitude = -73.5673, UtcOffsetJune = -4, Area = "downtown", SignalCycle = 80f },
        new MapInfo { Name = "Boulder", City = "Boulder", Country = "United States", Continent = "North America", Population = 105000, Latitude = 40.0176, Longitude = -105.2797, UtcOffsetJune = -6, Area = "Pearl Street" },
        // South America
        // (São Paulo: Avenida Paulista runs along a ridge's level top; at 140 m and 15 m it still rolled over the towers' blocks,
        // 3.9% in the mean, at 350 m and 45 m 1.3%, with the streets down the ridge's sides at up to 18%, as they are)
        new MapInfo { Name = "SaoPaulo", City = "São Paulo", Country = "Brazil", Continent = "South America", Population = 11500000, Latitude = -23.5614, Longitude = -46.6559, UtcOffsetJune = -3, Area = "Avenida Paulista", TerrainBumps = 350f, TerrainSmooth = 45f, SignalCycle = 100f },
        new MapInfo { Name = "Montevideo", City = "Montevideo", Country = "Uruguay", Continent = "South America", Population = 1300000, Latitude = -34.9060, Longitude = -56.1990, UtcOffsetJune = -3, Area = "Centro", SignalCycle = 80f },
        new MapInfo { Name = "Cusco", City = "Cusco", Country = "Peru", Continent = "South America", Population = 430000, Latitude = -13.5170, Longitude = -71.9785, UtcOffsetJune = -5, Area = "Plaza de Armas" },
        // Oceania
        new MapInfo { Name = "Sydney", City = "Sydney", Country = "Australia", Continent = "Oceania", Population = 5300000, Latitude = -33.8700, Longitude = 151.2070, UtcOffsetJune = 10, LeftHandTraffic = true, Area = "central business district" },
        new MapInfo { Name = "Auckland", City = "Auckland", Country = "New Zealand", Continent = "Oceania", Population = 1700000, Latitude = -36.8485, Longitude = 174.7633, UtcOffsetJune = 12, LeftHandTraffic = true, Area = "city centre" },
        new MapInfo { Name = "Wellington", City = "Wellington", Country = "New Zealand", Continent = "Oceania", Population = 215000, Latitude = -41.2865, Longitude = 174.7762, UtcOffsetJune = 12, LeftHandTraffic = true, Area = "city centre" },
    };

    public static int IndexOf(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < Maps.Length; i++)
            if (string.Equals(Maps[i].Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Maps[i].City, name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    public static bool TryGet(string name, out MapInfo map)
    {
        int i = IndexOf(name);
        map = i >= 0 ? Maps[i] : default;
        return i >= 0;
    }

    public static IEnumerable<string> Names()
    {
        foreach (var m in Maps) yield return m.Name;
    }
}
