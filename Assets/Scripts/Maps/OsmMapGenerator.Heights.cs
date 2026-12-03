using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Building heights. OpenStreetMap gives many buildings a height or a number of floors, but in much of the world most
/// have neither (Boulder, Cusco, Stellenbosch, Luang Prabang: over 90 % of the buildings). These used to be 11.5 m
/// each, a flat city of three-and-a-half-floor blocks. Now an untagged building takes:
/// <list type="number">
/// <item>its kind's height where the kind settles it (a garage, shed or kiosk 3 m, a hut 3.5 m, a house 7 m, a terrace 9.5 m,
/// a shop or supermarket 6.5 m, a warehouse or factory 8 m, a church 25 m), and 3 m for a footprint under 30 m²;</item>
/// <item>else the median height of the mapped buildings around it (at least 3 within 150 m, else 5 within 400 m; the
/// kinds above not counted): a street is about as tall as its mapped neighbours;</item>
/// <item>else a height by its footprint: 6.5 m (two floors) under 90 m², 9.5 m under 250 m², else 11.5 m.</item>
/// </list>
/// Heights from the neighbours or the footprint are whole floors (3 m each plus 1 m), one floor more or less for a third
/// of the buildings each (by the building's id: the same on every run), so a street does not stand at one height.
/// </summary>
public partial class OsmMapGenerator
{
    Dictionary<long, float> _guessedHeights;

    /// <summary>How the buildings got their heights: mapped (height or floors), from the kind, from the neighbours, from the footprint.</summary>
    public int HeightsMapped, HeightsByKind, HeightsFromNeighbours, HeightsByFootprint;

    /// <summary>A building's height (m): the mapped one, else the estimate (see the class notes).</summary>
    float BuildingHeight(OsmWay w)
    {
        float t = MappedHeight(w);
        if (t > 0f) return t;
        if (_guessedHeights == null) GuessHeights();
        if (_guessedHeights.TryGetValue(w.Id, out var g)) return g;
        return KindHeight(w.Tag("building"), 100f) ?? FootprintHeight(100f, w.Id);
    }

    /// <summary>The height OpenStreetMap gives (height, else building:levels at 3 m a floor plus 1 m), or -1.</summary>
    static float MappedHeight(OsmWay w)
    {
        float h = ParseMetres(w.Tag("height"), 0);
        if (h > 2) return h;
        if (float.TryParse(w.Tag("building:levels"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lv) && lv > 0) return lv * 3f + 1f;
        return -1f;
    }

    /// <summary>The height a building's kind settles (null: the kind says little), or 3 m for a footprint under 30 m².</summary>
    public static float? KindHeight(string kind, float area)
    {
        switch (kind)
        {
            case "garage": case "garages": case "shed": case "kiosk": case "roof": case "carport": case "toilets": return 3f;
            case "hut": case "cabin": case "bungalow": case "static_caravan": return 3.5f;
            case "house": case "detached": case "semidetached_house": case "farm": return 7f;
            case "terrace": return 9.5f;
            case "retail": case "supermarket": return 6.5f;
            case "industrial": case "warehouse": case "manufacture": case "hangar": return 8f;
            case "church": case "cathedral": return 25f;
        }
        return area < 30f ? 3f : (float?)null;
    }

    /// <summary>A height by footprint (m²) alone, with the id's floor more or less.</summary>
    public static float FootprintHeight(float area, long id) => Floors(area < 90f ? 6.5f : area < 250f ? 9.5f : 11.5f, id);

    /// <summary>A height rounded to whole floors (3 m each plus 1 m), one floor more or less for a third of the ids each (from two floors).</summary>
    public static float Floors(float height, long id)
    {
        int floors = Math.Max(1, (int)Math.Round((height - 1f) / 3f));
        uint hsh = (uint)(Math.Abs(id) * 2654435761L) >> 16;
        if (floors >= 2) floors += (int)(hsh % 3) - 1;
        return floors * 3f + 1f;
    }

    /// <summary>The median of a list (it is sorted in place).</summary>
    public static float Median(List<float> v)
    {
        v.Sort();
        int n = v.Count;
        return n % 2 == 1 ? v[n / 2] : (v[n / 2 - 1] + v[n / 2]) / 2f;
    }

    void GuessHeights()
    {
        _guessedHeights = new Dictionary<long, float>();
        HeightsMapped = HeightsByKind = HeightsFromNeighbours = HeightsByFootprint = 0;
        const float cell = 100f;
        var mapped = new Dictionary<(int, int), List<(V2 c, float h)>>();
        var open = new List<(OsmWay w, V2 c, float area)>();
        foreach (var w in _data.Ways)
        {
            if (!w.IsClosed || w.Tag("building") == null) continue;
            var poly = Line(w);
            if (poly.Count < 4) continue;
            var c = V2.Zero; for (int i = 0; i < poly.Count - 1; i++) c += poly[i]; c /= poly.Count - 1;
            float area = Math.Abs(Geometry2D.SignedArea(poly));
            float h = MappedHeight(w);
            var kindH = KindHeight(w.Tag("building"), area);
            if (h > 0f)
            {
                HeightsMapped++;
                if (kindH != null) continue;   // (garages and houses do not tell how tall a street is)
                var key = ((int)Math.Floor(c.X / cell), (int)Math.Floor(c.Y / cell));
                if (!mapped.TryGetValue(key, out var l)) mapped[key] = l = new List<(V2, float)>();
                l.Add((c, h));
            }
            else if (kindH != null) { _guessedHeights[w.Id] = kindH.Value; HeightsByKind++; }
            else open.Add((w, c, area));
        }
        var near = new List<float>();
        bool Around(V2 c, float r, int min)
        {
            near.Clear();
            int k = (int)Math.Ceiling(r / cell), cx = (int)Math.Floor(c.X / cell), cz = (int)Math.Floor(c.Y / cell);
            for (int i = -k; i <= k; i++)
                for (int j = -k; j <= k; j++)
                    if (mapped.TryGetValue((cx + i, cz + j), out var l))
                        foreach (var (p, h) in l) if (V2.DistanceSquared(p, c) <= r * r) near.Add(h);
            return near.Count >= min;
        }
        foreach (var (w, c, area) in open)
        {
            // (no taller than 4 times the side of its footprint: a 50 m² building among towers is not one, 28 m at most)
            if (Around(c, 150f, 3) || Around(c, 400f, 5)) { _guessedHeights[w.Id] = Math.Min(Floors(Median(near), w.Id), 4f * (float)Math.Sqrt(area)); HeightsFromNeighbours++; }
            else { _guessedHeights[w.Id] = FootprintHeight(area, w.Id); HeightsByFootprint++; }
        }
        Debug.Log($"OsmMapGenerator: building heights: {HeightsMapped} mapped, {HeightsByKind} by their kind, {HeightsFromNeighbours} from the mapped buildings around, {HeightsByFootprint} by their footprint");
    }
}
