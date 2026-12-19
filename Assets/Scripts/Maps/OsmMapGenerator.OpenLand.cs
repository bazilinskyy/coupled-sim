using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// The open land of a map without an aerial photo: where nothing is mapped (no building, road, path, square, car park,
/// green area or water) and the nearest of them is more than a cell away, the ground is grass with worn patches of
/// bare soil (mostly soil in deserts), not the paving of streets and yards. Without it the yards, lots and verges between
/// the buildings of Luang Prabang, Nairobi, Stellenbosch, Cairo or Ho Chi Minh City all came out as one pale grey car
/// park. Close to buildings and roads the ground stays paved (forecourts, the edges of the street), but not beside
/// footpaths, steps and tracks: the grass reaches up to them (the paths over Luang Prabang's Mount Phou Si each had a
/// band of paving several metres wide), and under the mapped green areas (where the hill poked up through their mesh, it
/// showed paving). <c>-noOpenLand</c> leaves it out.
/// </summary>
public partial class OsmMapGenerator
{
    static readonly bool _noOpenLand = Array.IndexOf(CommandLine.Args, "-noOpenLand") >= 0;
    const float OpenLandCell = 2f;

    void OpenLand(Transform world, Material grass, Material gravel)
    {
        // the extent of the map's own base ground
        var grounds = world.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "Ground").ToList();
        if (grounds.Count == 0) return;
        var b = grounds[0].bounds; foreach (var r in grounds) b.Encapsulate(r.bounds);
        float half = Mathf.Max(Mathf.Max(Mathf.Abs(b.min.x), Mathf.Abs(b.max.x)), Mathf.Max(Mathf.Abs(b.min.z), Mathf.Abs(b.max.z)));
        float cell = Mathf.Max(OpenLandCell, 2f * half / 1200f);
        int n = Mathf.CeilToInt(2f * half / cell); half = n * cell / 2f;

        // what is on top in each cell: the base ground alone (open), or something mapped on it (taken), looked down on
        // past the street furniture and trees (they stand on whatever ground is there)
        var containers = new HashSet<string> { "Street furniture", "Street furniture (OSM)", "Traffic signs", "Traffic signals", "Pedestrian crossings" };
        bool Furniture(Transform t) { for (; t != null; t = t.parent) if (containers.Contains(t.name)) return true; return false; }
        var open = new bool[n * n];
        var hits = new RaycastHit[16];
        int openCells = 0, underGreen = 0;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float x = -half + (i + 0.5f) * cell, z = -half + (j + 0.5f) * cell;
                int k = Physics.RaycastNonAlloc(new Vector3(x, 500f, z), Vector3.down, hits, 1000f, ~0, QueryTriggerInteraction.Ignore);
                float best = float.MaxValue; string top = null;
                for (int h = 0; h < k; h++)
                {
                    if (hits[h].distance >= best || Furniture(hits[h].collider.transform)) continue;
                    best = hits[h].distance; top = hits[h].collider.name;
                }
                if (top == "Ground") { open[j * n + i] = true; openCells++; }
                // (under the green areas too: on a steep hill the ground poked up through their draped mesh in patches of
                // paving, all over Luang Prabang's Mount Phou Si)
                else if (top == "Green areas") { open[j * n + i] = true; underGreen++; }
            }

        // nor in mapped areas that are paved though nothing drawn covers them: car parks (only their aisles are drawn: the
        // cars of a Nairobi car park stood on grass), and industrial, commercial and railway land
        int paved = 0;
        foreach (var w in _data.Ways)
        {
            if (!PavedArea(w.Tag("amenity"), w.Tag("landuse"), w.Tag("parking"))) continue;
            var poly = Line(w);
            if (poly.Count < 4 || poly[0] != poly[poly.Count - 1]) continue;
            float x0 = poly.Min(q => q.X), x1 = poly.Max(q => q.X), z0 = poly.Min(q => q.Y), z1 = poly.Max(q => q.Y);
            int i0 = Mathf.Max(0, (int)((x0 + half) / cell)), i1 = Mathf.Min(n - 1, (int)((x1 + half) / cell));
            int j0 = Mathf.Max(0, (int)((z0 + half) / cell)), j1 = Mathf.Min(n - 1, (int)((z1 + half) / cell));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (open[j * n + i] && Geometry2D.PointInPolygon(new V2(-half + (i + 0.5f) * cell, -half + (j + 0.5f) * cell), poly))
                    { open[j * n + i] = false; paved++; }
        }

        // footpaths, steps and tracks on the ground: the cells they cover need no paved strip beside them
        var pathCell = new bool[n * n];
        int pathCells = 0;
        foreach (var w in _data.Ways)
        {
            if (!FootpathKinds.Contains(w.Tag("highway") ?? "") || w.Tag("area") == "yes" || Layer(w) != 0 || w.Tag("tunnel") == "yes" || (w.Tag("bridge") ?? "no") != "no") continue;
            var line = Line(w);
            for (int s = 0; s + 1 < line.Count; s++)
            {
                var a = line[s]; var d = line[s + 1] - a; float len = d.Length();
                if (len < 1e-3f) continue;
                var nrm = new V2(-d.Y, d.X) / len;
                for (float t = 0f; t <= len; t += cell / 2f)
                    foreach (float off in new[] { -1f, 0f, 1f })
                    {
                        var q = a + d * (t / len) + nrm * off;
                        int i = (int)((q.X + half) / cell), j = (int)((q.Y + half) / cell);
                        if (i < 0 || j < 0 || i >= n || j >= n || open[j * n + i] || pathCell[j * n + i]) continue;
                        pathCell[j * n + i] = true; pathCells++;
                    }
            }
        }

        // a cell is open land when all cells within one cell of it are open (or under a footpath): a paved strip of at
        // least a cell along buildings and roads
        var cls = new byte[n * n];
        var (lat, lon) = (_map.Latitude, _map.Longitude);
        bool arid = Arid(lat, lon);
        int green = 0, soil = 0;
        for (int j = 1; j + 1 < n; j++)
            for (int i = 1; i + 1 < n; i++)
            {
                bool all = true;
                if (!open[j * n + i]) continue;
                for (int dj = -1; dj <= 1 && all; dj++) for (int di = -1; di <= 1 && all; di++) all = open[(j + dj) * n + i + di] || pathCell[(j + dj) * n + i + di];
                if (!all) continue;
                float x = -half + (i + 0.5f) * cell, z = -half + (j + 0.5f) * cell;
                // worn patches of bare soil (paths across a lawn, a yard's packed earth), in a field of about 25 m
                float wear = Mathf.PerlinNoise(x / 25f + 31.7f, z / 25f + 7.3f) + 0.35f * Mathf.PerlinNoise(x / 6f + 3.1f, z / 6f + 11.9f);
                bool bare = arid ? wear > 0.45f : wear > 0.95f;
                cls[j * n + i] = bare ? AerialPhoto.Soil : AerialPhoto.Green;
                if (bare) soil++; else green++;
            }
        var lawn = ClassOverlay(cls, n, half, AerialPhoto.Green, 0.004f, 4f, Terrain != null ? 0f : 8f);
        var earth = ClassOverlay(cls, n, half, AerialPhoto.Soil, 0.003f, 1.5f, Terrain != null ? 0f : 8f);
        if (lawn.V.Count > 0) { Emit(world, "Ground open land", lawn, grass, true); _grassMeshes.Add(lawn); }
        if (earth.V.Count > 0) Emit(world, "Ground open soil", earth, gravel, true);
        Debug.Log($"OsmMap: open land on the unmapped ground: {green * cell * cell / 1e4f:F1} ha of grass, {soil * cell * cell / 1e4f:F1} ha of bare soil{(arid ? " (arid)" : "")}, out of {openCells * cell * cell / 1e4f:F1} ha with nothing drawn ({paved * cell * cell / 1e4f:F1} ha of it in car parks and industrial or commercial land, paved; grass up to {pathCells * cell * cell / 1e4f:F1} ha of footpaths and under {underGreen * cell * cell / 1e4f:F1} ha of green areas) ({cell:F1} m cells)");
    }

    /// <summary>The ways the grass of the open land reaches up to (<see cref="OpenLand"/>).</summary>
    static readonly HashSet<string> FootpathKinds = new HashSet<string> { "footway", "path", "steps", "track", "bridleway", "cycleway" };

    /// <summary>Whether a mapped area is paved all over though only its edges or aisles are drawn: a car park (not an
    /// underground or multi-storey one), industrial, commercial, retail, railway or garage land.</summary>
    public static bool PavedArea(string amenity, string landuse, string parking) =>
        (amenity == "parking" && parking != "underground" && parking != "multi-storey") ||
        landuse == "industrial" || landuse == "commercial" || landuse == "retail" || landuse == "railway" || landuse == "garages";

    /// <summary>Whether a place lies in one of the big deserts and dry steppes (coarse boxes: the Sahara and Arabia, the
    /// American south-west, the Atacama and Peru's coast, inner Australia, the Kalahari and Namib), where open land is
    /// bare earth and sand with a little scrub rather than grass.</summary>
    public static bool Arid(double lat, double lon) =>
        (lat > 15 && lat < 35 && lon > -17 && lon < 60) ||
        (lat > 25 && lat < 38 && lon > -120 && lon < -103) ||
        (lat > -30 && lat < -5 && lon > -82 && lon < -75) ||
        (lat > -32 && lat < -18 && lon > 117 && lon < 145) ||
        (lat > -30 && lat < -17 && lon > 11 && lon < 26);
}
