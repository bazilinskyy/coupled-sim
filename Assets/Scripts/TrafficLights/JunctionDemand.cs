using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The detectors of an actuated junction (<see cref="TrafficLightsManager.Waiting"/>, <see cref="TrafficLightsManager.Coming"/>): for each stage, zones along its
/// approaches (a line running from the junction upstream, the stop line some metres along it, and the band across the
/// road its lanes take) and the kerbs where its pedestrians wait. A vehicle in a zone, heading for the stop line, waits
/// for the stage; one moving on to it within about three seconds, or standing at the line, still comes on its green.
/// Pedestrians standing at a kerb wait for it (the push button). Vehicles and pedestrians are the avatars (AI cars,
/// cyclists, the participants, AI pedestrians), looked at every quarter of a second. An AI car standing at one of the
/// stage's heads at red waits for it too (<see cref="CarTrafficLight.CalledAt"/>), wherever in the lanes it stands, and one
/// driving on to a turn arrow at green comes on it (<see cref="CarTrafficLight.ComingAt"/>).
/// </summary>
public class JunctionDemand
{
    public sealed class Zone
    {
        /// <summary>Points in the ground plane (x, z) from the junction upstream; the traffic runs towards point 0.</summary>
        public Vector2[] Line;
        /// <summary>The stop line's distance along <see cref="Line"/>.</summary>
        public float Stop;
        /// <summary>The band of the approach's lanes across the road: metres from the line, positive towards the kerb the traffic keeps to.</summary>
        public float From, To;
        /// <summary>A turn lane: only standing vehicles wait for its arrow (those driving through are not turning).</summary>
        public bool TurnOnly;
        public float Reach = 60f;
    }

    readonly List<Zone>[] _zones;
    readonly List<Vector2>[] _kerbs;
    readonly List<CarTrafficLight>[] _heads;
    readonly bool _leftHand;
    readonly Vector2 _centre;
    readonly float[] _waitingAt, _comingAt;
    readonly bool[] _waiting, _coming;

    public JunctionDemand(int stages, bool leftHandTraffic, Vector2 centre)
    {
        _zones = new List<Zone>[stages];
        _kerbs = new List<Vector2>[stages];
        _heads = new List<CarTrafficLight>[stages];
        for (int s = 0; s < stages; s++) { _zones[s] = new List<Zone>(); _kerbs[s] = new List<Vector2>(); _heads[s] = new List<CarTrafficLight>(); }
        _leftHand = leftHandTraffic;
        _centre = centre;
        _waitingAt = new float[stages]; _comingAt = new float[stages];
        _waiting = new bool[stages]; _coming = new bool[stages];
        for (int s = 0; s < stages; s++) { _waitingAt[s] = _comingAt[s] = -1f; }
    }

    public void AddZone(int stage, Zone z)
    {
        _zones[stage].Add(z);
        float len = 0f;
        for (int i = 1; i < z.Line.Length; i++) len += Vector2.Distance(z.Line[i - 1], z.Line[i]);
        _radiusSq = Mathf.Max(_radiusSq, Square(Vector2.Distance(_centre, z.Line[0]) + Mathf.Min(len, z.Stop + z.Reach) + 10f));
    }

    public void AddKerb(int stage, Vector2 p)
    {
        _kerbs[stage].Add(p);
        _radiusSq = Mathf.Max(_radiusSq, Square(Vector2.Distance(_centre, p) + 5f));
    }

    /// <summary>The stage's car heads: an AI car standing at one at red waits for the stage; one driving on to a green arrow comes on it.</summary>
    public void AddHeads(int stage, IEnumerable<CarTrafficLight> heads) => _heads[stage].AddRange(heads);

    float _radiusSq = 400f;
    static float Square(float x) => x * x;

    public bool HasDetectors(int stage) => _zones[stage].Count > 0 || _kerbs[stage].Count > 0;

    public bool Waiting(int stage)
    {
        if (_waitingAt[stage] == Time.time) return _waiting[stage];
        _waitingAt[stage] = Time.time;
        return _waiting[stage] = Look(stage, false);
    }

    public bool Coming(int stage)
    {
        if (_comingAt[stage] == Time.time) return _coming[stage];
        _comingAt[stage] = Time.time;
        return _coming[stage] = Look(stage, true);
    }

    bool Look(int stage, bool coming)
    {
        foreach (var h in _heads[stage])
            if (h != null && (coming ? h.ComingAt : h.CalledAt) is var at && at <= Time.time && Time.time - at < 1f) return true;
        Scan();
        for (int i = 0; i < _seen.Count; i++)
        {
            var v = _seen[i];
            if ((v.pos - _centre).sqrMagnitude > _radiusSq) continue;
            if (v.driver)
            {
                foreach (var z in _zones[stage])
                    if (InZone(z, v, coming)) return true;
            }
            else if (!coming && v.speed < 0.6f)
            {
                foreach (var k in _kerbs[stage])
                    if ((v.pos - k).sqrMagnitude < 3f * 3f) return true;
            }
        }
        return false;
    }

    bool InZone(Zone z, Seen v, bool coming)
    {
        var line = z.Line;
        float along0 = 0f;
        for (int j = 0; j + 1 < line.Length; j++)
        {
            var a = line[j]; var b = line[j + 1];
            float seg = Vector2.Distance(a, b);
            if (seg < 1e-3f) continue;
            var t = (a - b) / seg;                  // the travel direction: towards the junction
            float u = Vector2.Dot(v.pos - b, t);    // from b towards a
            if (u < -2f || u > seg + 2f) { along0 += seg; continue; }
            var kerb = new Vector2(t.y, -t.x) * (_leftHand ? -1f : 1f);
            float lateral = Vector2.Dot(v.pos - b, kerb);
            if (lateral < z.From || lateral > z.To) { along0 += seg; continue; }
            float along = along0 + seg - u;        // from the junction's end of the line
            float beyond = along - z.Stop;           // before the stop line (the car's centre stands some 3 m before it)
            if (beyond < -1.5f) return false;         // past the line: in the junction
            if (Vector2.Dot(v.dir, t) < 0.5f) { along0 += seg; continue; }   // (the way it faces: a queue leaving the junction is not one coming to it)
            if (coming)
            {
                // (on a turn arrow's green only those driving: a car standing in its lane goes straight on, at red)
                if (z.TurnOnly && v.speed < 1f) { along0 += seg; continue; }
                return beyond < Mathf.Max(12f, v.speed * 3f);
            }
            if (z.TurnOnly) return v.speed < 1f && beyond < 35f;
            return beyond < z.Reach;
        }
        return false;
    }

    /// <summary>
    /// The detectors fitted to where the map's routes run (<paramref name="routes"/>: their points a metre apart in the ground
    /// plane), once they are made: the lanes lie up to some metres off the mapped line, moved onto the surveyed road surface,
    /// and a turn lane is not always the carriageway's edge lane (at a left arrow in Eindhoven the turning routes ran 4 m
    /// beside the arrow's band, and its stage was never called). A turn arrow's band becomes that of the routes turning its
    /// way, 1.5 m either side of them (those within 6 m of the band); another band widens to take in the routes on its approach
    /// that run up to 3 m beyond it (further out: a slip road or a road beside it).
    /// Returns the bands changed; <paramref name="report"/>: how.
    /// </summary>
    public int FitToRoutes(List<Vector2[]> routes, out string report)
    {
        var sb = new System.Text.StringBuilder();
        int changed = 0;
        // (the stretches of the routes near the junction, once)
        var near = new List<(Vector2[] r, int from, int to)>();
        foreach (var r in routes)
        {
            int from = -1;
            for (int i = 0; i <= r.Length; i++)
            {
                bool inside = i < r.Length && (r[i] - _centre).sqrMagnitude <= _radiusSq;
                if (inside && from < 0) from = i;
                else if (!inside && from >= 0) { near.Add((r, from, i)); from = -1; }
            }
        }
        for (int s = 0; s < _zones.Length; s++)
        {
            var arrow = CarTrafficLight.TurnArrow.None;
            foreach (var h in _heads[s]) if (h != null && h.Arrow != CarTrafficLight.TurnArrow.None) { arrow = h.Arrow; break; }
            foreach (var z in _zones[s])
            {
                if (z.TurnOnly && arrow == CarTrafficLight.TurnArrow.None) continue;
                float lo = float.MaxValue, hi = float.MinValue; int n = 0;
                foreach (var (r, i0, i1) in near)
                {
                    // (the route's point nearest the stop line on this approach, before it: where a car stands at red)
                    int at = -1; float best = float.MaxValue, lat = 0f;
                    for (int i = i0; i < i1 && i + 1 < r.Length; i++)
                    {
                        var dir = r[i + 1] - r[i];
                        if (dir.sqrMagnitude < 1e-6f) continue;
                        if (!Project(z, r[i], dir.normalized, out float l, out float beyond)) continue;
                        // (not a road beside this one, a slip road, nor the junction past the line: a turn lane within 6 m of
                        // where it was taken to be, another approach's lanes within 3 m of its band)
                        float window = z.TurnOnly ? 6f : 3f;
                        if (beyond < -1.5f || beyond > 30f || l < z.From - window || l > z.To + window) continue;
                        if (beyond < best) { best = beyond; at = i; lat = l; }
                    }
                    if (at < 0 || best > 6f) continue;
                    if (z.TurnOnly && TurnOf(r, at) != arrow) continue;
                    lo = Mathf.Min(lo, lat); hi = Mathf.Max(hi, lat); n++;
                }
                if (n == 0) continue;
                float from = z.TurnOnly ? lo - 1.5f : Mathf.Min(z.From, lo - 1.5f), to = z.TurnOnly ? hi + 1.5f : Mathf.Max(z.To, hi + 1.5f);
                if (Mathf.Approximately(from, z.From) && Mathf.Approximately(to, z.To)) continue;
                sb.Append($"stage {s}{(z.TurnOnly ? $" ({arrow} arrow)" : "")} [{z.From:F1}, {z.To:F1}] -> [{from:F1}, {to:F1}] ({n} routes); ");
                z.From = from; z.To = to; changed++;
            }
        }
        report = sb.ToString();
        return changed;
    }

    /// <summary>Where a point heading <paramref name="dir"/> lies against the zone's line, its band aside: metres towards the
    /// kerb, and along from the stop line (positive before it); false where it is not beside the line, or heads another way.</summary>
    bool Project(Zone z, Vector2 pos, Vector2 dir, out float lateral, out float beyond)
    {
        lateral = beyond = 0f;
        var line = z.Line;
        float along0 = 0f;
        for (int j = 0; j + 1 < line.Length; j++)
        {
            var a = line[j]; var b = line[j + 1];
            float seg = Vector2.Distance(a, b);
            if (seg < 1e-3f) continue;
            var t = (a - b) / seg;
            float u = Vector2.Dot(pos - b, t);
            if (u < -2f || u > seg + 2f || Vector2.Dot(dir, t) < 0.5f) { along0 += seg; continue; }
            var kerb = new Vector2(t.y, -t.x) * (_leftHand ? -1f : 1f);
            lateral = Vector2.Dot(pos - b, kerb);
            beyond = along0 + seg - u - z.Stop;
            return true;
        }
        return false;
    }

    /// <summary>Which way a route turns after its point <paramref name="i"/> (more than 35° within 30 m), as a car takes its arrow.</summary>
    static CarTrafficLight.TurnArrow TurnOf(Vector2[] r, int i)
    {
        int j = Mathf.Min(r.Length - 2, i + 30);
        if (j <= i) return CarTrafficLight.TurnArrow.None;
        var a = r[i + 1] - r[i]; var b = r[j + 1] - r[j];
        float angle = Vector3.SignedAngle(new Vector3(a.x, 0f, a.y), new Vector3(b.x, 0f, b.y), Vector3.up);   // positive: to the right
        return angle < -35f ? CarTrafficLight.TurnArrow.Left : angle > 35f ? CarTrafficLight.TurnArrow.Right : CarTrafficLight.TurnArrow.None;
    }

    // ---- the avatars, shared by every junction
    struct Seen { public Vector2 pos, dir; public float speed; public bool driver; }
    static readonly List<Seen> _seen = new List<Seen>();
    static readonly Dictionary<PlayerAvatar, Vector2> _last = new Dictionary<PlayerAvatar, Vector2>();
    static readonly Dictionary<PlayerAvatar, Vector2> _now = new Dictionary<PlayerAvatar, Vector2>();
    static PlayerAvatar[] _avatars = new PlayerAvatar[0];
    static float _scanAt = -10f, _listAt = -10f;

    /// <summary>Look at the avatars again at the next question (tests: the time does not run in the editor).</summary>
    public static void Forget()
    {
        _scanAt = _listAt = -10f;
    }

    /// <summary>Forget the answers given at this time (tests).</summary>
    public void Reset()
    {
        for (int s = 0; s < _waitingAt.Length; s++) _waitingAt[s] = _comingAt[s] = -1f;
    }

    static void Scan()
    {
        float now = Time.time;
        if (now - _scanAt < 0.25f && now >= _scanAt) return;
        float dt = Mathf.Max(0.05f, now - _scanAt);
        _scanAt = now;
        if (now - _listAt > 1f || now < _listAt)
        {
            _listAt = now;
            _avatars = Object.FindObjectsByType<PlayerAvatar>(FindObjectsSortMode.None);
        }
        _seen.Clear();
        _now.Clear();
        foreach (var a in _avatars)
        {
            if (a == null || !a.enabled || !a.gameObject.activeInHierarchy || a.Type == AvatarType.Drone) continue;
            var t = a.transform;
            var p = new Vector2(t.position.x, t.position.z);
            var f = new Vector2(t.forward.x, t.forward.z);
            if (f.sqrMagnitude > 1e-6f) f.Normalize();
            float speed = 0f;
            var dir = f;
            if (a.Type == AvatarType.Driver && t.TryGetComponent<Rigidbody>(out var rb) && !rb.isKinematic)
            {
                var vel = rb.linearVelocity;
                speed = new Vector2(vel.x, vel.z).magnitude;
            }
            else if (_last.TryGetValue(a, out var before))
            {
                var d = p - before;
                speed = d.magnitude / dt;
                if (a.Type != AvatarType.Driver && speed > 0.1f) dir = d.normalized;
            }
            _now[a] = p;
            _seen.Add(new Seen { pos = p, dir = dir, speed = speed, driver = a.Type == AvatarType.Driver });
        }
        _last.Clear();
        foreach (var kv in _now) _last[kv.Key] = kv.Value;
    }
}
