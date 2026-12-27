using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// -debugRepeat [FILE]: where two runs of one drive part. A line "RepeatLog: t=..." in the log every second of game time,
/// from the scene's first frame: the frame, the physics step, how many vehicles, riders, walkers, animals and signal heads
/// there are and a checksum of each kind's state (places to a mm, speeds to a mm/s, the heads' lights), and one of Unity's
/// shared random numbers. Two runs that repeat give the same lines; the first line that differs says when they part, and
/// the checksum that differs in it what parts first. With a FILE, every one of them is written there each frame too, to see
/// which one it is. Nothing here changes the run: no random number is drawn and nothing is moved.
/// </summary>
[DefaultExecutionOrder(32000)]
public class RepeatLog : MonoBehaviour
{
    /// <summary>A sum over the agents of a hash of each one's name and state: the same in whatever order they come.</summary>
    public struct Checksum
    {
        public int Count; public uint Sum;
        public void Add(string name, Vector3 at, float speed, int state = 0)
        {
            uint h = 2166136261;
            foreach (char c in name) h = (h ^ c) * 16777619;
            foreach (int v in new[] { Mm(at.x), Mm(at.y), Mm(at.z), Mm(speed), state }) for (int b = 0; b < 32; b += 8) h = (h ^ (uint)((v >> b) & 255)) * 16777619;
            Count++; Sum += h;
        }
        static int Mm(float v) => float.IsNaN(v) ? int.MinValue : Mathf.RoundToInt(v * 1000f);
        public override string ToString() => $"{Count}/{Sum:x8}";
    }

    static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    StreamWriter _all;
    int _second = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        int i = Array.IndexOf(CommandLine.Args, "-debugRepeat");
        if (i < 0 || FindAnyObjectByType<RepeatLog>() != null) return;
        var go = new GameObject("Repeat log");
        DontDestroyOnLoad(go);
        var log = go.AddComponent<RepeatLog>();
        if (i + 1 < CommandLine.Args.Length && !CommandLine.Args[i + 1].StartsWith("-")) log._all = new StreamWriter(CommandLine.Args[i + 1]);
    }

    void OnDestroy() { _all?.Dispose(); _all = null; }

    void LateUpdate()
    {
        bool line = (int)Time.time != _second;
        if (!line && _all == null) return;
        _second = (int)Time.time;
        Checksum cars = default, riders = default, own = default, walkers = default, animals = default, heads = default;
        if (_all != null) _all.WriteLine(string.Format(Ci, "frame {0} t={1:R} dt={2:R} fixed={3:R} random {4}", Time.frameCount, Time.time, Time.deltaTime, Time.fixedTime, RandomState()));
        foreach (var a in FindObjectsByType<PlayerAvatar>())
        {
            if (a == null || a.GetComponent<AIPedestrian>() != null) continue;
            a.TryGetComponent<TrafficCar>(out var tc);
            a.TryGetComponent<Rigidbody>(out var rb);
            float v = tc != null ? tc.Speed : rb != null ? rb.linearVelocity.magnitude : 0f;
            string kind;
            if (tc == null) { own.Add(a.name, a.transform.position, v); kind = "own"; }
            else if (tc.IsRider) { riders.Add(a.name, a.transform.position, v); kind = "rider"; }
            else { cars.Add(a.name, a.transform.position, v); kind = "car"; }
            Write(kind, a.name, a.transform.position, v, tc != null ? tc.LeaderDescription : "");
        }
        foreach (var p in AIPedestrian.Active) if (p != null) { walkers.Add(p.name, p.transform.position, 0f); Write("walker", p.name, p.transform.position, 0f, ""); }
        foreach (var n in AnimalAgent.All) if (n != null) { animals.Add(n.name, n.transform.position, 0f); Write("animal", n.name, n.transform.position, 0f, ""); }
        foreach (var l in FindObjectsByType<CarTrafficLight>()) { heads.Add("car", l.transform.position, 0f, (int)l.State); Write("head", l.State.ToString(), l.transform.position, 0f, ""); }
        foreach (var l in FindObjectsByType<PedestrianTrafficLight>()) { heads.Add("ped", l.transform.position, 0f, (int)l.State); Write("head", l.State.ToString(), l.transform.position, 0f, ""); }
        if (line)
            Debug.Log(string.Format(Ci, "RepeatLog: t={0:F3} frame {1} physics {2:F3} own {3} cars {4} riders {5} walkers {6} animals {7} signals {8} random {9}",
                Time.time, Time.frameCount, Time.fixedTime, own, cars, riders, walkers, animals, heads, RandomState()));
    }

    void Write(string kind, string name, Vector3 at, float v, string what) =>
        _all?.WriteLine(string.Format(Ci, "{0};{1};{2:F4};{3:F4};{4:F4};{5:F4};{6}", kind, name, at.x, at.y, at.z, v, what));

    /// <summary>The state of UnityEngine.Random, without drawing from it.</summary>
    static string RandomState()
    {
        uint h = 2166136261;
        foreach (char c in JsonUtility.ToJson(UnityEngine.Random.state)) h = (h ^ c) * 16777619;
        return h.ToString("x8");
    }
}
