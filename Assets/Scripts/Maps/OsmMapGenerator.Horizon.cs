using System;
using System.IO;
using System.IO.Compression;
using CoupledSim.Maps;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The land on the horizon (StreamingAssets/Maps/{map}.horizon.bin.gz from Tools/horizon.py): the real terrain from the
/// map out to 80 km as one distant mesh, so the view ends in the hills and mountains that are there (Boulder lies at the
/// foot of the Flatirons and the Front Range; its map ended in flat grass to a level horizon). Rings round the map centre,
/// each lower by the Earth's curvature (refraction taken off); near the map it stays under the far ground, so only what
/// rises well above the ground beyond the map shows: it comes up from 300 m outside the map's ground (the area's
/// corridors on a map with an area) to its full height 1.5 km out, and stands 15 m low within 6 km, where the far ground
/// and the fields lie flat at the map's edge height. Coloured by height (prairie, foothills, forest, alpine meadows,
/// rock, snow above 3,700 m), without colliders or shadows, in its own aerial perspective (CoupledSim/HorizonLand): the
/// scene's fog is far too thick for land 20-80 km away. <c>-noHorizon</c> leaves it out.
/// </summary>
public partial class OsmMapGenerator
{
    /// <summary>How far the land on the horizon reaches (m; 0 without it): the cameras see that far.</summary>
    public float HorizonReach { get; private set; }

    void EmitHorizon(Transform world)
    {
        if (MapExtras.Disabled || string.IsNullOrEmpty(_map.Name) || Array.IndexOf(CommandLine.Args, "-noHorizon") >= 0) return;
        var path = Path.Combine(Application.streamingAssetsPath, "Maps", _map.Name + ".horizon.bin.gz");
        if (!File.Exists(path)) return;
        double lat0, lon0; float h0; int nA, nR; string credit; float[] radii, H;
        try
        {
            using (var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress))
            using (var r = new BinaryReader(gz))
            {
                if (new string(r.ReadChars(4)) != "HOR1") return;
                lat0 = r.ReadDouble(); lon0 = r.ReadDouble(); h0 = r.ReadSingle();
                nA = r.ReadInt32(); nR = r.ReadInt32();
                credit = System.Text.Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                radii = new float[nR]; for (int i = 0; i < nR; i++) radii[i] = r.ReadSingle();
                H = new float[nR * nA]; for (int i = 0; i < H.Length; i++) H[i] = r.ReadSingle();
            }
        }
        catch (Exception e) { Debug.LogWarning($"OsmMap: horizon not read ({e.Message})"); return; }
        if (nA < 8 || nR < 2) return;
        _proj.ToLocal(lat0, lon0, out var cx, out var cz);
        float low = (Terrain != null ? Terrain.Min : 0f) - 60f;
        // metres outside the map's own ground (its area's boxes and corridors, else its square)
        float Outside(Vector2 p) => Area != null ? -Area.Depth(new System.Numerics.Vector2(p.x, p.y)) : Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)) - HalfSize;
        var mb = new MeshBuilder();
        for (int k = 0; k < nR; k++)
        {
            float rr = radii[k];
            float drop = rr * rr / (2f * 6371000f) * 0.87f;   // (the Earth's curvature less the light's bending in the air)
            for (int i = 0; i <= nA; i++)
            {
                float b = (i % nA) * 2f * Mathf.PI / nA;
                var p = new Vector2((float)cx + Mathf.Sin(b) * rr, (float)cz + Mathf.Cos(b) * rr);
                float h = H[k * nA + i % nA];
                float o = Outside(p);
                float up = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(300f, 1500f, o));
                float sink = 15f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1500f, 6000f, o)));
                float y = Mathf.Lerp(low, Mathf.Max(low, h - drop - sink), up);
                mb.V.Add(new Vector3(p.x, y, p.y));
                // (u: variation along the land, v: the height above sea level from 1,000 to 5,000 m)
                mb.UV.Add(new Vector2((p.x + p.y) / 2500f, Mathf.Clamp(((h + h0) - 1000f) / 4000f, 0.02f, 0.98f)));
            }
        }
        int row = nA + 1;
        for (int k = 0; k + 1 < nR; k++)
            for (int i = 0; i < nA; i++)
            {
                int a = k * row + i, b2 = a + 1, c = a + row + 1, d = a + row;
                // (facing up: clockwise seen from above; the bearings go clockwise, the rings outwards)
                mb.T.Add(a); mb.T.Add(d); mb.T.Add(c); mb.T.Add(a); mb.T.Add(c); mb.T.Add(b2);
            }
        var shader = Resources.Load<Shader>("Shaders/HorizonLand");
        if (shader == null) { Debug.LogWarning("OsmMap: no CoupledSim/HorizonLand shader"); return; }
        var mat = new Material(shader) { name = "Horizon land" };
        mat.SetTexture("_BaseMap", Tex("horizon_land", 64, (x, y, rng) =>
        {
            float elev = 1000f + (y + 0.5f) / 64f * 4000f;
            double v = rng.NextDouble();
            Color Pick(float e)
            {
                if (e < 1750f) return v < 0.4 ? new Color(0.5f, 0.48f, 0.32f) : new Color(0.36f, 0.4f, 0.24f);   // prairie: dry and green grass
                if (e < 2050f) return v < 0.45 ? new Color(0.43f, 0.42f, 0.29f) : new Color(0.21f, 0.27f, 0.16f);   // foothills: meadows and pines
                if (e < 3350f) return v < 0.15 ? new Color(0.27f, 0.3f, 0.19f) : new Color(0.16f, 0.21f, 0.13f);   // forest
                if (e < 3700f) return v < 0.5 ? new Color(0.41f, 0.41f, 0.3f) : new Color(0.46f, 0.44f, 0.4f);   // alpine meadows and rock
                return v < (e < 4000f ? 0.18 : 0.4) ? new Color(0.88f, 0.9f, 0.93f) : new Color(0.47f, 0.45f, 0.42f);   // rock and snow
            }
            return Noise(Pick(elev + ((float)rng.NextDouble() - 0.5f) * 120f), rng, 0.12f);
        }));
        mat.SetFloat("_HazeDistance", 40000f);
        var go = new GameObject("Horizon land");
        go.transform.SetParent(world, false);
        go.AddComponent<MeshFilter>().sharedMesh = mb.Build("Horizon land");
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false;
        go.isStatic = true;
        HorizonReach = radii[nR - 1] + 1000f;
        RealDataCredits.Add($"land on the horizon to {radii[nR - 1] / 1000f:F0} km: {credit}");
        Debug.Log($"OsmMap: land on the horizon, {nA} bearings x {nR} rings to {radii[nR - 1] / 1000f:F0} km ({h0:F0} m above sea level at the centre)");
    }
}
