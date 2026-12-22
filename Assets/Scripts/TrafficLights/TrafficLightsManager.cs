using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System;

[Serializable]
public struct TrafficLightEvent
{
    //miningful description of cycle event
    public string name;
    //time that has to pass since previous event before activating this event
    public float deltaTime;

    //sections on which state change will be applied on
    public CarSection[] carSections;
    public PedestrianSection[] pedestrianSections;

    //state to be set on the carSections and pedestrainSections
    public LightState state; 
}

public enum LightState
{
    GREEN,
    BLINK_GREEN,
    RED,
    YELLOW,
    RED_AND_YELLOW,
    LOOP_BACK
}

//defines and executes traffic light cycle described as a sequence of TrafficLightEvents
public class TrafficLightsManager : MonoBehaviour
{

    [SerializeField]
    private TrafficLightEvent[] initialStreetLightSetup;
    [SerializeField]
    private TrafficLightEvent[] streetLightEvents;
    public int CurrentIndex = 0;
    public float CurrentTimer = 0;
    bool initialized = false;

    public void UpdateHost(List<int> initiallyTriggeredEvents, List<int> triggeredEvents)
    {
        if (!initialized)
        {
            if (initialStreetLightSetup != null)
            {
                for (int i = 0; i < initialStreetLightSetup.Length; i++)
                {
                    initiallyTriggeredEvents.Add(i);
                    TriggerEvent(i, true);
                }
            }
            initialized = true;
        }
        if (streetLightEvents == null || streetLightEvents.Length == 0) return;
        if (_stageCount > 0) { StepActuated(Time.deltaTime, Time.time, triggeredEvents); return; }

        int guard = 0;
        int maxSteps = streetLightEvents.Length * 2;
        while (CurrentIndex >= 0 && CurrentIndex < streetLightEvents.Length && CurrentTimer >= streetLightEvents[CurrentIndex].deltaTime && guard++ < maxSteps)
        {
            triggeredEvents.Add(CurrentIndex);
            TriggerEvent(CurrentIndex, false);
            CurrentTimer -= Mathf.Max(0f, streetLightEvents[CurrentIndex].deltaTime);
            CurrentIndex++;
            if (CurrentIndex >= streetLightEvents.Length)
            {
                CurrentIndex = 0;
            }
        }

        CurrentTimer += Time.deltaTime;
    }

    /// <summary>Sets the cycle from code (e.g. the traffic lights of a city map); <paramref name="startTimer"/> is the time already spent in the first event's wait.</summary>
    public void Configure(TrafficLightEvent[] initial, TrafficLightEvent[] events, float startTimer = 0f)
    {
        initialStreetLightSetup = initial;
        streetLightEvents = events;
        CurrentIndex = 0;
        CurrentTimer = startTimer;
        _stageCount = 0;
        initialized = false;
    }

    // ---- vehicle-actuated control (city maps): stages of green, and the events of the change from each stage to each
    // other one; the host picks the next stage from the traffic waiting for it

    /// <summary>Actuated control: whether vehicles or pedestrians wait for (or approach) a stage's green.</summary>
    public Func<int, bool> Waiting;
    /// <summary>Actuated control: whether vehicles still come on a stage's green (it is not wasted: no gap yet).</summary>
    public Func<int, bool> Coming;
    int _stageCount, _stage, _target = -1, _transitionEnd;
    int[] _transitionStart, _transitionEndAt;
    float[] _minGreen, _maxGreen, _fixedGreen;
    float _green, _nextLook;
    /// <summary>The stage that has green (or is changing to <see cref="Target"/>).</summary>
    public int Stage => _stage;
    public int Target => _target;
    public float GreenTime => _green;
    /// <summary>-debugTraffic counts: changes of stage, of them ended by a gap in the traffic, by the maximum green, and
    /// returns to the main road's green with no one waiting.</summary>
    public static int Changes, GapOuts, MaxOuts, ReturnsToMain;
    /// <summary>-debugTraffic times (s) over all junctions: each green as it ended; each wait for a stage's green, from
    /// when the first vehicle or pedestrian waited for it (on fixed time: from the end of its last green, amber and
    /// all-red included) to the green; and each cycle of the main road's stage, from one green to the next.</summary>
    public static readonly List<float> GreenTimes = new List<float>(), StageWaits = new List<float>(), MainCycles = new List<float>();
    float[] _endedAt, _waitingSince;
    float _mainGreenAt = -1f, _now;

    /// <summary>-debugTraffic: the median, 90th percentile and longest of the green, wait and cycle times so far.</summary>
    public static string TimesReport()
    {
        string Of(List<float> l)
        {
            if (l.Count == 0) return "none";
            var v = new List<float>(l); v.Sort();
            return $"{v.Count}, median {v[v.Count / 2]:F0} s, 90% {v[Mathf.Min(v.Count - 1, (int)(v.Count * 0.9f))]:F0} s, longest {v[v.Count - 1]:F0} s";
        }
        return $"greens {Of(GreenTimes)}; waits for green {Of(StageWaits)}; main-road cycles {Of(MainCycles)}";
    }

    /// <summary>
    /// Actuated control: <paramref name="stages"/> stages, stage 0 the main road's (where the junction rests while no one
    /// waits elsewhere); the events of the change from stage s to stage t are events[start[s * stages + t] ..
    /// end[s * stages + t]), the first of them at the decision. Without <see cref="Waiting"/> and <see cref="Coming"/> the stages run in turn with
    /// <paramref name="fixedGreen"/>. <paramref name="startGreen"/>: the time stage 0 has had green already.
    /// </summary>
    public void ConfigureActuated(TrafficLightEvent[] initial, TrafficLightEvent[] events, int stages, int[] start, int[] end,
        float[] minGreen, float[] maxGreen, float[] fixedGreen, float startGreen = 0f)
    {
        initialStreetLightSetup = initial;
        streetLightEvents = events;
        _stageCount = stages;
        _transitionStart = start; _transitionEndAt = end;
        _minGreen = minGreen; _maxGreen = maxGreen; _fixedGreen = fixedGreen;
        _stage = 0; _target = -1; _green = startGreen; _nextLook = 0f;
        CurrentIndex = 0; CurrentTimer = 0f;
        initialized = false;
    }

    /// <summary>Actuated control: <paramref name="dt"/> seconds on, at <paramref name="now"/> (the host's update; tests call it directly).</summary>
    public void StepActuated(float dt, float now, List<int> triggeredEvents)
    {
        if (_target >= 0)
        {
            _now = now;
            CurrentTimer += dt;
            RunTransition(triggeredEvents);
            return;
        }
        _now = now;
        _green += dt;
        if (_green < _minGreen[_stage] || _stageCount < 2) return;
        int next;
        if (Waiting == null || Coming == null)
            next = _green >= _fixedGreen[_stage] ? (_stage + 1) % _stageCount : -1;
        else
        {
            if (now < _nextLook) return;
            _nextLook = now + 0.5f;
            next = -1;
            if (TrafficCar.DebugTraffic && _waitingSince == null) { _waitingSince = new float[_stageCount]; for (int k = 0; k < _stageCount; k++) _waitingSince[k] = -1f; }
            for (int k = 1; k < _stageCount; k++)
            {
                int st = (_stage + k) % _stageCount;
                if (next >= 0 && _waitingSince == null) break;
                bool waits = Waiting(st);
                if (waits && next < 0) next = st;
                if (_waitingSince != null && waits && _waitingSince[st] < 0f) _waitingSince[st] = now;
            }
            if (next < 0)
            {
                // no one waits elsewhere: the green stays, a side road's until its traffic has gone, then back to the main road
                if (_stage == 0 || Coming(_stage)) return;
                next = 0;
                ReturnsToMain++;
            }
            else if (_green >= _maxGreen[_stage]) MaxOuts++;
            else if (!Coming(_stage)) GapOuts++;
            else return;
        }
        if (next < 0) return;
        Changes++;
        GreenTimes.Add(_green);
        if (_endedAt == null || _endedAt.Length != _stageCount) { _endedAt = new float[_stageCount]; for (int k = 0; k < _stageCount; k++) _endedAt[k] = -1f; }
        _endedAt[_stage] = now;
        _target = next;
        CurrentIndex = _transitionStart[_stage * _stageCount + next];
        _transitionEnd = _transitionEndAt[_stage * _stageCount + next];
        CurrentTimer = 0f;
        RunTransition(triggeredEvents);
    }

    void RunTransition(List<int> triggeredEvents)
    {
        while (CurrentIndex < _transitionEnd && CurrentTimer >= streetLightEvents[CurrentIndex].deltaTime)
        {
            triggeredEvents.Add(CurrentIndex);
            TriggerEvent(CurrentIndex, false);
            CurrentTimer -= Mathf.Max(0f, streetLightEvents[CurrentIndex].deltaTime);
            CurrentIndex++;
        }
        if (CurrentIndex >= _transitionEnd)
        {
            _stage = _target;
            _target = -1;
            if (_waitingSince != null) { if (_waitingSince[_stage] >= 0f) StageWaits.Add(_now - _waitingSince[_stage]); _waitingSince[_stage] = -1f; }
            else if (Waiting == null && _endedAt != null && _endedAt.Length == _stageCount && _endedAt[_stage] >= 0f) StageWaits.Add(_now - _endedAt[_stage]);
            if (_stage == 0) { if (_mainGreenAt >= 0f) MainCycles.Add(_now - _mainGreenAt); _mainGreenAt = _now; }
            _green = CurrentTimer;
            CurrentTimer = 0f;
        }
    }

    public void TriggerEvent(int idx, bool initialSetup)
    {
        if (initialSetup)
        {
            ChangeCarLightsState(ref initialStreetLightSetup[idx]);
            ChangePedestrianLightsState(ref initialStreetLightSetup[idx]);
        } else {
            ChangeCarLightsState(ref streetLightEvents[idx]);
            ChangePedestrianLightsState(ref streetLightEvents[idx]);
        }
    }

    private void ChangeCarLightsState(ref TrafficLightEvent streetLightEvent)
    {
        if (streetLightEvent.carSections == null || streetLightEvent.carSections.Length == 0)
        {
            return;
        }

        foreach (CarSection section in streetLightEvent.carSections)
        {
            foreach (CarTrafficLight light in section.carStreetLights)
            {
                switch (streetLightEvent.state)
                {
                    case LightState.GREEN:
                        light.TurnGreen();
                        break;

                    case LightState.YELLOW:
                        light.TurnYellow();
                        break;

                    case LightState.RED:
                        light.TurnRed();
                        break;

                    case LightState.RED_AND_YELLOW:
                        light.TurnRedAndYellow();
                        break;

                    case LightState.LOOP_BACK:
                        break;
                }
            }
        }
    }

    private void ChangePedestrianLightsState(ref TrafficLightEvent streetLightEvent)
    {
        if (streetLightEvent.pedestrianSections == null || streetLightEvent.pedestrianSections.Length == 0)
        {
            return;
        }
        foreach (PedestrianSection section in streetLightEvent.pedestrianSections)
        {
            foreach (PedestrianTrafficLight light in section.pedestrianLights)
            {
                switch (streetLightEvent.state)
                {
                    case LightState.GREEN:
                        light.TurnGreen();
                        break;
                    case LightState.RED:
                        light.TurnRed();
                        break;

                    case LightState.BLINK_GREEN:
                        light.TurnBlink();
                        break;
                    case LightState.LOOP_BACK:
                        break;
                }
            }
        }
    }

}
