using CoupledSim.Sound;
using UnityEngine;

/// <summary>
/// An ambulance's or a police car's blue lights and siren, on while it drives to a call (<see cref="TrafficCar.OnCall"/>;
/// on another participant's screen from its synced pose, <see cref="AvatarPose.Beacons"/>). Two blue lamps on the roof,
/// one each side, flash twice in turn, left then right, twice a second, as the blue lights of Dutch emergency vehicles
/// do, each with a blue light that lights the street around it. The siren is the two-tone horn
/// (<see cref="SoundClips.Siren"/>) at 110 dB(A) at 3 m, falling 6 dB per doubling of distance (3D, logarithmic
/// roll-off, Doppler shift, air absorption) and 20 dB quieter heard from inside a car, levels capped at 80 dB(A) at the
/// participant's ears as the drones' are.
/// </summary>
public class EmergencyBeacons : MonoBehaviour
{
    /// <summary>Siren level (dB(A)) at <see cref="SirenRefMetres"/>.</summary>
    public const float SirenDbA = 110f, SirenRefMetres = 3f, CapDbA = 80f;
    bool _on, _built;
    Renderer[] _lamps;
    Light[] _lights;
    Material _lit, _dark;
    AudioSource _src;
    AudioLowPassFilter _lp;
    float _phase;

    /// <summary>Blue lights and siren on.</summary>
    public bool On
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            if (_on && !_built) Build();
            if (!_built) return;
            if (!_on) Show(false, false);
            if (_src != null) { if (_on) { _src.time = Random.value * _src.clip.length * 0.9f; _src.Play(); } else _src.Stop(); }
        }
    }

    void Build()
    {
        _built = true;
        _phase = Random.value;
        // the roof: the top of the body's meshes (in the vehicle's own frame), in the middle across and along it
        bool any = false; Material template = null;
        Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
        foreach (var mf in GetComponentsInChildren<MeshFilter>())
        {
            var r = mf.GetComponent<MeshRenderer>();
            if (r == null || !r.enabled || mf.sharedMesh == null) continue;
            var mb = mf.sharedMesh.bounds;
            for (int k = 0; k < 8; k++)
            {
                var c = mb.center + Vector3.Scale(mb.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                var q = transform.InverseTransformPoint(mf.transform.TransformPoint(c));
                lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q);
            }
            any = true;
            if (template == null) template = r.sharedMaterial;
        }
        if (!any) return;
        var top = new Vector3((lo.x + hi.x) / 2f, hi.y, (lo.z + hi.z) / 2f);
        float halfAcross = Mathf.Clamp((hi.x - lo.x) * 0.22f, 0.25f, 0.45f);
        _lit = template != null ? new Material(template) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
        _lit.name = "Blue light (lit)";
        var blue = new Color(0.1f, 0.3f, 1f);
        if (_lit.HasProperty("_BaseColor")) _lit.SetColor("_BaseColor", blue);
        if (_lit.HasProperty("_BaseMap")) _lit.SetTexture("_BaseMap", null);
        if (_lit.HasProperty("_Color")) _lit.SetColor("_Color", blue);
        if (_lit.HasProperty("_MainTex")) _lit.SetTexture("_MainTex", null);
        _lit.SetColor("_EmissionColor", blue * 12f);
        _lit.EnableKeyword("_EMISSION");
        _lit.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        _dark = new Material(_lit) { name = "Blue light (dark)" };
        _dark.SetColor("_EmissionColor", Color.black);
        _dark.DisableKeyword("_EMISSION");
        if (_dark.HasProperty("_BaseColor")) _dark.SetColor("_BaseColor", new Color(0.05f, 0.1f, 0.35f));
        _lamps = new Renderer[2]; _lights = new Light[2];
        for (int i = 0; i < 2; i++)
        {
            var lamp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            lamp.name = i == 0 ? "Blue light left" : "Blue light right";
            // (no collider: it is not in anyone's way, nor counted by the checks and the collision audit)
            DestroyImmediate(lamp.GetComponent<Collider>());
            lamp.transform.SetParent(transform, false);
            lamp.transform.localPosition = top + new Vector3(i == 0 ? -halfAcross : halfAcross, 0.06f, 0f);
            lamp.transform.localScale = new Vector3(0.22f, 0.12f, 0.16f);
            var r = lamp.GetComponent<MeshRenderer>();
            r.sharedMaterial = _dark;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _lamps[i] = r;
            var lgo = new GameObject("Blue light");
            lgo.transform.SetParent(lamp.transform, false);
            lgo.transform.localPosition = new Vector3(0f, 1.5f, 0f);
            var l = lgo.AddComponent<Light>();
            l.type = LightType.Point; l.color = blue; l.range = 14f; l.intensity = 4f; l.shadows = LightShadows.None; l.enabled = false;
            _lights[i] = l;
        }
        // the siren (not where the participant listens to nothing: no AudioListener, as in the tests)
        if (FindAnyObjectByType<AudioListener>() == null && Soundscape.Current == null) return;
        _src = gameObject.AddComponent<AudioSource>();
        _src.clip = SoundClips.Siren();
        _src.loop = true;
        _src.playOnAwake = false;
        _src.spatialBlend = 1f;
        _src.rolloffMode = AudioRolloffMode.Logarithmic;
        // closer than this it stays at the cap
        _src.minDistance = SirenRefMetres * Mathf.Pow(10f, (SirenDbA - CapDbA) / 20f);
        _src.maxDistance = 2000f;
        _src.dopplerLevel = 1f;
        _src.volume = 0f;
        _lp = gameObject.AddComponent<AudioLowPassFilter>();
    }

    void Show(bool left, bool right)
    {
        if (_lamps == null) return;
        for (int i = 0; i < 2; i++)
        {
            bool on = i == 0 ? left : right;
            if (_lamps[i] != null) _lamps[i].sharedMaterial = on ? _lit : _dark;
            if (_lights[i] != null) _lights[i].enabled = on;
        }
    }

    void Update()
    {
        if (!_on || !_built) return;
        // two short flashes a side, left then right, twice a second
        float t = Mathf.Repeat(Time.time * 2f + _phase, 1f);
        bool Flash(float from) => (t >= from && t < from + 0.09f) || (t >= from + 0.17f && t < from + 0.26f);
        Show(Flash(0f), Flash(0.5f));
        if (_src == null) return;
        var sc = Soundscape.Current;
        bool inside = sc != null && sc.InsideCar;
        float cutoff = 22000f;
        if (sc != null && sc.Listener != null) cutoff = AirAbsorption.Cutoff(Vector3.Distance(sc.Listener.position, transform.position));
        if (inside) cutoff = Mathf.Min(cutoff, 1000f);
        _lp.cutoffFrequency = cutoff;
        _src.volume = sc != null ? sc.ClipGain(CapDbA + (inside ? -20f : 0f)) : 0.3f;
    }

    void OnDisable() { if (_src != null) _src.Stop(); }
    void OnEnable() { if (_on && _src != null && !_src.isPlaying) _src.Play(); }
}
