using System;
using System.Collections.Generic;
using System.Globalization;
using CoupledSim.Maps;
using UnityEngine;

/// <summary>
/// Which walls a map's buildings have: a palette of wall kinds by region (brick in the Netherlands, Belgium and the UK;
/// ochre and terracotta plaster around the Mediterranean; whitewash in North Africa and the Middle East; pale plasters in
/// the Nordic countries and Central Europe; bright plasters in Latin America; concrete and white tiles in East Asia), and
/// a building's own wall where OpenStreetMap maps it (building:material, building:colour).
/// Wall kinds: 0 red brick, 1 dark brick, 2 yellow brick, 3 plaster, 4 concrete, 5 ochre, 6 white, 7 terracotta,
/// 8 blue-grey and 9 yellow plaster, 10 beige render, 11 grey stone, 12 hollow brick and 13 stock brick.
/// The palettes themselves are in the regions' table (OsmMapGenerator.Regions.cs).
/// </summary>
public partial class OsmMapGenerator
{
    Color[] _wallColours;

    static readonly HashSet<string> Mediterranean = new HashSet<string>
        { "Italy", "Spain", "Portugal", "Malta", "Croatia", "Monaco", "San Marino", "Slovenia", "Montenegro", "Albania" };
    static readonly HashSet<string> Whitewashed = new HashSet<string>
        { "Greece", "Cyprus", "Morocco", "Tunisia", "Algeria", "Egypt", "Israel", "Lebanon", "Jordan", "United Arab Emirates", "Saudi Arabia",
          "Qatar", "Oman", "Kuwait", "Bahrain", "Turkey", "Iran", "India", "Pakistan" };
    static readonly HashSet<string> Nordic = new HashSet<string> { "Sweden", "Norway", "Finland", "Denmark", "Iceland", "Estonia", "Latvia", "Lithuania" };
    static readonly HashSet<string> CentralEurope = new HashSet<string>
        { "Germany", "Austria", "Switzerland", "Poland", "Czechia", "Czech Republic", "Slovakia", "Hungary", "Romania", "Bulgaria", "Serbia",
          "Ukraine", "Russia", "Belarus", "Luxembourg", "Liechtenstein" };
    static readonly HashSet<string> LatinAmerica = new HashSet<string>
        { "Mexico", "Brazil", "Peru", "Colombia", "Chile", "Argentina", "Uruguay", "Paraguay", "Bolivia", "Ecuador", "Venezuela", "Cuba",
          "Dominican Republic", "Puerto Rico", "Guatemala", "Costa Rica", "Panama", "Nicaragua", "Honduras", "El Salvador" };
    static readonly HashSet<string> EastAsia = new HashSet<string>
        { "Japan", "South Korea", "China", "Taiwan", "Hong Kong", "Singapore", "Vietnam", "Thailand", "Malaysia", "Philippines", "Indonesia", "Laos", "Cambodia" };

    /// <summary>The wall kinds: their colour (of the bricks between the joints where the photo of the wall up close draws
    /// them), the colour of the window frames, and whether they are brick.</summary>
    static (string name, Color wall, Color frame, bool brick)[] WallKinds(bool photos) => new (string name, Color wall, Color frame, bool brick)[]
    {
        ("red brick", photos ? new Color(0.6f, 0.38f, 0.29f) : new Color(0.52f, 0.23f, 0.17f), new Color(0.93f, 0.93f, 0.9f), true),
        ("dark brick", photos ? new Color(0.5f, 0.32f, 0.26f) : new Color(0.33f, 0.18f, 0.14f), new Color(0.9f, 0.9f, 0.88f), true),
        ("yellow brick", photos ? new Color(0.72f, 0.58f, 0.42f) : new Color(0.7f, 0.58f, 0.38f), new Color(0.15f, 0.25f, 0.2f), true),
        ("plaster", new Color(0.86f, 0.84f, 0.79f), new Color(0.2f, 0.22f, 0.25f), false),
        ("concrete", new Color(0.6f, 0.6f, 0.58f), new Color(0.25f, 0.27f, 0.3f), false),
        // the plasters of other regions (WallPalette): ochre, whitewash, terracotta, pale blue-grey, pale yellow
        ("ochre plaster", new Color(0.84f, 0.66f, 0.45f), new Color(0.3f, 0.22f, 0.15f), false),
        ("white plaster", new Color(0.95f, 0.94f, 0.91f), new Color(0.25f, 0.3f, 0.35f), false),
        ("terracotta plaster", new Color(0.8f, 0.52f, 0.4f), new Color(0.92f, 0.9f, 0.85f), false),
        ("blue plaster", new Color(0.7f, 0.77f, 0.82f), new Color(0.93f, 0.93f, 0.9f), false),
        ("yellow plaster", new Color(0.9f, 0.82f, 0.58f), new Color(0.93f, 0.93f, 0.9f), false),
        // beige render under dust (Egypt, East Africa), grey stone (Montreal, Montevideo), hollow brick left bare between a
        // concrete frame (Cairo, Cusco), London's yellow-brown stock brick
        ("beige render", new Color(0.76f, 0.68f, 0.56f), new Color(0.32f, 0.27f, 0.22f), false),
        ("grey stone", new Color(0.66f, 0.63f, 0.58f), new Color(0.22f, 0.22f, 0.22f), false),
        ("hollow brick", photos ? new Color(0.68f, 0.46f, 0.36f) : new Color(0.62f, 0.38f, 0.28f), new Color(0.35f, 0.33f, 0.3f), true),
        ("stock brick", photos ? new Color(0.6f, 0.51f, 0.4f) : new Color(0.54f, 0.45f, 0.33f), new Color(0.93f, 0.93f, 0.9f), true),
    };

    /// <summary>How many wall kinds there are.</summary>
    public static int WallKindCount => WallKinds(true).Length;

    /// <summary>The wall kinds a country's buildings are drawn from (a building's id picks one; repeats weigh them).</summary>
    public static int[] WallPalette(string country) => LookOf(country).Walls;

    static bool IsBrick(int kind) => kind < 3 || kind == 12 || kind == 13;

    /// <summary>The photo of wall up close for a wall kind (MapAssets.WallDetail has brick, plaster and concrete): the
    /// coloured plasters share the plaster's, grey stone the concrete's, and hollow and stock brick the red and the yellow brick's.</summary>
    static int PhotoKind(int kind) => kind == 11 ? 4 : kind == 12 ? 0 : kind == 13 ? 2 : kind >= 5 ? 3 : kind;

    /// <summary>A building's wall kind from its mapped material and colour (building:material, building:colour), or null
    /// to take the region's.</summary>
    int? MappedWallKind(OsmWay w)
    {
        var material = (w.Tag("building:material") ?? w.Tag("building:facade:material"))?.Trim().ToLowerInvariant();
        var colourTag = w.Tag("building:colour") ?? w.Tag("building:facade:colour");
        Color? colour = ParseColour(colourTag);
        int[] candidates;
        switch (material)
        {
            case "brick": case "bricks": 
                // (without a colour: the brick the region builds with)
                if (colour == null) foreach (var k in Look.Walls) if (IsBrick(k)) return k;
                candidates = new[] { 0, 1, 2, 12, 13 }; break;
            case "concrete": case "reinforced_concrete": case "metal": case "steel": return 4;
            case "plaster": case "render": case "stucco": case "plastered": case "cement_block": candidates = new[] { 3, 5, 6, 7, 8, 9, 10 }; break;
            case "stone": case "sandstone": case "limestone": case "marble": candidates = new[] { 11, 9, 6, 3, 5 }; break;
            case null: case "": candidates = null; break;
            default: return null;   // (glass, wood and others: the region's, as no wall kind draws them)
        }
        if (colour == null) return candidates?[0];
        if (candidates == null)
        {
            if (_wallColours == null) return null;
            candidates = new int[_wallColours.Length];
            for (int i = 0; i < candidates.Length; i++) candidates[i] = i;
        }
        int best = candidates[0]; float bestD = float.MaxValue;
        foreach (var k in candidates)
        {
            if (_wallColours == null || k >= _wallColours.Length) continue;
            var c = _wallColours[k];
            float d = (c.r - colour.Value.r) * (c.r - colour.Value.r) + (c.g - colour.Value.g) * (c.g - colour.Value.g) + (c.b - colour.Value.b) * (c.b - colour.Value.b);
            if (d < bestD) { bestD = d; best = k; }
        }
        return best;
    }

    /// <summary>An OpenStreetMap colour: #rgb, #rrggbb or a common name; null when it is neither.</summary>
    public static Color? ParseColour(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim().ToLowerInvariant();
        if (t.StartsWith("#")) t = t.Substring(1);
        if ((t.Length == 6 || t.Length == 3) && int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
        {
            if (t.Length == 3) return new Color(((hex >> 8) & 15) / 15f, ((hex >> 4) & 15) / 15f, (hex & 15) / 15f);
            return new Color(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f);
        }
        switch (t)
        {
            case "white": case "whitesmoke": case "snow": case "ivory": return new Color(0.95f, 0.95f, 0.93f);
            case "beige": case "cream": case "wheat": case "linen": case "antiquewhite": return new Color(0.92f, 0.87f, 0.74f);
            case "yellow": case "lightyellow": case "khaki": case "gold": return new Color(0.92f, 0.84f, 0.5f);
            case "orange": case "ochre": case "sandybrown": case "tan": return new Color(0.85f, 0.65f, 0.42f);
            case "red": case "darkred": case "firebrick": case "brick": return new Color(0.6f, 0.25f, 0.18f);
            case "brown": case "maroon": case "sienna": case "saddlebrown": return new Color(0.4f, 0.24f, 0.16f);
            case "pink": case "salmon": case "lightpink": case "coral": return new Color(0.88f, 0.65f, 0.58f);
            case "grey": case "gray": case "silver": case "darkgrey": case "darkgray": case "lightgrey": case "lightgray": return new Color(0.62f, 0.62f, 0.6f);
            case "blue": case "lightblue": case "skyblue": case "lightsteelblue": return new Color(0.68f, 0.76f, 0.84f);
            case "green": case "lightgreen": case "olive": return new Color(0.62f, 0.72f, 0.58f);
            case "black": return new Color(0.2f, 0.2f, 0.2f);
            default: return null;
        }
    }
}
