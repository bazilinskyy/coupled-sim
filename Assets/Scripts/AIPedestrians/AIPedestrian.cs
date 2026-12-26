using System.Collections.Generic;
using CoupledSim.Pedestrians;
using UnityEngine;
using UnityStandardAssets.Utility;
using SysVector2 = System.Numerics.Vector2;

public class AIPedestrian : MonoBehaviour
{
    public enum BehaviourMode
    {
        /// <summary>Original behaviour: follow the waypoints at the authored speed, ignore traffic and people.</summary>
        WaypointsOnly,
        /// <summary>Individual walking speed, social-force avoidance, gap acceptance at <see cref="PedestrianCrossing"/>s.</summary>
        BehaviourModels,
    }

    WaypointProgressTracker _tracker;
    public float moveSpeed = 1.6f;
    public float animationBlendFactor = 1f;
    float currentBlendFactor = 1f;
    static int _animLogs;
    public float HeightDampingFactor = 0.05f;
    public float SpeedDampingFactor = 0.05f;
    public Animator animator;

    [Header("Behaviour")]
    [Tooltip("WaypointsOnly keeps old experiments exactly as they were.")]
    public BehaviourMode Behaviour = BehaviourMode.WaypointsOnly;
    public AgeGroup AgeGroup = AgeGroup.Adult;
    [Tooltip("Seed for this pedestrian's individual parameters; -1 derives it from the object name, so trials repeat.")]
    public int Seed = -1;
    [Tooltip("Use the sampled walking speed instead of moveSpeed (PedestrianWaypoint speed changes still apply as factors).")]
    public bool SampleWalkingSpeed = true;
    public PedestrianProfile Profile = PedestrianProfile.Default;
    /// <summary>The least free walking speed (m/s) a sampled profile keeps (0: as drawn). The map's own crowd (MapTraffic)
    /// sets it: drawn down to 0.6 m/s, an adult walker paced over a zebra next to the participants at 0.65 m/s, back and forth,
    /// and read as someone loitering there.</summary>
    [System.NonSerialized] public float MinWalkingSpeed;
    public SocialForceParameters SocialForce = SocialForceParameters.Default;

    [Header("Animation")]
    [Tooltip("Blend and playback speed follow the actual walking speed, so the feet do not slide.")]
    public bool MatchAnimationToSpeed = true;
    [Tooltip("Head and eyes follow approaching traffic at the kerb and while crossing (needs IK Pass on the animator layer).")]
    public bool LookAtTraffic = true;
    [Tooltip("Place the feet on kerbs and uneven ground (needs IK Pass on the animator layer).")]
    public bool FootIK = true;
    [Tooltip("Walking speed (m/s) of the walk animation at full blend; 0 = measure it from the clip.")]
    public float WalkClipSpeed = 0f;

    // the walk controllers' range (Resources/Pedestrians/Walk_*: a blend tree on WalkSpeed from a slow to a fast walk,
    // each clip at its own speed), read from their parameters; 0 = another controller, driven by the Speed blend
    float _slowWalk, _fastWalk, _cadence = 1f;
    bool _walkChecked;

    /// <summary>Starts the walk at a phase of its own and gives it a cadence of its own (a few percent either way), so
    /// people placed at the same moment do not step in time with each other.</summary>
    public void VaryGait(System.Random rng)
    {
        _cadence = 0.94f + 0.12f * (float)rng.NextDouble();
        if (animator != null && animator.runtimeAnimatorController != null) animator.Play(0, 0, (float)rng.NextDouble());
    }

    void CheckWalkController()
    {
        _walkChecked = true;
        _slowWalk = _fastWalk = 0f;
        if (animator == null || animator.runtimeAnimatorController == null) return;
        foreach (var p in animator.parameters)
        {
            if (p.name == "SlowWalk") _slowWalk = p.defaultFloat;
            else if (p.name == "FastWalk") _fastWalk = p.defaultFloat;
        }
        if (_fastWalk <= _slowWalk) _slowWalk = _fastWalk = 0f;
    }

    [Header("State (read only)")]
    public CrossingPhase Phase;
    public string DecisionReason;

    static readonly List<AIPedestrian> _active = new List<AIPedestrian>();
    static readonly List<SocialAgent> _agents = new List<SocialAgent>();
    static readonly List<ApproachingVehicle> _vehicles = new List<ApproachingVehicle>();
    static readonly List<Vector3> _vehiclePositions = new List<Vector3>();

    GapAcceptanceModel _crossingModel;
    PedestrianCrossing _crossing;
    /// <summary>Crossing a road now (at a crossing, by its behaviour model).</summary>
    public bool IsCrossing => _crossing != null;
    /// <summary>The crossing it is at (waiting at its kerb or on its way over), or null.</summary>
    public PedestrianCrossing Crossing => _crossing;
    /// <summary>When it reached the kerb of <see cref="Crossing"/> (game time).</summary>
    public float AtCrossingSince { get; private set; }
    /// <summary>Roads crossed by AI pedestrians so far (-debugTraffic).</summary>
    public static int CrossingsDone;
    /// <summary>The enabled AI pedestrians (the map's traffic reads those at crossings from it).</summary>
    public static IReadOnlyList<AIPedestrian> Active => _active;
    /// <summary>Since when it has stood (game time), or -1 while it walks (-debugTraffic).</summary>
    public float StandsSince { get; private set; } = -1f;
    float _redWait;
    Vector3 _crossFrom, _crossTo, _waitAt;
    /// <summary>-debugTraffic: pedestrians who waited a step back from where they reached the kerb, clear of a car lane.</summary>
    public static int KerbStepsBack;
    SysVector2 _velocity;
    float _speedFactor = 1f; // from PedestrianWaypoint relative to the authored speed
    float _authoredSpeed;

    Vector3 _lookTarget;
    float _lookWeight;
    float _scanTimer;
    int _scanSide = 1;

    public void Init(WaypointCircuit circuit)
    {
        enabled = true;
        _tracker = GetComponent<WaypointProgressTracker>();
        _tracker.enabled = true;
        _tracker.Init(circuit);
        foreach (var waypoint in circuit.Waypoints)
        {
            var speedSettings = waypoint.GetComponent<PedestrianWaypoint>();
            if (speedSettings != null)
            {
                speedSettings.target = this;
            }
        }
        currentBlendFactor = animationBlendFactor;
        _authoredSpeed = Mathf.Max(0.01f, moveSpeed);

        if (Behaviour == BehaviourMode.BehaviourModels)
        {
            int seed = Seed >= 0 ? Seed : StableHash(name);
            var rng = new System.Random(seed);
            Profile = PedestrianProfile.Sample(rng, AgeGroup);
            if (MinWalkingSpeed > 0f && Profile.WalkingSpeed < MinWalkingSpeed) Profile.WalkingSpeed = MinWalkingSpeed;
            Profile.SampleSignalCompliance(new System.Random(seed ^ 0x5eed51));
            _crossingModel = new GapAcceptanceModel(Profile, rng);
            if (SampleWalkingSpeed)
            {
                moveSpeed = Profile.WalkingSpeed;
            }
            _velocity = ToSys(transform.forward) * moveSpeed;
            if (WalkClipSpeed <= 0f) WalkClipSpeed = MeasureWalkClipSpeed();
        }
    }

    /// <summary>Walking with others side by side (a map walker in a pair or a three, MapTraffic): the one it keeps level
    /// with, and its place across the way (m to the right of the walk's line, to the left negative).</summary>
    public AIPedestrian WalksWith;
    public float Side;

    /// <summary>Moves a map walker to another walk, out of the participants' sight (MapTraffic.WalkOn), walking on from
    /// <paramref name="progress"/> along it at <paramref name="at"/>.</summary>
    public void WalkOn(WaypointCircuit circuit, float progress, Vector3 at)
    {
        _crossing = null;
        var dir = circuit.GetRoutePoint(progress + 2f).position - at; dir.y = 0f;
        if (dir.sqrMagnitude < 1e-4f) dir = transform.forward;
        transform.SetPositionAndRotation(at, Quaternion.LookRotation(dir.normalized, Vector3.up));
        _tracker.Init(circuit);
        _tracker.SetProgress(progress);
        _velocity = ToSys(transform.forward) * moveSpeed;
    }

    // Speed of the walk clip: humanoid clips store their root speed normalised by the avatar's scale.
    float MeasureWalkClipSpeed()
    {
        float speed = 0f;
        if (animator != null && animator.runtimeAnimatorController != null)
        {
            foreach (var clip in animator.runtimeAnimatorController.animationClips)
            {
                if (clip.name.ToLower().Contains("walk"))
                {
                    float s = clip.averageSpeed.magnitude * (animator.isHuman ? animator.humanScale : 1f);
                    speed = Mathf.Max(speed, s);
                }
            }
        }
        return speed > 0.3f ? speed : 1.4f; // in-place clips: typical walking speed
    }

    static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }

    static int StableHash(string s)
    {
        unchecked
        {
            int h = 23;
            foreach (char c in s) h = h * 31 + c;
            return h & 0x7fffffff;
        }
    }

    void OnEnable() => _active.Add(this);
    void OnDisable() => _active.Remove(this);

    // Smoothing rate dictates the proportion of source remaining after one second
    public static float Damp(float source, float target, float smoothing, float dt)
    {
        return Mathf.Lerp(source, target, 1 - Mathf.Pow(smoothing, dt));
    }

    private void Update()
    {
        if (_tracker == null || _tracker.target == null) return;
        if (Behaviour == BehaviourMode.WaypointsOnly)
        {
            UpdateWaypointsOnly();
        }
        else
        {
            UpdateBehaviourModels(Time.deltaTime);
        }
    }

    void UpdateWaypointsOnly()
    {
        currentBlendFactor = Damp(currentBlendFactor, animationBlendFactor, SpeedDampingFactor, Time.deltaTime);
        animator.SetFloat("Speed", currentBlendFactor);
        var steer = Quaternion.LookRotation(_tracker.target.position - transform.position, Vector3.up).eulerAngles;
        var rot = transform.eulerAngles;
        rot.y = steer.y;
        transform.eulerAngles = rot;
        var pos = transform.position;
        pos += transform.forward * moveSpeed * Time.deltaTime;
        SnapToGround(ref pos);
        transform.position = pos;
        IgnoreMapVehiclesNear(pos);
    }

    void UpdateBehaviourModels(float dt)
    {
        if (dt <= 0) return;
        Vector3 desiredDir;
        float desiredSpeed = moveSpeed * _speedFactor;

        if (_crossing != null)
        {
            _crossing.GetApproachingVehicles(_crossFrom, _crossTo, _vehicles, _vehiclePositions);
            var phaseBefore = _crossingModel.Phase;
            // a signalised crossing: wait for green (opportunists: until their patience with the red runs out)
            bool held = false;
            var sig = _crossing.Signal;
            if (sig != null && phaseBefore != CrossingPhase.Crossing)
            {
                bool green = sig.State == LightState.GREEN, blink = sig.State == LightState.BLINK_GREEN;
                if (green) _redWait = 0f; else _redWait += dt;
                held = !Profile.MayStartAtSignal(green, blink, _redWait);
            }
            bool walk = !held && _crossingModel.Update(dt, _vehicles);
            if (walk && phaseBefore != CrossingPhase.Crossing)
            {
                PedestrianDecisionLog.Write(this, "start crossing", _crossingModel, _vehicles);
            }
            if (_crossingModel.Phase == CrossingPhase.Crossing)
            {
                desiredDir = _crossTo - transform.position;
                desiredSpeed = Profile.CrossingSpeed * _speedFactor * _crossingModel.CrossingSpeedFactor(_vehicles);
                var flat = desiredDir; flat.y = 0;
                // (or over the road and held there by something between them and the far kerb's point)
                bool over = flat.magnitude < _crossing.ArrivalRadius;
                if (!over && StandsSince >= 0f && Time.time - StandsSince > 2f
                    && OverTheRoad(transform.position, _crossFrom, _crossTo, OsmMap.Current != null && MapTraffic.OnCarriageway(transform.position)))
                {
                    over = true; CrossingsCutShort++;
                    if (TrafficCar.DebugTraffic) Debug.Log($"TrafficDebug: {name} is over the road at {_crossing.name}, held {flat.magnitude:F1} m short of its far kerb at ({transform.position.x:F1},{transform.position.z:F1}) by {NearestThing()}: walks on");
                }
                if (over)
                {
                    _crossingModel.FinishCrossing();
                    PedestrianDecisionLog.Write(this, "crossed", _crossingModel, _vehicles);
                    _crossing = null;
                    CrossingsDone++;
                }
            }
            else
            {
                // wait at the kerb, facing the road (stepping back to the place to wait first)
                var toWait = _waitAt - transform.position; toWait.y = 0f;
                if (toWait.sqrMagnitude > 0.15f * 0.15f) { desiredDir = toWait; desiredSpeed = Mathf.Min(desiredSpeed, 0.8f); }
                else { desiredDir = _crossTo - transform.position; desiredSpeed = 0f; }
            }
            if (_crossingModel != null)
            {
                Phase = _crossingModel.Phase;
                DecisionReason = held ? "waiting for green" : _crossingModel.Reason;
            }
        }
        else
        {
            var aim = _tracker.target.position;
            // (walking with others: at its place beside the line, keeping level with the other, a little faster or slower)
            if (Side != 0f)
            {
                var along = aim - transform.position; along.y = 0f;
                if (along.sqrMagnitude > 1e-4f) aim += Vector3.Cross(Vector3.up, along.normalized) * Side;
            }
            desiredDir = aim - transform.position;
            if (WalksWith != null && WalksWith.isActiveAndEnabled && !WalksWith.IsCrossing)
            {
                float ahead = Vector3.Dot(WalksWith.transform.position - transform.position, Flat(desiredDir));
                if (Mathf.Abs(ahead) < 6f) desiredSpeed *= Mathf.Clamp(1f + 0.5f * ahead, 0.6f, 1.4f);
            }
            Phase = CrossingPhase.Approaching;
        }
        desiredDir.y = 0;
        GoRound(ref desiredDir, desiredSpeed);

        // social force: other AI pedestrians and player-controlled pedestrians
        _agents.Clear();
        int self = -1;
        foreach (var p in _active)
        {
            if (p == this) self = _agents.Count;
            _agents.Add(new SocialAgent { Position = ToSys(p.transform.position), Velocity = p._velocity, Radius = p.Profile.Radius });
        }
        var system = NetworkingManager.Instance != null ? NetworkingManager.Instance.PlayerSystem : null;
        if (system != null)
        {
            foreach (var ped in system.Pedestrians)
            {
                if (ped == null) continue;
                // with the participant's own velocity (from where they were a moment ago), so a walker coming towards a
                // participant who walks steps aside in time (taken as standing, one walked into the participant on Pearl
                // Street in Boulder and then along overlapping them)
                _agents.Add(new SocialAgent { Position = ToSys(ped.transform.position), Velocity = ToSys(PlayerVelocity(ped.transform)), Radius = 0.3f });
            }
        }
        // and the vehicles near (within 8 m, off a crossing): each as circles along its body, so a pedestrian steps round a
        // car standing across the pavement (a driveway) rather than walking into it
        if (_crossing == null && VehicleTracker.Instance != null)
        {
            var here = transform.position;
            foreach (var v in VehicleTracker.Instance.Vehicles)
            {
                if (v.Avatar == null || (v.Position - here).sqrMagnitude > 8f * 8f || Mathf.Abs(v.Position.y - here.y) > 2.5f) continue;
                float len = 4.5f, wid = 1.8f;
                if (v.Avatar.TryGetComponent<TrafficCar>(out var tc)) { len = tc.IsRider ? 1.8f : tc.VehicleLength; wid = tc.IsRider ? 0.6f : tc.VehicleWidth; }
                var f = v.Forward; f.y = 0f; if (f.sqrMagnitude < 1e-4f) continue; f.Normalize();
                int k = Mathf.Max(1, Mathf.CeilToInt(len / Mathf.Max(wid, 0.5f)));
                for (int j = 0; j < k; j++)
                {
                    var c = v.Position + f * ((j + 0.5f) / k - 0.5f) * Mathf.Max(0f, len - wid);
                    _agents.Add(new SocialAgent { Position = ToSys(c), Velocity = ToSys(v.Velocity), Radius = wid / 2f + 0.1f });
                }
            }
        }
        var me = new SocialAgent { Position = ToSys(transform.position), Velocity = _velocity, Radius = Profile.Radius };
        if (Time.time >= _nextWalls) { _nextWalls = Time.time + 0.4f; ScanWalls(transform.position); }
        var acc = SocialForceModel.Acceleration(me, self, ToSys(desiredDir), desiredSpeed, _agents, _walls, SocialForce);
        _velocity = SocialForceModel.Integrate(_velocity, acc, Mathf.Max(desiredSpeed, 0.1f), dt, SocialForce);
        if (desiredSpeed <= 0.01f && _velocity.Length() < 0.05f) _velocity = SysVector2.Zero;

        var pos = transform.position;
        pos.x += _velocity.X * dt;
        pos.z += _velocity.Y * dt;
        // (and not into a wall: when the step would put the body into one it was clear of, it stays and slows)
        if (_walls.Count > 0 && InWall(pos) && !InWall(transform.position)) { pos.x = transform.position.x; pos.z = transform.position.z; _velocity *= 0.5f; }
        // (and, on a city map, not off the pavement onto the carriageway unless crossing: a step that would put its leading
        // side over the road turns along the kerb, or it stays; people making way for each other on a narrow London
        // pavement walked along the street half on the road)
        if (_crossing == null && OsmMap.Current != null && _velocity.LengthSquared() > 1e-4f) KeepOffCarriageway(ref pos, dt);
        SnapToGround(ref pos);
        transform.position = pos;
        IgnoreMapVehiclesNear(pos);

        // face the walking direction, or the road while waiting
        var look = _velocity.Length() > 0.2f ? new Vector3(_velocity.X, 0, _velocity.Y) : desiredDir;
        if (look.sqrMagnitude > 1e-4f)
        {
            var target = Quaternion.LookRotation(look, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, target, 1f - Mathf.Exp(-dt * 6f));
        }

        float speed = _velocity.Length();
        if (speed > 0.2f) StandsSince = -1f; else if (StandsSince < 0f) StandsSince = Time.time;
        float reference = MatchAnimationToSpeed ? WalkClipSpeed : Mathf.Max(0.1f, moveSpeed);
        if (!_walkChecked) CheckWalkController();
        if (_fastWalk > 0f)
        {
            // the walk controller: the blend follows the speed (for this person's size: the clips' speeds are for a
            // human scale of 1, a child's steps are shorter), held within the clips' range; outside it the clips play
            // slower or faster, never blended with the idle while walking (that gave half steps and hanging arms)
            float scale = animator.isHuman ? Mathf.Max(0.3f, animator.humanScale) : 1f;
            float v = speed / scale / _cadence;
            float w = speed < 0.2f ? 0f : Mathf.Clamp(v, _slowWalk, _fastWalk);
            currentBlendFactor = Damp(currentBlendFactor, w, 0.02f, dt);
            animator.SetFloat("WalkSpeed", currentBlendFactor);
            animator.speed = _cadence * (speed < 0.2f ? 1f : v < _slowWalk ? Mathf.Max(0.5f, v / _slowWalk) : v > _fastWalk ? Mathf.Min(1.8f, v / _fastWalk) : 1f);
        }
        else
        {
        float blend = animationBlendFactor * Mathf.Clamp01(speed / reference);
        currentBlendFactor = Damp(currentBlendFactor, blend, SpeedDampingFactor, dt);
        animator.SetFloat("Speed", currentBlendFactor);
        // faster than the clip: play it faster instead of sliding
        animator.speed = MatchAnimationToSpeed && speed > reference ? Mathf.Min(2f, speed / reference) : 1f;
        }
        if (speed > 0.6f && _animLogs < 12 && Time.time > 5f && System.Array.IndexOf(CommandLine.Args, "-debugAnimation") >= 0)
        {
            _animLogs++;
            var st = animator.GetCurrentAnimatorClipInfo(0);
            Debug.Log($"AnimDebug: {name} speed {speed:F2} reference {reference:F2} (walk clip {WalkClipSpeed:F2}, human scale {(animator.isHuman ? animator.humanScale : -1f):F2}) blend {currentBlendFactor:F2} enabled {animator.enabled} culling {animator.cullingMode} visible {GetComponentInChildren<SkinnedMeshRenderer>()?.isVisible} clips {string.Join(",", System.Linq.Enumerable.Select(st, c => c.clip.name + ":" + c.weight.ToString("F2")))}");
        }

        UpdateLookTarget(dt, desiredDir);
    }

    // Where the pedestrian looks: the most urgent approaching car at the kerb (or scanning both
    // ways), a close non-yielding car while crossing, otherwise ahead.
    float _glanceTimer = 2f, _glanceUntil; Vector3 _glanceAt; System.Random _glanceRng;

    void UpdateLookTarget(float dt, Vector3 desiredDir)
    {
        // (from its own eyes: a child's are lower)
        var head = transform.position + Vector3.up * (1.6f * (animator != null && animator.isHuman ? Mathf.Clamp(animator.humanScale, 0.6f, 1.2f) : 1f));
        var flatDir = desiredDir; flatDir.y = 0f;
        Vector3 target = head + (flatDir.sqrMagnitude > 1e-4f ? flatDir.normalized : Flat(transform.forward)) * 10f;
        float weight = 0.3f;
        var phase = _crossingModel != null ? _crossingModel.Phase : CrossingPhase.Approaching;
        if (_crossing != null && (phase == CrossingPhase.Waiting || phase == CrossingPhase.Starting || phase == CrossingPhase.Crossing))
        {
            int best = -1;
            float bestTta = phase == CrossingPhase.Crossing ? 4f : 30f;
            for (int i = 0; i < _vehicles.Count && i < _vehiclePositions.Count; i++)
            {
                var a = _crossingModel.Assess(_vehicles[i], _crossingModel.WaitingTime);
                if (phase == CrossingPhase.Crossing && a.Yielding) continue;
                if (a.TimeToArrival < bestTta) { bestTta = a.TimeToArrival; best = i; }
            }
            if (best >= 0)
            {
                target = _vehiclePositions[best] + Vector3.up * 1.2f;
                weight = 1f;
            }
            else if (phase != CrossingPhase.Crossing)
            {
                // no traffic: look left and right along the road
                _scanTimer -= dt;
                if (_scanTimer <= 0f) { _scanSide = -_scanSide; _scanTimer = 1.2f; }
                var across = _crossTo - _crossFrom; across.y = 0;
                var along = Vector3.Cross(Vector3.up, across.normalized);
                target = head + along * (15f * _scanSide) + across.normalized * 3f;
                weight = 1f;
            }
        }
        else if (_crossing == null)
        {
            // walking along: now and then a glance (every 3-8 s, for about a second) at a vehicle passing close by, or
            // aside, as people walking along a street do, rather than staring ahead
            _glanceTimer -= dt;
            if (_glanceTimer <= 0f)
            {
                _glanceTimer = 3f + (float)(_glanceRng ??= new System.Random(StableHash(name) ^ 0x6a1))!.NextDouble() * 5f;
                _glanceUntil = Time.time + 0.8f + (float)_glanceRng.NextDouble() * 0.7f;
                _glanceAt = Vector3.zero;
                float bestD = 20f;
                if (VehicleTracker.Instance != null)
                    foreach (var v in VehicleTracker.Instance.Vehicles)
                    {
                        if (!v.Active || v.Velocity.magnitude < 2f) continue;
                        var rel = v.Position - transform.position; rel.y = 0f;
                        if (rel.magnitude < bestD && Vector3.Dot(rel.normalized, transform.forward) > -0.3f) { bestD = rel.magnitude; _glanceAt = v.Position + Vector3.up * 1.1f; }
                    }
                if (_glanceAt == Vector3.zero)
                    _glanceAt = head + (transform.forward + transform.right * (_glanceRng.NextDouble() < 0.5 ? -1.2f : 1.2f)).normalized * 6f + Vector3.down * 0.3f;
            }
            if (Time.time < _glanceUntil && _glanceAt != Vector3.zero) { target = _glanceAt; weight = 0.6f; }
        }
        // (never more than 15° up or 25° down from level: a boy beside a man walking past tipped his head back)
        var toT = target - head; float flat = new Vector2(toT.x, toT.z).magnitude;
        if (flat > 0.1f) toT.y = Mathf.Clamp(toT.y, -flat * 0.47f, flat * 0.27f);
        target = head + toT;
        _lookTarget = Vector3.Lerp(_lookTarget == Vector3.zero ? target : _lookTarget, target, 1f - Mathf.Exp(-dt * 5f));
        _lookWeight = Mathf.Lerp(_lookWeight, weight, 1f - Mathf.Exp(-dt * 3f));
    }

    void OnAnimatorIK(int layerIndex)
    {
        if (Behaviour != BehaviourMode.BehaviourModels || animator == null) return;
        if (LookAtTraffic && _lookWeight > 0.01f)
        {
            animator.SetLookAtWeight(_lookWeight, 0.15f, 0.8f, 1f, 0.5f);
            animator.SetLookAtPosition(_lookTarget);
        }
        if (FootIK)
        {
            PlaceFoot(AvatarIKGoal.LeftFoot);
            PlaceFoot(AvatarIKGoal.RightFoot);
        }
    }

    // Shifts a foot by the difference between the ground under it and under the body (kerbs, slopes).
    void PlaceFoot(AvatarIKGoal foot)
    {
        var p = animator.GetIKPosition(foot);
        if (!Physics.Raycast(p + Vector3.up * 0.5f, Vector3.down, out var hit, 1.0f, ~0, QueryTriggerInteraction.Ignore)) return;
        float delta = hit.point.y - transform.position.y;
        if (Mathf.Abs(delta) < 0.02f || Mathf.Abs(delta) > 0.35f) return;
        // feet in the air (swing phase) are higher above the root: apply less
        float lift = p.y - transform.position.y;
        float w = Mathf.Clamp01(1f - lift / 0.2f);
        animator.SetIKPositionWeight(foot, w);
        animator.SetIKPosition(foot, p + Vector3.up * delta);
    }

    static readonly RaycastHit[] _groundHits = new RaycastHit[12];

    /// <summary>Onto the ground under the pedestrian: the highest surface no more than a kerb's step (0.35 m) above
    /// their feet, not a trigger, a vehicle or their own body (the first collider under a ray from 1 m up put them on top
    /// of a bollard or a tree's pit edge they walked past, in a jump).</summary>
    void SnapToGround(ref Vector3 pos)
    {
        int n = Physics.RaycastNonAlloc(pos + Vector3.up, Vector3.down, _groundHits, 2f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            var h = _groundHits[i];
            if (h.collider.attachedRigidbody != null || h.collider.transform.IsChildOf(transform)) continue;
            if (h.point.y > pos.y + 0.35f || h.point.y <= best) continue;
            best = h.point.y;
        }
        if (best > float.NegativeInfinity) pos.y = Damp(pos.y, best, HeightDampingFactor, Time.deltaTime);
    }

    static SysVector2 ToSys(Vector3 v) => new SysVector2(v.x, v.z);


    // ---- walls: building fronts, walls, posts and parked cars near the pedestrian, for the social force. Without them a
    // pedestrian stepping aside for another one or for a passing car walked into the doors and shop fronts beside the
    // pavement (London: 4-5 s against a door).
    readonly List<WallSegment> _walls = new List<WallSegment>();
    float _nextWalls;
    static readonly Collider[] _wallHits = new Collider[16];

    bool IsWall(Collider c)
    {
        if (c == null || c.isTrigger || c.transform.IsChildOf(transform)) return false;
        // (a participant's vehicle standing or creeping, under 3 m/s, is one too: the walker goes round it, not into it;
        // moved by setting its position, a walker crossing in front of the participant's car standing for her pushed its
        // nose aside, 1 m in half a second, and another stepped into its side as it crept past at 1.2 m/s, in Eindhoven;
        // faster, meeting it is a collision; the map's vehicles do not collide with walkers, IgnoreMapVehiclesNear)
        var rb = c.attachedRigidbody;
        if (rb != null) return !rb.isKinematic && rb.mass > 50f && !rb.name.StartsWith("Map ") && rb.linearVelocity.sqrMagnitude < 3f * 3f
            && rb.GetComponentInParent<AIPedestrian>() == null;
        var nm = c.name;
        if (nm.StartsWith("Roads") || nm.StartsWith("Road ") || nm.StartsWith("BGT") || nm.StartsWith("Ground") || nm.StartsWith("Terrain") || nm.StartsWith("Kerbs")
            || nm.StartsWith("Pavements") || nm.StartsWith("Cycle") || nm.StartsWith("Green") || nm.StartsWith("Zebra") || nm.StartsWith("Water") || nm.StartsWith("Crossing")) return false;
        if (c.GetComponentInParent<AIPedestrian>() != null || c.GetComponentInParent<PlayerAvatar>() != null || c.GetComponentInParent<AnimalAgent>() != null) return false;
        return true;
    }

    /// <summary>Eight rays at 1 m above the feet, 1.5 m long: each wall hit as a piece of wall 0.8 m long across its normal.</summary>
    /// <summary>
    /// Its collider kept from colliding with the bodies of the map's traffic within 2 m (every 0.2 s): it is moved by
    /// setting its position, so the physics pushed a vehicle it stepped into out of its way, as though the walker were a
    /// moving wall. In Eindhoven a pedestrian crossing between the cars of a queue pushed a car 2 m sideways (at 1.7 m/s)
    /// into a cyclist standing beside it, and another cyclist 1 m. Not the participants' vehicles, which still hit walkers.
    /// </summary>
    void IgnoreMapVehiclesNear(Vector3 at)
    {
        if (Time.time < _nextIgnore) return;
        _nextIgnore = Time.time + 0.2f;
        if (_ownCollider == null)
        {
            _ownCollider = GetComponentInParent<CharacterController>();
            if (_ownCollider == null) _ownCollider = GetComponentInChildren<CharacterController>();
            if (_ownCollider == null) { _nextIgnore = float.MaxValue; return; }
        }
        int n = Physics.OverlapSphereNonAlloc(at + Vector3.up, 2f, _nearColliders, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = _nearColliders[i]; var rb = c.attachedRigidbody;
            if (rb == null || !rb.name.StartsWith("Map ") || rb.GetComponent<AIPedestrian>() != null) continue;
            if (_ignored.Add(c)) Physics.IgnoreCollision(_ownCollider, c, true);
        }
    }
    float _nextIgnore;
    Collider _ownCollider;
    readonly HashSet<Collider> _ignored = new HashSet<Collider>();
    static readonly Collider[] _nearColliders = new Collider[64];

    // the player pedestrians' velocities, from their positions a frame or more apart (shared by all walkers)
    static readonly Dictionary<Transform, (Vector3 pos, float time, Vector3 vel)> _playerMotion = new Dictionary<Transform, (Vector3, float, Vector3)>();
    static Vector3 PlayerVelocity(Transform t)
    {
        float now = Time.time;
        if (!_playerMotion.TryGetValue(t, out var m)) { _playerMotion[t] = (t.position, now, Vector3.zero); return Vector3.zero; }
        if (now - m.time >= 0.1f)
        {
            var v = (t.position - m.pos) / (now - m.time); v.y = 0f;
            if (v.sqrMagnitude > 25f) v = Vector3.zero;   // (a teleport, not a walk)
            m = (t.position, now, v);
            _playerMotion[t] = m;
        }
        return m.vel;
    }

    void ScanWalls(Vector3 p)
    {
        _walls.Clear();
        var o = p + Vector3.up * 1.0f;
        for (int k = 0; k < 8; k++)
        {
            float a = k * Mathf.PI / 4f;
            var d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            if (!Physics.Raycast(o, d, out var h, 1.5f, ~0, QueryTriggerInteraction.Ignore) || !IsWall(h.collider)) continue;
            var n = h.normal; n.y = 0f;
            if (n.sqrMagnitude < 1e-4f) n = -d;
            var t = Vector3.Cross(Vector3.up, n.normalized) * 0.4f;
            _walls.Add(new WallSegment(ToSys(h.point - t), ToSys(h.point + t)));
        }
    }

    static readonly Collider[] _crossingHits = new Collider[16];
    float _kerbSince = -1f, _kerbOffUntil; Vector3 _kerbFrom;
    void KeepOffCarriageway(ref Vector3 pos, float dt)
    {
        var here = transform.position;
        var v = new Vector3(_velocity.X, 0f, _velocity.Y); float sp = v.magnitude; var dir = v / sp;
        const float lead = 0.3f;   // (the body's side and a little)
        if (Time.time < _kerbOffUntil) return;
        if (!MapTraffic.OnCarriageway(here + dir * lead) || MapTraffic.OnCarriageway(here)) { _kerbSince = -1f; return; }
        // (turned along the kerb for 2 s without getting half a metre anywhere, as in a building passage over a street
        // in London, where one walked 36 s into its wall: the kerb is let be for 6 s)
        if (_kerbSince < 0f) { _kerbSince = Time.time; _kerbFrom = here; }
        else if (Time.time - _kerbSince > 2f)
        {
            if ((here - _kerbFrom).sqrMagnitude < 0.5f * 0.5f) { _kerbOffUntil = Time.time + 6f; _kerbSince = -1f; return; }
            _kerbSince = Time.time; _kerbFrom = here;
        }
        // (not where its own way goes over the road: a footway across a street with no crossing marked, as out of a
        // building passage in London; a pedestrian kept off the road there stood against the passage's walls)
        if (_tracker != null && _tracker.Circuit != null)
            for (float a = 1f; a <= 4f; a += 1f)
                if (MapTraffic.OnCarriageway(_tracker.Circuit.GetRoutePosition(_tracker.ProgressDistance + a))) return;
        // (not near a crossing: its trigger, placed by the road's estimated width, may lie on the drawn road, and the
        // pedestrian has to reach it to cross)
        int nc = Physics.OverlapSphereNonAlloc(here, 2.5f, _crossingHits, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < nc; i++) if (_crossingHits[i].isTrigger && _crossingHits[i].GetComponent<PedestrianCrossing>() != null) return;
        // (along the kerb, half or a quarter turn either way, where that is clear of the road and of walls; with nowhere
        // else to go, between a wall and the road, the step stands: a pedestrian held there stood for good)
        foreach (float turn in new[] { 45f, -45f, 70f, -70f })
        {
            var d = Quaternion.Euler(0f, turn, 0f) * dir;
            if (MapTraffic.OnCarriageway(here + d * lead) || (_walls.Count > 0 && InWall(here + d * 0.2f))) continue;
            float keep = Mathf.Cos(turn * Mathf.Deg2Rad);
            var step = d * sp * keep;
            pos.x = here.x + step.x * dt; pos.z = here.z + step.z * dt;
            _velocity = new SysVector2(step.x, step.z);
            return;
        }
    }

    bool InWall(Vector3 p)
    {
        int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.6f, p + Vector3.up * 1.5f, 0.2f, _wallHits, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++) if (IsWall(_wallHits[i]) && _wallHits[i].bounds.max.y > p.y + 0.4f) return true;
        return false;
    }

    /// <summary>
    /// Whether the pedestrian's own way goes over the road at this crossing now: a point of its route in the next 40 m beyond
    /// the middle of the road, within 10 m of the crossing's line, before the route has led 5 m along the pavement away from it. A pedestrian of the map's crowd walking along the
    /// pavement past a crossing walks on: crossing anyway, it then walked back over the carriageway, away from the crossing,
    /// to the next point of its way on the first side (people all over the roads in Ho Chi Minh City).
    /// </summary>
    bool WayCrosses(PedestrianCrossing crossing)
    {
        if (_tracker == null || _tracker.Circuit == null) return true;
        var near = crossing.NearPoint; var across = crossing.FarPoint - near; across.y = 0f;
        float width = across.magnitude; if (width < 0.5f) return true;
        across /= width;
        var side = Vector3.Cross(Vector3.up, across);
        var c = _tracker.Circuit;
        // (not when the way first leads along the pavement away from the crossing, to cross back later: a walker over the
        // road and back, arriving at the far kerb in the trigger of the crossing back, crossed straight back without its
        // walk along the far side, over and over: in Eindhoven's rush hour two walkers kept a zebra busy, the main road's
        // cars giving way to them, and the queue reached back 400 m)
        float nearest = float.MaxValue;
        for (float s = 0f; s <= 40f; s += 1f)
        {
            var q = c.GetRoutePoint(_tracker.ProgressDistance + s).position - near; q.y = 0f;
            float off = Mathf.Abs(Vector3.Dot(q, side));
            if (Vector3.Dot(q, across) > width * 0.6f && off < 10f) return true;
            nearest = Mathf.Min(nearest, off);
            if (off > nearest + 5f) return false;
        }
        return false;
    }

    /// <summary>
    /// Where someone who came to a crossing at <paramref name="from"/> waits, and where they walk to over it: off the
    /// carriageway at both ends. A crossing's kerbs are half its own road's width from that road's line; where another
    /// carriageway or a turn lane runs beside it without an island, they lie on that one. In Auckland a pedestrian waited
    /// there in the middle of a junction, for the traffic that had stopped for him, through the whole green of the
    /// participant's car. The place to wait: up to 2 m back until 2 m from a car lane's line, up to 3 m until off the
    /// carriageway; false where there is none (the middle of the road: they walk on). The far side: on over the road beside,
    /// up to 15 m.
    /// </summary>
    public static bool KerbPlaces(ref Vector3 from, ref Vector3 to, System.Func<Vector3, bool> onRoad, System.Func<Vector3, float> laneDistance)
    {
        var way = to - from; way.y = 0f;
        if (way.sqrMagnitude < 1e-4f) return true;
        way.Normalize();
        var wait = from;
        for (int k = 0; k < 12 && (onRoad(wait) || k < 8 && laneDistance(wait) < 2f); k++) wait -= way * 0.25f;
        if (onRoad(wait)) return false;
        from = wait;
        if (onRoad(to))
            for (float d = 0.5f; d <= 15f; d += 0.5f)
                if (!onRoad(to + way * d)) { to += way * (d + 0.3f); break; }
        return true;
    }
    /// <summary>
    /// Whether someone standing at <paramref name="here"/> on their way over a crossing has the road behind them: past its
    /// middle and off the carriageway. A crossing's far kerb is a point beside the road; with a wall, a post or a hedge before it
    /// they never came within its 0.75 m, and stood there for good, within a metre and a half of the lane, whose cars waited
    /// for them: in Boulder a queue with the participant's car stood 33 s, to the end of the drive.
    /// </summary>
    public static bool OverTheRoad(Vector3 here, Vector3 from, Vector3 to, bool onRoad)
    {
        var way = to - from; way.y = 0f; var gone = here - from; gone.y = 0f;
        return !onRoad && Vector3.Dot(gone, way) > 0.5f * way.sqrMagnitude;
    }
    float _roundUntil = -1f, _roundLook; int _roundSide; Vector3 _roundDir;
    /// <summary>-debugTraffic: pedestrians who stood before something fixed and went round it.</summary>
    public static int WentRound;
    /// <summary>
    /// Someone who wants to walk and has stood 1.5 s, held by something fixed before them (a parked car, a hedge, a bench: the
    /// social force only pushes them off it), walks round it: at the least angle to where they want to go that is clear for 1.2 m,
    /// keeping to the side they began on, for up to 8 s, then on the other side. In Boulder a pedestrian over a crossing stood at a
    /// parked car behind it for the rest of the drive, a metre from the lane.
    /// </summary>
    void GoRound(ref Vector3 desiredDir, float desiredSpeed)
    {
        if (desiredSpeed < 0.3f || desiredDir.sqrMagnitude < 0.01f) { _roundUntil = -1f; return; }
        if (_roundUntil < Time.time)
        {
            if (_roundUntil > 0f && StandsSince >= 0f) _roundSide = -_roundSide;
            _roundUntil = -1f;
            if (_walls.Count == 0 || StandsSince < 0f || Time.time - StandsSince < 1.5f) return;
            if (Detour(transform.position, desiredDir, _roundSide, InWall) is var d0 && d0 == Vector3.zero) { _roundSide = 0; return; }
            _roundSide = Vector3.SignedAngle(desiredDir, d0, Vector3.up) >= 0f ? 1 : -1;
            _roundUntil = Time.time + 8f; _roundLook = 0f; WentRound++;
        }
        if (Time.time >= _roundLook)
        {
            _roundLook = Time.time + 0.25f;
            _roundDir = Detour(transform.position, desiredDir, _roundSide, InWall);
            // (clear straight on: past it)
            if (_roundDir == Vector3.zero || Vector3.Angle(_roundDir, desiredDir) < 1f) { _roundUntil = -1f; _roundSide = 0; return; }
        }
        desiredDir = _roundDir;
    }

    /// <summary>The direction nearest to <paramref name="goal"/> (in steps of 20 degrees up to 160) that is not blocked for 1.2 m
    /// from <paramref name="here"/>, to that side of it (1 right, -1 left, 0 either); zero when none is.</summary>
    public static Vector3 Detour(Vector3 here, Vector3 goal, int side, System.Func<Vector3, bool> blocked)
    {
        goal.y = 0f; goal.Normalize();
        bool Clear(Vector3 d)
        {
            for (float a = 0.1f; a <= 1.21f; a += 0.1f) if (blocked(here + d * a)) return false;
            return true;
        }
        if (Clear(goal)) return goal;
        for (float turn = 20f; turn <= 160f; turn += 20f)
            foreach (int s in new[] { 1, -1 })
            {
                if (side != 0 && s != side) continue;
                var d = Quaternion.Euler(0f, s * turn, 0f) * goal;
                if (Clear(d)) return d;
            }
        return Vector3.zero;
    }

    /// <summary>-debugTraffic: crossings finished short of the far kerb's point (OverTheRoad).</summary>
    public static int CrossingsCutShort;

    /// <summary>The nearest thing fixed within 1.2 m (the debug log).</summary>
    public string NearestThing()
    {
        string what = "nothing fixed"; float best = float.MaxValue;
        foreach (var c in Physics.OverlapSphere(transform.position + Vector3.up, 1.2f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!IsWall(c)) continue;
            float d = (c.bounds.ClosestPoint(transform.position + Vector3.up) - transform.position - Vector3.up).magnitude;
            if (d < best) { best = d; what = $"{(c.transform.parent != null ? c.transform.parent.name + "/" : "")}{c.name}"; }
        }
        return what;
    }

    /// <summary>-debugTraffic: pedestrians who came to a crossing in the middle of a road and walked on over it.</summary>
    public static int WalkedOn;

    void OnTriggerEnter(Collider other)
    {
        if (Behaviour == BehaviourMode.BehaviourModels)
        {
            var crossing = other.GetComponent<PedestrianCrossing>();
            if (crossing != null && _crossing == null && _crossingModel != null && WayCrosses(crossing))
            {
                // cross from wherever we reached the kerb, perpendicular-ish to the far kerb point
                // (and waits a step back from the road, 2 m or more from a car lane's line, as people wait on the
                // pavement: a lorry 3 m wide with its mirrors keeps 0.3 m from a pedestrian, so passes one 1.85 m from its
                // line; in Eindhoven one waited at the kerb 1.73 m from a lane's line, off the carriageway, the lorry stood
                // for her and she for the traffic, and the queue behind, with the participant's car, stood 115 s)
                var from = transform.position; var to = crossing.FarPoint;
                var mt = MapTraffic.Current;
                if (mt != null)
                {
                    // (no place to wait: walks on, the crossing of the road before this one)
                    if (!KerbPlaces(ref from, ref to, MapTraffic.OnCarriageway, q => mt.CarLaneDistance(q, 3f))) { WalkedOn++; return; }
                    if (from != transform.position) KerbStepsBack++;
                }
                _crossing = crossing;
                AtCrossingSince = Time.time;
                _crossFrom = _waitAt = from; _crossTo = to;
                var profile = Profile;
                if (crossing.Zebra && crossing.Signal == null) profile.CriticalGap *= 0.85f;   // drivers give way at a zebra, not at a green light
                _crossingModel.Profile = profile;
                _crossingModel.Reset();
                _crossingModel.ArriveAtKerb();
                _redWait = 0f;
                PedestrianDecisionLog.Write(this, "arrived at kerb", _crossingModel, _vehicles);
                return;
            }
        }

        PedestrianWaypoint speedSettings = other.GetComponent<PedestrianWaypoint>();
        if (speedSettings == null || (speedSettings.target != null && speedSettings.target != this))
        {
            return;
        }
        if (Behaviour == BehaviourMode.BehaviourModels && SampleWalkingSpeed)
        {
            // keep the authored speed change, relative to this pedestrian's own walking speed
            _speedFactor = speedSettings.targetSpeed / _authoredSpeed;
        }
        else
        {
            moveSpeed = speedSettings.targetSpeed;
        }
        animationBlendFactor = speedSettings.targetBlendFactor;
    }
}
