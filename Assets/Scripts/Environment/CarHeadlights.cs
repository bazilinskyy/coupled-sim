using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Headlights that light the road at night (and by day in rain, snowfall, fog or a heavy sky at dusk): the nearest cars to the viewer (8 by default)
/// get two spot lights (low beam: about 40 m, aimed slightly down) and their front lights switched
/// on; the others keep only their glowing lamps. Called once a second by OsmMap (city maps) and
/// works on any scene through <see cref="Update"/>.
/// </summary>
public static class CarHeadlights
{
    public static int MaxCars = 8;
    public static float Range = 40f, SpotAngle = 70f, Intensity = 8f;

    static readonly Dictionary<Transform, Light[]> _lights = new Dictionary<Transform, Light[]>();
    static readonly List<Transform> _cars = new List<Transform>();

    /// <summary>Updates which cars have lit headlights; <paramref name="sunElevation"/> in degrees; <paramref name="poorLight"/>:
    /// rain, snowfall, fog or a heavy sky at dusk, when drivers switch on their dipped beams by day too.</summary>
    public static void Update(float sunElevation, bool poorLight = false)
    {
        bool night = sunElevation < 1f || poorLight;
        var at = EnvironmentController.Viewer;
        _cars.Clear();
        if (night)
        {
            foreach (var a in Object.FindObjectsByType<PlayerAvatar>())
                if (a.Type == AvatarType.Driver && a.GetComponent<TwoWheelerController>() == null) _cars.Add(a.transform);
            foreach (var c in Object.FindObjectsByType<TrafficCar>())
                if (c.GetComponent<TwoWheelerController>() == null && !_cars.Contains(c.transform)) _cars.Add(c.transform);
            _cars.Sort((x, y) => (x.position - at).sqrMagnitude.CompareTo((y.position - at).sqrMagnitude));
            if (_cars.Count > MaxCars) _cars.RemoveRange(MaxCars, _cars.Count - MaxCars);
        }
        var keep = new HashSet<Transform>(_cars);
        var drop = new List<Transform>();
        foreach (var kv in _lights) if (kv.Key == null || !keep.Contains(kv.Key)) drop.Add(kv.Key);
        foreach (var t in drop)
        {
            if (_lights.TryGetValue(t, out var ls)) foreach (var l in ls) if (l != null) Object.Destroy(l.gameObject);
            if (!night && t != null && t.TryGetComponent<PlayerAvatar>(out var av) && av.frontLights != null) av.frontLights.SetActive(false);
            _lights.Remove(t);
        }
        foreach (var t in _cars)
        {
            if (_lights.ContainsKey(t)) continue;
            _lights[t] = Add(t);
            var avatar = t.GetComponent<PlayerAvatar>();
            if (avatar != null && avatar.frontLights != null) avatar.frontLights.SetActive(true);
        }
        // the participants' cars' tail lamps, with the headlights
        foreach (var a in Object.FindObjectsByType<PlayerAvatar>())
            if (a.Type == AvatarType.Driver && a.stopLights != null && a.GetComponent<TrafficCar>() == null)
                TailLamps.For(a).Night = night;
    }

    /// <summary>
    /// A participant's car's tail lamps: a dimmer copy of its brake lamps, lit at night while the brake lamps are not (the
    /// cars have brake lamps only, lit when braking: the participant's car drove at night with dark rear lamps; the traffic's
    /// look lit, as it brakes and stands so often). The brake lamps themselves stay as they were (logs and replays use them).
    /// </summary>
    public class TailLamps : MonoBehaviour
    {
        public bool Night;
        GameObject _brake, _tail;

        public static TailLamps For(PlayerAvatar a)
        {
            if (a.TryGetComponent<TailLamps>(out var t)) return t;
            t = a.gameObject.AddComponent<TailLamps>();
            t._brake = a.stopLights;
            t._tail = Object.Instantiate(a.stopLights, a.stopLights.transform.parent, false);
            t._tail.name = "TailLamps";
            foreach (var c in t._tail.GetComponentsInChildren<Transform>(true)) if (c.name.StartsWith("Flare") || c.GetComponent<Light>() != null) c.gameObject.SetActive(false);
            var mpb = new MaterialPropertyBlock();
            foreach (var r in t._tail.GetComponentsInChildren<Renderer>(true))
            {
                var m = r.sharedMaterial; if (m == null) continue;
                r.GetPropertyBlock(mpb);
                if (m.HasProperty("_EmissionColor")) mpb.SetColor("_EmissionColor", m.GetColor("_EmissionColor") * 0.35f);
                if (m.HasProperty("_BaseColor")) mpb.SetColor("_BaseColor", m.GetColor("_BaseColor") * 0.6f);
                r.SetPropertyBlock(mpb);
            }
            t._tail.SetActive(false);
            return t;
        }

        void LateUpdate()
        {
            if (_tail == null || _brake == null) return;
            bool on = Night && !_brake.activeSelf;
            if (_tail.activeSelf != on) _tail.SetActive(on);
        }

        void OnDestroy() { if (_tail != null) Object.Destroy(_tail); }
    }

    static Light[] Add(Transform car)
    {
        // the front of the car from its colliders (renderers include light beams)
        float front = 1.8f, halfWidth = 0.7f, height = 0.65f;
        foreach (var col in car.GetComponentsInChildren<Collider>())
        {
            if (col.isTrigger || col is WheelCollider) continue;
            var b = col.bounds;
            var f = car.InverseTransformPoint(b.center + car.forward * b.extents.magnitude);
            front = Mathf.Max(front, Mathf.Min(f.z, 3f));
        }
        var lights = new Light[2];
        for (int i = 0; i < 2; i++)
        {
            var go = new GameObject(i == 0 ? "Headlight left" : "Headlight right");
            go.transform.SetParent(car, false);
            go.transform.localPosition = new Vector3((i == 0 ? -1 : 1) * halfWidth, height, front);
            go.transform.localRotation = Quaternion.Euler(6f, 0f, 0f);
            var l = go.AddComponent<Light>();
            l.type = LightType.Spot;
            l.range = Range;
            l.spotAngle = SpotAngle;
            l.innerSpotAngle = SpotAngle * 0.5f;
            l.intensity = Intensity;
            l.color = new Color(1f, 0.96f, 0.88f);
            l.shadows = LightShadows.None;
            l.renderMode = LightRenderMode.ForcePixel;
            lights[i] = l;
        }
        return lights;
    }
}
