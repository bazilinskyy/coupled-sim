using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Moves a walking or riding participant along a path by itself, through the same inputs a person would give (for
/// demonstrations and videos; -autopilot): a pedestrian walks along the pavement (turning towards a point a few
/// metres ahead), a rider follows its riding line (MapTraffic.RideLine: a cycle path beside the road, else near the
/// kerb; steering towards a point ahead, pedalling or riding
/// at a steady effort, braking for the bends and for vehicles, people and animals ahead). At the end of the path it turns
/// round (pedestrians) or stops.
/// </summary>
public class ParticipantAutopilot : MonoBehaviour
{
    public List<Vector3> Path;
    public float LookAhead = 5f;
    [Tooltip("Rider's effort (0..1).")]
    public float Effort = 0.55f;
    /// <summary>A plan for the rider's effort and braking over time (the smoke test's -smokeRidePlan): (effort 0..1,
    /// brake 0..1), or null to ride as usual. The autopilot still steers and still eases off and brakes for bends and
    /// for what is in its way.</summary>
    public static System.Func<(float effort, float brake)?> RidePlan;
    KeyboardPlayerMovement _walker;
    float _walkTurn;
    static readonly Collider[] _people = new Collider[24];
    TwoWheelerController _rider;
    Rigidbody _body;
    int _index;
    bool _back;

    public void Init(List<Vector3> path)
    {
        Path = path;
        _walker = GetComponent<KeyboardPlayerMovement>();
        _rider = GetComponent<TwoWheelerController>();
        _body = GetComponent<Rigidbody>();
        // start at the nearest point of the path
        float best = float.MaxValue;
        for (int i = 0; i < Path.Count; i++) { float d = (Path[i] - transform.position).sqrMagnitude; if (d < best) { best = d; _index = i; } }
        if (_walker != null) _walker.UseExternalInput = true;
        if (_rider != null) _rider.UseExternalInput = true;
        if (_rider != null) LookAhead = 7f;   // (the most a rider aims ahead below 28 km/h)
        // a race cyclist rides at about 32-35 km/h on the flat (some 180 W)
        if (_rider != null && _rider.Type == CoupledSim.TwoWheelers.TwoWheelerType.RaceBike) Effort = 0.45f;
    }

    void FixedUpdate()
    {
        if (Path == null || Path.Count < 2) return;
        var p = transform.position;
        // the point to head for: the first point of the path at least LookAhead ahead
        int step = _back ? -1 : 1;
        float v = _body != null ? _body.linearVelocity.magnitude : 0f;
        // (a rider: about a second ahead, at least 3.5 m, at most LookAhead unless fast; a walker 2.5 m, so it does not weave
        // from point to point) (a rider aiming 7 m ahead at a cyclist's pace cut a right-angled corner in Ghent by 1.5 m,
        // over the pavement, into a sign's post, and stood there pedalling for the rest of the clip)
        float lookAhead = _rider != null ? Mathf.Clamp(v * 0.9f, 3.5f, Mathf.Max(LookAhead, v * 0.9f)) : Mathf.Max(LookAhead, 2.5f);
        if (_rider != null && SharpBendWithin(lookAhead + 2f)) lookAhead = Mathf.Max(3f, Mathf.Min(lookAhead, v * 0.7f));   // (closer still in a sharp bend)
        while (_index + step >= 0 && _index + step < Path.Count && Flat(Path[_index] - p).magnitude < lookAhead) _index += step;
        bool end = _index + step < 0 || _index + step >= Path.Count;
        if (end && Flat(Path[_index] - p).magnitude < 1.5f)
        {
            if (_walker != null) { _back = !_back; return; }   // a pedestrian turns round
            if (_rider != null) { _rider.Input = new CoupledSim.TwoWheelers.TwoWheelerInput { Brake = 1f }; return; }
        }
        var to = Flat(Path[_index] - p);
        float err = Vector3.SignedAngle(Flat(transform.forward), to, Vector3.up);
        if (_walker != null)
        {
            // (turning as people do: eased in and out, at most 90°/s, walking on in an arc, slower in a sharp turn; it turned
            // on the spot at 100°/s with the legs still walking)
            // (and round the people ahead, as one does: someone within 2.2 m in front turns it aside, the nearer the more,
            // and very near it slows; it walked straight into a boy in Boulder)
            float aside = 0f, slow = 1f;
            int n = Physics.OverlapSphereNonAlloc(p + Vector3.up, 2.2f, _people, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var ped = _people[i].GetComponentInParent<AIPedestrian>();
                if (ped == null || ped.transform == transform) continue;
                var rel = Flat(ped.transform.position - p); float d = rel.magnitude;
                if (d < 0.05f || Vector3.Dot(rel / d, Flat(transform.forward)) < 0.4f) continue;
                float side = Vector3.SignedAngle(Flat(transform.forward), rel, Vector3.up) >= 0f ? -1f : 1f;
                aside += side * 35f * (1f - d / 2.2f);
                if (d < 1.0f) slow = Mathf.Min(slow, 0.5f);
            }
            _walkTurn = Mathf.Lerp(_walkTurn, Mathf.Clamp(err * 1.8f + aside * 2f, -90f, 90f), 1f - Mathf.Exp(-Time.fixedDeltaTime / 0.25f));
            _walker.ExternalTurnRate = _walkTurn;
            _walker.ExternalMove = new Vector2(0f, (Mathf.Abs(err) > 100f ? 0.4f : Mathf.Abs(err) > 45f ? 0.65f : 1f) * slow);
        }
        if (_rider != null)
        {
            // bends ahead: slow down for sharp ones; the turn between the path's own pieces in the next 15 m (not from the
            // rider's position: from a point a few centimetres away its direction swung about, a "bend" of 90 degrees and
            // more), and only braking while faster than a walking pace: braking at 0.3 against an effort of 0.2 for a kink
            // at the start, a rider stood still for the whole ride (Eindhoven, at rush hour)
            float bend = 0f, run = 0f;
            for (int k = 0; k < 12 && run < 15f; k++)
            {
                int a = _index + step * k, b = a + step, c = b + step;
                if (a < 0 || a >= Path.Count || c < 0 || c >= Path.Count) break;
                var ab = Flat(Path[b] - Path[a]); var bc = Flat(Path[c] - Path[b]);
                run += ab.magnitude;
                if (ab.sqrMagnitude < 0.04f || bc.sqrMagnitude < 0.04f) continue;   // (points under 20 cm apart)
                bend = Mathf.Max(bend, Vector3.Angle(ab, bc));
            }
            float effort = bend > 50f && v > 2.5f ? 0.2f : Effort, brake = bend > 70f && v > 3f ? 0.3f : 0f;
            // a race cyclist sets off hard (out of the saddle), easing to its cruising effort by about 25 km/h
            if (_rider.Type == CoupledSim.TwoWheelers.TwoWheelerType.RaceBike && bend <= 50f && v < 7f) effort = Mathf.Lerp(0.95f, Effort, v / 7f);
            // fast (a race cyclist): slow down earlier for a bend, to about 25 km/h for a corner
            if (v > 7f && bend > 40f) { effort = Mathf.Min(effort, 0.1f); brake = Mathf.Max(brake, Mathf.Clamp01((v - 7f) / 4f) * 0.4f); }
            // something ahead (a vehicle, a person, an animal, a parked car): ease off, brake, wait 1.5 m behind it
            float obstacle = ObstacleAhead(), red = RedLightAhead();
            float gap = Mathf.Min(obstacle, red);
            if (DebugTraffic && Time.time >= _nextDebug)
            {
                _nextDebug = Time.time + 1f;
                Debug.Log($"TrafficDebug: rider t={Time.time:F1} at ({p.x:F1},{p.z:F1}) v={(_body != null ? _body.linearVelocity.magnitude : 0f):F1} obstacle {(obstacle < float.MaxValue ? obstacle.ToString("F1") : "-")} red light {(red < float.MaxValue ? red.ToString("F1") : "-")}{(_rider.Collided ? " blocked by " + _rider.BlockedBy : "")} input {_rider.Input.Drive:F2}/{_rider.Input.Brake:F2} index {_index}/{Path.Count}");
            }
            if (gap < float.MaxValue)
            {
                float speed = _body != null ? _body.linearVelocity.magnitude : 0f;
                float stopping = speed * speed / (2f * 3f) + 1.5f;   // braking at 3 m/s², stopping 1.5 m short
                if (gap < stopping + 1f) { effort = 0f; brake = Mathf.Clamp01((stopping + 1f - gap) / 2f + 0.3f); }
                else effort *= Mathf.Clamp01((gap - stopping) / 6f);
            }
            if (RidePlan != null && RidePlan() is var (planEffort, planBrake))
            {
                effort = planEffort * effort / Mathf.Max(0.01f, Effort);
                brake = Mathf.Max(brake, planBrake);
            }
            _rider.Input = new CoupledSim.TwoWheelers.TwoWheelerInput { Drive = effort, Steer = Mathf.Clamp(err / 25f, -1f, 1f), Brake = brake };
        }
    }

    static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

    /// <summary>Whether the path turns by more than 40 degrees between its own pieces within <paramref name="metres"/> of
    /// the point it heads for.</summary>
    bool SharpBendWithin(float metres)
    {
        int step = _back ? -1 : 1; float run = 0f;
        for (int k = 0; k < 8 && run < metres; k++)
        {
            int a = _index - step + step * k, b = a + step, c = b + step;
            if (a < 0 || a >= Path.Count || c < 0 || c >= Path.Count) break;
            var ab = Flat(Path[b] - Path[a]); var bc = Flat(Path[c] - Path[b]);
            run += ab.magnitude;
            if (ab.sqrMagnitude < 0.04f || bc.sqrMagnitude < 0.04f) continue;
            if (Vector3.Angle(ab, bc) > 40f) return true;
        }
        return false;
    }
    float Speed2() => _body != null ? _body.linearVelocity.sqrMagnitude : 0f;
    static readonly bool DebugTraffic = System.Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0;
    float _nextDebug;

    readonly Collider[] _near = new Collider[24];
    float _nextWaitLog;

    /// <summary>
    /// The distance along the path to the nearest vehicle, person, animal or parked car within 0.55 m of it (every metre,
    /// up to 12 m ahead, at a rider's height), float.MaxValue when the way is clear. Following the path, not a straight line
    /// ahead, so the parked cars on the inside of a bend do not count; kerbs, walls and posts beside it are not counted.
    /// </summary>
    float ObstacleAhead()
    {
        int step = _back ? -1 : 1;
        var prev = transform.position; float along = 0f;
        int k = _index;
        // from the rider's front along the path: the rest of the way to the next point, then point by point
        var points = new List<Vector3>();
        for (int i = 0; i < 10 && k >= 0 && k < Path.Count; i++, k += step) points.Add(Path[k]);
        foreach (var q in points)
        {
            var seg = Flat(q - prev); float len = seg.magnitude;
            for (float s = 1f; s <= len; s += 1f)
            {
                float d = along + s;
                if (d < 1.2f) continue;   // (the rider's own length)
                if (d > Mathf.Max(12f, Speed2() / 6f + 5f)) return Crossing();   // (far enough to stop at 3 m/s²)
                var c = prev + seg * (s / len) + Vector3.up * 0.9f;
                int n = Physics.OverlapSphereNonAlloc(c, 0.55f, _near, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    var col = _near[i];
                    if (col == null || col.transform.IsChildOf(transform)) continue;
                    bool mover = col.attachedRigidbody != null || col.GetComponentInParent<PlayerAvatar>() != null || col.GetComponentInParent<AnimalAgent>() != null;
                    bool parked = false;
                    for (var x = col.transform; x != null && !parked; x = x.parent) parked = x.name.StartsWith("Parked");
                    if (mover || parked)
                    {
                        if (Time.time > _nextWaitLog && _body != null && _body.linearVelocity.magnitude < 0.3f)
                        { _nextWaitLog = Time.time + 10f; Debug.Log($"ParticipantAutopilot: waiting for {col.name} ({col.transform.root.name}) {d:F1} m ahead: {(col.GetComponentInParent<TrafficCar>() is TrafficCar w ? w.LeaderDescription + ", " + w.Speed.ToString("F1") + " m/s" : "")}"); }
                        return Mathf.Max(0f, d - 1.2f);
                    }
                }
            }
            along += len; prev = new Vector3(q.x, prev.y, q.z);
        }
        return Crossing();
    }

    static readonly List<CarTrafficLight> _lights = new List<CarTrafficLight>();
    static float _nextLightScan = -1f;

    /// <summary>
    /// A red light (or a yellow one it can stop for at 3 m/s²) for the rider's way within 40 m: the distance to a metre
    /// before its stop line (the head hangs over the approach at the line, facing the traffic it controls), so the rider
    /// waits at the line; float.MaxValue when there is none. Riders on a cycle path beside the road keep the road's
    /// lights; turn-arrow heads are for the turning lane and do not count.
    /// </summary>
    float RedLightAhead()
    {
        if (Time.time >= _nextLightScan) { _nextLightScan = Time.time + 2f; _lights.Clear(); _lights.AddRange(FindObjectsByType<CarTrafficLight>()); }
        if (_lights.Count == 0) return float.MaxValue;
        int step = _back ? -1 : 1;
        var prev = transform.position; float along = 0f;
        float speed = _body != null ? _body.linearVelocity.magnitude : 0f;
        for (int i = 0, k = _index; i < 12 && k >= 0 && k < Path.Count && along < 40f; i++, k += step)
        {
            var seg = Flat(Path[k] - prev); float len = seg.magnitude;
            for (float s = 1f; s <= len; s += 1f)
            {
                var p = prev + seg * (s / len); float d = along + s;
                var dir = seg / Mathf.Max(len, 1e-3f);
                foreach (var light in _lights)
                {
                    if (light == null || (light.State != LightState.RED && light.State != LightState.YELLOW && light.State != LightState.RED_AND_YELLOW)) continue;
                    if (light.Arrow != CarTrafficLight.TurnArrow.None) continue;   // (a turn arrow is for the turning lane)
                    if (Flat(light.transform.position - p).sqrMagnitude > 6f * 6f || !TrafficCar.LightOverRoad(TrafficCar.LensHeight(light), Mathf.Lerp(prev.y, Path[k].y, s / len))) continue;
                    if (Vector3.Dot(Flat(TrafficCar.LightFacing(light.transform)).normalized, dir) > -0.7f) continue;
                    // the head hangs over the stop line: its distance along the path from the sample level with it (the
                    // samples are at most 2 m apart; the first one within reach of it is some 5 m short of the line)
                    float ahead = Vector3.Dot(Flat(light.transform.position - p), dir);
                    if (ahead > 1f || ahead <= -1f) continue;
                    if (d + ahead < 1f) continue;   // at the line already: ride on
                    // (the rider stops 1.5 m short of this: its front about 1.5 m before the line)
                    float stop = Mathf.Max(0f, d + ahead - 1f);
                    if (light.State == LightState.YELLOW && speed * speed / 6f > stop) continue;   // too close: ride on
                    return stop;
                }
            }
            along += len; prev = new Vector3(Path[k].x, prev.y, Path[k].z);
        }
        return float.MaxValue;
    }

    readonly Collider[] _around = new Collider[64];
    readonly HashSet<Rigidbody> _seen = new HashSet<Rigidbody>();
    readonly List<(Vector3 p, float d)> _samples = new List<(Vector3, float)>();

    /// <summary>
    /// Vehicles about to cross the path (from the side, at a junction): each moving vehicle within 25 m, straight on at
    /// its speed for the next 3 s, that reaches a point of the path within 1.3 m less than a second after the rider would
    /// (or before): the distance to that point, so the rider slows and gives way instead of riding into it.
    /// </summary>
    float Crossing()
    {
        if (_rider == null || _body == null) return float.MaxValue;
        int step = _back ? -1 : 1;
        _samples.Clear();
        var prev = transform.position; float along = 0f;
        for (int i = 0, k = _index; i < 8 && k >= 0 && k < Path.Count; i++, k += step)
        {
            var seg = Flat(Path[k] - prev); float len = seg.magnitude;
            for (float s = 1f; s <= len && along + s <= 20f; s += 1f) _samples.Add((prev + seg * (s / len), along + s));
            along += len; prev = new Vector3(Path[k].x, prev.y, Path[k].z);
            if (along > 20f) break;
        }
        float mySpeed = Mathf.Max(1f, _body.linearVelocity.magnitude);
        float best = float.MaxValue;
        _seen.Clear();
        int n = Physics.OverlapSphereNonAlloc(transform.position, 25f, _around, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var rb = _around[i].attachedRigidbody;
            if (rb == null || rb.transform.IsChildOf(transform) || transform.IsChildOf(rb.transform) || !_seen.Add(rb)) continue;
            var v = Flat(rb.linearVelocity);
            if (v.sqrMagnitude < 1f) continue;   // standing: ObstacleAhead's when on the path
            if (Vector3.Dot(v.normalized, Flat(transform.forward)) > 0.7f) continue;   // the same way: followed, not crossing
            for (float t = 0f; t <= 3f; t += 0.25f)
            {
                var q = rb.position + v * t;
                foreach (var (sp, sd) in _samples)
                {
                    if (sd >= best || Flat(q - sp).sqrMagnitude > 1.3f * 1.3f) continue;
                    if (t < sd / mySpeed + 1f) best = Mathf.Max(0f, sd - 2.5f);
                    break;
                }
            }
        }
        return best;
    }
}
