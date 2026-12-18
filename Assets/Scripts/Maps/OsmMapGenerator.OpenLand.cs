using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// The open land of a map without an aerial photo: where nothing is mapped (no building, road, path, square, car park,
/// green area or water) and the nearest of them is more than a cell away, the ground is grass with worn patches of
/// bare soil (mostly soil in deserts), not the paving of streets and yards. Without it the yards, lots and verges between
/// the buildings of Luang Prabang, Nairobi, Stellenbosch, Cairo or Ho Chi Minh City all came out as one pale grey car
/// park. Close to buildings and roads the ground stays paved (forecourts, the edges of the street). <c>-noOpenLand</c>
/// leaves it out.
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
        int openCells = 0;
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
            }

        // a cell is open land when all cells within one cell of it are open: a paved strip of at least a cell along
        // buildings, roads and paths
        var cls = new byte[n * n];
        var (lat, lon) = (_map.Latitude, _map.Longitude);
        bool arid = Arid(lat, lon);
        int green = 0, soil = 0;
        for (int j = 1; j + 1 < n; j++)
            for (int i = 1; i + 1 < n; i++)
            {
                bool all = true;
                for (int dj = -1; dj <= 1 && all; dj++) for (int di = -1; di <= 1 && all; di++) all = open[(j + dj) * n + i + di];
                if (!all) continue;
                float x = -half + (i + 0.5f) * cell, z = -half + (j + 0.5f) * cell;
                // worn patches of bare soil (paths across a lawn, a yard's packed earth), in a field of about 25 m
                float wear = Mathf.PerlinNoise(x / 25f + 31.7f, z / 25f + 7.3f) + 0.35f * Mathf.PerlinNoise(x / 6f + 3.1f, z / 6f + 11.9f);
                bool bare = arid ? wear > 0.45f : wear > 0.95f;
                cls[j * n + i] = bare ? AerialPhoto.Soil : AerialPhoto.Green;
                if (bare) soil++; else green++;
            }
        var lawn = ClassOverlay(cls, n, half, AerialPhoto.Green, 0.004f, 4f);
        var earth = ClassOverlay(cls, n, half, AerialPhoto.Soil, 0.003f, 1.5f);
        if (lawn.V.Count > 0) { Emit(world, "Ground open land", lawn, grass, true); _grassMeshes.Add(lawn); }
        if (earth.V.Count > 0) Emit(world, "Ground open soil", earth, gravel, true);
        Debug.Log($"OsmMap: open land on the unmapped ground: {green * cell * cell / 1e4f:F1} ha of grass, {soil * cell * cell / 1e4f:F1} ha of bare soil{(arid ? " (arid)" : "")}, out of {openCells * cell * cell / 1e4f:F1} ha with nothing mapped ({cell:F1} m cells)");
    }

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
