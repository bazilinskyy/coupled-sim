using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// The wear and the pattern of the ground's surfaces: wheel tracks, seams and cracks along a road's lanes, the joints
/// and odd slabs of pavements, worn paint, kerbstones, drains. Drawn by code when a map loads, as detail maps over the
/// photo textures (so without draw calls of their own), from fixed seeds: every run and every agent has the same street.
/// </summary>
public partial class OsmMapGenerator
{
    // ------------------------------------------------------------------ patterns (factors on a surface's colour: 1 no change)

    /// <summary>A road's wear covers this many lanes across and metres along before it repeats.</summary>
    const int WearLanes = 4;
    const float WearLength = 48f;
    /// <summary>A lane's width in the wear's texture (m): a road's strip is mapped so that each of its lanes is as wide.</summary>
    const float WearLane = 3.1f;

    /// <summary>Smooth noise from -1 to 1 on a grid of <paramref name="nx"/> by <paramref name="ny"/> random values that
    /// repeats without a seam (<paramref name="u"/>, <paramref name="v"/>: 0 to 1 over one repeat).</summary>
    static float TileNoise(float u, float v, int nx, int ny, int seed)
    {
        float x = u * nx, y = v * ny;
        int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
        float At(int i, int j) => Hash01(((i % nx) + nx) % nx, ((j % ny) + ny) % ny, seed) * 2f - 1f;
        return Mathf.Lerp(Mathf.Lerp(At(x0, y0), At(x0 + 1, y0), fx), Mathf.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), fx), fy);
    }

    /// <summary>A random number from 0 to 1 that belongs to a cell.</summary>
    static float Hash01(int i, int j, int seed)
    {
        unchecked
        {
            uint h = (uint)(i * 374761393 + j * 668265263 + seed * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16;
            return (h & 0xffffff) / 16777216f;
        }
    }

    /// <summary>The wear of a carriageway, <paramref name="w"/> by <paramref name="h"/> pixels over <see cref="WearLanes"/>
    /// lanes and <see cref="WearLength"/> metres: polished wheel tracks, oil between them, the paver's seam between lanes,
    /// a few cracks, some of them sealed with bitumen.</summary>
    static float[] RoadWear(int w, int h)
    {
        var f = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h, lane = u * WearLanes;
                int l = (int)lane;
                float d = (lane - l - 0.5f) * WearLane;                                  // metres from the lane's middle
                float g = 1f + 0.05f * TileNoise(u, v, 6, 20, 1) + 0.04f * TileNoise(u, v, 24, 90, 2);
                float use = 0.75f + 0.35f * TileNoise((l + 0.5f) / WearLanes, v, WearLanes, 12, 3);
                float track = (Mathf.Abs(d + 0.05f * TileNoise(u, v, WearLanes, 16, 4)) - 0.78f) / 0.3f, oil = d / 0.33f;
                g += use * (0.075f * Mathf.Exp(-track * track) - 0.12f * Mathf.Exp(-oil * oil));
                f[y * w + x] = g;
            }
        void Mark(int x, int y, float by) { x = ((x % w) + w) % w; y = ((y % h) + h) % h; f[y * w + x] *= by; }
        // the seam between two lanes, open in places
        for (int l = 0; l < WearLanes; l++)
            for (int y = 0; y < h; y++)
            {
                float open = TileNoise((l + 0.5f) / WearLanes, (float)y / h, WearLanes, 26, 5);
                if (open > -0.35f) Mark(l * w / WearLanes, y, Mathf.Lerp(0.86f, 0.62f, Mathf.InverseLerp(-0.35f, 0.4f, open)));
            }
        // cracks: across a lane or two, or along one
        var rng = new System.Random(7177);
        float mx = w / (WearLanes * WearLane), my = h / WearLength;                       // pixels per metre
        for (int k = 0; k < 9; k++)
        {
            float x = (float)rng.NextDouble() * w, y = (float)rng.NextDouble() * h;
            bool across = k % 3 != 2, sealedUp = k % 4 == 1;
            float length = across ? 1.5f + 4f * (float)rng.NextDouble() : 2f + 5f * (float)rng.NextDouble(), heading = 0f;
            for (float at = 0f; at < length; at += 0.02f)
            {
                heading = Mathf.Clamp(heading + ((float)rng.NextDouble() - 0.5f) * 0.35f, -0.7f, 0.7f);
                float fwd = 0.02f * Mathf.Cos(heading), side = 0.02f * Mathf.Sin(heading);
                float px = x, py = y;
                x += (across ? fwd : side) * mx; y += (across ? side : fwd) * my;
                if ((int)px == (int)x && (int)py == (int)y) continue;                      // (each pixel once)
                Mark(Mathf.FloorToInt(x), Mathf.FloorToInt(y), sealedUp ? 0.5f : 0.62f);
                if (sealedUp && across) Mark(Mathf.FloorToInt(x), Mathf.FloorToInt(y) + 1, 0.6f);
            }
        }
        return f;
    }

    /// <summary>What pavements are laid with.</summary>
    public enum PavingPattern
    {
        Slabs,   // concrete slabs of 60 x 30 cm in running bond (the photo's own joints)
        Flags,   // concrete poured in squares of 1.5 m (North America)
        Tiles,   // tiles of 40 cm (Spain, Latin America, South-East Asia, Egypt)
    }

    public static PavingPattern PavingOf(string country)
    {
        switch (country ?? "")
        {
            case "United States": case "Canada": return PavingPattern.Flags;
            case "Spain": case "Brazil": case "Uruguay": case "Peru": case "Vietnam": case "Laos": case "Egypt": return PavingPattern.Tiles;
            default: return PavingPattern.Slabs;
        }
    }

    /// <summary>The metres one repeat of a pavement's pattern covers (a whole number of its slabs, and of the photo's).</summary>
    static float PavingLength(PavingPattern p) => p == PavingPattern.Flags ? 24f : p == PavingPattern.Tiles ? 12.8f : 19.2f;

    /// <summary>A pavement's pattern, n by n pixels over <see cref="PavingLength"/>: a tone for each slab, a few of them
    /// replaced, the joints, dirt and old chewing gum.</summary>
    static float[] PavingWear(PavingPattern p, int n)
    {
        float metres = PavingLength(p), sx = p == PavingPattern.Flags ? 1.5f : p == PavingPattern.Tiles ? 0.4f : 0.6f, sy = p == PavingPattern.Slabs ? 0.3f : sx;
        int columns = Mathf.RoundToInt(metres / sx), rows = Mathf.RoundToInt(metres / sy);
        float tone = p == PavingPattern.Flags ? 0.13f : 0.17f, joint = p == PavingPattern.Flags ? 0.6f : 0.74f;
        var f = new float[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
                int row = (int)(v * rows);
                float shift = p == PavingPattern.Slabs && row % 2 == 1 ? 0.5f : 0f;         // (as the photo's rows)
                float column = u * columns - shift + columns; int c = (int)column % columns;
                float odd = Hash01(c, row, 12);
                float g = 1f + tone * (Hash01(c, row, 11) - 0.5f) + (odd < 0.02f ? 0.14f : odd > 0.975f ? -0.16f : 0f);
                g += 0.05f * TileNoise(u, v, 7, 7, 13) + 0.05f * TileNoise(u, v, 31, 31, 14);
                float stain = TileNoise(u, v, 13, 13, 15); if (stain > 0.55f) g -= 0.25f * (stain - 0.55f);
                if (Hash01(x, y, 16) < 0.0012f) g -= 0.2f;
                bool alongRow = (int)(v * rows) != (int)((v - 1f / n) * rows + rows) % rows, acrossRow = (int)column != (int)(column - (float)columns / n);
                if (alongRow || acrossRow) g *= joint;
                f[y * n + x] = g;
            }
        return f;
    }

    /// <summary>How much of the paint is left (0 to 1) on n by n pixels: worn through in flecks, most where wheels cross.</summary>
    static float[] PaintLeft(int n)
    {
        var f = new float[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
                float worn = 0.55f * TileNoise(u, v, 5, 5, 21) + 0.5f * TileNoise(u, v, 40, 40, 22) + 0.35f * TileNoise(u, v, 128, 128, 23);
                f[y * n + x] = 1f - 0.8f * Mathf.Clamp01((worn - 0.32f) / 0.22f);
            }
        return f;
    }

    // ------------------------------------------------------------------ textures and materials

    /// <summary>Factors on a colour as a detail map. The shader multiplies by two times the texture's value in linear light,
    /// so the texture is a linear one: in an sRGB texture mid grey is 0.21, and "no change" darkened the surface to 43%.
    /// Their mean is brought to 1, so that the pattern does not change how bright the surface is.</summary>
    static Texture2D DetailTexture(string name, int w, int h, Func<float[]> factors)
    {
        if (_textures.TryGetValue(name, out var t) && t != null) return t;
        var f = factors();
        float mean = f.Average();
        var px = new Color32[f.Length];
        for (int i = 0; i < f.Length; i++) { byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(f[i] / mean * 127.5f), 0, 255); px[i] = new Color32(b, b, b, 255); }
        t = new Texture2D(w, h, TextureFormat.RGBA32, true, true) { name = name, wrapMode = TextureWrapMode.Repeat, anisoLevel = 8 };
        t.SetPixels32(px);
        t.Apply(true, true);
        _textures[name] = t;
        return t;
    }

    void Detail(Material m, Texture2D detail, Vector2 tiling)
    {
        if (_noRelief) return;
        m.EnableKeyword("_DETAIL_MULX2");
        m.SetTexture("_DetailAlbedoMap", detail);
        m.SetFloat("_DetailAlbedoMapScale", 1f);
        m.SetTextureScale("_DetailAlbedoMap", tiling);   // (repeats per repeat of the base texture, whose tiling it shares)
    }

    /// <summary>Asphalt with the wear of its lanes (only for strips from <see cref="LaneStrip"/>).</summary>
    void LaneWear(Material m, float tileMetres) =>
        Detail(m, DetailTexture("road_wear", 512, 1024, () => RoadWear(512, 1024)), new Vector2(tileMetres / (WearLanes * WearLane), tileMetres / WearLength));

    /// <summary>The photo and the pattern of the country's pavements on a material with <paramref name="uvMetres"/> per UV unit.</summary>
    void PavingSurface(Material m, float uvMetres)
    {
        var p = PavingOf(_map.Country);
        // (slabs: the photo of them; poured concrete and tiles: a plain concrete surface under their own joints)
        if (p == PavingPattern.Slabs) GroundPhoto(m, "paving", uvMetres, new Color(0.95f, 1.06f, 1.25f));
        else GroundPhoto(m, "asphalt_light", uvMetres, p == PavingPattern.Flags ? new Color(0.92f, 0.95f, 0.94f) : new Color(0.88f, 0.86f, 0.82f));
        float tile = p == PavingPattern.Slabs ? 1.8f : 4f;
        Detail(m, DetailTexture("paving_wear_" + p, 512, 512, () => PavingWear(p, 512)), Vector2.one * (tile / PavingLength(p)));
    }

    /// <summary>Paint worn through in places to the road's dark (UVs in metres: <see cref="PaintUvs"/>).</summary>
    static Texture2D PaintTexture()
    {
        const string name = "worn_paint";
        if (_textures.TryGetValue(name, out var t) && t != null) return t;
        const int n = 512;
        var left = PaintLeft(n);
        var px = new Color32[n * n];
        for (int i = 0; i < px.Length; i++) { byte b = (byte)Mathf.RoundToInt(Mathf.Lerp(96f, 238f, left[i])); px[i] = new Color32(b, b, b, 255); }
        t = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = name, wrapMode = TextureWrapMode.Repeat, anisoLevel = 8 };
        t.SetPixels32(px);
        t.Apply(true, true);
        _textures[name] = t;
        return t;
    }

    const float PaintMetres = 6f;

    static bool IsPaint(string mesh) => mesh.StartsWith("Road markings") || mesh.StartsWith("Zebra crossings") || mesh.StartsWith("Stop lines");

    /// <summary>The place on the ground as the UVs of painted lines: the wear keeps its size on a dash and on a zebra's stripe.</summary>
    static void PaintUvs(MeshBuilder mb)
    {
        for (int i = 0; i < mb.V.Count; i++) mb.UV[i] = new Vector2(mb.V[i].x, mb.V[i].z) / PaintMetres;
    }

    /// <summary>Kerbstones of 1 m, each with its own tone, and their joints (UV along the kerb: 1.5 m a unit).</summary>
    Material KerbStones()
    {
        const int stones = 12, px = 48;
        var m = Mat("Kerb stones", new Color(0.62f, 0.61f, 0.58f), 0.2f, TexRect("kerb_stones", 16, stones * px, (x, y, r) =>
        {
            float g = 0.88f + 0.16f * (Hash01(y / px, 0, 31) - 0.5f) + 0.06f * ((float)r.NextDouble() - 0.5f);
            return y % px == 0 ? new Color(0.5f, 0.49f, 0.47f) : new Color(g, g, g);
        }));
        m.mainTextureScale = new Vector2(1f, 1.5f / stones);
        return m;
    }

    // ------------------------------------------------------------------ meshes

    /// <summary>A road's strip with UVs of 4 m along it (from <paramref name="start"/> metres on) and as many lanes of
    /// <see cref="WearLane"/> across it as the road has, whatever their width: the wear lies in the lanes.</summary>
    static void LaneStrip(MeshBuilder mb, List<V2> left, List<V2> right, float y, int lanes, float start)
    {
        float along = start, across = lanes * WearLane / 4f;
        for (int i = 0; i < left.Count - 1; i++)
        {
            float to = along + V2.Distance((left[i] + right[i]) / 2, (left[i + 1] + right[i + 1]) / 2);
            mb.Quad(P(left[i], y), P(left[i + 1], y), P(right[i + 1], y), P(right[i], y),
                new Vector2(0, along / 4f), new Vector2(0, to / 4f), new Vector2(across, to / 4f), new Vector2(across, along / 4f));
            along = to;
        }
    }

    /// <summary>A kerb's face, with the stones' joints where its top has them.</summary>
    static void KerbFace(MeshBuilder mb, List<V2> edge, float y0, List<float> y1, bool flip)
    {
        float along = 0f;
        for (int i = 0; i < edge.Count - 1; i++)
        {
            float to = along + V2.Distance(edge[i], edge[i + 1]) / 1.5f;
            int j = flip ? i + 1 : i, k = flip ? i : i + 1;
            float vj = flip ? to : along, vk = flip ? along : to;
            mb.Quad(P(edge[j], y0), P(edge[j], y1[j]), P(edge[k], y1[k]), P(edge[k], y0), new Vector2(0, vj), new Vector2(1, vj), new Vector2(1, vk), new Vector2(0, vk));
            along = to;
        }
    }

    readonly MeshBuilder _drains = new MeshBuilder();

    public int DrainCount => _drains.T.Count / 6;

    /// <summary>Grates in the gutter every 25 to 40 m along one side (-1 or 1) of a street with a kerb there.</summary>
    void Drains(List<V2> line, int side, float width, float y, long seed)
    {
        var rng = new System.Random((int)(Math.Abs(seed * 40503L + side + (long)(line[0].X * 10f)) % int.MaxValue));
        var gutter = new List<V2>(); var same = new List<V2>();
        Geometry2D.Strip(line, 0f, side * (width / 2f - 0.24f), gutter, same);
        float len = Geometry2D.Length(gutter);
        for (float d = 3f + 20f * (float)rng.NextDouble(); d < len - 3f; d += 25f + 15f * (float)rng.NextDouble())
        {
            var (c, dir) = Geometry2D.PointAt(gutter, d);
            if (!Inside(c)) continue;
            V2 a = dir * 0.25f, b = new V2(dir.Y, -dir.X) * 0.17f;
            _drains.Quad(P(c - a - b, y), P(c + a - b, y), P(c + a + b, y), P(c - a + b, y), Vector2.zero, Vector2.up, Vector2.one, Vector2.right);
        }
    }

    void EmitDrains(Transform world)
    {
        if (_drains.V.Count == 0) return;
        var m = Mat("Manhole grate", Color.white, 0.4f, TexRect("drain_grate", 64, 96, (x, y, r) =>
            x < 5 || x > 58 || y < 5 || y > 90 || y % 12 < 5 ? Noise(new Color(0.3f, 0.29f, 0.28f), r, 0.15f) : new Color(0.05f, 0.05f, 0.05f)));
        m.SetFloat("_Cull", 0f);
        Emit(world, "Drain grates", _drains, m, false);
    }
}
