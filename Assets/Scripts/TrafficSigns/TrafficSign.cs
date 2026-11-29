using System;
using System.Collections.Generic;
using UnityEngine;

public enum TrafficSignKind
{
    Stop, GiveWay, SpeedLimit, PedestrianCrossing, NoEntry, OneWay, PriorityRoad, Children,
    // more Dutch (RVV) signs, from the national register of traffic signs (NDW) on Dutch city maps
    EndSpeedLimit, ClosedToVehicles, NoParking, NoStopping, Parking, DisabledParking, PermitParking,
    CyclePath, MopedCyclePath, FootPath, KeepRightDown, KeepLeftDown, AheadOnly, TurnRight, TurnLeft, AheadOrRight,
    DeadEnd, ResidentialZone,
}

/// <summary>The look of the signs where a city map is: the Vienna Convention's (Europe and most of the world), the US
/// MUTCD's (SPEED LIMIT rectangles, YIELD, DO NOT ENTER, yellow-green crossing and school signs), Canada's (Quebec:
/// the limit in a red ring on a white rectangle), the UK's (Belisha beacons at zebra crossings), Japan's (blue limit
/// numbers) and Latin America's (yellow crossing diamonds).</summary>
public enum SignStyle { Vienna, UnitedStates, Canada, UnitedKingdom, Japan, LatinAmerica }

/// <summary>
/// A traffic sign on a pole (#24), drawn from code in the style of the Vienna Convention used in
/// Europe (stop, give way, speed limit, pedestrian crossing, no entry, one way, priority road,
/// children): no third-party assets. Place it anywhere (GameObject ➡️ Coupled Sim ➡️ Traffic
/// sign) with its front facing the traffic it is for; city maps get them from OpenStreetMap
/// (stop and give-way nodes, crossings, speed limits). The pole stands at the object's position.
/// </summary>
[ExecuteAlways]
public class TrafficSign : MonoBehaviour
{
    public TrafficSignKind Kind = TrafficSignKind.Stop;
    [Tooltip("SpeedLimit: km/h (or mph where that is the custom: the number is shown as is).")]
    public int SpeedLimit = 50;
    [Tooltip("Size of the sign (m): 0.6 in towns, 0.9 on main roads.")]
    public float Size = 0.65f;
    [Tooltip("Height of the sign's lower edge above the ground (m).")]
    public float Height = 2.2f;
    [Tooltip("The country's look of the sign (city maps set it from the map's country).")]
    public SignStyle Style = SignStyle.Vienna;

    const string VisualName = "Sign (generated)";
    TrafficSignKind _builtKind;
    int _builtLimit;
    float _builtSize, _builtHeight;
    SignStyle _builtStyle;

    void OnEnable() => Rebuild();

    void OnValidate()
    {
#if UNITY_EDITOR
        // rebuilding destroys objects: not allowed in OnValidate itself
        UnityEditor.EditorApplication.delayCall += () => { if (this != null) Rebuild(); };
#endif
    }

    public void Rebuild()
    {
        var existing = transform.Find(VisualName);
        if (existing != null && _builtKind == Kind && _builtLimit == SpeedLimit && Mathf.Approximately(_builtSize, Size) && Mathf.Approximately(_builtHeight, Height) && _builtStyle == Style) return;
        if (existing != null)
        {
            if (Application.isPlaying) Destroy(existing.gameObject); else DestroyImmediate(existing.gameObject);
        }
        _builtKind = Kind; _builtLimit = SpeedLimit; _builtSize = Size; _builtHeight = Height; _builtStyle = Style;
        var root = new GameObject(VisualName) { hideFlags = HideFlags.DontSave }.transform;
        root.SetParent(transform, false);

        // a zebra crossing in the UK has no sign: a Belisha beacon, an amber globe on a black-and-white pole, on each side
        if (Style == SignStyle.UnitedKingdom && Kind == TrafficSignKind.PedestrianCrossing) { Beacon(root); return; }

        float plateH = Size;
        float top = Height + plateH;
        // pole: a thin box (cheaper than a cylinder and looks the same at a distance)
        var pole = Quad(root, "Pole", PoleMesh(0.03f, top + 0.05f), PoleMaterial);
        pole.transform.localPosition = new Vector3(0f, 0f, -0.04f);
        // (solid: pedestrians placed along a pavement keep clear of it, and walked through it without)
        var poleCollider = pole.AddComponent<BoxCollider>();
        // (to 1.9 m: people's height, kept below the plate so a ray down for the ground seldom meets its top)
        poleCollider.center = new Vector3(0f, 0.95f, 0f);
        poleCollider.size = new Vector3(0.08f, 1.9f, 0.08f);

        var plate = new GameObject("Plate").transform;
        plate.SetParent(root, false);
        plate.localPosition = new Vector3(0f, Height + plateH / 2f, 0f);
        float w = Size;
        // the picture faces the object's forward (+z) axis: point that at the oncoming traffic
        Quad(plate, "Front", PlateMesh(w, plateH, false), SignMaterial(Kind, SpeedLimit, Style));
        Quad(plate, "Back", PlateMesh(w, plateH, true), BackMaterial(Kind, SpeedLimit, Style));
    }

    void Beacon(Transform root)
    {
        // the pole in bands of black and white, 2.4 m; the globe 0.3 m across on top, lit
        const int bands = 8; const float h = 2.4f;
        for (int i = 0; i < bands; i++)
        {
            var band = Quad(root, "Pole band", PoleMesh(0.04f, h / bands), i % 2 == 0 ? BeaconBlack : BeaconWhite);
            band.transform.localPosition = new Vector3(0f, i * h / bands, 0f);
        }
        var col = root.GetChild(0).gameObject.AddComponent<BoxCollider>();
        col.center = new Vector3(0f, 0.95f, 0f); col.size = new Vector3(0.1f, 1.9f, 0.1f);
        var globe = Quad(root, "Globe", SphereMesh, BeaconGlobe);
        globe.transform.localPosition = new Vector3(0f, h + 0.15f, 0f);
        globe.transform.localScale = Vector3.one * 0.3f;
    }

    static Mesh SphereMesh
    {
        get
        {
            if (_meshes.TryGetValue("sphere", out var m) && m != null) return m;
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            m = tmp.GetComponent<MeshFilter>().sharedMesh;
            if (Application.isPlaying) Destroy(tmp); else DestroyImmediate(tmp);
            return _meshes["sphere"] = m;
        }
    }

    static Material Plain(string key, Color c, float smooth, Color emission)
    {
        if (_materials.TryGetValue(key, out var m) && m != null) return m;
        m = new Material(LitShader) { name = key, hideFlags = HideFlags.DontSave };
        m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", smooth);
        if (emission.maxColorComponent > 0f) { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", emission); }
        return _materials[key] = m;
    }
    static Material BeaconBlack => Plain("Beacon black", new Color(0.05f, 0.05f, 0.05f), 0.4f, Color.black);
    static Material BeaconWhite => Plain("Beacon white", new Color(0.9f, 0.9f, 0.88f), 0.4f, Color.black);
    static Material BeaconGlobe => Plain("Beacon globe", new Color(1f, 0.55f, 0.08f), 0.7f, new Color(1f, 0.45f, 0.05f) * 1.2f);

    static GameObject Quad(Transform parent, string name, Mesh mesh, Material mat)
    {
        var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.TwoSided;
        return go;
    }

    // ---- meshes and materials (shared by all signs)

    static readonly Dictionary<string, Mesh> _meshes = new Dictionary<string, Mesh>();
    static readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();

    static Mesh PlateMesh(float w, float h, bool back)
    {
        var key = $"plate {w:F2} {h:F2} {back}";
        if (_meshes.TryGetValue(key, out var m) && m != null) return m;
        m = new Mesh { name = key, hideFlags = HideFlags.DontSave };
        float z = back ? -0.006f : 0.006f;
        m.vertices = new[] { new Vector3(-w / 2, -h / 2, z), new Vector3(w / 2, -h / 2, z), new Vector3(w / 2, h / 2, z), new Vector3(-w / 2, h / 2, z) };
        // the front looks towards +z (towards the traffic): the back's picture is mirrored
        m.uv = back ? new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) }
                    : new[] { new Vector2(1, 0), new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1) };
        m.triangles = back ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 };
        m.RecalculateNormals();
        m.RecalculateBounds();
        _meshes[key] = m;
        return m;
    }

    static Mesh PoleMesh(float r, float h)
    {
        var key = $"pole {r:F3} {h:F2}";
        if (_meshes.TryGetValue(key, out var m) && m != null) return m;
        m = new Mesh { name = key, hideFlags = HideFlags.DontSave };
        var v = new List<Vector3>(); var t = new List<int>();
        int seg = 8;
        for (int i = 0; i <= seg; i++)
        {
            float a = i * Mathf.PI * 2f / seg;
            v.Add(new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r));
            v.Add(new Vector3(Mathf.Cos(a) * r, h, Mathf.Sin(a) * r));
        }
        for (int i = 0; i < seg; i++) { int b = i * 2; t.AddRange(new[] { b, b + 1, b + 3, b, b + 3, b + 2 }); }
        m.SetVertices(v); m.SetTriangles(t, 0);
        m.RecalculateNormals(); m.RecalculateBounds();
        _meshes[key] = m;
        return m;
    }

    static Shader LitShader => Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

    static Material PoleMaterial
    {
        get
        {
            if (_materials.TryGetValue("pole", out var m) && m != null) return m;
            m = new Material(LitShader) { name = "Sign pole", hideFlags = HideFlags.DontSave };
            m.SetColor("_BaseColor", new Color(0.55f, 0.56f, 0.57f));
            m.SetFloat("_Metallic", 0.6f); m.SetFloat("_Smoothness", 0.45f);
            return _materials["pole"] = m;
        }
    }

    static Material Cutout(string name, Texture2D tex, float smooth)
    {
        var m = new Material(LitShader) { name = name, hideFlags = HideFlags.DontSave };
        m.SetTexture("_BaseMap", tex); m.SetTexture("_MainTex", tex);
        m.SetFloat("_AlphaClip", 1f); m.SetFloat("_Cutoff", 0.5f); m.EnableKeyword("_ALPHATEST_ON");
        m.SetFloat("_Smoothness", smooth);
        m.SetFloat("_Cull", 2f);
        return m;
    }

    static Material SignMaterial(TrafficSignKind kind, int limit, SignStyle style)
    {
        var key = $"{kind} {limit} {style}";
        if (_materials.TryGetValue(key, out var m) && m != null) return m;
        return _materials[key] = Cutout("Sign " + key, SignPainter.Paint(kind, limit, false, style), 0.55f);
    }

    static Material BackMaterial(TrafficSignKind kind, int limit, SignStyle style)
    {
        var key = $"back {kind} {style}";
        if (_materials.TryGetValue(key, out var m) && m != null) return m;
        return _materials[key] = Cutout("Sign back " + kind + " " + style, SignPainter.Paint(kind, limit, true, style), 0.3f);
    }
}
