using System.Collections.Generic;
using System.Linq;
using CoupledSim.Traffic;
using UnityEngine;
using UnityStandardAssets.Utility;

/// <summary>
/// Drives an AI car along its waypoint circuit with a car-following model (IDM, Gipps or Krauss).
/// It looks ahead along its own path for the nearest obstacle - another car, a pedestrian on the
/// road, or the stop line of a red/yellow traffic light - and gives AICar the resulting speed.
/// Added at spawn time by <see cref="TrafficSpawner"/>; runs on the host only.
/// </summary>
[RequireComponent(typeof(AICar))]
public class TrafficCar : MonoBehaviour
{
    public CarFollowingModelType ModelType = CarFollowingModelType.IDM;
    public float DesiredSpeed = 13.9f;
    /// <summary>On roads over 55 km/h (rural roads, motorways): the speed limit times this (a driver's own factor);
    /// below: DesiredSpeed, at most the limit. 0: always DesiredSpeed (a fixed speed was asked for).</summary>
    public float SpeedLimitFactor = 1f;
    float _limitDesired = -1f, _nextLimit;
    int _endsRoute;
    [Tooltip("How far ahead along the path the driver looks (m).")]
    public float LookAhead = 80f;
    [Tooltip("Sideways distance (m) from the path within which something counts as being in the lane.")]
    public float LaneHalfWidth = 1.4f;
    [Tooltip("Stop for pedestrians on the road ahead.")]
    public bool YieldToPedestrians = true;
    [Tooltip("Stop at red (and yellow, if it can stop comfortably) traffic lights.")]
    public bool ObeyTrafficLights = true;
    public float VehicleLength = 4.5f;
    /// <summary>The fastest it drives (m/s) whatever the limit: a lorry or a bus 80-88 km/h (VaryDriver).</summary>
    public float MaxSpeed = float.PositiveInfinity;
    /// <summary>A lorry or a bus: over 7.5 m long.</summary>
    public bool Heavy => VehicleLength > 7.5f;

    /// <summary>
    /// The driver's own ways (the map's traffic, after FitToBody): a car keeps 0.9-2.4 s behind the one ahead (most about
    /// 1.3 s), speeds up at 0.9-1.5 m/s² and brakes comfortably at 1.8-2.6 m/s²; a lorry or a bus keeps 1.6-2.2 s, speeds
    /// up at 0.5-0.75 m/s², brakes at 1.6 m/s² and drives no faster than 80-88 km/h (their limit in most of Europe and
    /// their speed limiters), in the right lane: on the A270 every vehicle kept the same 1.5 s and a lorry went at the
    /// cars' 100 km/h.
    /// </summary>
    public void VaryDriver(System.Random rng)
    {
        if (!(Model is IntelligentDriverModel idm)) return;
        float U() => (float)rng.NextDouble();
        if (Heavy)
        {
            idm.TimeHeadway = 1.6f + 0.6f * U(); idm.MaxAcceleration = 0.5f + 0.25f * U(); idm.ComfortableDeceleration = 1.6f;
            idm.LowSpeedBoost = 0.5f;   // (a lorry or a bus pulls away at about 1 m/s²)
            MaxSpeed = (80f + 8f * U()) / 3.6f;
        }
        else
        {
            float n = Mathf.Sqrt(-2f * Mathf.Log(Mathf.Max(1e-6f, U()))) * Mathf.Cos(2f * Mathf.PI * U());
            idm.TimeHeadway = Mathf.Clamp(1.3f * Mathf.Exp(0.25f * n), 0.9f, 2.4f);
            idm.MaxAcceleration = 0.9f + 0.6f * U(); idm.ComfortableDeceleration = 1.8f + 0.8f * U();
            idm.LowSpeedBoost = 1f;   // (pulling away at about 2-3 m/s²: IntelligentDriverModel.LowSpeedBoost)
        }
        // (its reaction moving off, MoveOffDelay: drawn after the rest, so those stay as they were)
        float r = Mathf.Sqrt(-2f * Mathf.Log(Mathf.Max(1e-6f, U()))) * Mathf.Cos(2f * Mathf.PI * U());
        _reactBase = Mathf.Clamp((Heavy ? 1.1f : 0.9f) * Mathf.Exp(0.3f * r), 0.5f, 1.8f);
        _reactRng = new System.Random(rng.Next());
        _baseHeadway = idm.TimeHeadway; _baseAccel = idm.MaxAcceleration; _baseDecel = idm.ComfortableDeceleration;
    }
    float _baseHeadway = -1f, _baseAccel, _baseDecel; Weather _wxApplied = (Weather)(-1);

    /// <summary>
    /// The weather's effect on driving and riding (EnvironmentController.Weather), as a factor on the speed it wants: in
    /// rain and snow drivers go slower, keep longer gaps and speed up and brake more gently, in fog slower still for what
    /// they cannot see. Free-flow speeds fall by about 2-4% in light rain and 5-10% in heavy rain, 8-10% in light snow,
    /// 30-40% in heavy snow (Highway Capacity Manual, chapter 11; Ibrahim and Hall, 1994; Rakha et al., 2008) and 10-12%
    /// in fog; drivers keep longer gaps in rain, fog and snow (longer time headways in fog in a driving simulator:
    /// Hoogendoorn et al., 2010), here 10-35% longer. Cyclists ride about as fast in rain (the wish to get out of it and the care on a wet road cancel) and slower
    /// in snow. Applied to the car-following model's gaps and accelerations once the weather changes (ApplyWeather).
    /// </summary>
    float WeatherSpeed()
    {
        var env = EnvironmentController.Instance;
        // (not the participant's autopilot, which keeps the speed the trial set)
        if (env == null || _automated) return 1f;
        var w = env.Weather;
        if (w != _wxApplied) ApplyWeather(w);
        if (IsRider) return w == Weather.HeavySnow ? 0.75f : w == Weather.LightSnow ? 0.85f : 1f;
        return WeatherSpeedOf(w);
    }

    /// <summary>The weather's longer gaps and gentler speeding up and braking (WeatherSpeed), on the driver's own values
    /// (VaryDriver).</summary>
    void ApplyWeather(Weather w)
    {
        _wxApplied = w;
        if (IsRider || _baseHeadway < 0f || !(Model is IntelligentDriverModel idm)) return;
        float h = 1f, a = 1f, b = 1f;
        switch (w)
        {
            case Weather.LightRain: h = 1.1f; b = 0.9f; break;
            case Weather.HeavyRain: h = 1.2f; a = 0.9f; b = 0.85f; break;
            case Weather.Fog: h = 1.15f; b = 0.9f; break;
            case Weather.LightSnow: h = 1.2f; a = 0.8f; b = 0.8f; break;
            case Weather.HeavySnow: h = 1.35f; a = 0.65f; b = 0.7f; break;
        }
        idm.TimeHeadway = _baseHeadway * h; idm.MaxAcceleration = _baseAccel * a; idm.ComfortableDeceleration = _baseDecel * b;
        if (DebugTraffic && !_weatherLogged) { _weatherLogged = true; Debug.Log($"TrafficDebug: weather {w}: speeds x{WeatherSpeedOf(w):F2}, gaps x{h:F2}, speeding up x{a:F2}, braking x{b:F2}"); }
    }
    static bool _weatherLogged;
    static float WeatherSpeedOf(Weather w) => w == Weather.LightRain ? 0.97f : w == Weather.HeavyRain ? 0.92f : w == Weather.Fog ? 0.88f : w == Weather.LightSnow ? 0.9f : w == Weather.HeavySnow ? 0.65f : 1f;
    float _reactBase, _goAt = -1f;
    bool _reacted;
    System.Random _reactRng;
    /// <summary>-debugTraffic: moves off from standing with the driver's reaction, and of them the slow ones (looking elsewhere).</summary>
    public static int MoveOffs, SlowMoveOffs;

    /// <summary>
    /// Moving off: a driver of the map's traffic standing over a second sets off a moment after its way clears (the light
    /// turning green, the one ahead moving off), not in the same step: 0.5-1.8 s, most about 0.9 s (a lorry or a bus 1.1 s),
    /// each start a little different; one start in 25 after standing over 10 s (at a red light, looking elsewhere) 1.5-3.5 s
    /// later still. With the car-following model alone the whole queue at a green light moved off in the same second, each
    /// car as soon as the gap ahead had grown by a few centimetres; drivers move off one after another, the queue leaving
    /// about 2 s a car. Not riders, nor the participant's autopilot.
    /// </summary>
    void MoveOffDelay()
    {
        if (_reactBase <= 0f || IsRider || _automated) return;
        // (once a standstill: crawling on in a queue, held a moment by its last check, it does not react again until it
        // has driven off, over 1 m/s)
        if (Speed > 1f) { _goAt = -1f; _reacted = false; return; }
        if (_reacted) return;
        if (Acceleration <= 0.2f) { _goAt = -1f; return; }
        if (Speed >= 0.1f || _stoppedSince <= 0f || Time.time - _stoppedSince < 1f) return;
        if (_goAt < 0f)
        {
            float t = _reactBase * (0.8f + 0.4f * (float)_reactRng.NextDouble());
            if (Time.time - _stoppedSince > 10f && _reactRng.NextDouble() < 0.04) { t += 1.5f + 2f * (float)_reactRng.NextDouble(); SlowMoveOffs++; }
            _goAt = Time.time + t; MoveOffs++;
        }
        if (Time.time < _goAt) { Acceleration = 0f; LeaderDescription += " (about to move off)"; }
        else _reacted = true;
    }
    public float VehicleWidth = 1.8f;

    /// <summary>The vehicle's length and width from its body (the box collider on its root that VehicleBuilder fits to
    /// the model): a van, a truck or a bus keeps its gap to the vehicle ahead from its own front bumper, and turns in its
    /// own wider circle (AICar.SteerPursuit), not a 4.5 m car's.</summary>
    public void FitToBody()
    {
        float length = 0f, width = 0f;
        if (TryGetComponent<BoxCollider>(out var box) && !box.isTrigger)
        {
            var s = transform.lossyScale;
            length = box.size.z * Mathf.Abs(s.z); width = box.size.x * Mathf.Abs(s.x);
        }
        // (a root box that is not the body, as the 1 m cube many models carry: the size of what one sees, its meshes,
        // so an SUV or a van is not taken for a 4.5 by 1.8 m car and brushed past)
        var seen = SeenSize(out var centre);
        // (a bus's or lorry's mirrors stand out 0.2-0.3 m a side above the cars: its box is the body)
        float mirrors = length >= 6f ? 0.5f : 0.1f;
        if (seen.x > 0f && (length < 2.5f || length > 25f || width < 1.2f || width > 3.2f || seen.y > length + 0.1f || seen.x > width + mirrors))
        { length = Mathf.Max(length < 2.5f || length > 25f ? 0f : length, seen.y); width = Mathf.Max(width < 1.2f || width > 3.2f ? 0f : width, seen.x); }
        if (length < 2.5f || length > 25f || width < 1.2f || width > 3.2f) return;   // (not a car's body)
        VehicleLength = length; VehicleWidth = width;
        if (DebugTraffic && _sizeLogged.Add(name.Split('(')[0]))
            Debug.Log($"TrafficDebug: size of {name}: {length:F2} by {width:F2} m (box {(box != null ? $"{box.size.z * Mathf.Abs(transform.lossyScale.z):F2} by {box.size.x * Mathf.Abs(transform.lossyScale.x):F2}" : "none")}, meshes {seen.y:F2} by {seen.x:F2}, their centre {centre.x:F2} m right, {centre.y:F2} m ahead of the pivot)");
    }
    static readonly HashSet<string> _sizeLogged = new HashSet<string>();

    /// <summary>
    /// A vehicle of the map's traffic whose body lies well ahead of or behind its pivot (the articulated bus: its pivot
    /// at the front section's rear axle, the body's middle 3.7 m ahead) gets its pivot moved to the body's middle: the
    /// traffic's checks (gaps, guards, stops clear of crossing lanes) and the collision audit take a vehicle's body as
    /// centred on its pivot, and took the bus's rear 3.7 m behind where it is (stopping for, and counting contacts with,
    /// a lamp post and a tree behind it in São Paulo) and its front 3.7 m short. Nothing moves in the world: the root
    /// moves forward and its parts, colliders and the hitch of a rear section back. Not for a participant's vehicle,
    /// whose position is logged.
    /// </summary>
    public void CentrePivot()
    {
        float ahead;
        if (TryGetComponent<BoxCollider>(out var box) && !box.isTrigger && Mathf.Abs(box.size.z * Mathf.Abs(transform.lossyScale.z) - VehicleLength) < 0.2f)
            ahead = box.center.z * transform.lossyScale.z;
        else { SeenSize(out var c); ahead = c.y; }
        if (Mathf.Abs(ahead) < 0.5f) return;
        float local = ahead / transform.lossyScale.z;
        var shift = new Vector3(0f, 0f, local);
        for (int i = 0; i < transform.childCount; i++) transform.GetChild(i).localPosition -= shift;
        foreach (var c in GetComponents<Collider>())
        {
            if (c is BoxCollider b) b.center -= shift;
            else if (c is CapsuleCollider cc) cc.center -= shift;
            else if (c is SphereCollider sc) sc.center -= shift;
            else if (c is WheelCollider wc) wc.center -= shift;
        }
        if (TryGetComponent<ArticulatedTrailer>(out var art)) art.HitchLocal -= shift;
        var to = transform.position + transform.forward * ahead;
        transform.position = to;
        if (TryGetComponent<Rigidbody>(out var rb)) { rb.position = to; if (!rb.automaticCenterOfMass) rb.centerOfMass -= shift; }
        Physics.SyncTransforms();
        if (DebugTraffic) Debug.Log($"TrafficDebug: {name}: pivot moved {ahead:F2} m ahead, to its body's middle");
    }

    /// <summary>The width (x) and length (y) of the vehicle's visible meshes, in its own frame (wheels, mirrors and all;
    /// not lights' glow, shadows or anything over 25 m), and their centre's offset from the pivot (x right, y ahead).</summary>
    Vector2 SeenSize(out Vector2 centre)
    {
        centre = Vector2.zero;
        var w2l = transform.worldToLocalMatrix;
        bool any = false; Vector3 min = Vector3.zero, max = Vector3.zero;
        // (an articulated vehicle's rear section, a child until it starts: not the front's body)
        var rear = TryGetComponent<ArticulatedTrailer>(out var art) ? art.Trailer : null;
        foreach (var r in GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer) continue;
            if (rear != null && r.transform.IsChildOf(rear)) continue;
            Bounds lb;
            if (r is MeshRenderer && r.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null) lb = mf.sharedMesh.bounds;
            else if (r is SkinnedMeshRenderer sk && sk.sharedMesh != null) lb = sk.sharedMesh.bounds;
            else continue;
            string n = r.name.ToLowerInvariant();
            if (n.Contains("shadow") || n.Contains("glow") || n.Contains("flare") || n.Contains("beam") || n.Contains("driver") || n.Contains("bip")) continue;
            var m = w2l * r.transform.localToWorldMatrix;
            for (int i = 0; i < 8; i++)
            {
                var c = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                var q = m.MultiplyPoint3x4(c);
                if (!any) { min = max = q; any = true; } else { min = Vector3.Min(min, q); max = Vector3.Max(max, q); }
            }
        }
        if (!any) return Vector2.zero;
        var size = max - min;
        if (size.z > 25f || size.x > 4f) return Vector2.zero;
        centre = new Vector2((min.x + max.x) / 2f, (min.z + max.z) / 2f);
        return new Vector2(size.x, size.z);
    }
    [Tooltip("Comfortable lateral acceleration in bends (m/s²); drivers slow down before curves to stay below it.")]
    public float MaxLateralAcceleration = 2.5f;

    [Header("State (read only)")]
    public float Speed;
    public float Acceleration;
    public string LeaderDescription;
    [Tooltip("Gap to what this car follows or stops for (m; infinite on a free road): how far it will go on.")]
    public float LeaderGap = float.PositiveInfinity;

    public ICarFollowingModel Model { get; private set; }

    /// <summary>
    /// SafetyOnly: the car keeps its own (scripted) speed profile; only when a car is close ahead
    /// is its speed capped to a safe following speed (Krauss safe speed), so scripted AVs do not
    /// run into traffic. Pedestrians and lights are left to the script in this mode.
    /// </summary>
    public bool SafetyOnly { get; private set; }

    AICar _car;
    WaypointProgressTracker _tracker;
    WaypointCircuit _circuit;

    // shared lists, rebuilt at most once per physics step
    struct CachedCar { public Transform t; public Vector3 pos, fwd; public TrafficCar tc; public string name; }
    struct CachedPed { public Vector3 pos; public string name; }
    struct CachedAnimal { public Vector3 pos; public string species; }
    /// <summary>A pedestrian at a zebra with no signal: its line from kerb to kerb, and how far over it the pedestrian is.</summary>
    struct CachedZebra { public Vector3 near, far, across; public float len, pedS; public string name; public int id; }
    struct CachedLight
    {
        public CarTrafficLight light;
        public Vector3 pos, facing;
        public float height;   // (of its lenses)
        public LightState state;
        public CarTrafficLight.TurnArrow arrow;
        public bool hasLeftArrow, hasRightArrow;
    }

    static readonly List<PlayerAvatar> _avatarObjects = new List<PlayerAvatar>();
    static readonly List<CarTrafficLight> _lights = new List<CarTrafficLight>();
    static readonly List<CachedCar> _cars = new List<CachedCar>();
    static readonly List<CachedPed> _pedestrians = new List<CachedPed>();
    static readonly List<CachedAnimal> _animals = new List<CachedAnimal>();
    static readonly List<CachedLight> _activeLights = new List<CachedLight>();
    static readonly List<CachedLight> _greenArrows = new List<CachedLight>();

    static readonly List<CachedCar> _nearCars = new List<CachedCar>();
    static readonly List<CachedPed> _nearPeds = new List<CachedPed>();
    static readonly List<CachedAnimal> _nearAnimals = new List<CachedAnimal>();
    static readonly List<CachedZebra> _zebras = new List<CachedZebra>();
    readonly List<CachedZebra> _nearZebras = new List<CachedZebra>();
    int _zebraFor; float _zebraSeen = -10f;
    static readonly List<CachedLight> _nearLights = new List<CachedLight>();
    static readonly List<CachedCar> _standing = new List<CachedCar>();
    /// <summary>The vehicle this one stopped or slowed for at its last look ahead (null: none, or not a vehicle), and the
    /// one it gave way to.</summary>
    Transform _blocker, _conflictWith;
    /// <summary>-debugTraffic: rings of vehicles waiting for each other, broken by the one giving way going on.</summary>
    static int RingsBroken;

    /// <summary>Whether <paramref name="t"/> waits for <paramref name="target"/>, directly or through up to eight others
    /// (<paramref name="lowest"/>: the lowest rank of those between them that give way, t included; not of those standing
    /// for a body in their path: a car giving way to the participant's car, which stood for that car's body in its way,
    /// never went on, the participant's rank being lower, and both stood for good).</summary>
    Transform _guardWhomLast; float _guardWhomAt = -10f;
    static bool WaitsFor(TrafficCar t, Transform target, out int lowest)
    {
        lowest = int.MaxValue;
        for (int i = 0; i < 8 && t != null; i++)
        {
            if (t._conflictWith != null && t._blocker == t._conflictWith) lowest = Mathf.Min(lowest, t._rank);
            // (or, with no vehicle ahead by the rules, the one the last check held it for within the last second: it
            // stands, so the check is not run every step; in Eindhoven a car with a free road stood 0 m short of one that
            // had nosed into its path and gave way to it, the two for good)
            var b = t._blocker != null ? t._blocker : Time.time - t._guardWhomAt < 1f ? t._guardWhomLast : null;
            if (b == null) return false;
            if (b == target) return true;
            if (!b.TryGetComponent(out t)) return false;
        }
        return false;
    }

    static int _cacheFrame = -1;
    static float _cacheFixedTime = -1f;
    static float _nextAvatarScan;
    static float _nextLightScan;

    public void Init(CarFollowingModelType type, float desiredSpeed, System.Random rng)
    {
        ModelType = type;
        DesiredSpeed = desiredSpeed;
        Model = CarFollowingModels.Create(type, desiredSpeed, rng);
        _car = GetComponent<AICar>();
        _tracker = GetComponent<WaypointProgressTracker>();
        _circuit = _tracker != null ? _tracker.Circuit : null;
        _car.ExternalSpeedControl = true;
        _rb = GetComponent<Rigidbody>();
        Speed = 0f;
    }

    /// <summary>On along another route, the same as its own up to a place ahead of it (MapTraffic.CarryOnAtRouteEnd): it is as
    /// far along that one as along its own.</summary>
    public void ChangeRoute(WaypointCircuit route)
    {
        float progress = _tracker.ProgressDistance;
        _tracker.Init(route);
        _tracker.SetProgress(progress);
        _circuit = route;
    }

    Rigidbody _rb;
    Collider[] _own;
    float _heldSince = -1f;
    /// <summary>Static obstacles (poles, trees, wall corners) this car was let through after being held by them.</summary>
    public static int Freed;

    /// <summary>Collision-avoidance supervisor for a car that follows its own script (e.g. the AV).</summary>
    public void InitSafetyOnly()
    {
        SafetyOnly = true;
        YieldToPedestrians = false;
        ObeyTrafficLights = false;
        _car = GetComponent<AICar>();
        _tracker = GetComponent<WaypointProgressTracker>();
        _circuit = _tracker != null ? _tracker.Circuit : null;
    }

    static void RefreshCaches()
    {
        float fixedNow = Time.fixedTime;
        if (_cacheFrame == Time.frameCount && _cacheFixedTime == fixedNow) return;
        _cacheFrame = Time.frameCount;
        _cacheFixedTime = fixedNow;

        float now = Time.time;
        if (now >= _nextAvatarScan || _avatarObjects.Count == 0)
        {
            _nextAvatarScan = now + 0.25f;
            _avatarObjects.Clear();
            _avatarObjects.AddRange(FindObjectsByType<PlayerAvatar>(FindObjectsSortMode.None));
        }
        if (now >= _nextLightScan)
        {
            _nextLightScan = now + 2f;
            _lights.Clear();
            _lights.AddRange(FindObjectsByType<CarTrafficLight>(FindObjectsSortMode.None));
        }

        _cars.Clear();
        _pedestrians.Clear();
        for (int i = 0; i < _avatarObjects.Count; i++)
        {
            var a = _avatarObjects[i];
            if (a == null || !a.gameObject.activeInHierarchy || a.Type == AvatarType.Drone) continue;
            var tr = a.transform;
            if (a.Type == AvatarType.Driver)
            {
                a.TryGetComponent<TrafficCar>(out var tc);
                _cars.Add(new CachedCar { t = tr, pos = tr.position, fwd = tr.forward, tc = tc, name = a.name });
            }
            else
            {
                _pedestrians.Add(new CachedPed { pos = tr.position, name = a.name });
            }
        }
        if (DebugTraffic) DebugCount();

        _animals.Clear();
        var allAnimals = AnimalAgent.All;
        for (int i = 0; i < allAnimals.Count; i++)
        {
            var animal = allAnimals[i];
            if (animal == null || animal.Current == AnimalAgent.State.Fly) continue;
            _animals.Add(new CachedAnimal { pos = animal.transform.position, species = animal.Species.ToString() });
        }

        // pedestrians at zebras with no signal, waiting at the kerb or on their way over (RVV 1990 art. 49: drivers let them
        // cross); not one that has stood at the kerb for over 30 s without going (drivers do not wait for ever)
        _zebras.Clear();
        var walkers = AIPedestrian.Active;
        for (int i = 0; i < walkers.Count; i++)
        {
            var pd = walkers[i];
            var pc = pd != null ? pd.Crossing : null;
            if (pc == null || !pc.Zebra || pc.Signal != null) continue;
            Vector3 a = pc.NearPoint, b = pc.FarPoint, across = Flat(b - a);
            float len = across.magnitude;
            if (len < 1f) continue;
            across /= len;
            float sp = Vector3.Dot(Flat(pd.transform.position - a), across);
            if (sp < 0.5f && Time.time - pd.AtCrossingSince > 30f) continue;
            _zebras.Add(new CachedZebra { near = a, far = b, across = across, len = len, pedS = sp, name = pd.transform.root.name, id = pc.GetEntityId().GetHashCode() });
        }
        ZebraWaits += _zebras.Count;

        _activeLights.Clear();
        _greenArrows.Clear();
        _recentGreen.Clear();
        for (int i = 0; i < _lights.Count; i++)
        {
            var light = _lights[i];
            if (light == null) continue;
            var st = light.State;
            if (DebugTraffic) NoteLight(light, st);
            if (st == LightState.GREEN && light.Arrow != CarTrafficLight.TurnArrow.None)
                _greenArrows.Add(new CachedLight { light = light, pos = light.transform.position, facing = LightFacing(light.transform), height = LensHeight(light), state = st, arrow = light.Arrow });
            if (st != LightState.RED && st != LightState.YELLOW && st != LightState.RED_AND_YELLOW) continue;
            var lt = light.transform;
            var lpos = lt.position;
            var lfacing = LightFacing(lt);
            bool hasLeft = false, hasRight = false;
            if (light.Arrow == CarTrafficLight.TurnArrow.None)
            {
                for (int j = 0; j < _lights.Count; j++)
                {
                    var o = _lights[j];
                    if (o == null || o.Arrow == CarTrafficLight.TurnArrow.None) continue;
                    if ((o.transform.position - lpos).sqrMagnitude < 8f * 8f && Vector3.Dot(LightFacing(o.transform), lfacing) > 0.9f)
                    {
                        if (o.Arrow == CarTrafficLight.TurnArrow.Left) hasLeft = true;
                        else if (o.Arrow == CarTrafficLight.TurnArrow.Right) hasRight = true;
                    }
                }
            }
            _activeLights.Add(new CachedLight
            {
                light = light,
                pos = lpos,
                facing = lfacing,
                height = LensHeight(light),
                state = st,
                arrow = light.Arrow,
                hasLeftArrow = hasLeft,
                hasRightArrow = hasRight,
            });
        }
    }

    void FixedUpdate()
    {
        if (SafetyOnly)
        {
            if (_circuit == null) return;
            Speed = TryGetComponent<Rigidbody>(out var rb) ? Mathf.Max(0f, Vector3.Dot(rb.linearVelocity, transform.forward)) : 0f;
            var lead = FindLeader(out LeaderDescription);
            if (lead.Present)
            {
                // Krauss safe speed with tau = 1 s and b = 4 m/s²
                const float tau = 1f, b = 4f;
                float g = Mathf.Max(0f, lead.Gap - 2f);
                float vMean = 0.5f * (Speed + lead.Speed);
                _car.SpeedCap = Mathf.Max(0f, lead.Speed + (g - lead.Speed * tau) / (vMean / b + tau));
            }
            else
            {
                _car.SpeedCap = float.PositiveInfinity;
            }
            return;
        }
        if (Model == null || _circuit == null) return;
        float dt = Time.fixedDeltaTime;
        Model.DesiredSpeed = Mathf.Min(LimitDesired(), CurveSpeed()) * WeatherSpeed();
        LookForEmergency();
        if (_onCall) Model.DesiredSpeed = Mathf.Min(OnCallSpeed(), CurveSpeed() * 1.1f);
        // (giving way to one: ahead of it the same way slowing to a crawl at the verge; in its way across or towards it,
        // stopping; at about 1.5-2 m/s², the model's wish a fifth under its speed: a wish far under it brakes at once)
        else if (_yieldMode > 0) Model.DesiredSpeed = Mathf.Min(Model.DesiredSpeed, Mathf.Max(_yieldMode == 1 ? 2f : 0.1f, Speed * 0.8f));
        if (IsRider && RideLanes) UpdateRideLane(dt);
        else if (!IsRider)
        {
            UpdateMotorwayLane(dt);
            UpdateTwoWay();
            // (where it drives across its lane: a lane over on a motorway; towards the verge for an oncoming one on a narrow
            // road; out round a cyclist)
            float goal = _laneDelta * _laneWidth + _kerbSide * _edge + _pass;
            goal += RoundFixed(goal);
            LateralRight = Mathf.MoveTowards(LateralRight, goal, dt * (_laneDelta != 0 || Mathf.Abs(_pass) > 0f ? 0.9f : 0.6f));
            if (_edge > 0f) Model.DesiredSpeed = Mathf.Min(Model.DesiredSpeed, 7f);
        }
        if (IsRider && Time.time >= _nextGroundLook)
        {
            _nextGroundLook = Time.time + 0.5f + (_rank % 5) * 0.05f;
            OnCyclePath = MapTraffic.SeenGroundAt(transform.position) == MapTraffic.Ground.Cycle;
        }
        if (IsRider && RideLanes) RideRound();
        var leader = FindLeader(out LeaderDescription);
        MarkArrowsComing();
        LeaderGap = leader.Present ? leader.Gap : float.PositiveInfinity;
        _leaderSpeed = leader.Speed;
        if (Speed > 0.3f) _stoppedSince = 0f; else if (_stoppedSince == 0f) _stoppedSince = Time.time;
        if (_stoppedSince > 0f) { _standFrom = _stoppedSince; _standTo = Time.time; }
        NoteCrossing();
        Acceleration = Model.Acceleration(Speed, leader, dt);
        // (merging: a gap in the lane it merges into, or giving way to the one merging into its lane)
        if (!IsRider && Time.time >= _nextMerge)
        {
            _nextMerge = Time.time + 0.25f;
            var m = MergeLeader(out var mergeWhat, out var mergeWith);
            if (mergeWith != null && mergeWith != _mergeWith)
            {
                MergeYields++;
                if (DebugTraffic && NearAutopilot(150f)) Debug.Log($"TrafficDebug: merge: {name} at ({transform.position.x:F0},{transform.position.z:F0}), {Speed * 3.6f:F0} km/h: {mergeWhat}");
            }
            _merge = m; _mergeWhat = mergeWhat; _mergeWith = mergeWith;
        }
        else if (_merge.Present) _merge.Gap = Mathf.Max(0.1f, _merge.Gap - (Speed - _merge.Speed) * dt);   // (closing in between the checks)
        if (_merge.Present && _mergeWith != null)
        {
            float a = Model.Acceleration(Speed, _merge, dt);
            if (a < Acceleration) { Acceleration = a; LeaderDescription = _mergeWhat; LeaderGap = _merge.Gap; _blocker = _mergeWith; }
        }
        MoveOffDelay();
        Speed = Mathf.Max(0f, Speed + Acceleration * dt);
        // the model's speed stays close to the body's: a car held by something (a pole, a kerb, another car) does not
        // go on believing it drives on, and the cars behind it, which follow its speed, stop behind it
        float body = _rb != null && !_rb.isKinematic ? Mathf.Max(0f, Vector3.Dot(_rb.linearVelocity, transform.forward)) : Speed;
        Speed = Mathf.Min(Speed, body + 1.5f);
        // the last check: the body swept along its path, whatever the rules above decided, touches nothing (another
        // vehicle, a rider, a pedestrian, an animal, a post, a tree, a wall, a parked car): no faster than stops before it
        if (AuditOn) GuardState = $"v {Speed:F2} m/s, not checked (standing)";
        if (Speed > 0.01f)   // (also creeping: a cyclist crept into a bollard at 5 cm/s)
        {
            float free = ClearAhead(out var guardWhat, out var guardWhom);
            if (AuditOn) GuardState = $"v {Speed:F2} m/s, free {free:F2} m{(guardWhat != null ? " short of " + guardWhat : "")}, rules: {LeaderDescription}";
            if (free < float.PositiveInfinity)
            {
                float vmax = Mathf.Sqrt(2f * GuardBraking * Mathf.Max(0f, free - 0.3f));
                if (Speed > vmax || vmax < 0.3f)
                {
                    if (_guardSince < 0f) _guardSince = Time.time;
                    _guardAt = Time.time;
                    _guardWhat = guardWhat;
                    Acceleration = Mathf.Min(Acceleration, (vmax - Speed) / dt);
                    Speed = Mathf.Min(Speed, vmax); GuardFrames++;
                    // (held by a vehicle: that one is what it waits for, so a ring of vehicles waiting for each other, one of
                    // them giving way to this one, is seen and broken: the one giving way goes on; a car that had right of
                    // way at a junction stood for good against one waiting for it)
                    if (guardWhom != null) { _blocker = guardWhom; _guardWhomLast = guardWhom; _guardWhomAt = Time.time; }
                    _guardHeldByFixed = guardWhom == null && guardWhat != null && !guardWhat.StartsWith("a pedestrian");
                    if (_guardHeldByFixed)
                    {
                        // (the last check is not run while it stands: held since it was last held within a second)
                        if (_fixedHoldSince < 0f || Time.time - _fixedHoldAt > 1f) _fixedHoldSince = Time.time;
                        _fixedHoldAt = Time.time;
                        if (IsRider && Time.time - _fixedHoldSince > 1.5f && _dodgeOf == null) DodgeFixed();
                    }
                    if (_guardHeldByFixed && _guardSince >= 0f && Time.time - _guardSince > 3f) _squeezeUntil = Time.time + 4f;
                    if (IsRider && guardWhom != null && _guardSince >= 0f && Time.time - _guardSince > 4f && guardWhom.TryGetComponent<TrafficCar>(out var gv) && gv.Speed < 0.1f)
                    { if (!SqueezingPast) RiderSqueezes++; _squeezePastUntil = Time.time + 4f; }
                    LeaderDescription = $"{LeaderDescription} [stopping {free:F1} m short of {guardWhat}]";
                    if (DebugTraffic && _guardLogged.Add(name + "|" + guardWhat) && (_guardLogged.Count <= 40 || GetComponent<AutomatedDriving>() != null))
                        Debug.Log($"TrafficDebug: guard: {name} at {Speed * 3.6f:F0} km/h kept {free:F1} m short of {guardWhat}{(guardWhom == null ? $" (standing at ({_fixedAt.x:F1},{_fixedAt.z:F1}), {SideOfPath(_fixedAt):F2} m beside its path)" : "")} at ({transform.position.x:F1},{transform.position.z:F1}); its rules: {LeaderDescription}{(_automated && _guardDetail != null ? "; " + _guardDetail : "")}");
                }
            }
        }
        // (held within the last 1.5 s, creeping at most, counts as held still: the check stops it, its speed is then nought
        // and the check is not run while it stands, and it creeps off and is stopped again. In Eindhoven at rush hour an
        // articulated bus stood 0.0 m short of an oncoming car in a narrow street, held on and off like that, so it never
        // counted as held for 4 s, neither backed up, and the queue behind it stood ~60 s until both were recycled)
        if (!LeaderDescription.Contains("[stopping ") && (Speed > 1f || Time.time - _guardAt > 1.5f)) _guardSince = -1f;
        if (Squeezing || SqueezingPast) Speed = Mathf.Min(Speed, 1.4f);
        // two vehicles each held by the other for over 4 s (one stopped to let the other through a narrow street, its nose
        // in the other's turn): the one placed later backs up, up to 4 m at walking pace into room clear behind it, and then
        // waits until the other has gone by, as a driver does; else both stood for good and the queue behind them too
        // (the other held by its last check, or standing over 4 s by its rules for this one in its path: two cars nose to
        // nose in a narrow street in London, one stopped by its check, the other by its rules for the first, stood 20 s)
        // (riders too, two cyclists each in the other's path, one held by its check and the other standing for it, as at a
        // cycle path's crossing in Eindhoven for 77 s: walked back half a metre to a metre and a half, as a cyclist does, with
        // the one behind it 1-2 m back)
        float needBack = IsRider ? 0.5f : 1f;
        // (a car and a rider: the car backs up, as a rider does not back up for a car; the rider walks back only when the car
        // has no room behind it. In Eindhoven a cyclist stood 0.0 m short of a car's nose, held by its check, the car standing
        // by its rules for the cyclist in its path, 2 m apart, for 94 s: a rider backed up only for a rider)
        // (what holds each: its last check's vehicle of the last 1.5 s, else what its rules wait for. The bus's rules waited
        // for a car standing 36 m ahead, its check for the oncoming car between them, which waited for the bus)
        var holder = Holder;
        if (_reverseLeft <= 0f && Time.time >= _reverseAgain && holder != null && holder.TryGetComponent<TrafficCar>(out var other)
            && other.Holder == transform && (other.HeldLong || other.WaitingLong) && (!IsRider || other.IsRider || other.ClearBehind() < 1f)
            // (not when the other backs up already, or waits for this one after it did: two cyclists backed up in the same
            // step, and each then let the other by)
            && other._reverseLeft <= 0f && other._waitFor != transform
            // (this one held by its check, or standing by its rules while the other, held by its check, has no room to back
            // up: in Montreal a car turning across stood with its nose in another's lane, a cyclist waiting behind it, and the
            // other, with the road clear behind it, never backed up; both stood 41 s)
            && (HeldLong || _narrowFor == other.transform || (WaitingLong && other.HeldLong && (other.ClearBehind() < needBack || (other.IsRider && !IsRider))))
            && ClearBehind() >= needBack && (_narrowFor == other.transform || !other.HeldLong || _rank > other._rank || other.ClearBehind() < needBack || (other.IsRider && !IsRider)))
        {
            _reverseLeft = IsRider ? 1.5f : 4f; _backFor = other.transform; Reversals++;
            if (DebugTraffic) Debug.Log($"TrafficDebug: {name} backs up for {other.name} at ({transform.position.x:F1},{transform.position.z:F1}): each held by the other for {Time.time - _guardSince:F0} s");
        }
        // held by something fixed for over 6 s while well beside its lane (a wide turn or a swerve that ended against a
        // hedge or a post): it backs up 2.5 m at walking pace and then steers back onto its lane, as a driver does
        // (inching past with 3 cm to spare did not free a car 1.4 m beside its lane against a hedge in Eindhoven at rush
        // hour, and the queue behind it stood for good)
        if (!IsRider && _reverseLeft <= 0f && Time.time >= _reverseAgain && _guardHeldByFixed && _guardSince >= 0f && Time.time - _guardSince > 6f
            && _circuit != null && ClearBehind() >= 1.5f && Mathf.Abs(LaneOffset() - LateralRight) > 0.5f)
        {
            _reverseLeft = 2.5f; _backFor = null; Reversals++;
            if (DebugTraffic) Debug.Log($"TrafficDebug: {name} backs up off something fixed at ({transform.position.x:F1},{transform.position.z:F1}), {LaneOffset():F2} m beside its lane, held for {Time.time - _guardSince:F0} s");
        }
        if (_reverseLeft > 0f)
        {
            float room = ClearBehind();
            // (a rider at walking pace while any room is left: ClearBehind keeps 0.15 m to the sides and behind already)
            float back = IsRider ? (room > 0f ? 0.6f : 0f) : room > 0.5f ? Mathf.Min(1f, Mathf.Sqrt(2f * 2f * (room - 0.5f))) : 0f;
            if (back < 0.05f) _reverseLeft = 0f; else _reverseLeft -= back * dt;
            if (_reverseLeft <= 0f) { _waitFor = _backFor; _waitUntil = Time.time + 10f; _reverseAgain = Time.time + 12f; }
            Speed = 0f; Acceleration = 0f;
            LeaderDescription = $"backing up for {(_backFor != null ? _backFor.name : "a vehicle")}";
            _car.ExternalSpeed = -back; _car.ExternalAcceleration = 0f;
            return;
        }
        // (after backing up: waiting while the other comes by, until it is past this one's rear or 8 m away from it once
        // alongside, or 10 s have gone. "8 m away" alone let an articulated bus that backed up for a car 19 m off set off again
        // at once, the car still waiting for it)
        if (_waitFor != null && Time.time < _waitUntil && WaitingToLetBy(_waitFor))
        { Speed = 0f; Acceleration = Mathf.Min(Acceleration, 0f); LeaderDescription = $"letting {_waitFor.name} by"; }
        else _waitFor = null;
        // held: nothing ahead to stop for, wanting to drive, but not moving
        bool held = body < 0.5f && Model.DesiredSpeed > 2f && LeaderGap > 6f;
        if (!held) _heldSince = -1f; else if (_heldSince < 0f) _heldSince = Time.time;
        if (DebugTraffic && Time.time >= _nextHistory)
        {
            _nextHistory = Time.time + 0.25f;
            var rbv = TryGetComponent<Rigidbody>(out var rb0) ? rb0.linearVelocity.magnitude : -1f;
            float off = LaneOffset() - LateralRight;   // (a cyclist: from its own place across the path)
            if (Mathf.Abs(off) > Mathf.Abs(_maxOff)) { _maxOff = off; _maxOffAt = transform.position; }
            if (!IsRider && Speed > 1f)
            {
                LaneSamples++; if (Mathf.Abs(off) > 0.5f) LaneOff05++; if (Mathf.Abs(off) > 1f) LaneOff10++;
                // (and by route, with where: which lanes a run's vehicles drive beside)
                if (Mathf.Abs(off) > 0.5f && _circuit != null)
                {
                    var p0 = transform.position;
                    LaneOffBy.TryGetValue(_circuit.name, out var e);
                    LaneOffBy[_circuit.name] = (e.n + 1, e.n == 0 || Mathf.Abs(off) > e.max ? p0 : e.at, Mathf.Max(e.max, Mathf.Abs(off)));
                }
            }
            var line = $"t={Time.time:F2} prog={_tracker.ProgressDistance:F1} v={Speed:F1} rb={rbv:F1} pos=({transform.position.x:F1},{transform.position.z:F1}) off={off:F2} {LeaderDescription}";
            _history.Enqueue(line);
            while (_history.Count > 12) _history.Dequeue();
            // (first more than 0.8 m off its lane: the last 3 s, with what it was doing and what was round it)
            if (Mathf.Abs(off) > 0.8f && !_offLogged && _offLogs < 40)
            {
                _offLogged = true; _offLogs++;
                string near = string.Join(", ", _cars.Where(c => c.t != transform && Flat2(c.pos - transform.position) < 6f * 6f).Select(c => $"{c.name} {Mathf.Sqrt(Flat2(c.pos - transform.position)):F1} m"));
                // (the lane's tightest bend within 10 m, and whether the vehicle is off to its inside or outside)
                float tight = float.MaxValue, bendSign = 0f;
                for (float d = -10f; d <= 10f; d += 1f)
                {
                    var a = Flat(_circuit.GetRoutePosition(_tracker.ProgressDistance + d - 3f)); var b = Flat(_circuit.GetRoutePosition(_tracker.ProgressDistance + d)); var c = Flat(_circuit.GetRoutePosition(_tracker.ProgressDistance + d + 3f));
                    float cr = Vector3.Cross(b - a, c - b).y, twice = Vector3.Cross(b - a, c - a).magnitude;
                    if (twice < 1e-4f) continue;
                    float rad = (b - a).magnitude * (c - b).magnitude * (a - c).magnitude / (2f * twice);
                    if (rad < tight) { tight = rad; bendSign = Mathf.Sign(cr); }
                }
                string bend = tight < 200f ? $"bend {tight:F1} m to the {(bendSign > 0 ? "right" : "left")}, off to its {(Mathf.Sign(off) == bendSign ? "inside" : "outside")}" : "straight";
                Debug.Log($"TrafficDebug: off its lane: {name} ({(IsRider ? "rider" : $"{VehicleLength:F1} m")}) {off:F2} m at ({transform.position.x:F1},{transform.position.z:F1}), {bend}; wants {LateralRight:F2} m across (lane {_laneDelta}, passing {(_passing != null ? _passing.name : "none")} {_pass:F2}, verge {_edge:F2}); near: {(near.Length > 0 ? near : "nothing")}; the last 3 s: " + string.Join(" | ", _history));
            }
            if (Mathf.Abs(off) < 0.4f) _offLogged = false;
            // (-debugCar "Map traffic Map route 24 15": that vehicle's every line, with its heading)
            if (DebugCar != null && System.Array.IndexOf(DebugCar.Split(','), name) >= 0) Debug.Log($"TrafficDebug: {name}: {line} gap={LeaderGap:F2} acc={Acceleration:F2} y={transform.position.y:F2} heading {transform.eulerAngles.y:F0} yaw rate {_car.YawRate * Mathf.Rad2Deg:F0}°/s");
            // the participant's autopilot: every 5 s
            if (Time.time >= _nextParticipantLog && GetComponent<AutomatedDriving>() != null)
            {
                _nextParticipantLog = Time.time + 5f;
                Debug.Log($"TrafficDebug: autopilot {line} limit {LimitDesired() * 3.6f:F0} km/h");
            }
            if (Time.time >= _nextSignalLog && GetComponent<AutomatedDriving>() != null)
            {
                _nextSignalLog = Time.time + 1f;
                LogSignalsInView();
            }
        }
        UpdateIndicators();
        _car.ExternalSpeed = Speed;
        _car.ExternalAcceleration = Acceleration;
    }

    CarBlinkers _blinkers; bool _blinkersChecked;
    float _nextSignal, _signalSince;

    /// <summary>
    /// The indicators, as drivers use them: before a turn off the road (a heading change of more than 35° over 20 m of
    /// the route at a junction, not the road's own bend; any such turn where the map's junctions are unknown, from 60°)
    /// and a move across to another lane (1.8 m sideways within 30 m without a turn), from 3 s or 30 m before it,
    /// whichever is further, until it is done; about 1.5 flashes a second. A van turned at a junction in Barcelona
    /// without indicating.
    /// </summary>
    static Transform[] _autopilots; static float _autopilotsAt = -10f;
    /// <summary>-debugTraffic: this vehicle is the participant's autopilot or within <paramref name="r"/> m of it.</summary>
    bool NearAutopilot(float r)
    {
        if (Time.time - _autopilotsAt > 5f) { _autopilotsAt = Time.time; _autopilots = FindObjectsByType<AutomatedDriving>().Select(a => a.transform).ToArray(); }
        foreach (var a in _autopilots) if (a != null && (a.position - transform.position).sqrMagnitude < r * r) return true;
        return false;
    }

    void UpdateIndicators()
    {
        if (IsRider || Time.time < _nextSignal) return;
        _nextSignal = Time.time + 0.2f;
        if (!_blinkersChecked)
        {
            _blinkersChecked = true;
            _blinkers = TryGetComponent<PlayerAvatar>(out var pa) ? pa.CarBlinkers : null;
            if (_blinkers == null) _blinkers = GetComponentInChildren<CarBlinkers>(true);
            if (_blinkers != null) _blinkers.BlinkInterval = 0.33f;
        }
        if (_blinkers == null || _circuit == null || _tracker == null) return;
        var want = BlinkerState.None;
        float start = _tracker.ProgressDistance;
        // a bus: towards the kerb pulling up at its stop, away from it in its last 3 s there
        if (_stopAt >= 0f)
        {
            bool lht = OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic;
            if (_dwellUntil > 0f && Time.time >= _dwellUntil - 3f) want = lht ? BlinkerState.Right : BlinkerState.Left;
            else if (Unloading && !DropsOff) want = BlinkerState.Hazard;
            else if (_dwellUntil > 0f || _stopAt - start < 50f) want = lht ? BlinkerState.Left : BlinkerState.Right;
        }
        float reach = Mathf.Max(30f, Speed * 3f);
        if (_endsRoute > 0) reach = Mathf.Min(reach, _circuit.OpenLength - Mathf.Repeat(start, _circuit.Length) - 20f);
        Vector3 Dir(float d) { var v = _circuit.GetRoutePoint(start + d).direction; v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Flat(transform.forward).normalized; }
        // (from just behind the car, so a turn it is in keeps the lamps going until it is out of it)
        for (float d = -6f; d <= reach && want == BlinkerState.None; d += 3f)
        {
            float a = Vector3.SignedAngle(Dir(d), Dir(d + 20f), Vector3.up);
            if (Mathf.Abs(a) < 45f) continue;
            var apex = _circuit.GetRoutePoint(start + d + 10f).position;
            bool? atJunction = MapTraffic.JunctionNear(apex, 15f);
            if (atJunction == false || (atJunction == null && Mathf.Abs(a) < 60f)) continue;
            want = a < 0f ? BlinkerState.Left : BlinkerState.Right;
        }
        if (want == BlinkerState.None)
        {
            // a move across to another lane: the route a full lane (2.8 m) to one side within 40 m, its heading the same
            var p0 = _circuit.GetRoutePoint(start).position; var f0 = Dir(0f);
            for (float d = 10f; d <= Mathf.Min(reach, 40f) && want == BlinkerState.None; d += 10f)
            {
                var p = _circuit.GetRoutePoint(start + d).position;
                if (Vector3.Angle(f0, Dir(d)) > 12f) break;
                float side = Vector3.Dot(Flat(p - p0), Vector3.Cross(Vector3.up, f0));
                if (Mathf.Abs(side) > 2.8f) want = side < 0f ? BlinkerState.Left : BlinkerState.Right;
            }
        }
        // (a lane change on a motorway: from 1.5 s before it until it is in the lane)
        if (want == BlinkerState.None && (_laneWant != _laneDelta || Mathf.Abs(_laneDelta * _laneWidth - LateralRight) > 0.3f))
        {
            float to = (_laneWant != _laneDelta ? _laneWant : _laneDelta) * _laneWidth - LateralRight;
            if (Mathf.Abs(to) > 0.3f) want = to < 0f ? BlinkerState.Left : BlinkerState.Right;
        }
        // (a few tenths of a second's hold, so a lamp does not flick off between two turns' readings)
        if (want == BlinkerState.None && _blinkers.State != BlinkerState.None && Time.time - _signalSince < 1f) return;
        if (want != _blinkers.State)
        {
            _blinkers.SwitchToState(want); _signalSince = Time.time;
            if (DebugTraffic && NearAutopilot(40f)) Debug.Log($"TrafficDebug: signal {want} t={Time.time:F1} {name} at ({transform.position.x:F0},{transform.position.z:F0}), {Speed * 3.6f:F0} km/h");
        }
        else if (want != BlinkerState.None) _signalSince = Time.time;
    }

    /// <summary>The desired speed from the speed limits here and ahead (slowing down comfortably, 1.5 m/s², before a
    /// lower limit), every half second.</summary>
    float LimitDesired()
    {
        if (SpeedLimitFactor <= 0f || !RoadSpeedLimits.Any || _circuit == null) return Mathf.Min(DesiredSpeed, MaxSpeed);
        if (Time.time < _nextLimit && _limitDesired > 0f) return _limitDesired;
        _nextLimit = Time.time + 0.5f;
        // (in town the driver's factor counts half again: in a 30 zone most drive 27-36 km/h, not all exactly 30; the
        // participant's car on the autopilot, factor 1, keeps to the limit)
        float town = Mathf.Clamp(1f + (SpeedLimitFactor - 1f) * 1.5f, 0.85f, 1.2f);
        float Want(float kmh) => kmh <= 0f ? DesiredSpeed : kmh > 55f ? kmh / 3.6f * SpeedLimitFactor : Mathf.Min(DesiredSpeed, kmh / 3.6f * town);
        float start = _tracker.ProgressDistance;
        float v = Want(RoadSpeedLimits.At(_circuit.GetRoutePoint(start).position));
        for (float d = 25f; d <= 150f; d += 25f)
        {
            float ahead = Want(RoadSpeedLimits.At(_circuit.GetRoutePoint(start + d).position));
            v = Mathf.Min(v, Mathf.Sqrt(ahead * ahead + 2f * 1.5f * d));
        }
        return _limitDesired = Mathf.Min(v, MaxSpeed);
    }

    /// <summary>
    /// Highest speed now that still lets the car take the bends ahead with at most
    /// MaxLateralAcceleration, braking comfortably (2 m/s²) before them.
    /// </summary>
    float CurveSpeed()
    {
        float start = _tracker.ProgressDistance;
        float limit = float.PositiveInfinity;
        const float step = 3f, comfortableBraking = 2f;
        var prevDir = _circuit.GetRoutePoint(start).direction;
        for (float d = step; d <= 60f; d += step)
        {
            var dir = _circuit.GetRoutePoint(start + d).direction;
            float angle = Vector3.Angle(Flat(prevDir), Flat(dir)) * Mathf.Deg2Rad;
            prevDir = dir;
            if (angle < 1e-3f) continue;
            float radius = step / angle;
            float vCurve = Mathf.Sqrt(MaxLateralAcceleration * radius);
            limit = Mathf.Min(limit, Mathf.Sqrt(vCurve * vCurve + 2f * comfortableBraking * Mathf.Max(0f, d - step)));
        }
        return Mathf.Max(2f, limit);
    }

    static Vector3 Flat(Vector3 v) { v.y = 0; return v; }

    float _guardSince = -1f, _guardAt = -10f; string _guardWhat; bool _guardHeldByFixed;
    float _reverseLeft, _reverseAgain, _waitUntil; Transform _backFor, _waitFor;
    /// <summary>How long (s) the last check has held it for something fixed (a wall, a post, a parked car), 0 when not.</summary>
    public float HeldByFixedFor => _guardHeldByFixed && _guardSince >= 0f ? Time.time - _guardSince : 0f;
    /// <summary>Held by the last check for over 4 s.</summary>
    bool HeldLong => _guardSince >= 0f && Time.time - _guardSince > 4f;
    /// <summary>The vehicle it backed up for still to come by: ahead of its rear and within 40 m, or within 8 m.</summary>
    bool WaitingToLetBy(Transform o)
    {
        var d = Flat(o.position - transform.position);
        return d.sqrMagnitude < 8f * 8f || (d.sqrMagnitude < 40f * 40f && Vector3.Dot(d, Flat(transform.forward).normalized) > -VehicleLength / 2f);
    }
    /// <summary>What holds it: the vehicle its last check stopped it for within 1.5 s, else what its rules wait for.</summary>
    Transform Holder => _guardWhomLast != null && Time.time - _guardWhomAt < 1.5f && _guardSince >= 0f ? _guardWhomLast : _blocker;
    /// <summary>Standing over 4 s (by its rules or its last check).</summary>
    bool WaitingLong => _stoppedSince > 0f && Time.time - _stoppedSince > 4f;
    /// <summary>-debugTraffic: deadlocks broken by one vehicle backing up.</summary>
    public static int Reversals;
    /// <summary>How long (s) it has stood in a standoff: waiting for a vehicle that waits for it, directly or through up to
    /// eight others (0 when not).</summary>
    public float StandoffFor => _stoppedSince > 0f && _blocker != null && _blocker.TryGetComponent<TrafficCar>(out var b) && WaitsFor(b, transform, out _) ? Time.time - _stoppedSince : 0f;
    /// <summary>The vehicles of its standoff, itself included (empty when not in one).</summary>
    public List<TrafficCar> Standoff()
    {
        var ring = new List<TrafficCar>();
        if (StandoffFor <= 0f) return ring;
        var t = this;
        for (int i = 0; i < 9 && t != null && !ring.Contains(t); i++) { ring.Add(t); t = t._blocker != null && t._blocker.TryGetComponent<TrafficCar>(out var n) ? n : null; }
        return ring;
    }
    public int Rank => _rank;

    /// <summary>How far apart (squared) the middles of two vehicles can be, by their half lengths, for one to touch the other
    /// within <paramref name="reach"/> m (2 m over, for their widths and margins).</summary>
    public static float Reach2(float reach, float halfLength, float otherHalfLength) => (reach + halfLength + otherHalfLength + 2f) * (reach + halfLength + otherHalfLength + 2f);

    /// <summary>How far (m, up to 5) this vehicle can back up straight before its body (0.15 m more at the sides, 0.3 m
    /// behind) touches another agent or something fixed.</summary>
    float ClearBehind()
    {
        float hl = VehicleLength / 2f, hw = VehicleWidth / 2f;
        var me = transform.position; var f = Flat(transform.forward).normalized;
        for (float sd = 0.5f; sd <= 5f; sd += 0.5f)
        {
            var pos = me - f * sd - f * 0.15f;
            foreach (var c in _cars)
            {
                if (c.t == transform) continue;
                float chl = (c.tc != null ? (c.tc.IsRider ? 1.8f : c.tc.VehicleLength) : 4.5f) / 2f;
                if (Flat2(c.pos - me) > Mathf.Max(15f * 15f, Reach2(5f, hl, chl))) continue;
                if (BoxesGap(pos, f, hl + 0.15f, hw + 0.15f, c.pos, Flat(c.fwd).normalized, chl, HalfWidth(c.t)) <= 0f
                    && BoxesGap(pos, f, hl, hw, c.pos, Flat(c.fwd).normalized, chl, HalfWidth(c.t)) < BoxesGap(me, f, hl, hw, c.pos, Flat(c.fwd).normalized, chl, HalfWidth(c.t))) return sd - 0.5f;
            }
            foreach (var q in _pedestrians) if (Flat2(q.pos - me) < 15f * 15f && BodyDist(q.pos, pos, f, hl + 0.15f, hw + 0.15f) < 0.3f) return sd - 0.5f;
            if (FixedAt(pos, f, hl + 0.15f, hw + FixedSide, out _, out _)) return sd - 0.5f;
        }
        return 5f;
    }
    /// <summary>A rider ahead in its lane that stands waiting for this car (its way ahead runs into the car's body, by its
    /// rules or its last check), the car having stood over 4 s for it: the car goes on past it, for up to 8 s, its last
    /// check keeping their bodies apart. Beside a cycle path joining the road in Eindhoven, a car stood for a cyclist 2 m
    /// ahead in its lane and the cyclist for the car's body across its way, 62-94 s.</summary>
    bool PassingWaitingRider(in CachedCar c)
    {
        if (IsRider || c.tc == null || !RiderOf(c.tc, c.t)) return false;
        bool waitsForMe = c.tc._blocker == transform && c.tc.Speed < 0.5f;
        // a pair riding two abreast counts as one: going on past one of them is going on past both
        bool same = c.t == _passingRider || (c.tc.RidesWith != null && c.tc.RidesWith.transform == _passingRider);
        if (same && Time.time < _passingRiderUntil) return waitsForMe || c.tc.Speed < 1f;
        if (!waitsForMe || !WaitingLong) return false;
        _passingRider = c.t; _passingRiderUntil = Time.time + 8f; RidersPassedWaiting++;
        if (DebugTraffic) Debug.Log($"TrafficDebug: {name} goes on past {c.name}, which waits for it, at ({transform.position.x:F1},{transform.position.z:F1})");
        return true;
    }
    Transform _passingRider; float _passingRiderUntil;
    /// <summary>-debugTraffic: cars that went on past a rider waiting for them (PassingWaitingRider).</summary>
    public static int RidersPassedWaiting;
    float _squeezeUntil;
    /// <summary>Inching past something fixed (held by it for over 3 s), for 4 s after that last held it.</summary>
    bool Squeezing => Time.time < _squeezeUntil;
    float _squeezePastUntil;
    /// <summary>A rider squeezing past a standing vehicle's body (ClearAhead: 3 cm to its side, at walking pace).</summary>
    bool SqueezingPast => Time.time < _squeezePastUntil;
    /// <summary>-debugTraffic: riders that began squeezing past a standing vehicle.</summary>
    public static int RiderSqueezes;
    /// <summary>-debugCollisions: what the last check found in this physics step.</summary>
    [System.NonSerialized] public string GuardState;
    static readonly bool AuditOn = System.Array.IndexOf(CommandLine.Args, "-debugCollisions") >= 0;
    float _nextNarrow, _narrowWait = float.MaxValue; string _narrowWhat; Transform _narrowFor;
    readonly List<(Vector3 at, Vector3 way)> _theirWay = new List<(Vector3, Vector3)>(), _ownWay = new List<(Vector3, Vector3)>();

    /// <summary>The part (m along the first way, its points 2 m apart; -1, -1: none) where two ways run head-on nearer than
    /// <paramref name="need"/> m to each other. Only head-on (within 60 degrees of opposite): where they cross or join, the
    /// junction's rules hold. On a small one-way triangle in São Paulo cars on its far side counted as oncoming in a narrow
    /// street, as their ways join on its next side, and stood waiting for each other over 20 s.</summary>
    public static (float from, float to) HeadOnPart(List<(Vector3 at, Vector3 way)> own, List<(Vector3 at, Vector3 way)> theirs, float need)
    {
        float from = -1f, to = -1f;
        for (int i = 0; i < own.Count; i++)
            for (int j = 0; j < theirs.Count; j++)
                if (Flat2(own[i].at - theirs[j].at) < need * need && Vector3.Dot(Flat(own[i].way).normalized, Flat(theirs[j].way).normalized) < -0.5f)
                {
                    if (from < 0f) from = 2f * i;
                    to = 2f * i;
                    break;
                }
        return (from, to);
    }

    /// <summary>
    /// Where (m ahead of the progress point, its front 1 m short) this car waits for an oncoming vehicle (within 40 m
    /// ahead) to come through a part of the street too narrow for both: where their paths come nearer than their half
    /// widths and 0.3 m. The one in the narrow part already goes on; with neither in it, the one that reaches it later (by
    /// its distance at its speed, at least 1 m/s; the one placed later on a tie) waits; with both in it, neither (the last
    /// check keeps them apart). MaxValue: no waiting. As drivers do in a street lined with parked cars or house fronts: in
    /// Montreal two cars met in a street with lanes 1.9 m apart and scraped past each other.
    /// </summary>
    float NarrowWait(float start, Vector3 me, Vector3 myFwd, out string what, out Transform whom)
    {
        what = null; whom = null;
        float best = float.MaxValue;
        var f = Flat(myFwd).normalized;
        var right = Vector3.Cross(Vector3.up, f);
        float hl = VehicleLength / 2f, hw = VehicleWidth / 2f;
        for (int i = 0; i < _cars.Count; i++)
        {
            var c = _cars[i];
            if (c.t == transform || c.tc == null || c.tc.IsRider || c.tc._circuit == null || c.tc._tracker == null) continue;
            // (not one that backed up for this car and lets it by: it does not come; both waited for each other until the
            // one that backed up set off again into the same standoff)
            if (c.tc._waitFor == transform && Time.time < c.tc._waitUntil) continue;
            if (Vector3.Dot(Flat(c.fwd).normalized, f) > -0.7f || Mathf.Abs(c.pos.y - me.y) > 3f) continue;
            var d = Flat(c.pos - me);
            float along = Vector3.Dot(d, f);
            if (along < 0f || along > 40f || Mathf.Abs(Vector3.Dot(d, right)) > 6f) continue;
            float need = hw + c.tc.VehicleWidth / 2f + 0.3f;
            // (less what both can move over towards their verges: UpdateTwoWay)
            need = Mathf.Max(0.5f, need - RoomToVerge(start) - c.tc.RoomToVerge(c.tc._tracker.ProgressDistance));
            // (its way towards this car, every 2 m; this car's way towards it, the parts nearer than need)
            _theirWay.Clear();
            float cStart = c.tc._tracker.ProgressDistance;
            for (float u = 0f; u <= along + 6f; u += 2f) { var rp = c.tc._circuit.GetRoutePoint(cStart + u); _theirWay.Add((rp.position, rp.direction)); }
            _ownWay.Clear();
            for (float sd = 0f; sd <= along + 2f; sd += 2f) { var rp = _circuit.GetRoutePoint(start + sd); _ownWay.Add((rp.position, rp.direction)); }
            var (from, to) = HeadOnPart(_ownWay, _theirWay, need);
            if (from < 0f) continue;
            float chl = c.tc.VehicleLength / 2f;
            bool meIn = from <= hl + 0.5f, theyIn = to >= along - chl - 0.5f;
            bool wait;
            if (meIn != theyIn) wait = theyIn;
            else if (meIn) wait = false;
            else
            {
                float mine = (from - hl) / Mathf.Max(Speed, 1f), theirs = (along - to - chl) / Mathf.Max(c.tc.Speed, 1f);
                wait = mine > theirs + 0.2f || (Mathf.Abs(mine - theirs) <= 0.2f && _rank > c.tc._rank);
            }
            // (the other waiting for this one too: each measured the narrow part from its own way and found the other in
            // it, and both stood for good in a Montreal street; the one placed first goes on)
            if (wait && c.tc._narrowFor == transform && c.tc._narrowWait < float.MaxValue && _rank < c.tc._rank) wait = false;
            if (!wait) continue;
            float at = from - hl - 1f;
            if (at < best) { best = at; what = $"waiting for oncoming {c.name} to come through the narrow street"; whom = c.t; }
        }
        return best;
    }

    /// <summary>Braking (m/s²) the last check allows for: hard, short of an emergency stop.</summary>
    const float GuardBraking = 6f;
    /// <summary>Room (m) the last check keeps beside a vehicle's sides from what stands fixed (a parked car, a tree, a
    /// wall): drivers squeeze past a parked car slowly, not with their mirror on it.</summary>
    const float FixedSide = 0.15f;

    float _fixedHoldSince = -1f, _fixedHoldAt = -10f;
    float _dodge, _dodgeUntil; Vector3? _dodgeOf;
    /// <summary>-debugTraffic: riders that moved across their path round something fixed that held them.</summary>
    public static int RiderDodges;

    /// <summary>
    /// A rider held for 1.5 s by something fixed beside its line (a tree, a post: no more than 3 m across, ahead of it within
    /// 6 m) moves across its path away from it, as far as it takes to pass it with its margin and 10 cm (at most 1.5 m),
    /// where nothing else fixed stands, until it is 1 m past it (or 15 s). A rider waited for good 0.1 m short of a conifer
    /// a metre and a half beside its line in Eindhoven, the riders behind it for a minute, and the cars behind them.
    /// </summary>
    void DodgeFixed()
    {
        if (_circuit == null || _tracker == null || _fixedCol == null) return;
        var b = _fixedCol.bounds;
        if (b.extents.x > 1.5f || b.extents.z > 1.5f) return;   // (a wall, a building: not something to go round)
        var fwd = Flat(transform.forward).normalized;
        float along = Vector3.Dot(Flat(b.center - transform.position), fwd);
        if (along <= 0f || along > 6f) return;
        // (across the path where it stands, not where the rider is: the path bends)
        float s0 = _tracker.ProgressDistance, sIt = s0 + along;
        var rp = _circuit.GetRoutePoint(sIt); var d = Flat(rp.direction);
        if (d.sqrMagnitude < 1e-6f) return;
        var right = Vector3.Cross(Vector3.up, d.normalized);
        var rp0 = _circuit.GetRoutePoint(s0); var d0 = Flat(rp0.direction);
        float latMe = d0.sqrMagnitude < 1e-6f ? LateralRight : Vector3.Dot(Flat(transform.position - rp0.position), Vector3.Cross(Vector3.up, d0.normalized));
        float latIt = Vector3.Dot(Flat(b.center - rp.position), right);
        float halfIt = Mathf.Abs(b.extents.x * right.x) + Mathf.Abs(b.extents.z * right.z);
        float need = halfIt + 0.35f + FixedSide + 0.1f - Mathf.Abs(latIt - latMe);   // (the last check's half width for a rider)
        if (need <= 0.02f) return;
        float dodge = Mathf.Min(1.5f, need) * (latIt > latMe ? -1f : 1f);
        for (float a = 1f; a <= 6f; a += 1f)
            if (MapTraffic.FixedNear(RidePoint(s0 + a, latMe + dodge), 0.45f, 0.45f)) return;
        _dodge = dodge + (latMe - LateralRight); _dodgeOf = b.center; _dodgeUntil = Time.time + 15f; RiderDodges++;
        if (DebugTraffic && RiderDodges <= 20) Debug.Log($"TrafficDebug: {name} moves {_dodge:F2} m across its path round {_guardWhat} at ({b.center.x:F1},{b.center.z:F1}), {along:F1} m ahead, from ({transform.position.x:F1},{transform.position.z:F1})");
    }

    readonly List<(float from, float to, float shift)> _narrows = new List<(float, float, float)>();
    float _narrowsSeen = -1f, _narrowsLast = -1f;
    /// <summary>-debugTraffic: places where a car's lane ran nearer to something fixed than its last check lets it, and it
    /// drove a little to the other side of its lane.</summary>
    public static int CarsRoundFixed;

    /// <summary>
    /// How far (m, to the right positive) a car moves over from its place across its lane, <paramref name="across"/>, for
    /// something fixed too near its way ahead. The lanes are laid clear of posts and walls for a car 1.8 m wide (MapTraffic.
    /// KeepLaneClear, then smoothed), and a wider one's last check, or one's that cuts inside its line in a bend, stopped it for
    /// good: in Cusco the participant's car stood 68 s of 75 behind a car held by a sign's post at a corner. Its way is
    /// looked at every metre, once, from 2 s and 8 m ahead; a driver sees the post and steers past it.
    /// </summary>
    float RoundFixed(float across)
    {
        if (_circuit == null || _tracker == null || !MovesOver(VehicleLength, Articulated)) return 0f;
        if (_laneDelta != 0 || _pass != 0f) { _narrows.Clear(); _narrowsSeen = -1f; return 0f; }
        float s = _tracker.ProgressDistance, hl = VehicleLength / 2f, hw = VehicleWidth / 2f;
        // (put elsewhere on its route: from here again)
        if (_narrowsSeen < s || _narrowsSeen > s + 80f || s < _narrowsLast - 5f) { _narrows.Clear(); _narrowsSeen = s; }
        _narrowsLast = s;
        for (float to = s + hl + 8f + 2f * Speed; _narrowsSeen < to; _narrowsSeen += 1f)
        {
            float at = _narrowsSeen;
            if (_endsRoute > 0 && at > _circuit.OpenLength - 1f) break;
            var p = RidePoint(at, across); var f = Flat(p - RidePoint(Mathf.Max(0f, at - 0.5f), across));
            if (f.sqrMagnitude < 1e-6f) continue;
            f.Normalize();
            float turn = Vector3.SignedAngle(Flat(_circuit.GetRoutePoint(Mathf.Max(0f, at - hl)).direction), Flat(_circuit.GetRoutePoint(at + hl).direction), Vector3.up);
            float cut = BendCut(hl, turn);
            float shift = ShiftClear(p + Vector3.Cross(Vector3.up, f) * (cut / 2f), f, hl + 0.15f, hw + FixedSide + 0.03f + Mathf.Abs(cut) / 2f, 0.5f, transform);
            // (no room for that too: at least clear by its line)
            if (shift == 0f && cut != 0f) shift = ShiftClear(p, f, hl + 0.15f, hw + FixedSide + 0.03f, 0.5f, transform);
            if (shift == 0f) continue;
            // (moving over at 0.6 m/s, and its body a little behind that)
            _narrows.Add((at - 4f - (1f + Mathf.Abs(shift) / 0.6f) * Mathf.Max(2f, Speed), at + 1f, shift));
            CarsRoundFixed++;
        }
        float most = 0f;
        for (int i = _narrows.Count - 1; i >= 0; i--)
        {
            var n = _narrows[i];
            if (s > n.to) { _narrows.RemoveAt(i); continue; }
            if (s >= n.from && Mathf.Abs(n.shift) > Mathf.Abs(most)) most = n.shift;
        }
        return most;
    }

    /// <summary>Whether a vehicle moves over in its lane for something fixed (RoundFixed): a car or a van. A bus or a lorry
    /// swings out wide of its lane in a bend, and a straight box of its length along the lane touches something there that it
    /// does not.</summary>
    public static bool MovesOver(float length, bool articulated) => !articulated && length <= 7f;

    /// <summary>
    /// How far (m, to the right positive) the side of a car of this half length comes inside its lane's line in a bend that
    /// turns by <paramref name="turn"/> degrees (to the right positive) over the car's length: half length squared over twice
    /// the radius, at most 0.4 m. (In Cusco a car turning right stood 70 s with its side against a sign's post 1.28 m inside
    /// its line, clear of it by the line alone.)
    /// </summary>
    public static float BendCut(float hl, float turn) => Mathf.Clamp(hl * turn * Mathf.Deg2Rad / 4f, -0.4f, 0.4f);

    /// <summary>
    /// The least move to one side (m, to the right positive, up to <paramref name="most"/> in steps of 0.1 m) with which a
    /// body of these half lengths and widths at <paramref name="p"/>, heading along <paramref name="f"/>, touches nothing
    /// fixed, staying on the ground it is on (no kerb between). 0: it is clear where it is, or nowhere.
    /// </summary>
    public static float ShiftClear(Vector3 p, Vector3 f, float hl, float hw, float most, Transform self)
    {
        if (!AnyFixed(p, f, hl, hw, self)) return 0f;
        var right = Vector3.Cross(Vector3.up, f);
        bool road = MapTraffic.OnCarriageway(p);
        for (float d = 0.1f; d <= most + 1e-3f; d += 0.1f)
            foreach (float side in new[] { 1f, -1f })
            {
                var q = p + right * (side * d);
                if (AnyFixed(q, f, hl, hw, self)) continue;
                if (road && !MapTraffic.OnCarriageway(q + right * (side * (hw - FixedSide)))) continue;
                return side * d;
            }
        return 0f;
    }

    static bool AnyFixed(Vector3 p, Vector3 f, float hl, float hw, Transform self)
    {
        int n = Physics.OverlapBoxNonAlloc(p + Vector3.up * 1.0f, new Vector3(hw, 0.6f, hl), _guardHits, Quaternion.LookRotation(f, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = _guardHits[i];
            if (c.attachedRigidbody != null || (self != null && c.transform.IsChildOf(self)) || IsGround(c) || c.bounds.max.y < p.y + 0.4f) continue;
            if (c.GetComponentInParent<PlayerAvatar>() != null || c.GetComponentInParent<AnimalAgent>() != null) continue;
            return true;
        }
        return false;
    }

    /// <summary>The map's ground, whatever its height beside a vehicle: roads, pavements, grass, a bridge's deck, water. (The
    /// grass of "Green areas" was not among it for the last check: on a slope in Stellenbosch a car stood 47 s at the grass
    /// beside its road, 0.4 m higher a car's length on, and the queue with the participant's car behind it.)</summary>
    static bool IsGround(Collider c)
    {
        var nm = c.name;
        return nm.StartsWith("Roads") || nm.StartsWith("Road ") || nm.StartsWith("BGT") || nm.StartsWith("Ground") || nm.StartsWith("Terrain") || nm.StartsWith("Zebra") || nm.StartsWith("Kerbs")
            || nm.StartsWith("Pavements") || nm.StartsWith("Cycle") || nm.StartsWith("Bridge decks") || nm.StartsWith("Water") || nm.StartsWith("Green areas");
    }

    /// <summary>How far across its path a rider is moving round something fixed (DodgeFixed), 0 once it is past it.</summary>
    float Dodge()
    {
        if (_dodgeOf == null) return 0f;
        if (Time.time > _dodgeUntil || Vector3.Dot(Flat(_dodgeOf.Value - transform.position), Flat(transform.forward).normalized) < -1f)
        { _dodgeOf = null; _dodge = 0f; return 0f; }
        return _dodge;
    }

    Transform _rounding; float _nextRound;
    /// <summary>-debugTraffic: riders that rode round a vehicle standing in their way that waited for them.</summary>
    public static int RidersRound;

    /// <summary>
    /// A rider that has stood 5 s for a vehicle standing within 8 m that waits for it in turn (directly or through others)
    /// rides round it, as a cyclist does: across its path to the nearer side with room for it, up to 2.2 m, on the road or
    /// a path, clear of the others standing there and of what is fixed. In Auckland the participant's car and a cyclist met
    /// on one line, the car backed up 4 m, the cyclist rode up to its bonnet again, and so on for the rest of the drive; in
    /// Delft two cyclists stood in each other's way at a cycle crossing for 70 s. Of two riders the one placed first goes,
    /// the other when that one has not in 3 s more.
    /// </summary>
    void RideRound()
    {
        if (_rounding != null)
        {
            // (past it, it has driven off, or 15 s gone: back to its own place)
            if (_dodgeOf != null && _rounding.gameObject.activeInHierarchy && !(_rounding.TryGetComponent<TrafficCar>(out var it) && it.Speed > 1f)) return;
            _rounding = null; _dodgeOf = null; _dodge = 0f;
            return;
        }
        if (_dodgeOf != null || _circuit == null || _tracker == null || Time.time < _nextRound || _stoppedSince <= 0f || Time.time - _stoppedSince < 5f) return;
        _nextRound = Time.time + 0.5f;
        var h = Holder;
        if (h == null || !h.TryGetComponent<TrafficCar>(out var o) || o.Speed > 0.1f || o._rounding == transform || Flat2(h.position - transform.position) > 8f * 8f) return;
        if (o._waitFor != transform && o.Holder != transform && !WaitsFor(o, transform, out _)) return;
        if (o.IsRider && _rank > o._rank && Time.time - _stoppedSince < 8f) return;
        float s0 = _tracker.ProgressDistance;
        var rp0 = _circuit.GetRoutePoint(s0); var d0 = Flat(rp0.direction);
        if (d0.sqrMagnitude < 1e-6f) return;
        // (from the path's point beside the rider; its body over to the new place within some 1.5 m)
        s0 = Mathf.Max(0f, s0 + Vector3.Dot(Flat(transform.position - rp0.position), d0.normalized));
        _roundPath.Clear(); _roundBodies.Clear();
        for (float a = 0f; a <= 12f; a += 0.5f) { var rp = _circuit.GetRoutePoint(s0 + a); _roundPath.Add((RidePoint(s0 + a, LateralRight), Flat(rp.direction).normalized)); }
        foreach (var c in _cars)
            if (c.t != transform && !BesideMate(c.tc) && Flat2(c.pos - transform.position) < 14f * 14f && Mathf.Abs(c.pos.y - transform.position.y) < 3f && (c.tc != null ? c.tc.Speed : SpeedOf(c.t)) < 1f)
                _roundBodies.Add((c.pos, Flat(c.fwd).normalized, (c.tc != null ? c.tc.IsRider ? 1.8f : c.tc.VehicleLength : 4.5f) / 2f, HalfWidth(c.t)));
        float past = Vector3.Dot(Flat(h.position - transform.position), d0.normalized) + (o.IsRider ? 0.9f : o.VehicleLength / 2f) + 1f;
        float shift = WayRound(_roundPath, _roundBodies, 1.5f, past, 0.35f + 0.15f + 0.05f, 2.2f, (at, i) =>
        {
            var g = MapTraffic.SeenGroundAt(at);
            return (g == MapTraffic.Ground.Road || g == MapTraffic.Ground.Cycle || g == MapTraffic.Ground.Paving || g == MapTraffic.Ground.Pavement) && !MapTraffic.FixedNear(at, 0.5f, 0.5f);
        });
        if (shift == 0f) return;
        _dodge = shift; _dodgeOf = _roundPath[Mathf.Min(_roundPath.Count - 1, Mathf.CeilToInt(past / 0.5f))].at; _dodgeUntil = Time.time + 15f; _rounding = h; RidersRound++;
        if (DebugTraffic) Debug.Log($"TrafficDebug: {name} rides round {h.name}, which waits for it, {shift:F1} m across its path, at ({transform.position.x:F1},{transform.position.z:F1})");
    }
    static readonly List<(Vector3 at, Vector3 way)> _roundPath = new List<(Vector3, Vector3)>();
    static readonly List<(Vector3 at, Vector3 fwd, float hl, float hw)> _roundBodies = new List<(Vector3, Vector3, float, float)>();

    /// <summary>
    /// The least move across a path (m, to the right positive, in steps of 0.2 m up to <paramref name="most"/>) with which
    /// every point of it from <paramref name="from"/> to <paramref name="to"/> m along (its points 0.5 m apart) is
    /// <paramref name="need"/> m clear of the bodies there and <paramref name="open"/> (null: anywhere). 0: none, or it is
    /// clear as it is.
    /// </summary>
    public static float WayRound(List<(Vector3 at, Vector3 way)> path, List<(Vector3 at, Vector3 fwd, float hl, float hw)> bodies, float from, float to, float need, float most, System.Func<Vector3, int, bool> open)
    {
        bool Clear(float shift)
        {
            for (int i = Mathf.CeilToInt(from / 0.5f); i < path.Count && i * 0.5f <= to; i++)
            {
                var p = path[i].at + Vector3.Cross(Vector3.up, path[i].way) * shift;
                foreach (var b in bodies) if (BodyDist(p, b.at, b.fwd, b.hl, b.hw) < need) return false;
                if (shift != 0f && open != null && !open(p, i)) return false;
            }
            return true;
        }
        if (Clear(0f)) return 0f;
        for (float d = 0.2f; d <= most + 1e-3f; d += 0.2f)
        {
            if (Clear(d)) return d;
            if (Clear(-d)) return -d;
        }
        return 0f;
    }
    /// <summary>Physics steps in which the last check slowed a vehicle (-debugTraffic reports them).</summary>
    public static int GuardFrames;
    static readonly HashSet<string> _guardLogged = new HashSet<string>();
    static readonly Collider[] _guardHits = new Collider[24];
    float _guardFixedAt = float.PositiveInfinity, _guardFixedTime = -1f; string _guardFixedWhat;

    /// <summary>
    /// How far (m) this vehicle can go on along its path before its body (its length and width, 5 cm more at the sides
    /// and 0.3 m at the front) touches anything: the other vehicles and riders where they are, the pedestrians and
    /// animals (0.3 m round), and what stands fixed from 0.4 to 1.6 m above the road (posts, trees, walls, parked cars;
    /// not the road, kerbs or pavements). The body moves from where it is onto its path within 6 m, turning with it.
    /// Up to what it could stop in at <see cref="GuardBraking"/> and 2 m more; infinity when nothing is in reach. Something
    /// it touches already does not count unless the path takes it nearer.
    /// </summary>
    float ClearAhead(out string what, out Transform whom)
    {
        what = null; whom = null;
        float reach = Speed * Speed / (2f * GuardBraking) + 2f;
        float hl = (IsRider ? 1.8f : VehicleLength) / 2f, hw = IsRider ? 0.35f : VehicleWidth / 2f;
        var me = transform.position; var fwd0 = Flat(transform.forward).normalized;
        float progress = _tracker.ProgressDistance, start = progress;
        var path0 = _circuit.GetRoutePoint(start).position + RideOffset(start);
        var offset = Flat(me - path0);
        // (from the path's point beside the body, not the tracker's: at speed the participant's tracker ran 6 m behind its
        // car, the first samples fell behind the body, their heading turned back, and a box swung across the lane met the
        // car beside it, 3.6 m away: the car stopped from 70 km/h on a free motorway)
        for (int it = 0; it < 2; it++)
        {
            var dir0 = Flat(_circuit.GetRoutePoint(start).direction);
            if (dir0.sqrMagnitude < 1e-6f) break;
            float ahead = Mathf.Clamp(Vector3.Dot(offset, dir0.normalized), -15f, 15f);
            if (Mathf.Abs(ahead) < 0.05f) break;
            start = Mathf.Max(0f, start + ahead);
            path0 = _circuit.GetRoutePoint(start).position + RideOffset(start);
            offset = Flat(me - path0);
        }
        // (the agents within reach)
        float near2 = (reach + hl + 6f) * (reach + hl + 6f);
        float best = float.PositiveInfinity;
        _guardCars.Clear(); _guardPeds.Clear();
        _guardSize.Clear();
        for (int i = 0; i < _cars.Count; i++)
        {
            var c = _cars[i];
            if (c.t == transform || Mathf.Abs(c.pos.y - me.y) > 3f) continue;
            // (within reach by its own length too: an articulated bus's nose is 9 m ahead of its middle, and a car in a narrow
            // street in Eindhoven, 11.5 m from the bus's middle, did not see it and pushed it 2 m back into the car behind it)
            float chl0 = (c.tc != null ? (c.tc.IsRider ? 1.8f : c.tc.VehicleLength) : 4.5f) / 2f;
            if (Flat2(c.pos - me) > (chl0 > 4f ? Reach2(reach, hl, chl0) : near2) || BesideMate(c.tc)) continue;
            _guardCars.Add(c);
            // (its half length and width, and its heading, once per check, not at every sample)
            _guardSize.Add((chl0, HalfWidth(c.t), Flat(c.fwd).normalized));
        }
        for (int i = 0; i < _pedestrians.Count; i++) { var pd = _pedestrians[i]; if (Flat2(pd.pos - me) <= near2 && Mathf.Abs(pd.pos.y - me.y) <= 2.5f) _guardPeds.Add(pd.pos); }
        for (int i = 0; i < _animals.Count; i++) { var an = _animals[i]; if (Flat2(an.pos - me) <= near2 && Mathf.Abs(an.pos.y - me.y) <= 2.5f) _guardPeds.Add(an.pos); }
        float step = Mathf.Max(0.5f, reach / 16f);
        var prev = me;
        if (_guardCars.Count > 0 || _guardPeds.Count > 0)
        for (float sd = step; sd <= reach + 1e-3f; sd += step)
        {
            var rp = _circuit.GetRoutePoint(start + sd);
            // (a rider riding round a vehicle is over on its new line within 2.5 m, as it steers)
            float k = Mathf.Clamp01(1f - sd / (_rounding != null ? 2.5f : 6f));
            var pos = rp.position + RideOffset(start + sd) + offset * k;
            var dir = Flat(pos - prev); prev = pos;
            var f = dir.sqrMagnitude > 1e-6f ? dir.normalized : fwd0;
            f = Vector3.Slerp(fwd0, f, Mathf.Clamp01(sd / 3f)).normalized;
            // (the front 0.3 m further: the body's centre moved on by that much, its half length kept)
            var front = pos + f * 0.15f;
            for (int i = 0; i < _guardCars.Count; i++)
            {
                var c = _guardCars[i];
                var (chl, chw, cf) = _guardSize[i];
                // (out of reach of this sample: centres further apart than both bodies' half diagonals and the margins)
                if (Flat2(c.pos - front) > (hl + hw + chl + chw + 0.6f) * (hl + hw + chl + chw + 0.6f)) continue;
                // (0.15 m beside its body, a vehicle passing one oncoming in a narrow street 5 cm: the lanes there are 1.9 m
                // apart, and they pass slowly)
                float side = Vector3.Dot(cf, f) < -0.7f ? 0.05f : 0.15f, lm = 0.15f;
                // (a rider held over 4 s by a vehicle's body standing in its way: squeezing past it at walking pace with 3 cm
                // to its side and 5 cm ahead, as a cyclist does round a car's corner. In Eindhoven a cyclist stood 73-90 s 0.3 m
                // short of the corner of a car queued with its nose 0.65 m from the cycle path's line, the car having no room
                // to back up)
                if (IsRider && SqueezingPast && c.tc != null && c.tc.Speed < 0.1f) { side = 0.03f; lm = 0.05f; }
                // the body along its path; over the first 3 m also at the heading halfway between its present one and the
                // path's (slow in a turn, a body lags its path's heading, and its rear corner swung into a car waiting
                // beside it); over the first 1.5 m also straight on (pressed against another, a car slid along it while its
                // progress along the path stood still)
                float gap = BoxesGap(pos + f * lm, f, hl + lm, hw + side, c.pos, cf, chl, chw), trueGap = BoxesGap(pos, f, hl, hw, c.pos, cf, chl, chw);
                if (sd <= 3f)
                {
                    var fm = (fwd0 + f).normalized;
                    gap = Mathf.Min(gap, BoxesGap(pos + fm * lm, fm, hl + lm, hw + side, c.pos, cf, chl, chw));
                    trueGap = Mathf.Min(trueGap, BoxesGap(pos, fm, hl, hw, c.pos, cf, chl, chw));
                }
                if (sd <= 1.5f)
                {
                    var ahead = me + fwd0 * sd;
                    gap = Mathf.Min(gap, BoxesGap(ahead + fwd0 * lm, fwd0, hl + lm, hw + side, c.pos, cf, chl, chw));
                    trueGap = Mathf.Min(trueGap, BoxesGap(ahead, fwd0, hl, hw, c.pos, cf, chl, chw));
                }
                if (gap > 0f) continue;
                // (within its margin already: only if the step brings the bodies no nearer, by the gap between them, not
                // their middles: a car creeping past one waiting nose to nose slid its corner into it, its middle moving
                // away; and then only with 5 cm between the bodies themselves, or parting them: a car crept along a waiting
                // cyclist at a hand's breadth, the gap within its margin but no smaller)
                float trueNow = BoxesGap(me, fwd0, hl, hw, c.pos, cf, chl, chw);
                if (BoxesGap(me + fwd0 * lm, fwd0, hl + lm, hw + side, c.pos, cf, chl, chw) is var gapNow && gapNow <= 0f && gap >= gapNow - 1e-3f
                    && (trueGap >= 0.05f || trueGap > trueNow + 0.01f)) continue;
                // (free up to the last sample that was clear, not this one: blocked at the first sample, a car was let on
                // at 1.5 m/s as though half a metre were free, and it pushed into the one waiting there)
                if (sd - step < best)
                {
                    best = sd - step; what = c.name; whom = c.t;
                    // (-debugTraffic, the participant's car: where its body met the other's)
                    if (DebugTraffic) _guardDetail = $"sample {sd:F1}/{step:F1} me ({me.x:F2},{me.z:F2}) heading {Mathf.Atan2(fwd0.x, fwd0.z) * Mathf.Rad2Deg:F0} lat {LateralRight:F2}; sample {sd:F1} m at ({pos.x:F1},{pos.z:F1}) heading {Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg:F0}, path point ({rp.position.x:F1},{rp.position.z:F1}) ride {RideOffset(start + sd).magnitude:F2} m, offset ({offset.x:F1},{offset.z:F1}); it at ({c.pos.x:F1},{c.pos.z:F1}) heading {Mathf.Atan2(cf.x, cf.z) * Mathf.Rad2Deg:F0}, {chl * 2f:F2} by {chw * 2f:F2} m; gap {gap:F2} true {trueGap:F2}";
                }
                break;
            }
            if (best < sd) break;
            for (int i = 0; i < _guardPeds.Count && best >= sd; i++)
            {
                var q = _guardPeds[i];
                if (BodyDist(q, front, f, hl + 0.15f, hw + 0.05f) >= 0.3f) continue;
                if (BodyDist(q, me, fwd0, hl, hw) < 0.3f && Flat2(pos - q) >= Flat2(me - q) - 1e-4f) continue;
                best = sd - step; what = "a pedestrian or animal"; whom = null;
            }
            if (best < sd) break;
        }
        // fixed things: every 0.2 s (they do not move), along the path at 1 m steps
        if (Time.time - _guardFixedTime >= 0.2f)
        {
            _guardFixedTime = Time.time; _guardFixedAt = float.PositiveInfinity; _guardFixedWhat = null;
            prev = me;
            // (what it touches already, a tree or a wall it is held against: not counted, so it can move off it; that one
            // collider, not all of the same name: every parked car is "Parked car")
            // (held by something fixed for over 3 s, a post or a parked car its lane passes too near: it inches past with
            // 3 cm to spare, no faster than 5 km/h, as drivers do, rather than standing there for good)
            float fs = Squeezing ? 0.03f : FixedSide;
            FixedAt(me, fwd0, hl, hw + fs, out var nowName, out var nowCollider);
            // (every 0.5 m over the first 3 m, then every metre; a hit found to 1/8 m between the last clear sample and it)
            bool HitAt(float sd, out string fw)
            {
                // (a rider moving across round something fixed, DodgeFixed: its path takes it over within 2.5 m, as it steers;
                // seen where it stands for 6 m, it stood as long against the tree as before)
                float fade = _dodgeOf != null ? 2.5f : 6f;
                var pos = _circuit.GetRoutePoint(start + sd).position + RideOffset(start + sd) + offset * Mathf.Clamp01(1f - sd / fade);
                var back = _circuit.GetRoutePoint(start + Mathf.Max(0f, sd - 0.5f)).position + RideOffset(start + Mathf.Max(0f, sd - 0.5f)) + offset * Mathf.Clamp01(1f - Mathf.Max(0f, sd - 0.5f) / fade);
                var dir = Flat(pos - back);
                var f = dir.sqrMagnitude > 1e-6f ? dir.normalized : fwd0;
                // (along the path, and over the first 2 m also straight on: a car slow in a tight turn cuts inside its path; not
                // a rider moving across round something fixed, which steers off straight on)
                if (FixedAt(pos + f * 0.15f, f, hl + 0.15f, hw + fs, out fw, out _, nowCollider)) return true;
                var fm = (fwd0 + f).normalized;
                if (_dodgeOf == null && sd <= 3f && fm.sqrMagnitude > 0.5f && FixedAt(pos + fm * 0.15f, fm, hl + 0.15f, hw + fs, out fw, out _, nowCollider)) return true;
                if (_dodgeOf == null && sd <= 2f && FixedAt(me + fwd0 * (sd + 0.15f), fwd0, hl + 0.15f, hw + fs, out fw, out _, nowCollider)) return true;
                // (the one within its margin now: only touching it, 2 cm, counts)
                if (nowCollider != null && Overlaps(pos + f * 0.15f, f, hl + 0.15f, hw + 0.02f, nowCollider)) { fw = nowName; return true; }
                return false;
            }
            float clear = 0f;
            for (float sd = 0.5f; sd <= reach + 1e-3f; sd += sd < 3f ? 0.5f : 1f)
            {
                if (!HitAt(sd, out var fw)) { clear = sd; continue; }
                float lo = clear, hi = sd; string w = fw;
                for (int it = 0; it < 3; it++) { float mid = (lo + hi) / 2f; if (HitAt(mid, out var fm)) { hi = mid; w = fm; } else lo = mid; }
                _guardFixedAt = lo; _guardFixedWhat = w; _guardFixedStart = progress;   // (from the body; aged by the tracker's progress)
                break;
            }
        }
        if (_guardFixedWhat != null)
        {
            // (measured from where the vehicle was then)
            float at = _guardFixedAt - (_tracker.ProgressDistance - _guardFixedStart);
            if (at < best) { best = Mathf.Max(0f, at); what = _guardFixedWhat; whom = null; }
        }
        return best;
    }
    float _guardFixedStart;
    string _guardDetail;
    bool? _automatedCache;
    bool _automated => _automatedCache ??= GetComponent<AutomatedDriving>() != null;
    static readonly List<CachedCar> _guardCars = new List<CachedCar>();
    static readonly List<(float hl, float hw, Vector3 fwd)> _guardSize = new List<(float, float, Vector3)>();
    static readonly List<Vector3> _guardPeds = new List<Vector3>();

    /// <summary>The gap (m) between two boxes on the ground (half lengths and widths): their largest separation along the
    /// four axes; negative when they overlap (the least it would take to part them).</summary>
    static float BoxesGap(Vector3 ca3, Vector3 fa3, float ahl, float ahw, Vector3 cb3, Vector3 fb3, float bhl, float bhw)
    {
        Vector2 ca = new Vector2(ca3.x, ca3.z), cb = new Vector2(cb3.x, cb3.z), fa = new Vector2(fa3.x, fa3.z), fb = new Vector2(fb3.x, fb3.z);
        if (fa.sqrMagnitude < 1e-6f) fa = Vector2.up; if (fb.sqrMagnitude < 1e-6f) fb = Vector2.up;
        Vector2 ra = new Vector2(fa.y, -fa.x), rb = new Vector2(fb.y, -fb.x);
        var d = cb - ca;
        float Sep(Vector2 ax) => Mathf.Abs(Vector2.Dot(d, ax)) - (Mathf.Abs(Vector2.Dot(fa, ax)) * ahl + Mathf.Abs(Vector2.Dot(ra, ax)) * ahw + Mathf.Abs(Vector2.Dot(fb, ax)) * bhl + Mathf.Abs(Vector2.Dot(rb, ax)) * bhw);
        return Mathf.Max(Mathf.Max(Sep(fa), Sep(ra)), Mathf.Max(Sep(fb), Sep(rb)));
    }

    static bool BoxesTouch(Vector3 ca3, Vector3 fa3, float ahl, float ahw, Vector3 cb3, Vector3 fb3, float bhl, float bhw)
    {
        Vector2 ca = new Vector2(ca3.x, ca3.z), cb = new Vector2(cb3.x, cb3.z), fa = new Vector2(fa3.x, fa3.z), fb = new Vector2(fb3.x, fb3.z);
        if (fa.sqrMagnitude < 1e-6f) fa = Vector2.up; if (fb.sqrMagnitude < 1e-6f) fb = Vector2.up;
        Vector2 ra = new Vector2(fa.y, -fa.x), rb = new Vector2(fb.y, -fb.x);
        var d = cb - ca;
        if ((ahl + ahw + bhl + bhw) * (ahl + ahw + bhl + bhw) < d.sqrMagnitude) return false;
        bool Apart(Vector2 ax) => Mathf.Abs(Vector2.Dot(d, ax)) > Mathf.Abs(Vector2.Dot(fa, ax)) * ahl + Mathf.Abs(Vector2.Dot(ra, ax)) * ahw + Mathf.Abs(Vector2.Dot(fb, ax)) * bhl + Mathf.Abs(Vector2.Dot(rb, ax)) * bhw;
        return !(Apart(fa) || Apart(ra) || Apart(fb) || Apart(rb));
    }

    /// <summary>Whether a body's box from 0.4 to 1.6 m above <paramref name="p"/> overlaps that collider.</summary>
    static bool Overlaps(Vector3 p, Vector3 f, float hl, float hw, Collider c)
    {
        int n = Physics.OverlapBoxNonAlloc(p + Vector3.up * 1.0f, new Vector3(hw, 0.6f, hl), _guardHits, Quaternion.LookRotation(f, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++) if (_guardHits[i] == c) return true;
        return false;
    }

    /// <summary>Something fixed (not a vehicle, a person or an animal; not the ground, a kerb or a road's surface) in a
    /// body's box from 0.4 to 1.6 m above <paramref name="p"/>.</summary>
    /// <summary>How far a point is beside this vehicle's path (the nearest of its points from 5 m behind to 60 m ahead;
    /// + to the right).</summary>
    float SideOfPath(Vector3 q)
    {
        float s0 = _tracker.ProgressDistance, bestD = float.MaxValue, side = 0f;
        for (float s = s0 - 5f; s <= s0 + 60f; s += 0.5f)
        {
            var rp = _circuit.GetRoutePoint(Mathf.Max(0f, s));
            var r = Flat(q - (rp.position + RideOffset(Mathf.Max(0f, s)))); var d = Flat(rp.direction).normalized;
            float along = Vector3.Dot(r, d);
            if (Mathf.Abs(along) > 0.6f || r.sqrMagnitude >= bestD) continue;
            bestD = r.sqrMagnitude; side = Vector3.Dot(r, Vector3.Cross(Vector3.up, d));
        }
        return side;
    }
    /// <summary>Where the last thing FixedAt found stands (-debugTraffic's guard lines).</summary>
    Vector3 _fixedAt; Collider _fixedCol;
    bool FixedAt(Vector3 p, Vector3 f, float hl, float hw, out string what, out Collider which, Collider ignore = null)
    {
        what = null; which = null;
        int n = Physics.OverlapBoxNonAlloc(p + Vector3.up * 1.0f, new Vector3(hw, 0.6f, hl), _guardHits, Quaternion.LookRotation(f, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = _guardHits[i];
            if (c == ignore || c.transform.IsChildOf(transform)) continue;
            // (vehicles are the agents' check; but an articulated vehicle's rear section, a kinematic body, counts here,
            // other than its own)
            if (c.attachedRigidbody != null && (!c.attachedRigidbody.isKinematic || !c.attachedRigidbody.name.StartsWith("Rear section")
                || (TryGetComponent<ArticulatedTrailer>(out var own) && own.Trailer != null && c.transform.IsChildOf(own.Trailer)))) continue;
            var nm = c.name;
            // (a bridge's deck is the road's surface, not a wall: where a deck rose steeply from the road onto it, 0.4 m within
            // a car's length, as over a creek path on Boulder's US 36 (the elevation model's gap under it), the drivers stopped at it for good)
            if (IsGround(c)) continue;
            if (c.bounds.max.y < p.y + 0.4f) continue;
            if (c.GetComponentInParent<PlayerAvatar>() != null || c.GetComponentInParent<AnimalAgent>() != null) continue;
            what = (c.transform.parent != null ? c.transform.parent.name + "/" : "") + nm; which = c; _fixedAt = c.bounds.center; _fixedCol = c;
            return true;
        }
        return false;
    }

    /// <summary>Walks along the own path in 2 m steps and returns the closest obstacle.</summary>
    Leader FindLeader(out string what)
    {
        RefreshCaches();
        what = "free road";
        _blocker = null;
        float start = _tracker.ProgressDistance;
        // the end of the route (a city map's routes end at its edge; the car stops there until it is started again): an
        // obstacle like the others, found in order of distance in the walk below
        if (_endsRoute == 0) _endsRoute = GetComponent<MapRouteRecycler>() != null ? 1 : -1;
        float routeEnd = _endsRoute > 0 ? _circuit.OpenLength - Mathf.Repeat(start, _circuit.Length) : float.MaxValue;
        var me = transform.position;
        var myFwd = transform.forward;
        // distance from the car to its progress point (the tracker lags a little behind)
        float offset = Vector3.Dot(_circuit.GetRoutePoint(start).position - me, myFwd);
        float lw2 = LaneHalfWidth * LaneHalfWidth;
        float maxRange2 = (LookAhead + 10f) * (LookAhead + 10f);

        _nearCars.Clear();
        bool anyCarClose = false;   // (any direction within 40 m: crossing and merging traffic, Conflict below)
        for (int i = 0; i < _cars.Count; i++)
        {
            var c = _cars[i];
            if (c.t == transform) continue;
            float d2 = Flat2(c.pos - me);
            if (d2 <= 40f * 40f) anyCarClose = true;
            if (BesideMate(c.tc)) continue;
            // (not a car on a bridge above or a road below)
            if (d2 <= maxRange2 && Vector3.Dot(c.fwd, myFwd) > 0.3f && Mathf.Abs(c.pos.y - me.y) < 3.5f) _nearCars.Add(c);
        }

        _nearAnimals.Clear();
        _nearPeds.Clear();
        if (YieldToPedestrians)
        {
            for (int i = 0; i < _animals.Count; i++)
                if (Flat2(_animals[i].pos - me) <= maxRange2) _nearAnimals.Add(_animals[i]);
            for (int i = 0; i < _pedestrians.Count; i++)
                if (Flat2(_pedestrians[i].pos - me) <= maxRange2) _nearPeds.Add(_pedestrians[i]);
        }
        _nearZebras.Clear();
        if (YieldToPedestrians)
            for (int i = 0; i < _zebras.Count; i++)
                if (Flat2(_zebras[i].near - me) <= maxRange2 && Mathf.Abs(_zebras[i].near.y - me.y) < 3.5f) { _nearZebras.Add(_zebras[i]); ZebraNear++; }

        _nearLights.Clear();
        if (ObeyTrafficLights)
        {
            for (int i = 0; i < _activeLights.Count; i++)
            {
                var l = _activeLights[i];
                if (Flat2(l.pos - me) <= maxRange2 && Vector3.Dot(l.facing, myFwd) < -0.7f)
                    _nearLights.Add(l);
            }
        }

        // vehicles standing within 40 m, whatever their heading (one waiting across this car's lane for a cyclist, with its
        // nose in the lane, was driven into: its middle was off the path, and it faced across): their bodies, against the
        // path below
        _standing.Clear();
        for (int i = 0; i < _cars.Count; i++)
        {
            var c = _cars[i];
            if (c.t == transform || Flat2(c.pos - me) > 40f * 40f || Mathf.Abs(c.pos.y - me.y) > 3.5f || BesideMate(c.tc)) continue;
            float vc = c.tc != null ? c.tc.Speed : SpeedOf(c.t);
            if (vc >= 1f) continue;
            // (also one that gives way to this car: the one giving way then sees the ring and goes on, below; but not one
            // beside it that makes room for it, the side-by-side rule above: it waits for this one to go on ahead, and a
            // car and a cyclist merging stood beside each other for ever)
            if (c.tc != null && c.tc.LeaderDescription != null && c.tc.LeaderDescription.StartsWith("making room for ") && c.tc.LeaderDescription.EndsWith(name)) continue;
            // (two standing in each other's way, as two cars meeting in a street too narrow for both: the one placed first
            // goes on; else both waited for ever)
            if (c.tc != null && c.tc.LeaderDescription != null && c.tc.LeaderDescription.StartsWith(name + " standing in the way") && _rank < c.tc._rank) continue;
            _standing.Add(c);
        }

        // a street too narrow for this car and an oncoming one to pass: the one not yet in the narrow part waits at its
        // mouth (every 0.25 s)
        if (!IsRider && Time.time >= _nextNarrow) { _nextNarrow = Time.time + 0.25f; _narrowWait = NarrowWait(start, me, myFwd, out _narrowWhat, out _narrowFor); }
        if (!IsRider && _narrowWait < float.MaxValue) { what = _narrowWhat; _blocker = _narrowFor; return Leader.Stationary(Mathf.Max(0.1f, _narrowWait)); }

        // a rider whose line moves across the road ahead (from the kerb towards the middle, onto another line) moves over
        // only with a clear gap: not while a car close behind or beside it on that side would have to brake for it (one
        // swerved from the edge across the lane in front of the autopilot's bonnet); it keeps its line and waits
        if (IsRider && _rideBlockUntil > Time.time) { what = "keeping to its line for a car behind"; return Leader.Stationary(3f); }
        if (IsRider)
        {
            var ahead = _circuit.GetRoutePoint(start + 8f).position;
            var myRight = Vector3.Cross(Vector3.up, Flat(myFwd).normalized);
            float lat = Vector3.Dot(Flat(ahead - me), myRight);
            if (Mathf.Abs(lat) > 0.8f)
            {
                float side = Mathf.Sign(lat);
                foreach (var c in _cars)
                {
                    if (c.t == transform || RiderOf(c.tc, c.t) || Vector3.Dot(c.fwd, myFwd) < 0.5f || Mathf.Abs(c.pos.y - me.y) > 3.5f) continue;
                    var rel = Flat(c.pos - me);
                    float along = Vector3.Dot(rel, Flat(myFwd).normalized), across = Vector3.Dot(rel, myRight) * side;
                    if (along < -25f || along > 4f || across < -0.5f || across > Mathf.Abs(lat) + 2.5f) continue;
                    // (where the rider's line goes is on that car's way: within its half width, the rider's and 0.5 m of
                    // its path; in a bend both turn together, and the rider rides on)
                    if (c.tc == null || c.tc._circuit == null || c.tc._tracker == null) continue;
                    float near = float.MaxValue, cs = c.tc._tracker.ProgressDistance;
                    for (float k = 0f; k <= 30f; k += 2f) near = Mathf.Min(near, Flat2(c.tc._circuit.GetRoutePosition(cs + k) - ahead));
                    float r = HalfWidth(c.t) + 0.4f + 0.5f;
                    if (near > r * r) continue;
                    float vc = c.tc != null ? c.tc.Speed : SpeedOf(c.t);
                    // (beside it, or coming up behind it within 3 s)
                    if (along > -6f && vc > 0.5f || vc > Speed + 0.5f && (-along - 4f) / (vc - Speed) < 3f)
                    {
                        _rideBlockUntil = Time.time + 1f;
                        what = $"keeping to its line for {c.name}";
                        return Leader.Stationary(3f);
                    }
                }
            }
        }

        if (routeEnd < LookAhead) anyCarClose = true;   // (not the shortcut below: the route ends ahead)
        // a bus: its next stop on the kerb side along its route; it pulls up with its front a little past the pole and
        // waits there, then drives on (not a stop it could only reach braking harder than 2.5 m/s²: it drives past)
        float busStop = BusStopAhead(start);
        float toStop = busStop + offset + 1.5f - VehicleLength / 2f;
        if (busStop < float.MaxValue && _dwellUntil < 0f && toStop < Speed * Speed / 5f - 0.5f) { _servedTo = _stopAt + 5f; _stopAt = -1f; busStop = float.MaxValue; }
        if (busStop < float.MaxValue && _dwellUntil < 0f && toStop < 2f && Speed < 0.3f)
            _dwellUntil = Time.time + DwellTime();
        if (busStop < LookAhead) anyCarClose = true;
        if (!anyCarClose && _nearCars.Count == 0 && _nearAnimals.Count == 0 && _nearPeds.Count == 0 && _nearLights.Count == 0)
            return Leader.None;

        const float step = 2f;
        // side by side with another vehicle heading the same way (two routes merging into one lane or cycle path): the
        // earlier spawned one goes on, this one holds back
        foreach (var c in _nearCars)
        {
            var dv = c.pos - me; dv.y = 0f;
            if (dv.sqrMagnitude > VehicleLength * VehicleLength) continue;
            float al = Vector3.Dot(dv, transform.forward), ac = Mathf.Abs(Vector3.Dot(dv, transform.right));
            int rk = c.tc != null ? c.tc._rank : int.MinValue;
            // the one further back waits (the other ahead by up to three quarters of a vehicle length); level with it
            // (within 0.3 m): the earlier spawned goes on
            bool beside = Mathf.Abs(al) <= 0.3f && rk < _rank, justAhead = al > 0.3f && al < VehicleLength * 0.75f;
            // (overlapping: closer across than their half widths together; a car is about 1.8 m wide, a bicycle 0.6 m)
            float halfWidths = HalfWidth(transform) + HalfWidth(c.t);
            if (ac < halfWidths && (beside || justAhead))
            {
                what = $"making room for {c.name}";
                _blocker = c.t; return Leader.Stationary(0.1f);
            }
        }
        // the nearest vehicle ahead on the same route, by distance along the route (each corrected for where the car
        // really is against its progress point): the 2 m path samples below miss a car standing off the route's line or
        // in a tight bend (a U-turn), where its heading differs from this car's
        float sameAlong = float.MaxValue; TrafficCar sameCar = null;
        float myS = start - offset;
        foreach (var c in _cars)
        {
            var o = c.tc;
            if (o == null || o == this || o._circuit != _circuit || o._tracker == null) continue;
            if (Vector3.Dot(c.fwd, myFwd) < -0.3f) continue;   // (a route that comes back along the same street: oncoming, Conflict's)
            // (riding beside it, or past it: their places across the path apart, and their bodies too: a rider dropping in
            // behind its mate, onto the line the mate had left, stopped seeing it 3 m ahead of it on the same line and rode
            // into it, in Eindhoven)
            if (IsRider && o.IsRider && Mathf.Abs(o.LateralRight - LateralRight) >= 0.8f
                && Mathf.Abs(Vector3.Dot(Flat(c.pos - me), Vector3.Cross(Vector3.up, Flat(myFwd).normalized))) >= 0.65f) continue;
            if (!IsRider && !o.IsRider && Mathf.Abs(o.LateralRight - LateralRight) >= 1.8f) continue;   // (in the lane beside it, overtaking)
            if (Flat2(c.pos - me) > (LookAhead + 10f) * (LookAhead + 10f)) continue;
            float os = o._tracker.ProgressDistance;
            float oS = os - Vector3.Dot(_circuit.GetRoutePoint(os).position - c.pos, c.fwd);
            float diff = oS - myS;
            float len = _circuit.Length;
            if (len > 0f) { if (diff < -len / 2f) diff += len; else if (diff > len / 2f) diff -= len; }
            // (in a bend the cars cut the corner: no further than straight across)
            if (diff > 0f) diff = Mathf.Min(diff, Mathf.Sqrt(Flat2(c.pos - me)));
            if (diff > 0f && diff <= LookAhead && diff < sameAlong) { sameAlong = diff; sameCar = o; }
        }
        string conflictWhat = null;
        float conflict = NoYield || _onCall ? float.MaxValue : Conflict(start, offset, out conflictWhat);
        // (not giving way to a vehicle that itself waits, through others, for this one: a ring, as a pickup waiting across
        // a lane for the car in it, which waited for the car ahead of it, which waited for the pickup standing in its way;
        // the one giving way goes on)
        // (only the vehicle of the lowest rank in the ring, so that two giving way in it do not both go on and meet)
        if (conflict < float.MaxValue && _conflictWith != null && _conflictWith.TryGetComponent<TrafficCar>(out var yieldTo) && WaitsFor(yieldTo, transform, out int lowest) && _rank < lowest)
        { conflict = float.MaxValue; RingsBroken++; }
        // (closer than the first sample, which is 2 m past the progress point: now; else when the samples pass it)
        if (sameCar != null && sameAlong <= conflict && sameAlong < step + offset)
        {
            what = $"car {sameCar.name} at {sameAlong:F0} m (same route)";
            _blocker = sameCar.transform; return Queue(BehindRider(sameAlong - (VehicleLength + sameCar.VehicleLength) / 2f - RoomToGoRound(sameCar), sameCar, sameCar.transform), sameCar.Speed, start, offset, ref what);
        }
        var prevP = _circuit.GetRoutePoint(start).position;
        var prevSeg = _circuit.GetRoutePoint(start - step).position;
        float myReach = HalfWidth(transform) + 0.05f;
        float riderReach2 = (HalfWidth(transform) + 0.4f + 1.5f) * (HalfWidth(transform) + 0.4f + 1.5f);
        // (a rider on a cycle path or a cycle lane of its own, the car on the carriageway: the car stays in its lane and
        // passes it with room for their bodies and 0.3 m; with 1.5 m, cars waited behind riders on a cycle path beside
        // their lane, and behind a queue of them at the riders' light, for 80 s and more)
        float riderOwnReach2 = (HalfWidth(transform) + 0.4f + 0.3f) * (HalfWidth(transform) + 0.4f + 0.3f);
        for (float d = step; d <= LookAhead; d += step)
        {
            var p = _circuit.GetRoutePoint(start + d).position + RideOffset(start + d);
            var segFrom = prevP; prevP = p;
            // (in a bend tighter than this vehicle can turn, a lorry or a bus, it runs wide of its path by about the
            // difference of the radii: its body sweeps that much further out, and what stands there is in its way)
            float wide = 0f;
            if (d > step && Vector3.Angle(Flat(p - segFrom), Flat(segFrom - prevSeg)) is var bend && bend > 1f)
                wide = Mathf.Clamp(MinTurnRadius - step / (bend * Mathf.Deg2Rad), 0f, 2.5f);
            prevSeg = segFrom;
            float along = d + offset;
            if (along < 1f) continue;
            if (busStop < float.MaxValue && along >= busStop + offset)
            {
                // (held short of it by something fixed, standing 4 s with the stop ahead: it waits there, as close as it gets;
                // at Eindhoven's station a building's passage held a bus 12 m short of its stop for good)
                if (_dwellUntil < 0f && Speed < 0.3f)
                {
                    if (_stopHeldSince < 0f) _stopHeldSince = Time.time;
                    else if (Time.time - _stopHeldSince > 4f) _dwellUntil = Time.time + DwellTime();
                }
                else _stopHeldSince = -1f;
                string stopKind = IsBus ? "bus stop" : DropsOff ? "stop at the kerb" : "delivery stop";
                what = _dwellUntil > 0f ? $"at its {stopKind} for {_dwellUntil - Time.time:F0} s more" : $"{stopKind} at {busStop + offset:F0} m";
                return Leader.Stationary(Mathf.Max(0.1f, toStop + 2f));
            }
            if (d >= routeEnd - 4f)
            {
                what = $"end of the route at {routeEnd:F0} m";
                return Leader.Stationary(Mathf.Max(0.1f, routeEnd - 4f + offset));
            }
            if (along >= conflict)
            {
                what = conflictWhat;
                float gap = conflict - VehicleLength / 2f - 2f;
                // (not waiting with the body across another lane: the car stops before a lane it crosses on its way to the
                // conflict, as drivers keep a junction clear, unless it is in that lane already)
                float back = KeepLanesClear(start, offset, gap);
                if (back > 0f) what += $" (clear of {_keepOf}, which it crosses, {back:F0} m back)";
                _blocker = _conflictWith; return Leader.Stationary(Mathf.Max(0.1f, gap - back));
            }
            if (along >= sameAlong && sameCar != null)
            {
                what = $"car {sameCar.name} at {sameAlong:F0} m (same route)";
                _blocker = sameCar.transform; return Queue(BehindRider(sameAlong - (VehicleLength + sameCar.VehicleLength) / 2f - RoomToGoRound(sameCar), sameCar, sameCar.transform), sameCar.Speed, start, offset, ref what);
            }

            if (along <= 42f)
                for (int i = 0; i < _standing.Count; i++)
                {
                    var c = _standing[i];
                    // (this car's body, half its width and 5 cm to either side of the path, would touch the other's; two cars
                    // in the narrowest two-way streets' lanes, 1.9 m apart, pass)
                    if (BodyDist(p, c) >= myReach + wide && BodyDist((segFrom + p) / 2f, c) >= myReach + wide) continue;
                    if (along - step < 0.5f && Vector3.Dot(Flat(c.pos - me), myFwd) < 0f) continue;   // (behind it)
                    what = $"{c.name} standing in the way at {along:F0} m";
                    float sa = c.tc != null ? CentreAhead(c, start, offset, me, myFwd) : -1f;
                    _blocker = c.t; return Queue(BehindRider(sa > 0f ? sa - (VehicleLength + c.tc.VehicleLength) / 2f : along - step / 2f - VehicleLength / 2f, c.tc, c.t), 0f, start, offset, ref what);
                }

            for (int i = 0; i < _nearCars.Count; i++)
            {
                var c = _nearCars[i];
                if (PassingWaitingRider(c)) continue;
                // (within the lane anywhere along the 2 m since the last sample, not only near the samples: a vehicle up to
                // a metre between two of them and 0.8 m beside the line, as one overtaken on a parallel route, was missed)
                // (a rider ahead: within this car's half width, the rider's 0.4 m and 1.5 m beside the path a car does not
                // pass it but follows it: it passes a cyclist only with 1.5 m to spare)
                // (a rider and a car ahead: the rider passes it only with half a metre between the car's body and its own,
                // else it follows; by the car's middle alone a race cyclist overtook a car slowing beside it a hand's
                // breadth from its side)
                float carReach = HalfWidth(c.t) + 0.4f + 0.5f;
                float reach2 = !IsRider && RiderOf(c.tc, c.t) ? (c.tc != null && c.tc.OnCyclePath ? riderOwnReach2 : riderReach2) : IsRider && !RiderOf(c.tc, c.t) ? Mathf.Max(lw2, carReach * carReach) : lw2;
                // (and two cars: the other's body within 0.25 m of this one's along the path, not only its middle within the
                // lane: a car on a route 2 m beside this one's, the same way along a narrow street, was let pass a hand's
                // breadth from its side and the autopilot drove into it)
                bool bodyIn = !IsRider && !RiderOf(c.tc, c.t) && (BodyDist(p, c) < myReach + 0.25f || BodyDist((segFrom + p) / 2f, c) < myReach + 0.25f);
                if (SegmentDist2(c.pos, segFrom, p, out float u) < reach2 || bodyIn)
                {
                    float at = along - step * (1f - u);   // (where along the segment it is)
                    if (at < 1f) continue;   // (beside this vehicle: the side-by-side rule above)
                    float leaderSpeed = c.tc != null ? c.tc.Speed : SpeedOf(c.t);
                    what = $"car {c.name} at {at:F0} m";
                    // (centre to centre: half of each one's length; a participant's car without TrafficCar taken as 4.5 m; one
                    // going its way measured where its middle is along the route, CentreAhead)
                    float ca = CentreAhead(c, start, offset, me, myFwd);
                    _blocker = c.t; return Queue(BehindRider((ca > 0f ? ca : at) - (VehicleLength + (c.tc != null ? c.tc.VehicleLength : 4.5f)) / 2f - RoomToGoRound(c.tc), c.tc, c.t), leaderSpeed, start, offset, ref what);
                }
            }
            if (YieldToPedestrians)
            {
                for (int i = 0; i < _nearAnimals.Count; i++)
                {
                    var animal = _nearAnimals[i];
                    if (Flat2(animal.pos - p) < lw2 * 1.2f && Mathf.Abs(animal.pos.y - p.y) < 1.5f)
                    {
                        what = $"{animal.species} at {along:F0} m";
                        return Leader.Stationary(Mathf.Max(0.1f, along - VehicleLength / 2f - 1.5f));
                    }
                }
                for (int i = 0; i < _nearPeds.Count; i++)
                {
                    var ped = _nearPeds[i];
                    if (Flat2(ped.pos - p) < lw2 * 1.2f && Mathf.Abs(ped.pos.y - p.y) < 1.5f)
                    {
                        what = $"pedestrian {ped.name} at {along:F0} m";
                        return Leader.Stationary(Mathf.Max(0.1f, along - VehicleLength / 2f - 1.5f));
                    }
                }
            }
            // a zebra this stretch of the path goes over, with a pedestrian waiting at it or on it who has not yet passed
            // this car's way: the car stops a metre before the stripes (2 m either side of the crossing's line), where it can
            // stop comfortably (under 3 m/s²; once it gives way to them it keeps doing so)
            for (int i = 0; i < _nearZebras.Count; i++)
            {
                var z = _nearZebras[i];
                if (!SegmentsMeet(segFrom, p, z.near - z.across, z.far + z.across, out float u, out var hit)) continue;
                float sMe = Vector3.Dot(Flat(hit - z.near), z.across);
                if (z.pedS > sMe + 1.5f) continue;   // (over this car's way already, walking on away from it)
                float at = along - step * (1f - u);
                float toLine = at - 2f - VehicleLength / 2f - 1f;
                ZebraLooks++;
                if (toLine < -0.5f) continue;   // (on the stripes already: drives on over)
                bool kept = z.id == _zebraFor && Time.time - _zebraSeen < 1f;
                if (!kept && Speed * Speed / (2f * Mathf.Max(0.5f, toLine)) > 3f) { ZebraTooLate++; continue; }
                if (!kept) ZebraYields++;
                _zebraFor = z.id; _zebraSeen = Time.time;
                what = $"giving way at a zebra to {z.name} at {at:F0} m";
                return Leader.Stationary(Mathf.Max(0.1f, toLine + 2f));
            }
            if (ObeyTrafficLights)
            {
                for (int i = 0; i < _nearLights.Count; i++)
                {
                    var l = _nearLights[i];
                    // the head hangs over the approach at its stop line, facing the traffic: taken at the sample level with
                    // it (within a metre along the route), where its distance along the route is known (the first sample
                    // within reach of it would be some 5 m short of the line, and cars stopped 8-10 m before it)
                    if (Flat2(l.pos - p) > 6f * 6f || !LightOverRoad(l.height, p.y)) continue;
                    float ahead = Vector3.Dot(Flat(l.pos - p), Flat(_circuit.GetRoutePoint(start + d).direction).normalized);
                    if (ahead > 1f || ahead <= -1f) continue;
                    // turn arrows: an arrow head is for the cars turning its way, the main head of that approach for the others
                    var turn = TurnAfter(start + d);
                    bool hasTurnArrow = (turn == CarTrafficLight.TurnArrow.Left && l.hasLeftArrow) || (turn == CarTrafficLight.TurnArrow.Right && l.hasRightArrow);
                    if (l.arrow != CarTrafficLight.TurnArrow.None ? turn != l.arrow : turn != CarTrafficLight.TurnArrow.None && hasTurnArrow) continue;
                    // the front of the car stops a metre before the line (the model keeps its minimum gap, 2 m, to the
                    // obstacle: the obstacle is put 1 m past the line)
                    float toLine = along + ahead - VehicleLength / 2f - 1f;
                    if (toLine < -0.5f) { _redGo = false; _redSince = -1f; continue; }   // over the line already: clear the junction
                    // (one rider in twelve crosses on red when nothing comes, after standing a moment at the line, as many
                    // do in Dutch towns: no vehicle within 15 m of it, none coming towards it within 8 s)
                    // (on a call: slowing to walking pace at the line and going on as soon as nothing comes, the traffic
                    // giving way to it)
                    if ((_redRunner || _onCall) && l.state == LightState.RED)
                    {
                        if (_redGo) continue;
                        if (_onCall ? toLine < 6f && Speed < 4f : toLine < 3f && Speed < 1f)
                        {
                            if (_redSince < 0f) _redSince = Time.time;
                            if (Time.time - _redSince > (_onCall ? 0f : 2f) && CrossClear()) { _redGo = true; if (_onCall) EmergencyRedCrossings++; else RedRuns++; continue; }
                        }
                    }
                    else if (l.state != LightState.RED) { _redGo = false; _redSince = -1f; }
                    if (l.state == LightState.YELLOW && Speed * Speed / (2f * 3f) > toLine)
                        continue; // too close to stop comfortably: drive on
                    what = $"{l.state} light at {along + ahead:F0} m";
                    // (a rider waits clear of a car lane that crosses its path before its stop line, which the map put
                    // there: the cars go on past the riders' queue)
                    float lineBack = IsRider && toLine + 2f > 0.5f ? KeepLanesClear(start, offset, toLine + 2f) : 0f;
                    if (lineBack > 0f) what += $" (clear of {_keepOf}, which it crosses, {lineBack:F0} m back)";
                    // (standing at it: the head's stage is called, as by a loop in the lane)
                    if (l.state != LightState.YELLOW && toLine - lineBack < 4f && Speed < 1f && l.light != null) l.light.CalledAt = Time.time;
                    return Leader.Stationary(Mathf.Max(0.1f, toLine + 2f - lineBack));
                }
            }
        }
        return Leader.None;
    }

    /// <summary>-debugTraffic: how a queue leaves at a green light. Each head's light seen turning green; each car of the
    /// map's traffic that stood in the queue when it did (not a rider, not the participant's) counted as it crosses the
    /// stop line, by its place in the queue: the mean time from the green to crossing for the 1st to the 8th, against
    /// the about 2 s lost at the start and 1.9-2 s a car after it of the Highway Capacity Manual (the 4th crosses at
    /// about 9.5 s).</summary>
    sealed class LightPhase { public LightState last; public float greenAt = -1f; public int n; }
    static readonly Dictionary<CarTrafficLight, LightPhase> _lightPhase = new Dictionary<CarTrafficLight, LightPhase>();
    public static readonly float[] DischargeSum = new float[8];
    public static readonly int[] DischargeN = new int[8];
    float _standFrom = -1f, _standTo = -1f;
    CarTrafficLight _crossed;
    static readonly List<(CarTrafficLight light, Vector3 pos, Vector3 facing, LightPhase ph)> _recentGreen = new List<(CarTrafficLight, Vector3, Vector3, LightPhase)>();
    static void NoteLight(CarTrafficLight light, LightState st)
    {
        if (!_lightPhase.TryGetValue(light, out var ph)) { _lightPhase[light] = new LightPhase { last = st }; return; }
        if (st == LightState.GREEN && ph.last != LightState.GREEN) { ph.greenAt = Time.time; ph.n = 0; }
        ph.last = st;
        if (st == LightState.GREEN && ph.greenAt >= 0f && Time.time - ph.greenAt < 40f)
            _recentGreen.Add((light, light.transform.position, LightFacing(light.transform), ph));
    }
    float _lineSide = float.NaN;
    static int _dischargeLogs;
    /// <summary>Its front crossing the stop line of a light turned green in the last 40 s (the head stands at the line,
    /// facing the traffic): counted by its place among the cars that stood in the queue at the green.</summary>
    void NoteCrossing()
    {
        if (!DebugTraffic || IsRider || _automated || _recentGreen.Count == 0) return;
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        var front = me + fwd * VehicleLength / 2f;
        for (int k = 0; k < _recentGreen.Count; k++)
        {
            var g = _recentGreen[k];
            if (Flat2(g.pos - me) > 12f * 12f || Vector3.Dot(g.facing, fwd) > -0.7f) continue;
            float side = Vector3.Dot(Flat(front - g.pos), g.facing);
            if (_crossed != g.light) { _crossed = g.light; _lineSide = side; continue; }
            bool crossed = _lineSide > 0f && side <= 0f;
            _lineSide = side;
            if (!crossed) continue;
            var ph = g.ph;
            if (_standFrom < 0f || _standFrom >= ph.greenAt || _standTo < ph.greenAt - 0.05f) return;   // (not standing in the queue at the green)
            if (++ph.n > DischargeSum.Length) return;
            DischargeSum[ph.n - 1] += Time.time - ph.greenAt; DischargeN[ph.n - 1]++;
            if (ph.n <= 3 && _dischargeLogs++ < 40) Debug.Log($"TrafficDebug: queue at {g.light.name} ({g.pos.x:F0},{g.pos.z:F0}): {name} crosses {ph.n}{(ph.n == 1 ? "st" : ph.n == 2 ? "nd" : "rd")} at {Time.time - ph.greenAt:F1} s after the green (t={Time.time:F1})");
            return;
        }
    }
    static string DischargeReport() => string.Join(", ", Enumerable.Range(0, DischargeSum.Length).Where(i => DischargeN[i] > 0).Select(i => $"{i + 1}: {DischargeSum[i] / DischargeN[i]:F1} s ({DischargeN[i]})"));

    /// <summary>A turn arrow showing green that this car turns its way at and reaches within about three seconds (or stands
    /// at): the arrow's stage still has traffic coming (<see cref="CarTrafficLight.ComingAt"/>).</summary>
    void MarkArrowsComing()
    {
        if (!ObeyTrafficLights || _greenArrows.Count == 0) return;
        var me = transform.position;
        var myFwd = transform.forward;
        float reach = Mathf.Max(12f, Speed * 3f) + VehicleLength / 2f + 1f;
        float start = _tracker.ProgressDistance;
        for (int i = 0; i < _greenArrows.Count; i++)
        {
            var l = _greenArrows[i];
            if (Flat2(l.pos - me) > (reach + 6f) * (reach + 6f) || Vector3.Dot(l.facing, myFwd) >= -0.7f) continue;
            // (taken as the red head is: within 6 m of a path sample, level with it within a metre along the route)
            for (float d = 0f; d <= reach; d += 2f)
            {
                var rp = _circuit.GetRoutePoint(start + d);
                if (Flat2(l.pos - rp.position) > 6f * 6f || !LightOverRoad(l.height, rp.position.y)) continue;
                float ahead = Vector3.Dot(Flat(l.pos - rp.position), Flat(rp.direction).normalized);
                if (ahead > 1f || ahead <= -1f) continue;
                if (TurnAfter(start + d) == l.arrow) l.light.ComingAt = Time.time;
                break;
            }
        }
    }

    readonly List<Vector3> _ahead = new List<Vector3>();
    float _stoppedSince;
    public bool IsRider => LaneHalfWidth < 1f;

    // ---- riders: a place of their own across the path, and overtaking
    /// <summary>The map's cyclists: each keeps a place of its own across the path (0-0.5 m in from its line along the
    /// kerb) and overtakes a slower one ahead, 1.1 m out, where the path has room (a cycle path or cycle lane, the place
    /// beside clear, no one coming the other way near): Dutch cyclists rode in single file, each on the same line, and
    /// queued behind the slower ones.</summary>
    public bool RideLanes;
    /// <summary>How far (m) to the right of its route's line the rider rides, or the car drives, now (to the left of it,
    /// negative).</summary>
    public float LateralRight;
    /// <summary>A rider on a cycle path or a cycle lane (looked at twice a second), not on the carriageway itself.</summary>
    public bool OnCyclePath;
    float _nextGroundLook;
    float _baseLateral, _lateralTarget, _overtakeUntil, _nextOvertakeCheck; Transform _overtaking; int _middleSign = -1;

    public void InitRideLane(System.Random rng, bool leftHandTraffic)
    {
        RideLanes = true;
        _middleSign = leftHandTraffic ? 1 : -1;   // (towards the middle of the path, away from the kerb)
        _baseLateral = _middleSign * (float)rng.NextDouble() * 0.5f;
        _lateralTarget = LateralRight = _baseLateral;
        _redRunner = rng.NextDouble() < 1.0 / 12.0;
    }

    /// <summary>A rider riding two abreast with <paramref name="mate"/>: on its side towards the middle of the path, 0.9 m
    /// out; where there is no room for two (the path too narrow, someone coming the other way, something beside it) it drops
    /// behind the other, and comes up beside it again after.</summary>
    public void RideBeside(TrafficCar mate)
    {
        RidesWith = mate; mate.RidesWith = this; _outer = true; _abreast = true;
        RideLanes = true; _middleSign = mate._middleSign;
        _baseLateral = mate._baseLateral + _middleSign * 0.9f;
        _lateralTarget = LateralRight = _baseLateral;
        _redRunner = mate._redRunner;
    }
    /// <summary>The rider this one rides two abreast with (MapTraffic: one in seven on a cycle path).</summary>
    public TrafficCar RidesWith;
    /// <summary>Its partner riding two abreast, beside it (over 0.75 m across their path, of the 0.9 m it rides out): neither its rules nor its last
    /// check stop for it. Their bodies, 0.9 m apart, met the check's margin (the rider's 0.35 m and 0.15 m, the other's 0.4
    /// m): one held by its check for its partner a little ahead beside it, the other keeping level with it, stood 33-57 s in
    /// Eindhoven. Dropped behind it onto its line, the partner is in its way again.</summary>
    bool BesideMate(TrafficCar o) => o != null && RidesWith == o && Mathf.Abs(o.LateralRight - LateralRight) > 0.75f;
    bool _outer, _abreast, _redRunner, _redGo; float _redSince = -1f;
    /// <summary>-debugTraffic: checks of riders two abreast that found no room for two (the outer one dropped behind), and
    /// riders who crossed on red.</summary>
    public static int SingleFile, RedRuns;

    /// <summary>Whether there is room for a rider at <paramref name="lateral"/> along the next 10-15 m: cycle path under it,
    /// no one there or coming the other way near that line within 25 m, nothing fixed beside it.</summary>
    bool RoomAt(float start, float lateral, TrafficCar except)
    {
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        for (float a = 0f; a <= 10f; a += 2.5f)
        {
            var q = RidePoint(start + a, lateral);
            if (MapTraffic.SeenGroundAt(q) != MapTraffic.Ground.Cycle || MapTraffic.AtDrop(q, Vector3.Cross(Vector3.up, fwd))) return false;
            foreach (var c in _cars)
            {
                if (c.t == transform || c.tc == except) continue;
                float r = Vector3.Dot(c.fwd, fwd) < -0.3f ? 1.4f : 1.0f;
                if (Flat2(c.pos - q) < r * r) return false;
                if (Vector3.Dot(c.fwd, fwd) < -0.3f && Flat2(c.pos - me) < 25f * 25f && Mathf.Abs(Vector3.Dot(Flat(c.pos - q), Vector3.Cross(Vector3.up, fwd))) < 1.3f) return false;
            }
        }
        for (float a = 0f; a <= 15f; a += 1f)
            if (MapTraffic.FixedNear(RidePoint(start + a, lateral), 0.6f, 1f)) return false;
        return true;
    }

    /// <summary>Riding two abreast (RideBeside): the outer one out beside the other where there is room, else behind it on
    /// its line; each keeps level with the other, a little faster or slower. False: not riding with another now (the other
    /// gone or far off: moved back near the participants on its own).</summary>
    bool UpdateAbreast(float start, float dt)
    {
        var mate = RidesWith;
        if (mate == null || !mate.isActiveAndEnabled || mate._circuit != _circuit) return false;
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        var rel = Flat(mate.transform.position - me);
        if (rel.sqrMagnitude > 15f * 15f) return false;
        float ahead = Vector3.Dot(rel, fwd);
        if (_outer && Time.time >= _nextOvertakeCheck)
        {
            _nextOvertakeCheck = Time.time + 0.5f;
            bool was = _abreast;
            _abreast = RoomAt(start, _baseLateral, mate);
            if (was && !_abreast) SingleFile++;
        }
        bool abreast = !_outer ? mate._abreast : _abreast;
        if (abreast) Model.DesiredSpeed *= Mathf.Clamp(1f + 0.3f * ahead, 0.75f, 1.25f);
        else if (_outer) Model.DesiredSpeed *= ahead < 2.5f ? 0.7f : 1f;   // (dropping behind it)
        // (the outer one on the other's line once it is behind it, out again when there is room)
        // (its whole bicycle behind the other's: with 2 m, about a bicycle's length, the two touched whenever one moved)
        // (onto the line it rides on now, which may not be its own: it may be drawing up at a light, or going round someone)
        _lateralTarget = _outer && !abreast && ahead > 2.6f ? mate.LateralRight : _baseLateral;
        LateralRight = Mathf.MoveTowards(LateralRight, _lateralTarget + Dodge(), dt * 0.6f);
        return true;
    }

    /// <summary>Its offset from its route's line at route distance s, in the world (a rider's place across the path, a car
    /// in the lane beside its route's).</summary>
    Vector3 RideOffset(float s)
    {
        if (Mathf.Abs(LateralRight) < 0.01f || _circuit == null) return Vector3.zero;
        var d = _circuit.GetRoutePoint(s).direction; d.y = 0f;
        return d.sqrMagnitude < 1e-6f ? Vector3.zero : Vector3.Cross(Vector3.up, d.normalized) * LateralRight;
    }

    Vector3 RidePoint(float s, float lateral)
    {
        var rp = _circuit.GetRoutePoint(s); var d = rp.direction; d.y = 0f;
        return d.sqrMagnitude < 1e-6f ? rp.position : rp.position + Vector3.Cross(Vector3.up, d.normalized) * lateral;
    }

    void UpdateRideLane(float dt)
    {
        if (_circuit == null || _tracker == null) return;
        float start = _tracker.ProgressDistance;
        if (RidesWith != null && UpdateAbreast(start, dt)) return;
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        if (_overtaking != null)
        {
            // past it (2.5 m ahead of it), or it has gone, or 15 s: back to its own place
            var rel = _overtaking != null ? Flat(_overtaking.position - me) : Vector3.zero;
            if (_overtaking == null || !_overtaking.gameObject.activeInHierarchy || Vector3.Dot(rel, fwd) < -2.5f || Time.time > _overtakeUntil || rel.magnitude > 20f)
            { _overtaking = null; _lateralTarget = _baseLateral; }
        }
        else if (Time.time >= _nextOvertakeCheck)
        {
            _nextOvertakeCheck = Time.time + 0.5f;
            _lateralTarget = _baseLateral;
            TrafficCar slow = null; float slowAt = float.MaxValue;
            foreach (var c in _cars)
            {
                var o = c.tc;
                if (o == null || o == this || !o.IsRider || o._circuit != _circuit || Vector3.Dot(c.fwd, fwd) < 0.5f) continue;
                var rel = Flat(c.pos - me); float along = Vector3.Dot(rel, fwd);
                if (along < 1.5f || along > 9f || Mathf.Abs(o.LateralRight - LateralRight) >= 0.8f) continue;
                // (slower than this one wants to ride, and riding: not one stopped at a light or in a queue)
                if (o.Speed < 1f || Model.DesiredSpeed < o.Speed + 0.8f) continue;
                if (along < slowAt) { slowAt = along; slow = o; }
            }
            if (slow != null)
            {
                float target = slow.LateralRight + _middleSign * 1.1f;
                bool room = true;
                for (float a = 0f; a <= 10f && room; a += 2.5f)
                {
                    var q = RidePoint(start + a, target);
                    if (MapTraffic.SeenGroundAt(q) != MapTraffic.Ground.Cycle) room = false;
                    foreach (var c in _cars)
                    {
                        if (!room) break;
                        if (c.t == transform || c.tc == slow) continue;
                        // (someone there, or coming the other way within 20 m near that place)
                        float r = Vector3.Dot(c.fwd, fwd) < -0.3f ? 1.4f : 1.0f;
                        if (Flat2(c.pos - q) < r * r) room = false;
                        else if (Vector3.Dot(c.fwd, fwd) < -0.3f && Flat2(c.pos - me) < 20f * 20f && Mathf.Abs(Vector3.Dot(Flat(c.pos - q), Vector3.Cross(Vector3.up, fwd))) < 1.3f) room = false;
                    }
                }
                // (and nothing fixed beside the path out there for the whole pass, some 30 m: a rider out 1.1 m to overtake came
                // within half a metre of a street lamp in Eindhoven, and its guard stopped it short)
                for (float a = 0f; a <= 30f && room; a += 1f)
                    if (MapTraffic.FixedNear(RidePoint(start + a, target), 0.6f, 1f)) room = false;
                if (room) { _overtaking = slow.transform; _lateralTarget = target; _overtakeUntil = Time.time + 15f; Overtakes++; }
                else OvertakesForgone++;
            }
            else BunchAtRed(start, me, fwd);
        }
        float target0 = _overtaking == null ? Meeting(start, _lateralTarget) : _lateralTarget;
        LateralRight = Mathf.MoveTowards(LateralRight, target0 + Dodge(), dt * 0.6f);
    }

    float _nextMeeting, _meeting;
    /// <summary>Where across its line a rider rides for one coming the other way within 20 m: over to its own side until their
    /// lines are 1.2 m apart, up to 0.9 m from its place, on the path or the road and clear of posts; else where it wants to be
    /// (<paramref name="own"/>). Each has a place up to half a metre towards the path's middle: two that met on the 4 m
    /// path along Avenida Paulista came within 0.6-0.9 m of each other and stood nose to nose.</summary>
    float Meeting(float start, float own)
    {
        if (Time.time < _nextMeeting) return own + _meeting;
        _nextMeeting = Time.time + 0.25f; _meeting = 0f;
        var me = transform.position; var f = Flat(transform.forward).normalized; float want = own;
        foreach (var c in _cars)
        {
            if (c.t == transform || Vector3.Dot(Flat(c.fwd).normalized, f) > -0.7f || Mathf.Abs(c.pos.y - me.y) > 2f || !RiderOf(c.tc, c.t)) continue;
            float along0 = Vector3.Dot(Flat(c.pos - me), f);
            if (along0 < -1f || along0 > 20f || !AlongRoute(start, c.pos, along0, out _, out float across)) continue;
            float place = MeetingPlace(own, across, -_middleSign);
            if ((place - want) * -_middleSign > 0f) want = place;
        }
        // (as far as the path or the road goes, clear of what stands beside it)
        for (; (want - own) * -_middleSign > 0.05f; want += _middleSign * 0.2f)
        {
            bool room = true;
            for (float a = 0f; a <= 6f && room; a += 2f)
            {
                var q = RidePoint(start + a, want); var edge = RidePoint(start + a, want - _middleSign * 0.3f);
                room = OnWay(q) && OnWay(edge) && !MapTraffic.FixedNear(q, 0.45f, 0.6f);
            }
            if (room) { _meeting = want - own; if (Mathf.Abs(_meeting) > 0.1f) RidersMadeRoom++; break; }
        }
        return own + _meeting;
        static bool OnWay(Vector3 p) => MapTraffic.SeenGroundAt(p) is MapTraffic.Ground.Cycle or MapTraffic.Ground.Road;
    }

    /// <summary>-debugTraffic: looks (four a second) at which a rider kept to its own side for one coming the other way.</summary>
    public static int RidersMadeRoom;

    /// <summary>A rider's place across its line (m to the right) with another coming the other way at <paramref name="across"/>:
    /// 1.2 m from it to its own side (<paramref name="ownSide"/>, 1 right or -1 left), at most 0.9 m from where it wants to
    /// be; unchanged when it is that far already, or when the other is over on its own side already (passed on the other side).</summary>
    public static float MeetingPlace(float own, float across, int ownSide)
    {
        float from = (own - across) * ownSide;   // (how far it is to its own side of the other)
        return from >= 1.2f || from < -0.5f ? own : own + ownSide * Mathf.Min(1.2f - from, 0.9f);
    }

    /// <summary>Standing in a riders' queue at a red light (at the line, or behind one who is).</summary>
    bool _atRedQueue;
    /// <summary>-debugTraffic: riders who drew up beside another at a red light.</summary>
    public static int RidersBunched;
    /// <summary>-debugTraffic: riders that came up to one standing at a red light, and the sides found without room
    /// (not cycle path, something fixed, someone there, someone coming the other way).</summary>
    static int BunchTries, BunchNoGround, BunchFixed, BunchTaken, BunchOncoming;
    static readonly List<string> BunchLog = new List<string>();

    /// <summary>
    /// At a red light riders do not queue in single file: one coming up to a rider standing in the queue (within 2-8 m
    /// ahead on its route) draws up beside it, 1 m across, on the side towards the path's middle or the other, where the
    /// cycle path goes on there (or the road, for one standing on the road, clear of vehicles), nobody stands or comes the other way and nothing fixed stands; when the light turns green
    /// they ride on and drop back into line (as after an overtake, OvertakeBack). Dutch riders wait two and three abreast:
    /// in Eindhoven fifteen riders in single file reached 60 m back from their light, and a car behind them on their road
    /// stood 90 s.
    /// </summary>
    void BunchAtRed(float start, Vector3 me, Vector3 fwd)
    {
        _atRedQueue = Speed < 0.5f && LeaderDescription != null && (LeaderDescription.Contains(" light at ")
            || (_blocker != null && _blocker.TryGetComponent<TrafficCar>(out var b) && b.IsRider && b._atRedQueue));
        if (Speed < 0.3f || Speed > 5f) return;
        TrafficCar ahead = null; float aheadAt = float.MaxValue;
        foreach (var c in _cars)
        {
            var o = c.tc;
            if (o == null || o == this || !o.IsRider || o._circuit != _circuit || !o._atRedQueue || o.Speed > 0.5f || Vector3.Dot(c.fwd, fwd) < 0.7f) continue;
            float along = Vector3.Dot(Flat(c.pos - me), fwd);
            if (along < 2f || along > 8f || Mathf.Abs(o.LateralRight - LateralRight) >= 0.6f) continue;
            if (along < aheadAt) { aheadAt = along; ahead = o; }
        }
        if (ahead == null) return;
        BunchTries++;
        float s0 = start + aheadAt;
        // (on the cycle path; or, where the one standing stands on the road, as at a light on a street with no cycle path
        // or where the path meets the carriageway, on the road beside it, clear of the vehicles: Dutch riders wait side by
        // side there too, and in Eindhoven every rider coming up to one at a light stood on the road)
        bool onRoad = MapTraffic.SeenGroundAt(ahead.transform.position) == MapTraffic.Ground.Road;
        if (DebugTraffic && BunchLog.Count < 8)
        {
            // (how far the cycle path reaches to either side of the one standing, and what lies beyond)
            string Side(float sd)
            {
                float w = 0f;
                while (w < 2.5f && MapTraffic.SeenGroundAt(RidePoint(s0, ahead.LateralRight + sd * (w + 0.1f))) == MapTraffic.Ground.Cycle) w += 0.1f;
                return $"{w:F1} m then {MapTraffic.SeenGroundAt(RidePoint(s0, ahead.LateralRight + sd * (w + 0.1f)))}";
            }
            var at0 = ahead.transform.position;
            BunchLog.Add($"{name} behind {ahead.name} at ({at0.x:F0},{at0.z:F0}), {ahead.LateralRight:F2} m off its line: middle side {Side(_middleSign)}, kerb side {Side(-_middleSign)}");
        }
        foreach (float side in new[] { _middleSign, -_middleSign })
        {
            float target = ahead.LateralRight + side * 1.0f;
            bool room = true;
            for (float a = aheadAt - 3f; a <= aheadAt + 1f && room; a += 1f)
            {
                var q = RidePoint(start + a, target);
                var g = MapTraffic.SeenGroundAt(q);
                if (g != MapTraffic.Ground.Cycle && !(onRoad && g == MapTraffic.Ground.Road)) { room = false; BunchNoGround++; }
                else if (MapTraffic.FixedNear(q, 0.5f, 1f)) { room = false; BunchFixed++; }
                else if (onRoad)
                    foreach (var c in _cars)
                        if (!RiderOf(c.tc, c.t) && c.t != transform && BodyDist(q, c) < 0.7f) { room = false; BunchTaken++; break; }
            }
            var spot = RidePoint(s0, target);
            foreach (var c in _cars)
            {
                if (!room) break;
                if (c.t == transform || c.tc == ahead) continue;
                if (Flat2(c.pos - spot) < 0.8f * 0.8f) { room = false; BunchTaken++; }
                else if (Vector3.Dot(c.fwd, fwd) < -0.3f && Flat2(c.pos - spot) < 15f * 15f) { room = false; BunchOncoming++; }
            }
            if (!room) continue;
            _overtaking = ahead.transform; _lateralTarget = target; _overtakeUntil = Time.time + 90f; RidersBunched++;
            return;
        }
    }
    /// <summary>-debugTraffic: overtakes begun by the map's cyclists.</summary>
    public static int Overtakes;
    /// <summary>-debugTraffic: checks for an overtake that found no room (the ground, someone there, something fixed beside the path).</summary>
    public static int OvertakesForgone;

    // ---- cars on a motorway or a dual carriageway: overtaking in the lane beside and keeping right
    /// <summary>Lanes over from its route's lane (towards the overtaking side: the left where traffic keeps right) that the
    /// car drives in now, wants to drive in after signalling, and where its lane change started.</summary>
    int _laneDelta, _laneWant;
    float _laneCheckAt, _laneMoveAt, _laneWidth = 3.5f, _laneSince, _dropBackTo = -1f; Transform _overtaken;
    bool? _laneChanger;
    /// <summary>-debugTraffic: lane changes to overtake, moves back to the driver's side, and moves back forced by the lane
    /// beside ending or the route leaving the road.</summary>
    public static int LaneChanges, LaneReturns, LaneReturnsForced;

    /// <summary>
    /// A car on a one-way road of two lanes and more with a limit of 70 km/h and over (a motorway, a dual carriageway)
    /// overtakes (in town, 45-60 km/h, also past a bus standing at its stop, with the lane beside going on for 8 s and at
    /// least 120 m): behind a vehicle driving steadily slower (it wants at least 7 km/h more; not one speeding up out of a
    /// queue) closer than 3.5 s, it signals for 1.5 s and moves a lane over to the overtaking side, where that lane goes on
    /// for 12 s at its speed (and at least 250 m) on the same road, there is a gap of at least 0.8 s ahead and of half a
    /// second (more for a faster one coming) behind in it, and the vehicle ahead there is not as slow. It moves back to
    /// its own lane once past the one it overtook (its length and 4 m), at least 5 s after moving out, where that has room
    /// (HomeAheadClear; half a second behind); before the lane
    /// beside ends or its route leaves the road (10 s at its speed, at least 120 m ahead) it moves back into a gap of 0.4 s,
    /// dropping back behind the one beside it where there is none,
    /// as drivers keep right on Dutch motorways and pass on the left. About 0.9 m/s across: 4 s for a lane.
    /// </summary>
    void UpdateMotorwayLane(float dt)
    {
        if (_laneChanger == null) _laneChanger = !IsRider && GetComponent<AutomatedDriving>() == null;
        if (_laneChanger != true || !RoadLanes.Any || _circuit == null || _tracker == null) return;
        float s = _tracker.ProgressDistance;
        int pass = OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic ? 1 : -1;
        if (Time.time >= _laneCheckAt)
        {
            _laneCheckAt = Time.time + 0.5f;
            if (HomeLane(s, out var here)) _laneWidth = here.Width;
            if (_laneDelta != 0)
            {
                bool ends = !LaneHolds(s, _laneDelta, Mathf.Max(120f, Speed * 10f));
                _dropBackTo = -1f;
                // (past the one it overtook, at least 5 s after moving out: not straight back in front of it)
                bool past = _overtaken == null || !_overtaken.gameObject.activeInHierarchy
                    || Vector3.Dot(Flat(_overtaken.position - transform.position), Flat(transform.forward).normalized) < -(VehicleLength + 4f);
                float level = -1f;
                if (ends ? LaneClear(s, 0, true, 0f, out level) : Time.time - _laneSince > 5f && past && LaneClear(s, 0, false) && HomeAheadClear(s))
                {
                    _laneDelta = _laneWant = 0; _overtaken = null;
                    if (ends) LaneReturnsForced++; else LaneReturns++;
                    if (DebugTraffic && NearAutopilot(150f)) Debug.Log($"TrafficDebug: lane change: {name} back to its lane{(ends ? " (the lane beside ends or its route leaves the road)" : "")} at ({transform.position.x:F0},{transform.position.z:F0}), {Speed * 3.6f:F0} km/h");
                }
                // (its lane ends and no gap beside: it drops back behind the one there, not cutting in)
                else if (ends && level >= 0f) _dropBackTo = Mathf.Max(0f, level - 2f);
            }
            else if (_laneWant != 0)
            {
                // (signalled: moves over now if there is still a gap)
                if (Time.time >= _laneMoveAt)
                {
                    if (LaneHolds(s, _laneWant, Mathf.Max(200f, Speed * 10f)) && LaneClear(s, _laneWant, false))
                    {
                        _laneDelta = _laneWant; _laneSince = Time.time; LaneChanges++; if (RoadSpeedLimits.At(transform.position) < 70f) TownLaneChanges++;
                        if (DebugTraffic && NearAutopilot(150f)) Debug.Log($"TrafficDebug: lane change: {name} overtakes at ({transform.position.x:F0},{transform.position.z:F0}), {Speed * 3.6f:F0} km/h, behind a vehicle at {LeaderGap:F0} m doing {_leaderSpeed * 3.6f:F0} km/h");
                    }
                    else _laneWant = 0;
                }
            }
            else if (RoadSpeedLimits.At(transform.position) is float limit && (limit >= 70f
                ? WantsToPass(s) && LaneHolds(s, pass, Mathf.Max(250f, Speed * 12f)) && LaneClear(s, pass, false, _leaderSpeed + 1.5f)
                // (in town, 45-60 km/h: past one driving steadily slower, or a bus standing at its stop, where the lane beside
                // goes on for 8 s at its speed and at least 120 m, as drivers in town do on roads of two lanes each way)
                : limit >= 45f && (WantsToPass(s) || PastBusAtStop()) && LaneHolds(s, pass, Mathf.Max(120f, Speed * 8f)) && LaneClear(s, pass, false, _leaderSpeed + 1.5f)))
            { _laneWant = pass; _laneMoveAt = Time.time + 1.5f; _overtaken = _blocker; }
        }
        if (_laneDelta != 0 && _dropBackTo >= 0f) Model.DesiredSpeed = Mathf.Min(Model.DesiredSpeed, _dropBackTo);
    }

    float _nextMerge; Leader _merge = Leader.None; string _mergeWhat; Transform _mergeWith;
    readonly List<Vector3> _theirPath = new List<Vector3>();
    /// <summary>-debugTraffic: merges in which a vehicle let another go first and followed it in.</summary>
    public static int MergeYields;

    /// <summary>
    /// Merging on a fast road (70 km/h and over where the lanes join: a slip road onto a motorway, a lane that ends):
    /// with a vehicle in another lane whose way joins this one's within 5 s at its speed (at least 60 m), the one coming
    /// from the slower road gives way (on the same road, the one whose lane bends into the other's; else the one that gets
    /// there later, the one placed later on a tie). Vehicles changing lanes are left to their own gaps (LaneClear).
    /// Giving way, it follows the other into the lane as though it were ahead already (by how far each has to go to where
    /// the lanes join); with the other behind, it goes first only with a gap of 0.6 s at the other's speed (2 s more for
    /// each m/s the other is faster), else it holds back short of where the lanes join until the other has gone by. A
    /// vehicle standing behind does not count. As drivers merge from a slip road: a car on the A270 cut in 5 m ahead of
    /// the participant's, which stopped for 2 s.
    /// </summary>
    Leader MergeLeader(out string what, out Transform whom)
    {
        what = null; whom = null;
        if (_circuit == null || _tracker == null) return Leader.None;
        // (changing lanes, or in the lane beside its route's: the lane change's own gaps, LaneClear)
        if (_laneDelta != 0 || _laneWant != 0 || Mathf.Abs(LateralRight) > 0.3f) return Leader.None;
        RefreshCaches();
        float start = _tracker.ProgressDistance;
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        float reach = Mathf.Clamp(5f * Speed, 60f, 160f);
        if (Mathf.Max(RoadSpeedLimits.At(me), RoadSpeedLimits.At(_circuit.GetRoutePoint(start + reach / 2f).position), RoadSpeedLimits.At(_circuit.GetRoutePoint(start + reach).position)) < 70f) return Leader.None;
        if (_endsRoute > 0) reach = Mathf.Min(reach, _circuit.OpenLength - Mathf.Repeat(start, _circuit.Length));
        float hl = VehicleLength / 2f, hw = VehicleWidth / 2f;
        Leader best = Leader.None; float bestA = float.MaxValue;
        foreach (var c in _cars)
        {
            var o = c.tc;
            if (c.t == transform || o == null || o.IsRider || o._circuit == null || o._tracker == null || o._circuit == _circuit) continue;
            if (o._laneDelta != 0 || Mathf.Abs(o.LateralRight) > 0.3f) continue;   // (one changing lanes: its own gaps)
            if (Vector3.Dot(Flat(c.fwd).normalized, fwd) < 0.5f || Mathf.Abs(c.pos.y - me.y) > 3f) continue;
            var rel = Flat(c.pos - me);
            float along0 = Vector3.Dot(rel, fwd);
            if (along0 < -reach || along0 > reach || Mathf.Abs(Vector3.Dot(rel, Vector3.Cross(Vector3.up, fwd))) > 15f) continue;
            float need = hw + o.VehicleWidth / 2f + 0.3f;
            // (in this lane already: followed, FindLeader's)
            if (AlongRoute(start, c.pos, along0, out _, out float across) && Mathf.Abs(across - LateralRight) < need) continue;
            // where their ways join: the first point of this one's within need of the other's
            _theirPath.Clear();
            float os = o._tracker.ProgressDistance;
            for (float u = 0f; u <= reach + 2f * Mathf.Max(0f, -along0) + 20f; u += 2f) _theirPath.Add(o._circuit.GetRoutePoint(os + u).position + o.RideOffset(os + u));
            float at = -1f, theirs = 0f;
            for (float sd = 0f; sd <= reach && at < 0f; sd += 2f)
            {
                var p = _circuit.GetRoutePoint(start + sd).position + RideOffset(start + sd);
                for (int j = 0; j < _theirPath.Count; j++)
                    if (Flat2(p - _theirPath[j]) < need * need) { at = sd; theirs = j * 2f; break; }
            }
            // (joined already, or side by side within a body length: the side-by-side rule and the last check)
            if (at < 0f || at < hl + 1f || theirs < o.VehicleLength / 2f + 1f) continue;
            var joint = _circuit.GetRoutePoint(start + at).position;
            if (RoadSpeedLimits.At(joint) < 70f) continue;
            // who gives way: the one from the slower road; on the same road, the one whose lane turns into the other's (its
            // way bends more over the 40 m before the join: a lane that ends, a slip road's), else the one there later
            float mineLimit = RoadSpeedLimits.At(me), theirLimit = RoadSpeedLimits.At(c.pos);
            float tMe = at / Mathf.Max(Speed, 1f), tThem = theirs / Mathf.Max(o.Speed, 1f);
            float bendMe = Vector3.Angle(Flat(_circuit.GetRoutePoint(start + Mathf.Max(0f, at - 40f)).direction), Flat(_circuit.GetRoutePoint(start + at).direction));
            float bendThem = Vector3.Angle(Flat(o._circuit.GetRoutePoint(os + Mathf.Max(0f, theirs - 40f)).direction), Flat(o._circuit.GetRoutePoint(os + theirs).direction));
            bool yield = mineLimit < theirLimit - 5f || Mathf.Abs(mineLimit - theirLimit) <= 5f
                && (bendMe > bendThem + 2f || Mathf.Abs(bendMe - bendThem) <= 2f && (tMe > tThem + 0.3f || Mathf.Abs(tMe - tThem) <= 0.3f && _rank > o._rank));
            float x = at - theirs, half = (VehicleLength + o.VehicleLength) / 2f;
            Leader l;
            if (!yield)
            {
                // (with right of way: one giving way that is nearer the join and can no longer stop short of it without
                // braking over 3 m/s², is let in, followed from here: a car on a slip road held back 10 m before the
                // join at 34 km/h, slid in 1 m ahead of the participant's at 90, and that one braked to 30)
                float theirRoom = theirs - o.VehicleLength / 2f - 2f;
                if (x <= 0f || o.Speed < 3f || o.Speed * o.Speed / (2f * Mathf.Max(0.5f, theirRoom)) <= 3f) continue;
                l = Leader.Vehicle(Mathf.Max(0.1f, x - half), o.Speed);
            }
            else if (x > 0f) l = Leader.Vehicle(Mathf.Max(0.1f, x - half), o.Speed);   // (ahead of it: followed in)
            else
            {
                float behind = -x - half;
                if (o.Speed < 1f || behind >= Mathf.Max(4f, 0.6f * o.Speed + 2f * Mathf.Max(0f, o.Speed - Speed))) continue;   // (it goes first)
                // (too near the join to stop short of it without braking over 3 m/s²: it goes on in, and the other lets it)
                if (Speed > 3f && Speed * Speed / (2f * Mathf.Max(0.5f, at - hl - 2f)) > 3f) continue;
                l = Leader.Stationary(Mathf.Max(0.1f, at - hl - 2f));   // (holds back short of the join)
            }
            float a = Model.Acceleration(Speed, l, Time.fixedDeltaTime);
            if (a < bestA) { bestA = a; best = l; whom = c.t; what = $"merging behind {c.name} ({at:F0} m to where the lanes join, it {theirs:F0} m)"; }
        }
        return best;
    }

    // ---- two-way roads: making room for oncoming traffic on a narrow road, and passing cyclists
    float _edge, _pass, _nextTwoWay, _roomAt = -10f, _room; int _kerbSide = 1; Transform _passing;
    /// <summary>-debugTraffic: the first of the standing queue a standing vehicle is in (following the vehicles it waits
    /// for, up to 60).</summary>
    static TrafficCar QueueHead(TrafficCar x, HashSet<Transform> standing)
    {
        for (int i = 0; i < 60 && x._blocker != null && standing.Contains(x._blocker) && x._blocker.TryGetComponent<TrafficCar>(out var b) && b != x; i++) x = b;
        return x;
    }

    /// <summary>-debugTraffic: oncoming vehicles passed edging towards the verge, and cyclists passed.</summary>
    public static int EdgedPasses, RiderPasses;

    /// <summary>
    /// On a road too narrow for two vehicles to pass in their lanes (their bodies within 0.4 m): an oncoming one within
    /// 40 m has each of them move over towards the verge (half of what is missing and 0.1 m, up to 0.9 m: onto the
    /// grass, gravel or paving there, clear of posts, trees and walls; a cyclist moves over for no one, so the car takes
    /// it all) and slow to 25 km/h, as drivers do on the Dutch country roads of 4-5 m; only where that is not room enough
    /// does one wait for the other (NarrowWait). And a car behind a cyclist (within 25 m, the cyclist at least 7 km/h
    /// slower than it wants) passes with 1.5 m between them where the road beside is carriageway, it goes on without a
    /// junction or a sharp bend for the whole pass and no one comes the other way that far and 40 m more: on Breeldere,
    /// beside the A270, oncoming cars stood nose to nose and backed up, and cars stayed behind cyclists for good.
    /// </summary>
    void UpdateTwoWay()
    {
        if (_circuit == null || _tracker == null || Time.time < _nextTwoWay) return;
        if (_laneChanger == false || _laneDelta != 0) { _edge = 0f; _pass = 0f; return; }
        _nextTwoWay = Time.time + 0.25f;
        RefreshCaches();
        _kerbSide = OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic ? -1 : 1;
        float start = _tracker.ProgressDistance;
        var me = transform.position; var f = Flat(transform.forward).normalized;
        float hw = VehicleWidth / 2f;
        // oncoming within 40 m whose way comes nearer than 0.4 m between the bodies
        float edge = 0f;
        foreach (var c in _cars)
        {
            if (c.t == transform || Vector3.Dot(Flat(c.fwd).normalized, f) > -0.7f || Mathf.Abs(c.pos.y - me.y) > 3f) continue;
            float along0 = Vector3.Dot(Flat(c.pos - me), f);
            if (along0 < 0f || along0 > 40f || !AlongRoute(start, c.pos, along0, out _, out float across)) continue;
            bool rider = RiderOf(c.tc, c.t);
            float theirs = rider || c.tc == null ? 0f : c.tc._edge;
            // (where it would be in its own lane: its move towards its verge, to this one's left in right-hand traffic, undone)
            float apart = Mathf.Abs(across + _kerbSide * theirs);
            float need = hw + HalfWidth(c.t) + 0.4f;
            float shortBy = need - apart;
            if (shortBy <= 0f || apart < 0.5f) continue;   // (passing clear, or in this lane: FindLeader's)
            float mine = rider || c.tc == null || c.tc._laneChanger != true ? shortBy + 0.1f : shortBy / 2f + 0.1f;
            edge = Mathf.Max(edge, mine);
        }
        if (_yieldMode > 0) edge = Mathf.Max(edge, 0.9f);   // (an emergency vehicle coming: to the verge)
        bool oncomingEdge = edge > 0f;
        // (a car pulling up at the kerb: over to it from 25 m before, back out in its last 2 s there)
        if (DropsOff && _stopAt >= 0f && _stopAt - start < 25f && !(_dwellUntil > 0f && Time.time >= _dwellUntil - 2f)) edge = Mathf.Max(edge, 0.9f);
        if (edge > 0f)
        {
            edge = Mathf.Min(edge, RoomToVerge(start));
            if (edge > 0.05f && _edge <= 0f && oncomingEdge) EdgedPasses++;
        }
        _edge = edge > 0.05f ? edge : 0f;

        // passing a cyclist
        if (_passing != null)
        {
            var rel = Flat(_passing.position - me);
            float behind = VehicleLength / 2f + 4f + (_passing.TryGetComponent<TrafficCar>(out var pt) && !pt.IsRider ? pt.VehicleLength / 2f : 0f);
            // (on a call, the head of a whole queue may be 150 m on)
            bool past = Vector3.Dot(rel, f) < -behind || !_passing.gameObject.activeInHierarchy || rel.magnitude > (_onCall ? 150f : 40f);
            // (a rider that rides away from it, or something fixed ahead of it out there while the rider is still ahead: back
            // into its lane behind it. An 18 m bus in London, moving off at 7 km/h, went out for a rider at 17, stayed out
            // for 35 m and stood against the house fronts)
            float ahead = Vector3.Dot(rel, f) - VehicleLength / 2f;
            bool giveUp = !_onCall && ahead > 2f && (pt != null && pt.IsRider && ahead > 20f && pt.Speed > Speed + 0.5f || !RoomOut(start, _pass, VehicleLength / 2f + 10f));
            if (past || giveUp || _edge > 0f || OncomingWithin(start, _onCall ? 10f : 30f)) { _passing = null; _pass = 0f; }
            else return;
        }
        // (or a van standing at its delivery stop, or a bus at its stop: also from a standstill behind it, an oncoming
        // vehicle gone by)
        if (_edge > 0f || _blocker == null || LeaderGap > 25f || !_blocker.TryGetComponent<TrafficCar>(out var rd) || !(rd.IsRider || rd.Unloading || rd.AtBusStop || _onCall)) return;
        if (rd.IsRider) FollowRider(rd);
        if (rd.IsRider && Speed < 2f) { NoPass(rd, "slower than 2 m/s"); return; }
        if (rd.IsRider && Speed < _leaderSpeed - 1f) { NoPass(rd, "slower than the rider"); return; }
        if (_leaderSpeed > Model.DesiredSpeed - 2f) { NoPass(rd, "the rider near its own speed"); return; }
        // (on a call, behind a queue: past the whole queue, the cars standing or crawling one behind the other its way,
        // up to twelve, to its head; one car at a time it moved back in behind the next and out again)
        var passed = rd;
        float along1 = Vector3.Dot(Flat(rd.transform.position - me), f);
        if (!AlongRoute(start, rd.transform.position, along1, out float ra, out float racross)) { NoPass(rd, "not along its route"); return; }
        float target = racross - _kerbSide * (rd.IsRider ? 0.4f + 1.5f + hw + 0.1f : rd.VehicleWidth / 2f + 0.6f + hw);
        // (and clear of the one standing furthest out: one merging into the queue from a side road stands at an angle,
        // and an ambulance going by 2.5 m out stood against its corner)
        if (_onCall && !rd.IsRider)
            for (int k = 0; k < 12; k++)
            {
                var nb = passed._blocker;
                if (nb == null || !nb.TryGetComponent<TrafficCar>(out var n) || n == this || n.IsRider || n.Speed > 2f || Vector3.Dot(Flat(nb.forward).normalized, f) < 0.7f) break;
                float a2 = Vector3.Dot(Flat(nb.position - me), f);
                if (!AlongRoute(start, nb.position, a2, out float ra2, out float rc2)) break;
                passed = n; ra = ra2;
                float t2 = rc2 - _kerbSide * (n.VehicleWidth / 2f + 0.6f + hw);
                if (t2 * _kerbSide < target * _kerbSide) target = t2;
            }
        if (!rd.IsRider) ra += passed.VehicleLength / 2f;
        if (_onCall)
        {
            // (the corners of the first one, at an angle to the way, as far out as they reach)
            var rf = Flat(rd.transform.forward).normalized; var rr = Vector3.Cross(Vector3.up, rf);
            foreach (float sl in new[] { -1f, 1f })
                foreach (float sw in new[] { -1f, 1f })
                {
                    var corner = rd.transform.position + rf * sl * rd.VehicleLength / 2f + rr * sw * rd.VehicleWidth / 2f;
                    if (!AlongRoute(start, corner, Vector3.Dot(Flat(corner - me), f), out _, out float cc)) continue;
                    float t3 = cc - _kerbSide * (0.6f + hw);
                    if (t3 * _kerbSide < target * _kerbSide) target = t3;
                }
        }
        if (target * _kerbSide >= 0f) { NoPass(rd, "room beside already"); return; }   // (beside the cyclist already with room: its path is clear)
        // the pass: to 5 m past the cyclist at the speed it wants over the cyclist's, its own length and 20 m more
        float rel1 = Mathf.Max(2f, Model.DesiredSpeed - _leaderSpeed);
        float dist = Mathf.Min(250f, (ra + VehicleLength + 9f) / rel1 * Model.DesiredSpeed + 20f);
        // (round one standing still, a van, a car at the kerb, a bus at its stop: only to just past it, its length and its
        // own and 6 m more; a junction 20-30 m beyond it kept the cars behind a car at the kerb for 90 s in Eindhoven)
        if (!rd.IsRider && rd.Speed < 0.5f && !_onCall) dist = Mathf.Min(dist, ra + VehicleLength + 6f);
        // (on a call: the oncoming give way to it, stopping at their verge)
        // (passing a rider: the oncoming within its way out there, as far as its side comes and 0.5 m; a cyclist coming the
        // other way at the far kerb is no reason to stay behind one, and with 6 m either side cars followed riders for
        // over 20 s, some 45 a 100 s in London and Montreal)
        if (OncomingWithin(start, _onCall ? 15f : dist + 40f, rd.IsRider && !_onCall ? Mathf.Abs(target) + hw : -1f)) { NoPass(rd, "oncoming within the pass and 40 m"); return; }
        var d0 = Flat(_circuit.GetRoutePoint(start).direction).normalized;
        for (float d = 0f; d <= dist; d += 5f)
        {
            var rp = _circuit.GetRoutePoint(start + d); var dd = Flat(rp.direction).normalized;
            // (on a call also into a junction, which it crosses slowly)
            if (Vector3.Angle(d0, dd) > 30f) { NoPass(rd, "a bend"); return; }
            // (across a junction it goes straight over, past a rider: allowed, as in the Netherlands, where overtaking at a
            // junction is forbidden except past a bicycle or a moped, RVV 1990 art. 11; the bend check above keeps it to
            // going straight, its rules at the junction still hold)
            if (!_onCall && !rd.IsRider && MapTraffic.JunctionNear(rp.position, 8f) == true) { NoPass(rd, "a junction"); return; }
            var side = Vector3.Cross(Vector3.up, dd);
            if (MapTraffic.SeenGroundAt(rp.position + side * (target - _kerbSide * hw)) != MapTraffic.Ground.Road) { NoPass(rd, "no carriageway beside"); return; }
            if (MapTraffic.SeenGroundAt(rp.position + side * target) != MapTraffic.Ground.Road) { NoPass(rd, "no carriageway beside"); return; }
        }
        if (!RoomOut(start, target, dist)) { NoPass(rd, "something fixed beside"); return; }
        _passing = passed.transform; _pass = target;
        if (rd.IsRider) RiderPasses++; else if (_onCall) EmergencyPasses++; else if (rd.IsBus) BusPasses++; else if (rd.DropsOff) KerbPasses++; else DeliveryPasses++;
        if (DebugTraffic && NearAutopilot(150f)) Debug.Log($"TrafficDebug: {name} passes {passed.name}{(passed != rd ? $" (a queue from {rd.name})" : "")} at ({me.x:F0},{me.z:F0}), {Speed * 3.6f:F0} km/h, {target:F1} m across");
    }

    /// <summary>Whether nothing fixed (a wall, a post, a parked car) stands in its way <paramref name="across"/> m beside its route
    /// over the next <paramref name="dist"/> m, with 0.3 m and a twentieth of its length to spare at its sides (a long
    /// vehicle's front swings out further than its middle).</summary>
    bool RoomOut(float start, float across, float dist)
    {
        for (float d = 0f; d <= dist; d += 5f)
        {
            var rp = _circuit.GetRoutePoint(start + d); var dd = Flat(rp.direction).normalized;
            if (FixedAt(rp.position + Vector3.Cross(Vector3.up, dd) * across, dd, 2.5f, VehicleWidth / 2f + 0.3f + 0.05f * VehicleLength, out _, out _)) return false;
        }
        return true;
    }

    /// <summary>-debugTraffic: why a car behind a rider did not pass it (counted once a second a car), and the cars that
    /// followed one rider for over 20 s.</summary>
    public static readonly Dictionary<string, int> RiderPassNo = new Dictionary<string, int>();
    public static int LongBehindRider;
    Transform _followedRider; float _followSince, _noPassAt;
    void FollowRider(TrafficCar rd)
    {
        if (!DebugTraffic) return;
        if (_followedRider != rd.transform) { _followedRider = rd.transform; _followSince = Time.time; }
        else if (_followSince > 0f && Time.time - _followSince > 20f) { LongBehindRider++; _followSince = -1f; }
    }
    void NoPass(TrafficCar rd, string why)
    {
        if (!DebugTraffic || !rd.IsRider || Time.time < _noPassAt) return;
        _noPassAt = Time.time + 1f;
        RiderPassNo.TryGetValue(why, out int n); RiderPassNo[why] = n + 1;
    }

    /// <summary>VergeRoom for a car of the map's traffic (once a second), 0 for others.</summary>
    float RoomToVerge(float start)
    {
        if (_laneChanger != true || _circuit == null) return 0f;
        if (Time.time - _roomAt > 1f) { _roomAt = Time.time; _room = VergeRoom(start); }
        return _room;
    }

    /// <summary>Whether a vehicle or a rider comes the other way within <paramref name="dist"/> m along its route, near
    /// its way (within 6 m of it).</summary>
    bool OncomingWithin(float start, float dist, float reach = -1f)
    {
        var me = transform.position; var f = Flat(transform.forward).normalized;
        foreach (var c in _cars)
        {
            if (c.t == transform || Vector3.Dot(Flat(c.fwd).normalized, f) > -0.5f || Mathf.Abs(c.pos.y - me.y) > 3f) continue;
            float along0 = Vector3.Dot(Flat(c.pos - me), f);
            if (along0 < -5f || along0 > dist + 10f) continue;
            // (reach: how far out this car's side comes; the other's body within it and 0.5 m)
            float within = reach < 0f ? 6f : reach + HalfWidth(c.t) + 0.5f;
            if (AlongRoute(start, c.pos, along0, out float a, out float across) && a <= dist && Mathf.Abs(across) < within) return true;
        }
        return false;
    }

    /// <summary>How far (m, up to 0.9) it can move towards its verge here and over the next 16 m (every 4 m): the ground under its
    /// outer wheels carriageway, paving, grass or bare (not a cycle path, nor a pavement), nothing fixed (a post, a tree,
    /// a wall, a parked car) within 0.1 m of its side.</summary>
    float VergeRoom(float start)
    {
        float room = 0.9f;
        // (every 4 m: a car's body checked at points 8 m apart missed a trunk between them, and a car edging over for an
        // oncoming one on De Zaale stood against it, the traffic queued behind)
        for (float d = 0f; d <= 16f && room > 0f; d += 4f)
        {
            var rp = _circuit.GetRoutePoint(start + d); var dd = Flat(rp.direction).normalized;
            var side = Vector3.Cross(Vector3.up, dd) * _kerbSide;
            float ok = 0f;
            for (float e = 0.15f; e <= room + 1e-3f; e += 0.15f)
            {
                var g = MapTraffic.SeenGroundAt(rp.position + side * (e + VehicleWidth / 2f));
                if (g != MapTraffic.Ground.Road && g != MapTraffic.Ground.Paving && g != MapTraffic.Ground.Green && g != MapTraffic.Ground.Bare) break;
                if (FixedAt(rp.position + side * e, dd, VehicleLength / 2f, VehicleWidth / 2f + 0.1f, out _, out _)) break;
                ok = e;
            }
            room = Mathf.Min(room, ok);
        }
        return room;
    }

    /// <summary>Moved to another place on its route (recycled): in its route's lane.</summary>
    public void BackInLane() { if (IsRider) return; _laneDelta = _laneWant = 0; _dropBackTo = -1f; _edge = _pass = 0f; _passing = null; LateralRight = 0f; _narrows.Clear(); _narrowsSeen = -1f; }

    float _leaderSpeed;
    /// <summary>Behind a slower vehicle (a car, a lorry: not a queue, nor a stop) closer than 3.5 s.</summary>
    /// <summary>Whether the vehicle ahead, within 40 m, is a bus standing at its stop (in town a driver behind moves out past it).</summary>
    bool PastBusAtStop() => _blocker != null && _blocker.TryGetComponent<TrafficCar>(out var bus) && bus._dwellUntil > 0f && Time.time < bus._dwellUntil - 2f && LeaderGap < 40f && Speed > 1f;
    /// <summary>-debugTraffic: lane changes in town (under 70 km/h).</summary>
    public static int TownLaneChanges;

    bool WantsToPass(float s)
    {
        if (Speed < 8f || _blocker == null || !_blocker.TryGetComponent<TrafficCar>(out var lead) || lead.IsRider) return false;
        // (one driving steadily slower: not one speeding up out of a queue, which this one would pass and cut in front of)
        if (lead.Acceleration > 0.3f || Speed < lead.Speed - 1f) return false;
        // (a lorry or a bus only past one at least 10 km/h slower than it wants: they keep right)
        return _leaderSpeed > 5f && _leaderSpeed < Model.DesiredSpeed - (Heavy ? 2.8f : 2f) && LeaderGap < Mathf.Max(30f, 3.5f * Speed);
    }

    /// <summary>The lane its route runs in at route distance s.</summary>
    bool HomeLane(float s, out RoadLanes.Lane lane)
    {
        var rp = _circuit.GetRoutePoint(s);
        return RoadLanes.At(rp.position, rp.direction, out lane);
    }

    /// <summary>Whether the lane <paramref name="delta"/> over from its route's runs beside it on the same road for the next
    /// <paramref name="dist"/> m (and its route goes on that far).</summary>
    bool LaneHolds(float s, int delta, float dist)
    {
        if (_endsRoute > 0 && _circuit.OpenLength - Mathf.Repeat(s, _circuit.Length) < dist + 10f) return false;
        for (float d = 0f; d <= dist; d += 10f)
        {
            if (!HomeLane(s + d, out var l)) return false;
            int k = l.Index + delta;
            if (k < 0 || k >= l.Count) return false;
        }
        return true;
    }

    /// <summary>Whether the lane <paramref name="delta"/> over from its route's has room for it: a gap ahead of at least
    /// 0.8 s at its speed (and 2 s more for each m/s it is faster than the one there) and behind of at least half a second
    /// at the speed of the one there (and 2.5 s for each m/s that one is faster); when it must move back, 0.4 s at the
    /// speed of the one behind (1.5 s more for each m/s it is faster) and ahead, at least 5 m. With <paramref name="aheadFaster"/>: the one ahead there (within 150 m) must also go at least that fast.</summary>
    bool LaneClear(float s, int delta, bool urgent, float aheadFaster = 0f) => LaneClear(s, delta, urgent, aheadFaster, out _);

    /// <summary>LaneClear, and the speed of the vehicle that leaves no room (-1 when there is room).</summary>
    bool LaneClear(float s, int delta, bool urgent, float aheadFaster, out float blockerSpeed)
    {
        RefreshCaches();
        blockerSpeed = -1f;
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        float lat = delta * _laneWidth;
        foreach (var c in _cars)
        {
            if (c.t == transform || Vector3.Dot(Flat(c.fwd).normalized, fwd) < 0.8f || Mathf.Abs(c.pos.y - me.y) > 3f) continue;
            float along0 = Vector3.Dot(Flat(c.pos - me), fwd);
            if (along0 < -120f || along0 > 150f) continue;
            if (!AlongRoute(s, c.pos, along0, out float along, out float across) || Mathf.Abs(across - lat) > _laneWidth * 0.55f) continue;
            float half = (VehicleLength + (c.tc != null ? (c.tc.IsRider ? 1.8f : c.tc.VehicleLength) : 4.5f)) / 2f;
            float vc = c.tc != null ? c.tc.Speed : SpeedOf(c.t);
            if (along >= 0f)
            {
                float gap = along - half;
                if (gap < (urgent ? Mathf.Max(5f, 0.4f * Speed) : Mathf.Max(8f, 0.8f * Speed + 2f * Mathf.Max(0f, Speed - vc)))) { blockerSpeed = vc; return false; }
                if (aheadFaster > 0f && vc < aheadFaster) { blockerSpeed = vc; return false; }
            }
            else
            {
                float gap = -along - half;
                if (gap < (urgent ? Mathf.Max(5f, 0.4f * vc + 1.5f * Mathf.Max(0f, vc - Speed)) : Mathf.Max(6f, 0.5f * vc + 2.5f * Mathf.Max(0f, vc - Speed)))) { blockerSpeed = vc; return false; }
            }
        }
        return true;
    }

    /// <summary>Whether its own lane ahead has room to move back into and drive on in: the next vehicle there 2 s ahead at
    /// its speed, and for one slower than it wants, as far again as it would close in 10 s (not back in behind the next
    /// slow lorry, to move out again a moment later); 1.2 s for one going about as fast as it wants (within 5 km/h).</summary>
    bool HomeAheadClear(float s)
    {
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        foreach (var c in _cars)
        {
            if (c.t == transform || Vector3.Dot(Flat(c.fwd).normalized, fwd) < 0.8f || Mathf.Abs(c.pos.y - me.y) > 3f) continue;
            float along0 = Vector3.Dot(Flat(c.pos - me), fwd);
            if (along0 < 0f || along0 > 150f) continue;
            if (!AlongRoute(s, c.pos, along0, out float along, out float across) || Mathf.Abs(across) > _laneWidth * 0.55f || along < 0f) continue;
            float gap = along - (VehicleLength + (c.tc != null ? c.tc.VehicleLength : 4.5f)) / 2f;
            float vc = c.tc != null ? c.tc.Speed : SpeedOf(c.t);
            if (gap < (vc >= Model.DesiredSpeed - 1.4f ? 1.2f * Speed : 2f * Speed + 10f * (Model.DesiredSpeed - vc))) return false;
        }
        return true;
    }

    /// <summary>
    /// How far ahead along its route (from this vehicle's middle) the middle of a vehicle going its way is (-1: not going
    /// its way, or not along its route). The walk ahead finds a vehicle at the first sample within reach of its body, 2 m
    /// apart: that sample marks its back already, and less half of each one's length the gap came out some 3.5 m short
    /// (a car standing 3.1 m behind another took it for 0.1 m and waited until the one ahead was 4 m on before it even
    /// began to move off: a queue left a green light 4.5-7 s a car, against about 2 s).
    /// </summary>
    float CentreAhead(in CachedCar c, float start, float offset, Vector3 me, Vector3 myFwd)
    {
        var f = Flat(myFwd).normalized;
        if (Vector3.Dot(Flat(c.fwd).normalized, f) < 0.7f) return -1f;
        if (!AlongRoute(start, c.pos, Vector3.Dot(Flat(c.pos - me), f) - offset, out float a, out _)) return -1f;
        return a + offset > 0f ? a + offset : -1f;
    }
    /// <summary>Where p is against its route: how far along it from route distance s, and how far to the right of its line.</summary>
    bool AlongRoute(float s, Vector3 p, float along0, out float along, out float across)
    {
        float sc = s + along0;
        for (int i = 0; i < 2; i++)
        {
            var rp0 = _circuit.GetRoutePoint(sc); var d0 = Flat(rp0.direction);
            if (d0.sqrMagnitude < 1e-6f) { along = across = 0f; return false; }
            sc += Vector3.Dot(Flat(p - rp0.position), d0.normalized);
        }
        var rp = _circuit.GetRoutePoint(sc); var d = Flat(rp.direction).normalized;
        along = sc - s; across = Vector3.Dot(Flat(p - rp.position), Vector3.Cross(Vector3.up, d));
        return Mathf.Abs(Vector3.Dot(Flat(p - rp.position), d)) < 3f;
    }
    /// <summary>-debugTraffic: samples (every 0.25 s) of the moving cars, and of those more than 0.5 m and 1 m off their lane.</summary>
    public static int LaneSamples, LaneOff05, LaneOff10;
    static readonly Dictionary<string, (int n, Vector3 at, float max)> LaneOffBy = new Dictionary<string, (int, Vector3, float)>();
    /// <summary>Its smallest turning circle (as AICar.SteerPursuit steers it): about 4.7 m for a car, 6.5 m for a lorry,
    /// 7 m for a rigid bus and 8.4 m for an articulated one (<see cref="TurnRadiusFor"/>).</summary>
    public float MinTurnRadius => TurnRadiusFor(VehicleLength, Articulated);
    int _articulated;
    bool Articulated { get { if (_articulated == 0) _articulated = GetComponent<ArticulatedTrailer>() != null ? 1 : -1; return _articulated > 0; } }

    /// <summary>The smallest circle the middle of a vehicle <paramref name="length"/> long is steered round: 0.6 times its
    /// length and 2 m (a car 4.7 m, a bicycle 3 m), at most 9 m. A rigid vehicle counts as 8.4 m long at most (7 m): a 12 m
    /// bus, its wheelbase some 6 m, turns its middle round about 6 m; an articulated bus counts its front section, its rear
    /// section pushing it on a tighter circle.</summary>
    public static float TurnRadiusFor(float length, bool articulated) => Mathf.Clamp(0.6f * (articulated ? length : Mathf.Min(length, 8.4f)) + 2f, 2.5f, 9f);
    float _rideBlockUntil;
    static bool RiderOf(TrafficCar tc, Transform t) => tc != null ? tc.LaneHalfWidth < 1f : t != null && t.GetComponent<TwoWheelerController>() != null;
    /// <summary>
    /// Following a vehicle ahead (gap: from this one's front to its back): as <see cref="Leader.Vehicle"/>, but behind a
    /// queue that stands or moves slowly (under 4 m/s) a vehicle does not move up onto a lane or cycle route that crosses its
    /// way, where it would stand across it: it waits before it until there is room beyond (as drivers keep a junction
    /// clear, and cyclists the road they cross). Central Eindhoven: a queue of cyclists backed up across a car lane, and
    /// the car waited in front of them for two minutes. (Under 2 m/s at first: a car followed one slowing at 2-4 m/s onto a
    /// cycle crossing, that one stopped for riders crossing its turn, and the car stood across the cycle path for 40 s.)
    /// </summary>
    Leader Queue(float gap, float leaderSpeed, float start, float offset, ref string what)
    {
        // (not behind a rider riding on, over 1.5 m/s: it follows the rider over the crossing, as drivers do; north of
        // Eindhoven's centre a car stood 48-89 s before two cycle crossings, held back each time the rider ahead had got
        // clear, while the next rider joined its lane 4 m ahead)
        bool riderRidingOn = leaderSpeed > 1.5f && _blocker != null && RiderOf(_blocker.GetComponent<TrafficCar>(), _blocker);
        if (leaderSpeed < 4f && gap > 0.5f && !riderRidingOn)
        {
            float back = KeepLanesClear(start, offset, gap);
            if (back > 0f)
            {
                what += $" (clear of {_keepOf}, which it crosses, {back:F0} m back)";
                return Leader.Stationary(Mathf.Max(0.1f, gap - back));
            }
        }
        return Leader.Vehicle(Mathf.Max(0.1f, gap), leaderSpeed);
    }

    /// <summary>The gap a car keeps behind a cyclist (or a moped rider): the model's own gap less 3 m and 0.8 s at its speed, so
    /// it stays 5 m and about 2 s back and slows early, as drivers do behind a rider. Standing, it is 1 m (3 m back, as a
    /// driver stops behind a cyclist at a light), growing to the 3 m by 3 m/s: with 3 m standing too, a car moved off only
    /// once the rider ahead was 5 m clear, and a cyclist cutting in at the stop line as the light turned green held the
    /// queue behind it some 3 s longer (in Montreal the participant's autopilot, fourth in the queue, moved off 11 s after
    /// the green). A rider behind a rider stops 0.6-1.2 m
    /// behind its back wheel, not the model's 2 m (cyclists waiting at a light stand close together: a queue of riders 4.3
    /// m apart, wheel to wheel 2.5 m, was half as long again as it is); the model's gap is kept for everything else, which
    /// is placed with it in mind (a stop line, a conflict).</summary>
    float BehindRider(float gap, TrafficCar otc, Transform ot) => !IsRider ? (RiderOf(otc, ot) ? gap - Mathf.Lerp(1f, 3f, Speed / 3f) - 0.8f * Speed : gap)
        : RiderOf(otc, ot) ? gap + 2f - StandGap : gap;
    /// <summary>The gap this rider keeps standing behind another rider (0.6-1.2 m, its own).</summary>
    float StandGap => _standGap > 0f ? _standGap : (_standGap = 0.6f + (Mathf.Abs(name.GetHashCode()) % 7) * 0.1f);
    float _standGap;

    static float HalfWidth(Transform v) => v.TryGetComponent<TrafficCar>(out var tc) ? (tc.LaneHalfWidth < 1f ? 0.4f : tc.VehicleWidth / 2f)
        : v.GetComponent<TwoWheelerController>() != null ? 0.4f : 0.9f;
    static int _ranks;
    /// <summary>-noYield: no yielding to crossing traffic (for comparisons); -debugTraffic: logs overlaps and yielding every 10 s.</summary>
    public static readonly bool NoYield = System.Array.IndexOf(CommandLine.Args, "-noYield") >= 0;
    float _nextParticipantLog, _nextSignalLog;

    /// <summary>-debugTraffic, the participant's autopilot: every second, the signal heads within 35 m ahead that shine
    /// towards it (car and pedestrian heads), with their state, so a head that faces the wrong way or shows the wrong
    /// phase can be found from a video's time.</summary>
    void LogSignalsInView()
    {
        var me = transform.position; var fwd = Flat(transform.forward).normalized;
        var sb = new System.Text.StringBuilder();
        void Add(Transform t, string kind, LightState st)
        {
            var d = Flat(t.position - me);
            if (d.sqrMagnitude > 35f * 35f || Vector3.Dot(d, fwd) < 2f) return;
            float facing = Vector3.Dot(Flat(LightFacing(t)).normalized, fwd);
            if (facing > -0.5f) return;   // (not shining towards the participant)
            sb.Append($"; {kind} {t.name} {st} at {Vector3.Dot(d, fwd):F0} m ahead, {Vector3.Dot(d, Vector3.Cross(Vector3.up, fwd)):F1} m right, facing {facing:F2}");
        }
        foreach (var l in _lights) if (l != null) Add(l.transform, l.Arrow != CarTrafficLight.TurnArrow.None ? "arrow" : "car", l.State);
        foreach (var l in FindObjectsByType<PedestrianTrafficLight>(FindObjectsSortMode.None)) if (l != null) Add(l.transform, "pedestrian", l.State);
        // oncoming vehicles within 30 m ahead: how far over they are, and the angle between their heading and their motion
        foreach (var c in _cars)
        {
            if (c.t == null || c.t == transform) continue;
            var d = Flat(c.pos - me);
            if (d.sqrMagnitude > 30f * 30f || Vector3.Dot(d, fwd) < 0f || Vector3.Dot(c.fwd, fwd) > -0.3f) continue;
            float slip = c.t.TryGetComponent<Rigidbody>(out var orb) && Flat(orb.linearVelocity).sqrMagnitude > 0.25f ? Vector3.Angle(Flat(c.fwd), Flat(orb.linearVelocity)) : 0f;
            sb.Append($"; oncoming {c.name} at {Vector3.Dot(d, fwd):F0} m, {Vector3.Dot(d, Vector3.Cross(Vector3.up, fwd)):F1} m right, heading {Vector3.SignedAngle(-fwd, Flat(c.fwd), Vector3.up):F0}°, slip {slip:F0}°{(c.tc != null ? " [" + c.tc.LeaderDescription + "]" : "")}");
        }
        Debug.Log($"TrafficDebug: participant t={Time.time:F1} at ({me.x:F1},{me.z:F1}) heading {Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg:F0} v={Speed:F1} off={LaneOffset():F2} {LeaderDescription}{sb}");
        if (Speed < 0.5f && Holder != null) Debug.Log($"TrafficDebug: participant's queue t={Time.time:F1}: {QueueAhead(this)}");
    }
    internal static readonly bool DebugTraffic = System.Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0;
    static readonly string DebugCar = System.Array.IndexOf(CommandLine.Args, "-debugCar") is var dci && dci >= 0 && dci + 1 < CommandLine.Args.Length ? CommandLine.Args[dci + 1] : null;
    static bool _routesDumped;
    static int _overlapFrames, _yieldFrames, _frames; static float _nextReport = 10f;
    /// <summary>-debugTraffic: where each vehicle was the frame before, and how often one slid sideways (a push: its own
    /// steering moves it only along its heading). In Eindhoven a car crawling in a queue slid 2 m sideways at 1.7 m/s
    /// into a cyclist standing beside it, with nothing logged of what pushed it.</summary>
    static readonly Dictionary<Transform, Vector3> _lastPos = new Dictionary<Transform, Vector3>();
    static int _slides;
    /// <summary>What a standing vehicle waits for, down the queue to its head: each vehicle with what holds it, up to 25
    /// ("ring": the last one waits for one of them), so a stand of the participant's car has its cause in the log.</summary>
    static string QueueAhead(TrafficCar t)
    {
        var sb = new System.Text.StringBuilder();
        var seen = new HashSet<TrafficCar>();
        for (int i = 0; i < 25 && t != null; i++)
        {
            if (!seen.Add(t)) { sb.Append($" <- ring {t.name}"); break; }
            sb.Append(i == 0 ? "" : " <- ").Append($"{t.name} ({t.transform.position.x:F0},{t.transform.position.z:F0}) {t.Speed:F1} m/s: {t.LeaderDescription}");
            var h = t.Speed < 0.5f ? t.Holder : null;
            if (h == null || !h.TryGetComponent(out t)) break;
        }
        return sb.ToString();
    }

    static void DebugSlides()
    {
        float dt = Time.deltaTime; if (dt <= 1e-4f) return;
        foreach (var c in _cars)
        {
            if (c.t == null) continue;
            var p = c.t.position;
            if (_lastPos.TryGetValue(c.t, out var p0))
            {
                var mv = Flat(p - p0);
                float side = Vector3.Dot(mv, Vector3.Cross(Vector3.up, Flat(c.fwd).normalized)) / dt;
                // (faster than 1 m/s sideways, and slower than 2 m/s along: in a bend the cars slip by up to 0.7 m/s)
                if (Mathf.Abs(side) > 1f && c.tc != null && c.tc.Speed < 2f && mv.magnitude < 3f && ++_slides <= 15)
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (var o in _cars)
                    {
                        if (o.t == null || o.t == c.t || Flat2(o.pos - p) > 8f * 8f) continue;
                        float ov = o.t.TryGetComponent<Rigidbody>(out var orb) ? Flat(orb.linearVelocity).magnitude : -1f;
                        sb.Append($"; {o.name} at ({o.pos.x:F1},{o.pos.z:F1}) heading {Mathf.Atan2(o.fwd.x, o.fwd.z) * Mathf.Rad2Deg:F0}, {ov:F1} m/s, {(o.tc != null ? $"{o.tc.VehicleWidth:F1} by {o.tc.VehicleLength:F1} m" : "")}{(o.tc != null ? " [" + o.tc.LeaderDescription + "]" : "")}");
                    }
                    Debug.Log($"TrafficDebug: t={Time.time:F2} {c.name} slid {side:F1} m/s to its {(side > 0f ? "right" : "left")} at ({p.x:F1},{p.z:F1}) heading {Mathf.Atan2(c.fwd.x, c.fwd.z) * Mathf.Rad2Deg:F0}, speed {(c.tc != null ? c.tc.Speed : -1f):F1}; within 8 m{sb}");
                }
            }
            _lastPos[c.t] = p;
        }
    }
    static void DebugCount()
    {
        _frames++;
        DebugSlides();
        for (int i = 0; i < _cars.Count; i++)
        {
            var a = _cars[i].t; if (a == null) continue;
            if (a.TryGetComponent<TrafficCar>(out var ta) && ta.LeaderDescription != null && ta.LeaderDescription.StartsWith("yielding")) _yieldFrames++;
            for (int j = i + 1; j < _cars.Count; j++)
            {
                var b = _cars[j].t; if (b == null) continue;
                var d = b.position - a.position;
                if (Mathf.Abs(d.y) > 3.5f) continue;   // (one on a bridge over the other)
                d.y = 0f;
                if (d.sqrMagnitude > 14f * 14f) continue;
                // overlapping footprints: the two bodies (rectangles of their lengths and widths, a little smaller: 0.15 m
                // all round) overlap; by their own sizes, so a lorry's side driven into is counted (by their middles alone,
                // 3 m apart at most, it was not)
                if (BodiesOverlap(_cars[i], _cars[j], 0.15f))
                {
                    _overlapFrames++;
                    if (_reportedPairs.Add(a.name + "|" + b.name) && _reportedPairs.Count <= 12)
                        Debug.Log($"TrafficDebug: first overlap of {a.name} and {b.name}:\n  {a.name}: {string.Join("\n  " + a.name + ": ", a.TryGetComponent<TrafficCar>(out var h1) ? h1._history : new Queue<string>())}\n  {b.name}: {string.Join("\n  " + b.name + ": ", b.TryGetComponent<TrafficCar>(out var h2) ? h2._history : new Queue<string>())}");
                    if (_overlapFrames <= 10 || _overlapFrames % 50 == 0) Debug.Log($"TrafficDebug: {a.name} and {b.name} overlap at {a.position}, facing {Vector3.Dot(a.forward, b.forward):F2}, {Describe(a)} / {Describe(b)}");
                }
            }
        }
        if (Time.time >= _nextReport)
        {
            _nextReport += 10f;
            Debug.Log($"TrafficDebug: t={Time.time:F0} s, {_frames} frames, car-overlap frames {_overlapFrames}, sideways slides {_slides}, yielding car-frames {_yieldFrames}, freed from obstacles {Freed}, stops kept clear of crossing lanes {KeptClear}, rings of waiting vehicles broken {RingsBroken}, steps slowed by the last check {GuardFrames}, deadlocks broken by backing up {Reversals}, riders squeezing past a standing vehicle {RiderSqueezes}, riders moving across round something fixed {RiderDodges}, cars moving over in their lane for something fixed {CarsRoundFixed}, overtakes by cyclists {Overtakes} ({OvertakesForgone} checks without room), lane changes to overtake {LaneChanges} ({TownLaneChanges} in town; back {LaneReturns}, {LaneReturnsForced} of them before the lane ended), merges giving way {MergeYields}, stops giving way by the junction's rules {PriorityYields} (looks for a gap after waiting over 20 s {ImpatientLooks}) ({RiderPriorityYields} of riders outside built-up areas), buses waited at stops {BusStopsServed} (cars going round one {BusPasses}), delivery stops of vans {DeliveryStops} (cars going round one {DeliveryPasses}), cars pulling up at the kerb {KerbStops} (cars going round one {KerbPasses}, pulling out held back by traffic going past {PullOutWaits}), emergency calls {MapTraffic.CallsSent} (vehicles giving way {EmergencyGiveWays}, passes {EmergencyPasses}, crossings on red {EmergencyRedCrossings}), stops of turning cars giving way to riders {RiderYields}, moves off from standing after the driver's reaction {MoveOffs} ({SlowMoveOffs} slow), cars going on past a rider waiting for them {RidersPassedWaiting}, riders two abreast dropping into single file {SingleFile}, riders crossing on red {RedRuns}, looks at which a rider kept to its own side for one coming the other way {RidersMadeRoom}, riders drawing up beside another at a red light {RidersBunched} (of {BunchTries}; sides without room: not cycle path {BunchNoGround}, fixed {BunchFixed}, taken {BunchTaken}, oncoming {BunchOncoming}), stops giving way at zebras {ZebraYields} ({ZebraWaits} pedestrian-refreshes at one, {ZebraNear} car-looks near one, {ZebraLooks} looks over one with a pedestrian at it, {ZebraTooLate} too late to stop), roads crossed by pedestrians {AIPedestrian.CrossingsDone} ({AIPedestrian.KerbStepsBack} waited a step back from a car lane, {AIPedestrian.WalkedOn} walked on over a crossing in the middle of a road, {AIPedestrian.CrossingsCutShort} held short of the far kerb went on, {AIPedestrian.WentRound} went round something in their way), walkers who walked on at the end of their pavement out of sight {MapTraffic.WalkedOn} ({MapTraffic.TurnedInSight} turned in sight), oncoming passed edging to the verge {EdgedPasses}, cyclists passed {RiderPasses}, moving car samples {LaneSamples} ({LaneOff05} over 0.5 m and {LaneOff10} over 1 m off their lane), lane points eased out of too tight bends {MapTraffic.BendsEased}, cyclists moved back near the participants {MapRouteRecycler.KeptNear}, moved on past something fixed {MapRouteRecycler.MovedOn}, standoffs left out of sight {MapRouteRecycler.OtherWay}, restarted beyond a taken route start {MapRouteRecycler.FurtherStarts}, put over a step in the road {MapRouteRecycler.Lifted}, fell under their lane {MapRouteRecycler.Fallen}, signal stage changes {TrafficLightsManager.Changes} ({TrafficLightsManager.GapOuts} at a gap, {TrafficLightsManager.MaxOuts} at the maximum green, {TrafficLightsManager.ReturnsToMain} back to the main road)");
            Debug.Log($"SignalTimes: t={Time.time:F0} s, {TrafficLightsManager.TimesReport()}");
            if (RiderPassNo.Count > 0) Debug.Log($"TrafficDebug: cars behind a rider not passing it (car-seconds): " + string.Join(", ", RiderPassNo.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")) + $"; cars that followed one rider over 20 s: {LongBehindRider}, riders passed: {RiderPasses}");
            if (DischargeN[0] > 0) Debug.Log("TrafficDebug: queues leaving at a green light, mean time from the green to crossing the stop line by place in the queue: " + DischargeReport());
            if (RidersRound > 0) Debug.Log($"TrafficDebug: riders that rode round a vehicle waiting for them: {RidersRound}");
            if (LaneOffBy.Count > 0) Debug.Log("TrafficDebug: samples over 0.5 m off their lane by route: " + string.Join("; ", LaneOffBy.OrderByDescending(kv => kv.Value.n).Take(8).Select(kv => $"{kv.Key} {kv.Value.n} (up to {kv.Value.max:F1} m, at ({kv.Value.at.x:F0},{kv.Value.at.z:F0}))")));
            if (BunchLog.Count > 0) Debug.Log("TrafficDebug: riders coming up to one standing at a red light: " + string.Join("; ", BunchLog));
            // how high the vehicles stand on the ground under them (a two-wheeler's wheels sunk into the road: below 0)
            var heights = new List<(string kind, float h)>();
            string lowest = null; float lowestH = 0f;
            foreach (var cc in _cars)
            {
                if (cc.t == null || cc.tc == null) continue;
                var hits = Physics.RaycastAll(cc.pos + Vector3.up * 2f, Vector3.down, 6f, ~0, QueryTriggerInteraction.Ignore);
                float ground = float.NegativeInfinity;
                foreach (var h in hits) if (h.collider.attachedRigidbody == null && h.normal.y > 0.7f && h.point.y < cc.pos.y + 1f && h.point.y > ground) ground = h.point.y;
                if (ground > float.NegativeInfinity) heights.Add((cc.tc.LaneHalfWidth < 1f ? "two-wheelers" : "cars", cc.pos.y - ground));
                if (ground > float.NegativeInfinity && cc.tc.LaneHalfWidth < 1f && cc.pos.y - ground < lowestH - 0.05f)
                {
                    lowestH = cc.pos.y - ground;
                    var gname = hits.Where(h => h.collider.attachedRigidbody == null && Mathf.Abs(h.point.y - ground) < 1e-3f).Select(h => h.collider.name).FirstOrDefault();
                    cc.t.TryGetComponent<Rigidbody>(out var rrb);
                    lowest = $"{cc.name} {lowestH:F2} m under {gname} at ({cc.pos.x:F0},{cc.pos.z:F0}), gravity {(rrb != null && rrb.useGravity)}, kinematic {(rrb != null && rrb.isKinematic)}, external {(cc.t.TryGetComponent<AICar>(out var ac) && ac.ExternalSpeedControl)}, controller {cc.t.GetComponent<TwoWheelerController>() != null}";
                }
            }
            foreach (var g in heights.GroupBy(x => x.kind))
                Debug.Log($"TrafficDebug: {g.Key} above the ground: {g.Count()}, from {g.Min(x => x.h):F2} to {g.Max(x => x.h):F2} m, mean {g.Average(x => x.h):F2} m");
            if (lowest != null) Debug.Log($"TrafficDebug: two-wheeler lowest: {lowest}");
            LogWheelContact();
            // (the vehicles indicating now, by side)
            int il = 0, ir = 0;
            foreach (var x in _cars) if (x.tc != null && x.tc._blinkers != null) { if (x.tc._blinkers.State == BlinkerState.Left) il++; else if (x.tc._blinkers.State == BlinkerState.Right) ir++; }
            Debug.Log($"TrafficDebug: indicating now: {il} left, {ir} right; pedestrians {_pedestrians.Count}, animals {_animals.Count}");
            // the queues: vehicles standing, and what the first of each waits for (one not standing behind another standing)
            var standing = _cars.Where(x => x.tc != null && x.t != null && x.tc.Speed < 0.5f).Select(x => x.tc).ToList();
            var standingSet = new HashSet<Transform>(standing.Select(x => x.transform));
            var heads = standing.Where(x => x._blocker == null || !standingSet.Contains(x._blocker)).ToList();
            Debug.Log($"TrafficDebug: standing {standing.Count} ({standing.Count(x => x.IsRider)} riders), queue heads {heads.Count}: "
                + string.Join("; ", heads.Select(x => (x, n: standing.Count(y => QueueHead(y, standingSet) == x))).OrderByDescending(q => q.n).Take(8)
                    .Select(q => $"{q.n} behind {q.x.name} at ({q.x.transform.position.x:F0},{q.x.transform.position.z:F0}): {q.x.LeaderDescription}")));
            // the vehicles the last check has held for more than 10 s (its rules wanted to go on: a deadlock, or a path
            // through something fixed)
            var heldLong = _cars.Where(x => x.tc != null && x.tc._guardSince >= 0f && Time.time - x.tc._guardSince > 10f).Select(x => x.tc).ToList();
            if (heldLong.Count > 0) Debug.Log($"TrafficDebug: held by the last check for over 10 s: {heldLong.Count}: " + string.Join("; ", heldLong.Take(8).Select(x => $"{x.name} {Time.time - x._guardSince:F0} s short of {x._guardWhat} at ({x.transform.position.x:F1},{x.transform.position.z:F1}){(x.IsRider ? $", {x.LateralRight:F2} m beside its route's line" : "")}{(x._keepBack > 0f ? $", kept {x._keepBack:F0} m back clear of {x._keepOf}" : "")}{HolderKeep(x._guardWhat)}{(x._guardDetail != null ? " [" + x._guardDetail + "]" : "")}")));
            // the vehicles furthest beside their lanes in the last 10 s (a wide turn: over the line into the next lane)
            var wide = _cars.Where(x => x.tc != null && x.t != null).Select(x => x.tc).OrderByDescending(x => Mathf.Abs(x._maxOff)).Take(6).ToList();
            Debug.Log("TrafficDebug: furthest beside their lanes: " + string.Join("; ", wide.Select(x => $"{x.name} {x._maxOff:F2} m at ({x._maxOffAt.x:F0},{x._maxOffAt.z:F0})")));
            int over1 = _cars.Count(x => x.tc != null && Mathf.Abs(x.tc._maxOff) > 1f);
            Debug.Log($"TrafficDebug: vehicles more than 1 m beside their lanes in the last 10 s: {over1} of {_cars.Count(x => x.tc != null)}");
            foreach (var x in _cars) if (x.tc != null) x.tc._maxOff = 0f;
            int n = 0;
            foreach (var cc in _cars)
                if (cc.t is Transform c && c != null && c.TryGetComponent<TrafficCar>(out var tc) && tc._stoppedSince > 0f && Time.time - tc._stoppedSince > 20f && n++ < 8)
                    Debug.Log($"TrafficDebug: stopped {Time.time - tc._stoppedSince:F0} s: {c.name} at {c.position}: {tc.LeaderDescription}");
            // (and every vehicle stopped for 5 s and more within 60 m of the participant, with what it waits for: rings of
            // vehicles waiting for each other show here)
            var me = _cars.FirstOrDefault(x => x.t != null && x.t.GetComponent<AutomatedDriving>() != null);
            if (me.t != null)
                foreach (var cc in _cars)
                    if (cc.tc != null && cc.t != me.t && cc.tc._stoppedSince > 0f && Time.time - cc.tc._stoppedSince > 5f && Flat2(cc.pos - me.pos) < 60f * 60f)
                        Debug.Log($"TrafficDebug: near the participant, stopped {Time.time - cc.tc._stoppedSince:F0} s: {cc.name} at ({cc.pos.x:F1},{cc.pos.z:F1}): {cc.tc.LeaderDescription}");
            // (and the pedestrians standing in the carriageway for 5 s and more, with the crossing they wait at: a kerb put on
            // the road, or one nobody lets go on)
            foreach (var w in AIPedestrian.Active)
                if (w.StandsSince >= 0f && Time.time - w.StandsSince > 5f && w.transform.position is var wp
                    && (MapTraffic.OnCarriageway(wp) || _cars.Exists(c => c.tc != null && c.tc.Speed < 0.5f && c.tc.LeaderDescription != null && c.tc.LeaderDescription.StartsWith("pedestrian " + w.name))))
                    Debug.Log($"TrafficDebug: standing in the carriageway or in a car's way for {Time.time - w.StandsSince:F0} s: {w.name} at ({wp.x:F1},{wp.z:F1}): "
                        + (w.Crossing != null ? $"{w.Phase} at {w.Crossing.name} (kerb ({w.Crossing.NearPoint.x:F1},{w.Crossing.NearPoint.z:F1}) to ({w.Crossing.FarPoint.x:F1},{w.Crossing.FarPoint.z:F1})), light {(w.Crossing.Signal != null ? w.Crossing.Signal.State.ToString() : "none")}, {w.DecisionReason}" : "at no crossing") + $", beside {w.NearestThing()}");
            // (-debugStopsAt x,z: the same within 30 m of that point, to follow a jam away from the participant)
            if (_stopsFocus == null)
            {
                _stopsFocus = new Vector3(float.NaN, 0f, 0f);
                int ia = System.Array.IndexOf(CommandLine.Args, "-debugStopsAt");
                if (ia >= 0 && ia + 1 < CommandLine.Args.Length && CommandLine.Args[ia + 1].Split(',') is var xz && xz.Length == 2
                    && float.TryParse(xz[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fx)
                    && float.TryParse(xz[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fz))
                    _stopsFocus = new Vector3(fx, 0f, fz);
            }
            // (and every route through it, within 12 m, once the cyclists are out (their routes kept): where each one's line
            // runs, every metre, and its heading)
            if (!_routesDumped && Time.time > 30f && !float.IsNaN(_stopsFocus.Value.x) && MapTraffic.Current != null)
            {
                _routesDumped = true;
                foreach (var (r, kind) in MapTraffic.Current.Routes.Select(r => (r, "car")).Concat(MapTraffic.Current.CycleRoutes.Select(r => (r, "cycle"))))
                {
                    if (r == null) continue;
                    var sb = new System.Text.StringBuilder();
                    for (float d = 0f; d < r.OpenLength; d += 1f)
                    {
                        var rp = r.GetRoutePoint(d);
                        if (Flat2(rp.position - _stopsFocus.Value) > 12f * 12f) continue;
                        sb.Append($" {d:F0}:{rp.position.x:F1},{rp.position.z:F1}@{Mathf.Atan2(rp.direction.x, rp.direction.z) * Mathf.Rad2Deg:F0}");
                    }
                    if (sb.Length > 0) Debug.Log($"TrafficDebug: {kind} route {r.name} near the focus:{sb}");
                }
            }
            if (!float.IsNaN(_stopsFocus.Value.x))
                foreach (var cc in _cars)
                    if (cc.tc != null && cc.tc._stoppedSince > 0f && Time.time - cc.tc._stoppedSince > 5f && Flat2(cc.pos - _stopsFocus.Value) < 30f * 30f)
                        Debug.Log($"TrafficDebug: at the focus, stopped {Time.time - cc.tc._stoppedSince:F0} s: {cc.name} at ({cc.pos.x:F1},{cc.pos.z:F1}) heading {Mathf.Atan2(cc.fwd.x, cc.fwd.z) * Mathf.Rad2Deg:F0}: {cc.tc.LeaderDescription}");
        }
    }
    static Vector3? _stopsFocus;
    float _maxOff; Vector3 _maxOffAt;
    /// <summary>-debugTraffic: how far the vehicle is beside its route's line (m, to the right positive), from the nearest
    /// point of the route within 15 m of its progress point.</summary>
    float LaneOffset()
    {
        var me = transform.position; float best = float.MaxValue, bd = 0f;
        for (float d = -15f; d <= 15f; d += 0.5f)
        {
            float e = Flat2(_circuit.GetRoutePosition(_tracker.ProgressDistance + d) - me);
            if (e < best) { best = e; bd = d; }
        }
        var rp = _circuit.GetRoutePoint(_tracker.ProgressDistance + bd);
        var right = Vector3.Cross(Vector3.up, Flat(rp.direction).normalized);
        return Vector3.Dot(Flat(me - rp.position), right);
    }

    /// <summary>-debugTraffic: per vehicle model, how far the bottoms of its wheel models are above the ground under them
    /// (below 0: sunk into the road), and where its wheel colliders hold it.</summary>
    static readonly Dictionary<string, (Vector3 hub, float radius)> _wheelShape = new Dictionary<string, (Vector3, float)>();
    static void LogWheelContact()
    {
        var rows = new List<(string model, float gap, float hubDiff, float rModel, float rCol, float hubLocal, float colTop)>();
        foreach (var cc in _cars)
        {
            if (cc.t == null || cc.tc == null || cc.tc.LaneHalfWidth < 1f) continue;
            var pa = cc.t.GetComponent<PlayerAvatar>();
            string model = pa != null && !string.IsNullOrEmpty(pa.PrefabName) ? pa.PrefabName : cc.t.name;
            if (cc.t.GetComponent<AutomatedDriving>() != null) model += " (participant)";
            foreach (var s in cc.t.GetComponentsInChildren<VehicleBehaviour.Suspension>(true))
            {
                if (s.wheelModel == null || !s.TryGetComponent<WheelCollider>(out var wc)) continue;
                // the wheel's centre and radius in the body, from its meshes' vertices (once per model and wheel: turning
                // about its axle does not change them)
                var key = model + "|" + s.name;
                if (!_wheelShape.TryGetValue(key, out var shape))
                {
                    Vector3 lo = Vector3.one * float.MaxValue, hi = Vector3.one * float.MinValue;
                    foreach (var mf in s.wheelModel.GetComponentsInChildren<MeshFilter>())
                    {
                        if (mf.sharedMesh == null) continue;
                        var m = cc.t.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                        foreach (var v in mf.sharedMesh.vertices) { var q = m.MultiplyPoint3x4(v); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); }
                    }
                    shape = _wheelShape[key] = hi.y >= lo.y ? ((lo + hi) / 2f, (hi.y - lo.y) / 2f) : (Vector3.zero, -1f);
                }
                if (shape.radius <= 0f) continue;
                var centre = cc.t.TransformPoint(shape.hub); float radius = shape.radius;
                var hits = Physics.RaycastAll(centre + Vector3.up * 1.5f, Vector3.down, 4f, ~0, QueryTriggerInteraction.Ignore);
                float ground = float.NegativeInfinity;
                foreach (var h in hits) if (h.collider.attachedRigidbody == null && h.normal.y > 0.7f && h.point.y < centre.y + 0.5f && h.point.y > ground) ground = h.point.y;
                if (float.IsNegativeInfinity(ground)) continue;
                wc.GetWorldPose(out var hub, out _);
                var up = cc.t.up;
                rows.Add((model, centre.y - radius - ground, Vector3.Dot(hub - centre, up), radius, wc.radius * wc.transform.lossyScale.y,
                    cc.t.InverseTransformPoint(hub).y, cc.t.InverseTransformPoint(wc.transform.TransformPoint(wc.center)).y));
            }
        }
        foreach (var g in rows.GroupBy(x => x.model).OrderBy(g => g.Average(x => x.gap)))
            Debug.Log($"TrafficDebug: wheels of {g.Key}: {g.Count()}, bottom above the ground {g.Min(x => x.gap):F3} to {g.Max(x => x.gap):F3} m (mean {g.Average(x => x.gap):F3}); collider hub above the model's {g.Average(x => x.hubDiff):F3} m, radius model {g.Average(x => x.rModel):F3} collider {g.Average(x => x.rCol):F3}, hub at {g.Average(x => x.hubLocal):F3} in the body (suspension top {g.Average(x => x.colTop):F3})");
    }

    readonly int _rank = ++_ranks;
    float _nextHistory;
    bool _offLogged; static int _offLogs;
    readonly Queue<string> _history = new Queue<string>();
    static readonly HashSet<string> _reportedPairs = new HashSet<string>();

    static readonly HashSet<string> _reportedHits = new HashSet<string>();

    /// <summary>Whether what holds it is only the side of a bridge (a parapet at the turn onto a canal bridge in Delft): the
    /// deck's body, while the road's own surface carries the car and goes on level 3 m ahead. Not a step.</summary>
    bool BesideBridge(Collider c)
    {
        if (!c.name.StartsWith("Bridge decks") || _circuit == null || _tracker == null) return false;
        foreach (var h in Physics.RaycastAll(transform.position + Vector3.up, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider.attachedRigidbody == null && h.normal.y > 0.7f && h.collider != c && !h.collider.name.StartsWith("Bridge decks")
                && MapTraffic.SurfaceAt(_circuit.GetRoutePoint(_tracker.ProgressDistance + 3f).position, out var ahead) && Mathf.Abs(ahead.y - h.point.y) < 0.6f) return true;
        return false;
    }

    void OnCollisionStay(Collision c)
    {
        // held for 1.5 s by something fixed that is not the ground (a pole, a tree, the corner of a building where the
        // route cuts a tight bend): drive on through it rather than block the street for every car behind
        if (_heldSince > 0f && Time.time - _heldSince > 1.5f && c.collider != null && c.collider.attachedRigidbody == null
            && c.contactCount > 0 && Mathf.Abs(c.GetContact(0).normal.y) < 0.6f && !c.collider.name.StartsWith("Quay"))   // (never into a canal)
        {
            // (a surface it drives on, at a step where a map's surfaces do not meet: over the step, never through it. Freed from
            // the ground, cars fell out of the map: 23 km under Sao Paulo after 4 min, 36 km under Wellington)
            if (MapTraffic.DrivenOn(c.collider) && !BesideBridge(c.collider))
            {
                _heldSince = Time.time;
                var from = transform.position;
                if (TryGetComponent<MapRouteRecycler>(out var route) && route.OverStep(VehicleLength) && DebugTraffic)
                    Debug.Log($"TrafficDebug: {name} put over a step in {c.collider.name} at {from}");
                return;
            }
            if (_own == null) _own = GetComponentsInChildren<Collider>();
            foreach (var o in _own) if (o != null) Physics.IgnoreCollision(o, c.collider, true);
            Freed++;
            if (DebugTraffic) Debug.Log($"TrafficDebug: {name} freed from {c.collider.name} at {transform.position}");
            _heldSince = Time.time;
        }
        if (!DebugTraffic || Speed < 2f || c.collider == null) return;
        float rbv = TryGetComponent<Rigidbody>(out var rb) ? rb.linearVelocity.magnitude : -1f;
        if (rbv > Speed * 0.5f) return;
        var t = c.collider.transform; var path = t.name; for (var q = t.parent; q != null && path.Length < 120; q = q.parent) path = q.name + "/" + path;
        if (_reportedHits.Add(name + "|" + path) && _reportedHits.Count <= 40)
            Debug.Log($"TrafficDebug: {name} held by {path} (model {Speed:F1} m/s, body {rbv:F1} m/s) at {transform.position}"
                + (c.collider.attachedRigidbody != null && c.collider.attachedRigidbody.TryGetComponent<TrafficCar>(out var other)
                    ? $"; this one ({VehicleLength:F1} m long): {LeaderDescription}; the other ({other.VehicleLength:F1} m): {other.LeaderDescription}; its last 3 s:\n  {string.Join("\n  ", _history)}" : ""));
    }

    static string Describe(Transform t)
    {
        if (!t.TryGetComponent<TrafficCar>(out var tc)) return t.GetComponent<TwoWheelerController>() != null ? "rider" : "participant";
        return $"[{tc.LeaderDescription}; v {tc.Speed:F1} m/s; at {(tc._tracker != null ? tc._tracker.ProgressDistance : -1f):F0} of {(tc._circuit != null ? tc._circuit.Length : 0f):F0} m on {(tc._circuit != null ? tc._circuit.name : "?")}]";
    }

    /// <summary>
    /// Crossing, turning and merging traffic: the distance along the own path to the first point that a nearby car
    /// heading another way will reach before this car (its next 3 s, straight on at its speed), or is on now; at about
    /// the same time the car with the lower id goes first. Followed cars ahead (same direction) are FindLeader's.
    /// A car turning across the oncoming traffic (left; right in left-hand traffic) gives way to it as drivers do: to
    /// an oncoming vehicle that would reach the point where it crosses its lane (in the next 6 s) before this car has
    /// crossed it with a gap to spare (the time to clear the lane, its length and 4 m at its speed, at least 3 m/s, and
    /// 1.5 s more), not only to one that would be there first; else it turns across just in front of the oncoming car,
    /// which has to brake hard.
    /// </summary>
    float Conflict(float start, float offset, out string what)
    {
        what = null; _conflictWith = null;
        float best = float.MaxValue;
        var me = transform.position;
        _ahead.Clear();
        for (float d = 2f; d <= 30f; d += 2f) _ahead.Add(_circuit.GetRoutePoint(start + d).position);
        var across = OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic ? CarTrafficLight.TurnArrow.Right : CarTrafficLight.TurnArrow.Left;
        var turn = TurnAfter(start);
        bool turnsAcross = turn == across;
        // (a car turning gives way to the riders going straight on, the Dutch rule and every country's: on a cycle lane or
        // path beside it, or crossing the road it turns into; not a rider to another)
        // (outside built-up areas the riders give way instead: JunctionPriority)
        UpdatePriority();
        bool yieldsToRiders = turn != CarTrafficLight.TurnArrow.None && !IsRider && !_prioOutside;
        float clearLane = (VehicleLength + 4f) / Mathf.Max(Speed, 3f) + 1.5f;
        float myHalfWidth = HalfWidth(transform);
        foreach (var cc in _cars)
        {
            var c = cc.t;
            if (c == null || c == transform || Flat2(cc.pos - me) > 40f * 40f || Mathf.Abs(cc.pos.y - me.y) > 3.5f) continue;
            // (the same route, heading this way: followed, FindLeader; coming back towards this car: oncoming traffic)
            if (cc.tc != null && cc.tc._circuit == _circuit && Vector3.Dot(cc.fwd, transform.forward) >= -0.3f) continue;
            // (one that backed up for this one and stands to let it by does not come, nor does the one a rider is riding round,
            // which waits for it: only their bodies are in the way, FindLeader's. At a cycle crossing in Delft a cyclist let
            // another by that gave way to it, 10 s at a time, for the whole drive, the participant's car in the queue)
            if (cc.tc != null && cc.tc.Speed < 0.1f && (cc.tc._waitFor == transform && Time.time < cc.tc._waitUntil || cc.t == _rounding)) continue;
            float facing = Vector3.Dot(cc.fwd, transform.forward);
            bool rider = yieldsToRiders && RiderOf(cc.tc, c);
            if (rider && facing > 0.3f)
            {
                // (on the side this car turns to, beside its lane: one ahead in its lane is followed, FindLeader)
                float side = Vector3.Dot(Flat(cc.pos - me), transform.right) * (turn == CarTrafficLight.TurnArrow.Right ? 1f : -1f);
                if (side < myHalfWidth + 0.2f) continue;
                // a rider beside or behind this car, heading the same way, straight on across the road this car turns
                // into (to the kerb side: the right, or the left in left-hand traffic): where its line crosses this car's
                // path, it goes first while it would be there before this car had crossed it with a gap to spare
                float at = RiderCrossing(cc, offset, myHalfWidth);
                if (at < best) { best = at; _conflictWith = c; what = $"yielding to {c.name} riding straight on at {at:F0} m"; }
                continue;
            }
            if (facing > 0.3f && IsRider && cc.tc != null && !cc.tc.IsRider)
            {
                // a rider beside a car outside a built-up area that turns off across its way: the rider gives way
                float at = TurnsAcross(cc.tc, offset);
                if (at < best) { best = at; _conflictWith = c; what = $"giving way to {c.name} turning across it outside the built-up area at {at:F0} m"; CountPriorityYield(); }
                continue;
            }
            if (facing > 0.3f) continue;
            // oncoming traffic counts only when it is in this lane (a head-on); crossing traffic from 0.6 m beside it
            float reach = facing < -0.7f ? LaneHalfWidth * LaneHalfWidth : (LaneHalfWidth + 0.6f) * (LaneHalfWidth + 0.6f);
            var tc = cc.tc;
            float vc = tc != null ? tc.Speed : SpeedOf(c);
            var fwd = Flat(c.forward).normalized;
            // (a car stopping at its red light or behind its leader goes no further than that)
            float further = tc != null ? tc.LeaderGap + 1f : float.PositiveInfinity;
            // turning across an oncoming vehicle's lane: further ahead, in steps of at most 1.5 m of its way (so its
            // positions do not skip the narrow strip where this car's path crosses its lane)
            // the rules of the road at a junction without lights (JunctionPriority): one giving way waits for a gap as one
            // turning across does; one with priority stops only for one that could no longer stop before its path
            int prio = facing >= -0.7f && !rider ? PriorityOver(tc, c.position, fwd) : 0;
            bool gap = (turnsAcross && facing < -0.7f || rider || prio < 0) && vc >= 1f;
            float horizon = gap ? 6f : 3f, dt = gap ? Mathf.Clamp(1.5f / vc, 0.1f, 0.5f) : 0.5f;
            // (a vehicle standing beside the path, oncoming or across, or crossing it, is in the way where its body comes
            // within half this one's width and 0.3 m of the path, whatever its heading: by its middle alone, a cyclist rode
            // up to the nose of a pickup standing across its way, and a car turning across drove into one waiting for it)
            float myHalf = myHalfWidth + 0.3f, hlOther = (tc != null ? tc.VehicleLength : 4.5f) / 2f, hwOther = HalfWidth(c);
            for (float tt = 0f; tt <= horizon; tt += dt)
            {
                var q = c.position + fwd * Mathf.Min(vc * tt, further);
                // (by body: one standing, oncoming or across, and one crossing, at its place then; an oncoming one passing
                // in its own lane by its middle, as before)
                bool byBody = (tt == 0f && vc < 1f) || facing >= -0.7f;
                for (int k = 0; k < _ahead.Count; k++)
                {
                    if (Flat2(q - _ahead[k]) > reach && (!byBody || BodyDist(_ahead[k], q, fwd, hlOther, hwOther) >= myHalf)) continue;
                    float along = (k + 1) * 2f + offset;
                    if (along >= best) break;
                    // committed: its front is at the conflict point already, or it could not stop before it braking at
                    // 4 m/s²; it clears the junction (the other car, which has it on its path, gives way) instead of
                    // stopping in the middle of it
                    // (not for a vehicle there now, standing or crossing: that is an obstacle, not traffic that will have
                    // passed, and this car brakes for it; and not when this car stands: it can stay where it is; a tow truck
                    // reckoning itself committed drove into a pickup crossing in front of it)
                    if (tt > 0f && Speed > 0.5f && along - VehicleLength / 2f < 1f + Speed * Speed / 8f) break;
                    float mine = along / Mathf.Max(Speed, 0.5f);
                    bool slowBoth = vc < 1f && Speed < 1f;
                    // (a tie: the earlier spawned car goes first; a participant's vehicle before any traffic car)
                    int rank = tc != null ? tc._rank : int.MinValue;
                    bool theyFirst = slowBoth ? rank < _rank : tt < mine - 0.4f || Mathf.Abs(tt - mine) <= 0.4f && rank < _rank;
                    if (gap) theyFirst = rider ? tt < RiderGap(along) : tt < GapNeeded(along, clearLane);
                    else if (prio > 0) theyFirst = vc < 1f ? tt == 0f : tt < vc / 8f + 1f / vc;
                    if (theyFirst) { best = along; _conflictWith = c; what = $"yielding to {c.name} at {along:F0} m{(rider && gap ? " (a rider, turning)" : prio < 0 && gap ? " (" + _prioWhy + ")" : gap ? " (turning across)" : "")}"; if (rider && gap) CountRiderYield(); else if (prio < 0 && gap) CountPriorityYield(); }
                    break;
                }
            }
        }
        return best;
    }

    // ---- the rules of the road at junctions without lights (JunctionPriority)
    float _prioAt = -10f, _priorityYieldAt = -10f;
    int _prioRank = 1;
    bool _prioRoundabout, _prioSign, _prioOutside;
    Vector3 _signAt;
    string _prioWhy;
    /// <summary>-debugTraffic: stops giving way by the junction's rules (signs, roundabouts, a major road, from the right).</summary>
    public static int PriorityYields, RiderPriorityYields;

    /// <summary>This vehicle's road (its class, a roundabout) and whether it has passed a give-way or stop sign for the
    /// junction ahead (until 30 m past the sign), every half second.</summary>
    void UpdatePriority()
    {
        if (Time.time - _prioAt < 0.5f || !JunctionPriority.Any) return;
        _prioAt = Time.time;
        var p = transform.position; var f = transform.forward;
        if (JunctionPriority.RoadAt(p, f, out var rank, out var roundabout, out var kmh))
        {
            _prioRank = rank; _prioRoundabout = roundabout;
            // (outside a built-up area: on a road of 60 km/h or more; on a roundabout, as on the road it came from)
            if (!roundabout && kmh > 0f) _prioOutside = kmh >= 59f;
        }
        float sign = JunctionPriority.SignAhead(p, f, 35f);
        if (sign >= 0f) { _prioSign = true; _signAt = p + Flat(f).normalized * sign; }
        else if (_prioSign && Flat2(p - _signAt) > 30f * 30f) _prioSign = false;
    }

    /// <summary>Who goes first at a junction without lights, this vehicle or <paramref name="o"/> crossing its path: 1 this
    /// one, -1 the other (and <see cref="_prioWhy"/> why), 0 neither by the rules (riders, an all-way stop, a vehicle
    /// that is not crossing from a side): the first there goes first.</summary>
    int PriorityOver(TrafficCar o, Vector3 oPos, Vector3 oFwd)
    {
        if (o == null || !JunctionPriority.Any) return 0;
        if (IsRider || o.IsRider)
        {
            // a rider and a car outside a built-up area: the car first (between riders, or in town: the first there)
            if (IsRider == o.IsRider) return 0;
            var car = IsRider ? o : this;
            car.UpdatePriority();
            if (!car._prioOutside) return 0;
            _prioWhy = "a road outside the built-up area";
            return IsRider ? -1 : 1;
        }
        o.UpdatePriority();
        if (_prioSign != o._prioSign) { _prioWhy = "a give-way sign"; return _prioSign ? -1 : 1; }
        if (_prioSign) return 0;
        if (_prioRoundabout != o._prioRoundabout) { _prioWhy = "entering a roundabout"; return _prioRoundabout ? 1 : -1; }
        if (_prioRank != o._prioRank) { _prioWhy = "a major road"; return _prioRank > o._prioRank ? 1 : -1; }
        // the same class: from the right first (from the left in left-hand traffic)
        float side = Vector3.Dot(Flat(oPos - transform.position), transform.right), heading = Vector3.Dot(Flat(oFwd), transform.right);
        bool fromRight = side > 0f && heading < -0.3f, fromLeft = side < 0f && heading > 0.3f;
        if (OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic) (fromRight, fromLeft) = (fromLeft, fromRight);
        _prioWhy = "from the right";
        return fromRight ? -1 : fromLeft ? 1 : 0;
    }

    /// <summary>-debugTraffic: counts giving way by the rules once a stop (not again within 2 s of the last).</summary>
    void CountPriorityYield()
    {
        if (Time.time - _priorityYieldAt > 2f) { PriorityYields++; if (IsRider) RiderPriorityYields++; }
        _priorityYieldAt = Time.time;
    }

    // ---- buses at their stops
    int _isBus;
    float _stopAt = -1f, _scanTo, _servedTo = -1f, _dwellUntil = -1f, _lastStart, _stopHeldSince = -1f;
    static readonly List<Vector3> _stopsNear = new List<Vector3>();
    /// <summary>-debugTraffic: stops buses pulled up at and waited at.</summary>
    public static int BusStopsServed;

    bool IsBus
    {
        get
        {
            if (_isBus == 0) _isBus = TryGetComponent<PlayerAvatar>(out var pa) && pa.PrefabName != null && pa.PrefabName.ToLowerInvariant().Contains("bus") ? 1 : -1;
            return _isBus > 0;
        }
    }

    /// <summary>A bus's next stop (<see cref="BusStops"/>): a pole within 7 m of its lane on the kerb side (the right, or
    /// the left in left-hand traffic), its distance along the route from <paramref name="start"/>; float.MaxValue when
    /// none is within reach, the vehicle is not a bus, or it has waited at that stop.</summary>
    float BusStopAhead(float start)
    {
        if (IsRider || _circuit == null) return float.MaxValue;
        if (!IsBus) return Delivers ? DeliveryStopAhead(start) : float.MaxValue;
        if (!BusStops.Any) return float.MaxValue;
        if (start < _lastStart - 20f) { _stopAt = -1f; _scanTo = 0f; _servedTo = -1f; _dwellUntil = -1f; }   // (started again elsewhere)
        _lastStart = start;
        if (_stopAt >= 0f && _dwellUntil > 0f && Time.time >= _dwellUntil) { _servedTo = _stopAt + 5f; _stopAt = -1f; _dwellUntil = -1f; BusStopsServed++; }
        if (_stopAt >= 0f && start > _stopAt + 3f) { _servedTo = _stopAt + 5f; _stopAt = -1f; _dwellUntil = -1f; }   // (past it)
        if (_stopAt < 0f)
        {
            float from = Mathf.Max(_scanTo, start + 2f), to = start + LookAhead + 10f;
            bool lht = OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic;
            for (float d = from; d <= to && _stopAt < 0f; d += 2f)
            {
                if (d <= _servedTo) continue;
                var rp = _circuit.GetRoutePoint(d);
                var dir = Flat(rp.direction);
                if (dir.sqrMagnitude < 1e-6f) continue;
                dir.Normalize();
                var kerb = new Vector3(dir.z, 0f, -dir.x) * (lht ? -1f : 1f);
                _stopsNear.Clear();
                BusStops.Near(rp.position, LaneHalfWidth + 7f, _stopsNear);
                foreach (var s in _stopsNear)
                {
                    var rel = s - rp.position;
                    if (Mathf.Abs(rel.y) > 3f) continue;
                    float a = Vector3.Dot(Flat(rel), dir), lat = Vector3.Dot(Flat(rel), kerb);
                    if (Mathf.Abs(a) <= 1f && lat > LaneHalfWidth * 0.5f && lat < LaneHalfWidth + 7f) { _stopAt = d + a; break; }
                }
            }
            _scanTo = _stopAt >= 0f ? _stopAt + 2f : Mathf.Max(_scanTo, to);
        }
        return _stopAt < 0f ? float.MaxValue : _stopAt - start;
    }

    /// <summary>A van of the map's traffic delivering (MapTraffic: a delivery van, a post van or a panel van): now and then
    /// in town it stops in its lane for a minute or two, its hazard lights on, as a parcel or post van does, and the
    /// traffic behind goes round it when the other lane is clear (UpdateTwoWay), or changes lanes (PastBusAtStop).</summary>
    public bool Delivers;
    /// <summary>An ordinary car of the map's traffic that, as a van delivers (Delivers, set with it), pulls up at the kerb
    /// now and then for 15-60 s (dropping someone off, picking someone up, a quick errand): signalling towards the kerb
    /// from 50 m before and while it stands there, over at the kerb as far as there is room (up to 0.9 m, VergeRoom), and
    /// in its last 3 s signalling away from it to pull out, which it does only once nothing comes past it on that side
    /// (NothingComingPast).</summary>
    public bool DropsOff;
    /// <summary>-debugTraffic: cars pulling up at the kerb, cars going round one, and pulling out held back by traffic going past them.</summary>
    public static int KerbStops, PullOutWaits, KerbPasses;
    bool _pullOutWaited;
    float _nextDelivery = -1f;
    System.Random _deliveryRng;
    /// <summary>-debugTraffic: stops of delivery vans, and cars that went round one.</summary>
    public static int DeliveryStops, DeliveryPasses, BusPasses;
    /// <summary>Standing at its delivery stop (not a bus at a bus stop).</summary>
    public bool Unloading => Delivers && !IsBus && _dwellUntil > 0f;
    /// <summary>A bus standing at its stop, not yet signalling to pull out (its last 3 s there): the traffic behind may go
    /// round it; once it signals, it is let go first, as Dutch rules ask in built-up areas (RVV 1990, article 50).</summary>
    public bool AtBusStop => IsBus && _dwellUntil > 0f && Time.time < _dwellUntil - 3f;

    /// <summary>The room a car leaves behind a van standing at its delivery stop beyond the usual 2 m: 3 m, to steer out
    /// round it when the other lane is clear.</summary>
    float RoomToGoRound(TrafficCar o) => o != null && (o.Unloading || o.AtBusStop) && !IsRider ? 3f : 0f;

    /// <summary>How long it stands at the stop it reached: a bus 12-31 s, a delivery van 40-120 s, a car at the kerb 15-60 s.</summary>
    float DwellTime()
    {
        if (IsBus || _deliveryRng == null) return 12f + (Mathf.Abs((name + (int)_stopAt).GetHashCode()) % 1900) / 100f;
        _pullOutWaited = false;
        if (DropsOff) { KerbStops++; return 15f + 45f * (float)_deliveryRng.NextDouble(); }
        DeliveryStops++;
        return 40f + 80f * (float)_deliveryRng.NextDouble();
    }
    /// <summary>Seconds after the start when the delivery vans first look for a place to stop (trial parameter
    /// deliveries=N, for tests); below 0, 20-150 s, each its own.</summary>
    public static float FirstDeliveryLook = -1f;

    /// <summary>A delivery van's next stop, its distance along the route from <paramref name="start"/> (float.MaxValue
    /// when it has none). After 20-150 s of driving at first and 60-180 s after a stop, it looks every 4 s (one look in
    /// eight) for a place 40-70 m ahead (DeliverySpot).</summary>
    float DeliveryStopAhead(float start)
    {
        if (_deliveryRng == null) { _deliveryRng = new System.Random(Mathf.Abs(name.GetHashCode())); _nextDelivery = Time.time + (FirstDeliveryLook >= 0f ? FirstDeliveryLook : 20f + 130f * (float)_deliveryRng.NextDouble()); }
        if (start < _lastStart - 20f) { _stopAt = -1f; _dwellUntil = -1f; }   // (started again elsewhere)
        _lastStart = start;
        // (pulling out once nothing comes past it on the road side, signalling meanwhile)
        if (_stopAt >= 0f && _dwellUntil > 0f && Time.time >= _dwellUntil && !NothingComingPast())
        { _dwellUntil = Time.time + 0.5f; if (!_pullOutWaited) { _pullOutWaited = true; PullOutWaits++; } }
        if (_stopAt >= 0f && _dwellUntil > 0f && Time.time >= _dwellUntil)
        { _stopAt = -1f; _dwellUntil = -1f; _nextDelivery = Time.time + (DropsOff ? 300f + 600f * (float)_deliveryRng.NextDouble() : 60f + 120f * (float)_deliveryRng.NextDouble()); }
        if (_stopAt >= 0f && start > _stopAt + 3f) { _stopAt = -1f; _dwellUntil = -1f; }   // (past it)
        if (_stopAt < 0f && Time.time >= _nextDelivery && Speed > 3f)
        {
            _nextDelivery = Time.time + 4f;
            if (_deliveryRng.NextDouble() < 0.125)
                for (float d = 40f; d <= 70f && _stopAt < 0f; d += 5f)
                    if (DeliverySpot(start + d)) { _stopAt = start + d; if (DebugTraffic) Debug.Log($"TrafficDebug: {name} will {(DropsOff ? "pull up at the kerb" : "stop to deliver")} at {d:F0} m ahead, ({_circuit.GetRoutePoint(start + d).position.x:F0},{_circuit.GetRoutePoint(start + d).position.z:F0})"); }
        }
        return _stopAt < 0f ? float.MaxValue : _stopAt - start;
    }

    /// <summary>Whether, standing at its stop, nothing comes past it on the road side: a vehicle going round it and moving
    /// (UpdateTwoWay), or one moving its way over 1.5 m/s in the next lane or the other way's, from 30 m behind it to
    /// beside it (pulling out, the driver looks over the shoulder first).</summary>
    bool NothingComingPast()
    {
        var me = transform.position; var f = Flat(transform.forward).normalized; var right = Vector3.Cross(Vector3.up, f);
        int kerb = OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic ? -1 : 1;
        foreach (var c in _cars)
        {
            if (c.t == transform) continue;
            var rel = Flat(c.pos - me); float along = Vector3.Dot(rel, f);
            if (along < -30f || along > VehicleLength / 2f + 2f) continue;
            // (one going round it that has stopped, held by it pulling out, does not count: in Eindhoven a car stood 90 s
            // half out beside a car at the kerb that waited for it to go by)
            if (c.tc != null && c.tc._passing == transform && c.tc.Speed > 0.5f) return false;
            float out1 = -kerb * Vector3.Dot(rel, right);
            if (out1 > 1.2f && out1 < 5.5f && Vector3.Dot(Flat(c.fwd).normalized, f) > 0.7f && c.tc != null && c.tc.Speed > 1.5f) return false;
        }
        return true;
    }

    /// <summary>Whether a delivery van may stop at <paramref name="at"/> along its route: a street with a limit of 50 km/h
    /// or less, straight 20 m either way, over 25 m from a junction, a signal, a zebra and a bus stop, with road on the far
    /// side of its lane for the traffic to go round (another lane, or the other way's), and no other van delivering within
    /// 60 m.</summary>
    bool DeliverySpot(float at)
    {
        var rp = _circuit.GetRoutePoint(at); var p = rp.position;
        float kmh = RoadSpeedLimits.At(p);
        if (kmh <= 0f || kmh > 50f || MapTraffic.JunctionNear(p, 25f) != false) return false;
        var d0 = Flat(_circuit.GetRoutePoint(at - 20f).direction).normalized; var d1 = Flat(_circuit.GetRoutePoint(at + 20f).direction).normalized;
        var dir = Flat(rp.direction).normalized;
        if (Vector3.Angle(d0, dir) > 8f || Vector3.Angle(dir, d1) > 8f) return false;
        foreach (var l in _activeLights) if (Flat2(l.pos - p) < 25f * 25f) return false;
        foreach (var z in _zebras) if (Flat2((z.near + z.far) / 2f - p) < 25f * 25f) return false;
        if (BusStops.Any) { _stopsNear.Clear(); BusStops.Near(p, 25f, _stopsNear); if (_stopsNear.Count > 0) return false; }
        foreach (var c in _cars) if (c.tc != null && c.tc.Delivers && c.tc._stopAt >= 0f && c.t != transform && Flat2(c.pos - p) < 60f * 60f) return false;
        bool lht = OsmMap.Current != null && OsmMap.Current.Info.LeftHandTraffic;
        for (float e = -10f; e <= 10f; e += 5f)
        {
            var q = _circuit.GetRoutePoint(at + e); var qd = Flat(q.direction).normalized;
            var away = Vector3.Cross(Vector3.up, qd) * (lht ? 1f : -1f);   // (away from the kerb)
            if (MapTraffic.SeenGroundAt(q.position) != MapTraffic.Ground.Road) return false;
            if (MapTraffic.SeenGroundAt(q.position + away * 3f) != MapTraffic.Ground.Road || MapTraffic.SeenGroundAt(q.position + away * 4.5f) != MapTraffic.Ground.Road) return false;
        }
        return true;
    }

    /// <summary>An ambulance or a police car of the map's traffic (MapTraffic: by its model), which may be sent on a call.</summary>
    public bool EmergencyVehicle;
    /// <summary>
    /// Driving to a call (MapTraffic.EmergencyCalls), blue lights and siren on (EmergencyBeacons): a third over the limit,
    /// up to 20 km/h over it, at most 25 km/h near a junction; not giving way by the junction's rules but slowing at a red
    /// light to walking pace and going on as soon as nothing comes; round the traffic ahead where the other way's lane is
    /// clear. The traffic gives way to it (LookForEmergency).
    /// </summary>
    public bool OnCall
    {
        get => _onCall;
        set
        {
            if (_onCall == value) return;
            _onCall = value;
            if (_onCall) OnCallNow.Add(this); else OnCallNow.Remove(this);
            if (!TryGetComponent<EmergencyBeacons>(out var eb) && value) eb = gameObject.AddComponent<EmergencyBeacons>();
            if (eb != null) eb.On = value;
            _redGo = false; _redSince = -1f;
        }
    }
    bool _onCall;
    /// <summary>The vehicles on a call now.</summary>
    public static readonly List<TrafficCar> OnCallNow = new List<TrafficCar>();
    /// <summary>-debugTraffic: vehicles that began giving way to one on a call, and its crossings on red.</summary>
    public static int EmergencyGiveWays, EmergencyRedCrossings, EmergencyPasses;
    int _yieldMode; float _nextEmergencyLook;
    void OnDisable() { if (_onCall) OnCallNow.Remove(this); }
    void OnEnable() { if (_onCall && !OnCallNow.Contains(this)) OnCallNow.Add(this); }

    float OnCallSpeed()
    {
        var p = transform.position;
        float kmh = RoadSpeedLimits.Any ? RoadSpeedLimits.At(p) : 0f;
        if (kmh <= 0f) kmh = Mathf.Max(30f, DesiredSpeed * 3.6f);
        float v = Mathf.Min(kmh * 1.33f, kmh + 20f) / 3.6f;
        // (at most 25 km/h at a junction, slowing for it at 2 m/s² from up to 60 m before it)
        if (_circuit != null && _tracker != null)
            for (float d = 0f; d <= 60f; d += 10f)
                if (MapTraffic.JunctionNear(_circuit.GetRoutePoint(_tracker.ProgressDistance + d).position, 12f) == true)
                { float vj = 25f / 3.6f; v = Mathf.Min(v, Mathf.Sqrt(vj * vj + 2f * 2f * d)); break; }
        return Mathf.Min(v, MaxSpeed);
    }

    /// <summary>
    /// Giving way to an emergency vehicle on a call (OnCall) within 80 m that comes towards it (this one ahead of it
    /// within 30° of its heading, 8 m either side of its line), every 0.25 s: going its way, to the verge and down to a
    /// crawl until it has gone by; across its way or towards it, stopping (at the verge where there is room). Riders on
    /// their paths are not in its way.
    /// </summary>
    void LookForEmergency()
    {
        if (_onCall || IsRider || OnCallNow.Count == 0) { _yieldMode = 0; return; }
        if (Time.time < _nextEmergencyLook) return;
        _nextEmergencyLook = Time.time + 0.25f;
        int mode = 0;
        var me = transform.position; var f = Flat(transform.forward).normalized;
        foreach (var e in OnCallNow)
        {
            if (e == null || e == this) continue;
            var ep = e.transform.position;
            var rel = Flat(me - ep); float d = rel.magnitude;
            if (d > 80f || d < 0.1f || Mathf.Abs(me.y - ep.y) > 4f) continue;
            var ef = Flat(e.transform.forward).normalized;
            if (Vector3.Dot(ef, rel / d) < 0.85f) continue;
            if (Mathf.Abs(Vector3.Dot(rel, Vector3.Cross(Vector3.up, ef))) > 8f) continue;
            mode = Mathf.Max(mode, Vector3.Dot(ef, f) > 0.7f ? 1 : 2);
        }
        if (mode > 0 && _yieldMode == 0) EmergencyGiveWays++;
        _yieldMode = mode;
    }

    /// <summary>-debugTraffic: stops of turning cars giving way to riders.</summary>
    public static int RiderYields;
    /// <summary>-debugTraffic: stops giving way to pedestrians at zebras.</summary>
    public static int ZebraYields, ZebraLooks, ZebraTooLate, ZebraWaits, ZebraNear;
    float _riderYieldAt = -10f, _riderWaitSince = -1f;

    /// <summary>
    /// The gap (s) a car giving way at a junction, or turning across oncoming traffic, needs before the other reaches the
    /// point <paramref name="along"/> m ahead where their paths cross: the time to get there (at its speed, or speeding up
    /// at 1.5 m/s² from a standstill or a crawl: at a crawl's own speed a car 6 m from it reckoned 12 s) and to clear the
    /// lane. After 20 s of waiting it takes a shorter gap, down to two thirds of it after a minute, as drivers waiting long
    /// do (critical gaps fall with the time waited: Polus et al., 2003); at a busy junction a car waited 70 s for a gap in a
    /// stream of cars and cyclists, and the queue behind it reached back over the next junction.
    /// </summary>
    float GapNeeded(float along, float clearLane)
    {
        float reach = Speed > 2f ? along / Speed : Mathf.Sqrt(2f * Mathf.Max(0f, along) / 1.5f);
        float waited = _stoppedSince > 0f ? Time.time - _stoppedSince : 0f;
        if (waited > 20f) ImpatientLooks++;
        return (reach + clearLane) * Mathf.Lerp(1f, 0.65f, (waited - 20f) / 40f);
    }
    /// <summary>-debugTraffic: looks for a gap by cars that had waited over 20 s.</summary>
    public static int ImpatientLooks;

    /// <summary>
    /// The gap (s) a turning car needs before a rider reaches the point <paramref name="along"/> m ahead where their
    /// paths cross: the time to get there (at its speed, or speeding up at 1.5 m/s² from a crawl) and to have its body
    /// past it (its length and a metre), at least 3 m/s by then. After 15 s of giving way to riders it goes on in front
    /// of one that is no nearer than the time to get there and a second (as drivers do in a stream of cyclists: the rider
    /// slows; a car waited 115 s for a stream of them).
    /// </summary>
    float RiderGap(float along)
    {
        float reach = Speed > 2f ? along / Speed : Mathf.Sqrt(2f * Mathf.Max(0f, along) / 1.5f);
        float clear = (VehicleLength + 1f) / Mathf.Max(Speed, 3f);
        bool impatient = _riderWaitSince >= 0f && Time.time - _riderYieldAt <= 2f && Time.time - _riderWaitSince > 15f;
        return impatient ? reach + 1f : reach + clear;
    }

    /// <summary>-debugTraffic: counts a car's giving way to riders once a stop (not again within 2 s of the last).</summary>
    void CountRiderYield()
    {
        if (Time.time - _riderYieldAt > 2f) { RiderYields++; _riderWaitSince = Time.time; }
        _riderYieldAt = Time.time;
    }

    /// <summary>
    /// The distance along this car's path to where a rider heading the same way, straight on, crosses it (its line within
    /// the halves of both and 0.5 m), when the rider is to go first there: moving, it reaches that point within 6 s and
    /// before this car has got past it (<see cref="RiderGap"/>); and this car can still stop before it.
    /// float.MaxValue otherwise.
    /// </summary>
    float RiderCrossing(CachedCar cc, float offset, float myHalfWidth)
    {
        float vr = cc.tc != null ? cc.tc.Speed : SpeedOf(cc.t);
        if (vr < 1.5f) return float.MaxValue;
        var rf = Flat(cc.fwd).normalized;
        float reach = myHalfWidth + 0.4f + 0.5f;
        for (int k = 0; k < _ahead.Count; k++)
        {
            var d = Flat(_ahead[k] - cc.pos);
            float s = Vector3.Dot(d, rf);
            if (s < -1f) continue;
            if (Mathf.Abs(Vector3.Cross(rf, d).y) > reach) continue;
            float along = (k + 1) * 2f + offset;
            // (its line under this car's front now: riding alongside it; where the path crosses it further on, if it does)
            if (along - VehicleLength / 2f < 0.5f) continue;
            // committed: it could not stop before that point braking at 4 m/s²
            if (Speed > 0.5f && along - VehicleLength / 2f < 1f + Speed * Speed / 8f) return float.MaxValue;
            float theirs = Mathf.Max(0f, s) / vr;
            if (theirs > 6f) return float.MaxValue;
            if (theirs >= RiderGap(along)) return float.MaxValue;
            CountRiderYield();
            return along;
        }
        return float.MaxValue;
    }

    /// <summary>A rider's stop for a car beside it, heading its way, that turns off across its path outside a built-up area
    /// (the Dutch rule there: the cyclist on the path beside the road gives way): where the car's route crosses the rider's
    /// path, less 2 m, while the car would be there before the rider or within 3 s after it, and the rider can still stop;
    /// else float.MaxValue.</summary>
    float TurnsAcross(TrafficCar car, float offset)
    {
        car.UpdatePriority();
        if (!car._prioOutside || car._circuit == null || car._tracker == null || _ahead.Count < 2) return float.MaxValue;
        float from = car._tracker.ProgressDistance, vCar = Mathf.Max(car.Speed, 1f);
        for (float d = 0f; d <= 24f; d += 1.5f)
        {
            var rp = car._circuit.GetRoutePoint(from + d);
            var dir = Flat(rp.direction); if (dir.sqrMagnitude < 1e-6f) continue;
            dir.Normalize();
            for (int k = 0; k < _ahead.Count; k++)
            {
                if (Flat2(_ahead[k] - rp.position) > 1.4f * 1.4f) continue;
                var mine = Flat(k > 0 ? _ahead[k] - _ahead[k - 1] : _ahead[1] - _ahead[0]).normalized;
                if (Mathf.Abs(Vector3.Dot(mine, dir)) > 0.7f) continue;   // (running alongside it, not across)
                float along = (k + 1) * 2f + offset;
                if (Speed > 0.5f && along < 1f + Speed * Speed / 8f) return float.MaxValue;   // (committed)
                if (d / vCar > along / Mathf.Max(Speed, 1f) + 3f) return float.MaxValue;     // (well after the rider)
                return Mathf.Max(0f, along - 2f);
            }
        }
        return float.MaxValue;
    }

    readonly Dictionary<Transform, (Vector3 pos, float time, float speed)> _speedCache = new Dictionary<Transform, (Vector3, float, float)>();

    // speed of a car without TrafficCar (player car, AV, SUMO car), from its position change
    float SpeedOf(Transform c)
    {
        if (c.TryGetComponent<Rigidbody>(out var rb) && !rb.isKinematic)
            return Mathf.Max(0f, Vector3.Dot(rb.linearVelocity, c.forward));
        float now = Time.time;
        if (_speedCache.TryGetValue(c, out var prev) && now - prev.time > 0.05f)
        {
            float s = Mathf.Max(0f, Vector3.Dot(c.position - prev.pos, c.forward) / (now - prev.time));
            _speedCache[c] = (c.position, now, s);
            return s;
        }
        if (!_speedCache.ContainsKey(c)) _speedCache[c] = (c.position, now, 0f);
        return _speedCache[c].speed;
    }

    // A signal head for this car faces against the driving direction (its axis along the road).
    bool FacesTraffic(Transform light) => Vector3.Dot(LightFacing(light), transform.forward) < -0.7f;

    /// <summary>Which way the own path turns just after <paramref name="dist"/> (more than 35° within 30 m).</summary>
    CarTrafficLight.TurnArrow TurnAfter(float dist)
    {
        var a = Flat(_circuit.GetRoutePoint(dist).direction); var b = Flat(_circuit.GetRoutePoint(dist + 30f).direction);
        float angle = Vector3.SignedAngle(a, b, Vector3.up);   // positive: to the right
        return angle < -35f ? CarTrafficLight.TurnArrow.Left : angle > 35f ? CarTrafficLight.TurnArrow.Right : CarTrafficLight.TurnArrow.None;
    }

    /// <summary>Whether the approach of a main head also has a turn-arrow head for this turn.</summary>
    static bool HasArrow(CarTrafficLight main, CarTrafficLight.TurnArrow turn)
    {
        foreach (var l in _lights)
            if (l != null && l.Arrow == turn && (l.transform.position - main.transform.position).sqrMagnitude < 8f * 8f && Vector3.Dot(LightFacing(l.transform), LightFacing(main.transform)) > 0.9f) return true;
        return false;
    }

    /// <summary>Whether nothing comes across a rider's way: no vehicle within 15 m of it (but those going its way), none
    /// coming towards it from within 8 s.</summary>
    bool CrossClear()
    {
        var me = transform.position; var f = Flat(transform.forward).normalized;
        foreach (var c in _cars)
        {
            if (c.t == transform || Mathf.Abs(c.pos.y - me.y) > 3.5f) continue;
            if (Vector3.Dot(Flat(c.fwd).normalized, f) > 0.8f) continue;   // (going its way)
            var rel = Flat(c.pos - me); float d = rel.magnitude;
            if (d > 80f) continue;
            float vc = c.tc != null ? c.tc.Speed : SpeedOf(c.t);
            if (_onCall) { if (d < 6f || (vc > 1f && Vector3.Dot(Flat(c.fwd).normalized, -rel / d) > 0.3f && d / vc < 3f)) return false; continue; }
            if (d < 15f) return false;
            if (vc > 1f && Vector3.Dot(Flat(c.fwd).normalized, -rel / d) > 0.3f && d / vc < 8f) return false;
        }
        return true;
    }

    /// <summary>Direction the lights of a signal head shine to (towards the traffic it controls).</summary>
    public static Vector3 LightFacing(Transform light) => light.right; // the signal heads in this project shine along their local x axis

    /// <summary>How high a light's lenses hang (its middle one, else any; its own place without them).</summary>
    public static float LensHeight(CarTrafficLight light)
    {
        var l = light.Lenses; var lens = l[1] != null ? l[1] : l[0] != null ? l[0] : l[2];
        return lens != null ? lens.transform.position.y : light.transform.position.y + 3f;
    }

    /// <summary>Whether a light hangs over the road at this height, 1 to 8.5 m up: not on a bridge over it, nor on the road
    /// under the bridge it is on (cars stopped for those too: they looked only from above).</summary>
    public static bool LightOverRoad(float lens, float road) => lens - road > 1f && lens - road < 8.5f;

    static float Flat2(Vector3 v) => v.x * v.x + v.z * v.z;

    /// <summary>-debugTraffic: what the vehicle named holding another back keeps clear of, and where its front is.</summary>
    static string HolderKeep(string holder)
    {
        foreach (var c in _cars)
            if (c.tc != null && c.tc.name == holder)
            {
                var fr = c.pos + Flat(c.fwd).normalized * c.tc.VehicleLength / 2f;
                return $" (its front at ({fr.x:F1},{fr.z:F1}), heading {Mathf.Atan2(c.fwd.x, c.fwd.z) * Mathf.Rad2Deg:F0}, kept {c.tc._keepBack:F1} m back{(c.tc._keepOf != null ? $" of {c.tc._keepOf}" : "")})";
            }
        return "";
    }

    /// <summary>How much further back than <paramref name="gap"/> (from its front, along its path) this car has to stop so
    /// that, standing, its body is clear of other car lanes and cycle routes that cross its path (MapTraffic.CrossingLaneNear); 0 when
    /// the stop is clear, or when no clear place lies between the car and it (it is in that lane already).</summary>
    float _keepBack, _keepFor = float.NaN, _nextKeep;
    string _keepOf;   // (the lane it keeps clear of, for the debug log)
    /// <summary>-debugTraffic: stops moved back clear of a crossing lane (counted every quarter second while they last).</summary>
    static int KeptClear;
    float KeepLanesClear(float start, float offset, float gap)
    {
        var mt = MapTraffic.Current;
        if (mt == null || gap <= 0.5f) return 0f;
        // (every quarter second, or when the place to stop at has moved by more than a metre)
        float stopAt = start - offset + gap;
        if (Time.time < _nextKeep && Mathf.Abs(stopAt - _keepFor) < 1f) return Mathf.Min(_keepBack, gap - 0.1f);
        _nextKeep = Time.time + 0.25f; _keepFor = stopAt;
        _keepBack = KeepLanesClearNow(start, offset, gap);
        if (_keepBack > 0f) KeptClear++;
        return _keepBack;
    }

    float KeepLanesClearNow(float start, float offset, float gap)
    {
        var mt = MapTraffic.Current;
        // everywhere its body can stand when it stops there: its front from 2 m short of the obstacle (IDM's gap) up to
        // the obstacle itself (in a queue the cars creep closer), its back a car's length behind that; then back in 1 m
        // steps (along its path from its middle, start - offset; gap from its front), down to where it can still stop
        // gently: a car crawling up to a crossing stops where it is. Central Eindhoven: checking only the place 2 m short,
        // half a car's length too far ahead, and no nearer than 2 m, a car crept on with its back across a cycle crossing.
        float half = VehicleWidth / 2f, front = VehicleLength / 2f + gap;
        float last = gap - Mathf.Clamp(Speed * Speed / 4f, 0.5f, 2f);
        if (!(last >= 0f)) return 0f;
        // (also a car lane and a cycle route that cross at 25-45°, each kept clear of the other, not two car lanes or two
        // cycle routes, which merge at such angles: at the focus in Eindhoven a car route crossed a cycle path at 33°, and
        // the riders queued at their light stood across it, the cars waiting behind them for over a minute; with only the
        // riders keeping clear, the cars stood across the path and the riders waited for them)
        float carSame = IsRider ? 0.9f : 0.7f, cycleSame = IsRider ? 0.7f : 0.9f;
        // (and a metre ahead of its front: a lane's middle just beyond its bumper leaves no room for those in it; in
        // Eindhoven a car queued with its nose half a metre from a cycle route's line, a cyclist held by its check stood
        // for it 64 s, and a car behind the cyclist 80 s)
        for (float back = 0f; ; back = Mathf.Min(back + 1f, last))
        {
            bool clear = true;
            for (float b = front - back + 1f; b >= front - back - 2f - VehicleLength - 0.01f && clear; b -= 0.5f)
            {
                var rp = _circuit.GetRoutePoint(start - offset + b);
                if (mt.CrossingLaneNear(rp.position, rp.direction, half, _circuit, out var lane, carSame, cycleSame)) { clear = false; if (back == 0f) _keepOf = lane.name; }
            }
            if (clear) return back;
            if (back >= last) break;
        }
        // no clear place: in that lane already (from its back up to its middle), it drives on, out of it; with the lane only
        // ahead of its middle (its nose in it, or just ahead) it stays as far back as it can, where it is: a car stopped for
        // a cyclist with its nose at a cycle crossing, a queue beyond it, crept on onto the crossing and stood across it,
        // and the next cyclist rode into it (central Eindhoven)
        for (float b = 0f; b >= -VehicleLength / 2f; b -= 0.5f)
        {
            var rp = _circuit.GetRoutePoint(start - offset + b);
            if (mt.CrossingLaneNear(rp.position, rp.direction, half, _circuit, out _, carSame, cycleSame)) return 0f;
        }
        return last;
    }

    /// <summary>Distance on the ground from p to the body of a vehicle (a rectangle of its length and width; 4.5 by 1.8 m
    /// for one without TrafficCar, a participant's car), 0 inside it.</summary>
    static float BodyDist(Vector3 p, CachedCar c)
    {
        float hl = (c.tc != null ? c.tc.VehicleLength : 4.5f) / 2f, hw = HalfWidth(c.t);
        return BodyDist(p, c.pos, c.fwd, hl, hw);
    }

    /// <summary>Whether the bodies of two vehicles (rectangles of their lengths and widths, each shrunk by
    /// <paramref name="inset"/> all round) overlap on the ground (separating axis test).</summary>
    static bool BodiesOverlap(CachedCar a, CachedCar b, float inset)
    {
        static void Box(CachedCar c, out Vector2 centre, out Vector2 f, out float hl, out float hw)
        {
            centre = new Vector2(c.pos.x, c.pos.z);
            f = new Vector2(c.fwd.x, c.fwd.z); if (f.sqrMagnitude < 1e-6f) f = Vector2.up; f.Normalize();
            hl = (c.tc != null ? c.tc.VehicleLength : 4.5f) / 2f; hw = HalfWidth(c.t);
        }
        Box(a, out var ca, out var fa, out var la, out var wa); Box(b, out var cb, out var fb, out var lb, out var wb);
        la -= inset; wa -= inset; lb -= inset; wb -= inset;
        var ra = new Vector2(fa.y, -fa.x); var rb = new Vector2(fb.y, -fb.x);
        var d = cb - ca;
        foreach (var axis in new[] { fa, ra, fb, rb })
        {
            float pa = la * Mathf.Abs(Vector2.Dot(fa, axis)) + wa * Mathf.Abs(Vector2.Dot(ra, axis));
            float pb = lb * Mathf.Abs(Vector2.Dot(fb, axis)) + wb * Mathf.Abs(Vector2.Dot(rb, axis));
            if (Mathf.Abs(Vector2.Dot(d, axis)) > pa + pb) return false;
        }
        return true;
    }

    /// <summary>Distance on the ground from p to a rectangle (centre, forward, half length, half width), 0 inside it.</summary>
    public static float BodyDist(Vector3 p, Vector3 centre, Vector3 forward, float halfLength, float halfWidth)
    {
        var f = new Vector3(forward.x, 0f, forward.z);
        if (f.sqrMagnitude < 1e-6f) f = Vector3.forward;
        f.Normalize();
        var r = new Vector3(f.z, 0f, -f.x);
        var d = new Vector3(p.x - centre.x, 0f, p.z - centre.z);
        float a = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(d, f)) - halfLength), b = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(d, r)) - halfWidth);
        return Mathf.Sqrt(a * a + b * b);
    }

    /// <summary>Whether the segments a-b and c-d meet on the ground (u: where along a-b, 0 at a, 1 at b; hit: the point).</summary>
    static bool SegmentsMeet(Vector3 a, Vector3 b, Vector3 c, Vector3 d, out float u, out Vector3 hit)
    {
        float rx = b.x - a.x, rz = b.z - a.z, sx = d.x - c.x, sz = d.z - c.z;
        float den = rx * sz - rz * sx;
        u = 0f; hit = a;
        if (Mathf.Abs(den) < 1e-6f) return false;
        float qx = c.x - a.x, qz = c.z - a.z;
        u = (qx * sz - qz * sx) / den;
        float t = (qx * rz - qz * rx) / den;
        if (u < 0f || u > 1f || t < 0f || t > 1f) return false;
        hit = a + (b - a) * u;
        return true;
    }

    /// <summary>Squared distance on the ground from q to the segment a-b (t: where along it, 0 at a, 1 at b).</summary>
    static float SegmentDist2(Vector3 q, Vector3 a, Vector3 b, out float t)
    {
        float abx = b.x - a.x, abz = b.z - a.z, l2 = abx * abx + abz * abz;
        t = l2 > 1e-6f ? Mathf.Clamp01(((q.x - a.x) * abx + (q.z - a.z) * abz) / l2) : 1f;
        float dx = q.x - (a.x + abx * t), dz = q.z - (a.z + abz * t);
        return dx * dx + dz * dz;
    }
}
