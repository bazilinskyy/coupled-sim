using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityStandardAssets.Utility;

/// <summary>
/// Background traffic on city maps without SUMO: lane routes across the map (<see cref="CoupledSim.Maps.MapRoutes"/>) driven by
/// <see cref="TrafficCar"/> (a car-following model; stops at red lights, for pedestrians and animals). A car that
/// reaches the end of its route, at the map's edge, starts again at its beginning (also at the edge) when that is
/// clear. Runs on the host when the map has no SUMO traffic (SUMO not installed), or always with -mapTraffic.
/// Also the participant's <b>autopilot</b> (-autopilot [km/h], trial parameter autopilot): the participant's car
/// drives itself along the route nearest to it, with the automated driving of the AV (<see cref="AutomatedDriving"/>,
/// TrafficModel mode), e.g. for demonstrations and videos.
/// Command line: -mapTraffic cars-per-km (0: none), -autopilot [km/h]; trial parameters mapTraffic, autopilot.
/// </summary>
public class MapTraffic : CarSpawnerBase, IExperimentModifier
{
    [Tooltip("Cars per km of route lane in an average city by day (times the city's CROWD factor and the time of day's; trial parameter mapTraffic sets it as it is).")]
    public float CarsPerKm = 20f;
    [Tooltip("At most this many vehicles, those nearest the participants.")]
    public int MaxCars = 150;
    [Tooltip("Cyclists per km of route in an average country (times its cycling factor: the Netherlands 3; trial parameter cyclistsPerKm).")]
    public float CyclistsPerKm = 8f;
    public int MaxCyclists = 100;
    [Tooltip("Pedestrians per km of pavement in an average city (times its CROWD factor; trial parameter pedestriansPerKm).")]
    public float PedestriansPerKm = 24f;
    public int MaxPedestrians = 100;
    [Tooltip("Share of the pedestrians whose walk goes over the road at one of the map's crossings and back.")]
    [Range(0f, 1f)] public float CrossingShare = 0.3f;
    [Tooltip("Unmarked crossings between the junctions of quiet streets (30 km/h and under), where people cross wherever they like (trial parameter midBlock=0 to switch off).")]
    public bool MidBlockCrossings = true;
    [Tooltip("Share of the vehicles that are buses (on routes they can drive; trial parameter busShare).")]
    [Range(0f, 0.5f)] public float BusShare = 0.04f;
    [Tooltip("Now and then an ambulance or a police car of the traffic drives to a call, blue lights and siren on, and the traffic gives way to it: the first 1-4 min after the start, one at a time for 1.5-3 min, 4-8 min apart. Off unless a trial asks for it: trial parameter emergency=1 (or emergency=N for the first call N s after the start; emergency=0 off).")]
    public bool EmergencyCalls = false;
    float _firstCall = -1f;
    /// <summary>-debugTraffic: calls emergency vehicles were sent on.</summary>
    public static int CallsSent;
    [Tooltip("Delivery and post vans stop now and then in town streets for a minute or two, hazard lights on, and the traffic goes round them (trial parameter deliveries=0 to switch off).")]
    public bool DeliveryStops = true;
    [Tooltip("One ordinary car in sixteen pulls up at the kerb now and then for 15-60 s, in town where a van may stop to deliver, signalling, and pulls out once nothing comes past it (trial parameter kerbstops=0 to switch off; deliveries=N sets when they first look for a place too).")]
    public bool KerbStops = true;
    [Tooltip("auto (by the time of day: a weekday's hourly curves, MapTraffic.HourlyFactors; normal without one), normal, quiet, rush, night (trial parameter traffic).")]
    public string TrafficPreset = "auto";
    [Tooltip("Scale cars and pedestrians by the city's figures in CROWD (trial parameter crowd=0 to switch off).")]
    public bool UseCrowd = true;
    /// <summary>The trial's time of day (time=HH:MM), for the auto preset; negative: not given.</summary>
    public float HourOfDay = -1f;
    bool _setCars, _setCyclists, _setPedestrians, _setBus, _setMax;
    [Tooltip("Share of the cyclists that are road racing cyclists (AIRaceBicycle): on the carriageway near the kerb, at 28-38 km/h.")]
    [Range(0f, 1f)] public float RaceCyclistShare = 0.1f;
    /// <summary>Road speed limit (km/h) up to which a race cyclist rides on the carriageway; beside faster roads it takes the
    /// cycle path (in the Netherlands one beside such a road is nearly always compulsory, the blue sign G11).</summary>
    public const float RaceOnRoadUpToKmh = 50f;
    public float DesiredSpeedKmh = 40f, DesiredSpeedSdKmh = 6f;
    [Tooltip("Car prefabs (each in NetworkingManager ➡️ AI Car System ➡️ Prefabs); empty: SUMO's car list or the AI car system's prefabs.")]
    public AICar[] CarPrefabs;
    public Color[] Colors = { Color.white, Color.black, new Color(0.6f, 0.6f, 0.62f), new Color(0.55f, 0.05f, 0.05f), new Color(0.1f, 0.2f, 0.5f), new Color(0.75f, 0.75f, 0.75f), new Color(0.2f, 0.3f, 0.25f) };
    public int Seed = 3;
    [Tooltip("Participant's autopilot speed (km/h); 0: off.")]
    public float AutopilotKmh;
    /// <summary>The autopilot's speed was given (-autopilot 50): it keeps it everywhere; else it follows the speed limits on fast roads.</summary>
    public bool AutopilotFixed;
    /// <summary>"lat,lon": the autopilot drives there by the quickest route (trial parameter destination, -destination).</summary>
    public string Destination;
    List<CoupledSim.Maps.MapRoutes.RoadLine> _lines, _rideLines;
    WaypointCircuit _autopilotRoute;
    float _autopilotFrom;
    /// <summary>The way the participant on the autopilot will go (car, rider or pedestrian): points every 20 m of its next
    /// 1.2 km, each with a handicap of 0.3 m for every metre to go (NearParticipants).</summary>
    readonly List<(Vector3 at, float handicap)> _wayAhead = new List<(Vector3, float)>();

    /// <summary>
    /// How near a place is to the participants (squared metres), for placing the traffic, cyclists and pedestrians nearest
    /// first: the distance to the nearest participant, or with a participant on the autopilot to a point of its way ahead
    /// plus 0.3 m for every metre it has to go to get there, so they are where it will be in the next minute too, not only
    /// where it starts: a rush hour stays a rush hour along the way (cyclists placed only round a car's start were all
    /// behind it after 20 s on De Zaale in Eindhoven).
    /// </summary>
    float NearParticipants(Vector3 q, List<Vector3> players)
    {
        float b = float.MaxValue;
        foreach (var c in players) b = Mathf.Min(b, (c - q).magnitude);
        foreach (var (c, h) in _wayAhead) if (h < b) b = Mathf.Min(b, (c - q).magnitude + h);
        return b * b;
    }

    void SetWayAhead(List<Vector3> path, int from)
    {
        _wayAhead.Clear();
        float s = 0f, next = 20f;
        for (int i = Mathf.Max(0, from) + 1; i < path.Count && s <= 1200f; i++)
        {
            s += Vector3.Distance(path[i - 1], path[i]);
            if (s >= next) { _wayAhead.Add((path[i], 0.3f * s)); next = s + 20f; }
        }
    }

    public static MapTraffic Current { get; private set; }
    public readonly List<WaypointCircuit> Routes = new List<WaypointCircuit>();
    public readonly List<TrafficCar> Cars = new List<TrafficCar>();
    bool _forced;

    protected override bool HasValidSpawnParams => true;

    /// <summary>Host: on city maps, the map traffic (made here unless the experiment has one).</summary>
    public static void Ensure(AICarSyncSystem sync)
    {
        if (OsmMap.Current == null || Current != null) return;
        var go = new GameObject("Map traffic");
        var t = go.AddComponent<MapTraffic>();
        t.ApplyCommandLine();
        t.Init(sync);
    }

    /// <summary>Clients: only the autopilot of their own participant (-autopilot; the host runs the traffic).</summary>
    public static void EnsureLocalAutopilot()
    {
        if (OsmMap.Current == null || Current != null || Array.IndexOf(CommandLine.Args, "-autopilot") < 0) return;
        var t = new GameObject("Map routes (autopilot)").AddComponent<MapTraffic>();
        t.ApplyCommandLine();
        t.CarsPerKm = 0f; t._forced = false;
        t.StartCoroutine(t.SpawnCoroutine());
    }

    void Awake() => Current = this;
    void OnDestroy() { if (Current == this) Current = null; }

    void ApplyCommandLine()
    {
        var args = CommandLine.Args;
        var ci = CultureInfo.InvariantCulture;
        int i = Array.IndexOf(args, "-mapTraffic");
        if (i >= 0) { _forced = true; if (i + 1 < args.Length && float.TryParse(args[i + 1], NumberStyles.Float, ci, out var d)) CarsPerKm = d; }
        i = Array.IndexOf(args, "-autopilot");
        // -autopilot: 35 km/h in town and the speed limit on faster roads (a motorway); -autopilot 50: always 50 km/h
        if (i >= 0)
        {
            float k = 0f;
            AutopilotFixed = i + 1 < args.Length && float.TryParse(args[i + 1], NumberStyles.Float, ci, out k);
            AutopilotKmh = AutopilotFixed ? k : 35f;
        }
        i = Array.IndexOf(args, "-destination");
        if (i >= 0 && i + 1 < args.Length) Destination = args[i + 1];
        // (-cyclistsPerKm 20, -pedestriansPerKm 40, -busShare 0.1, -raceCyclistShare 0.2, -maxCars 200, -maxCyclists,
        // -maxPedestrians, -traffic rush, -crowd 0: as the trial parameters of those names; -trafficSeed 7: another layout
        // of the traffic, for testing a change on more than one)
        for (int a = 0; a + 1 < args.Length; a++)
            if (args[a].StartsWith("-") && Set(args[a].Substring(1), args[a + 1])) a++;
        var nm = NetworkingManager.Instance;
        var trial = nm != null && nm.trials != null && nm.trials.Length > 0 ? nm.trials[Mathf.Clamp(nm.CurrentTrial, 0, nm.trials.Length - 1)] : null;
        if (trial?.experimentParameters != null) SetParameter(trial.experimentParameters);
    }

    public void SetParameter(NetworkingManager.ExperimentParameter[] ps)
    {
        var ci = CultureInfo.InvariantCulture;
        foreach (var p in ps)
        {
            var n = p.name.ToLowerInvariant();
            if (n == "maptraffic" && float.TryParse(p.value, NumberStyles.Float, ci, out var d)) { CarsPerKm = d; _forced = true; _setCars = true; }
            if (n == "autopilot" && float.TryParse(p.value, NumberStyles.Float, ci, out var k)) { AutopilotKmh = k; AutopilotFixed = true; }
            if (n == "destination") Destination = p.value;
            Set(p.name, p.value);
        }
    }

    /// <summary>The density parameters by name (any case; trial parameters and command line): cyclistsPerKm,
    /// pedestriansPerKm, busShare, raceCyclistShare, maxCars, maxCyclists, maxPedestrians, traffic, crowd, time.
    /// False for any other name.</summary>
    bool Set(string name, string value)
    {
        var ci = CultureInfo.InvariantCulture;
        bool F(out float v) => float.TryParse(value, NumberStyles.Float, ci, out v);
        switch (name.ToLowerInvariant())
        {
            case "cyclistsperkm": if (F(out var c)) { CyclistsPerKm = c; _setCyclists = true; } return true;
            case "trafficseed": if (F(out var sd)) Seed = (int)sd; return true;
            case "pedestriansperkm": if (F(out var pd)) { PedestriansPerKm = pd; _setPedestrians = true; } return true;
            case "busshare": if (F(out var b)) { BusShare = Mathf.Clamp(b, 0f, 0.5f); _setBus = true; } return true;
            case "racecyclistshare": if (F(out var r)) RaceCyclistShare = Mathf.Clamp01(r); return true;
            case "maxcars": if (F(out var mc)) { MaxCars = Mathf.Max(0, (int)mc); _setMax = true; } return true;
            case "maxcyclists": if (F(out var my)) { MaxCyclists = Mathf.Max(0, (int)my); _setMax = true; } return true;
            case "maxpedestrians": if (F(out var mp)) { MaxPedestrians = Mathf.Max(0, (int)mp); _setMax = true; } return true;
            case "traffic": TrafficPreset = value.Trim().ToLowerInvariant(); return true;
            case "midblock": MidBlockCrossings = !(value == "0" || value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)); return true;
            case "emergency":
                if (value == "0" || value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)) EmergencyCalls = false;
                else { EmergencyCalls = true; if (F(out var fc) && fc > 1f) _firstCall = fc; }
                return true;
            case "kerbstops":
                KerbStops = !(value == "0" || value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase));
                return true;
            case "deliveries":
                DeliveryStops = !(value == "0" || value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase));
                if (DeliveryStops && F(out var fl) && fl > 1f) TrafficCar.FirstDeliveryLook = fl;
                return true;
            case "crowd": UseCrowd = !(value == "0" || value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)); return true;
            case "time":
                var hm = value.Split(':');
                if (hm.Length >= 2 && float.TryParse(hm[0], NumberStyles.Float, ci, out var h) && float.TryParse(hm[1], NumberStyles.Float, ci, out var m)) HourOfDay = h + m / 60f;
                return false;   // (also the environment's)
        }
        return false;
    }

    /// <summary>The preset in force: the one asked for, or by the time of day (auto).</summary>
    public string PresetNow()
    {
        if (TrafficPreset != "auto") return TrafficPreset;
        if (HourOfDay < 0f) return "normal";
        if ((HourOfDay >= 7f && HourOfDay < 9.5f) || (HourOfDay >= 16f && HourOfDay < 18.5f)) return "rush";
        if (HourOfDay >= 22f || HourOfDay < 6f) return "night";
        return "normal";
    }

    // a weekday in a city, hour by hour against the daytime average (1): cars from urban traffic counts (the morning peak
    // at 08:00, the evening one at 17:00, a fifth of the day's at night); cyclists with sharper peaks (school and work:
    // 08:00 and 17:00, few at night); pedestrians through the day to the evening, most at lunchtime and after work; buses
    // by their timetables (none between 01:00 and 05:00, more often at the peaks)
    static readonly float[] CarsByHour = { 0.25f, 0.15f, 0.1f, 0.1f, 0.15f, 0.35f, 0.75f, 1.45f, 1.6f, 1.2f, 1f, 1f, 1.05f, 1.05f, 1.05f, 1.2f, 1.5f, 1.6f, 1.3f, 0.95f, 0.75f, 0.6f, 0.5f, 0.35f };
    static readonly float[] CyclistsByHour = { 0.06f, 0.03f, 0.02f, 0.02f, 0.03f, 0.1f, 0.35f, 1.8f, 2.5f, 1.2f, 0.9f, 0.9f, 1.1f, 1f, 1f, 1.4f, 2f, 2.3f, 1.4f, 0.8f, 0.6f, 0.45f, 0.3f, 0.15f };
    static readonly float[] PedestriansByHour = { 0.2f, 0.12f, 0.08f, 0.06f, 0.08f, 0.15f, 0.35f, 0.8f, 1.2f, 1f, 1.1f, 1.3f, 1.5f, 1.5f, 1.4f, 1.4f, 1.5f, 1.5f, 1.3f, 1.05f, 0.85f, 0.65f, 0.45f, 0.3f };
    static readonly float[] BusesByHour = { 0.3f, 0f, 0f, 0f, 0f, 0.3f, 0.8f, 1.8f, 1.8f, 1.2f, 1f, 1f, 1f, 1f, 1f, 1.2f, 1.8f, 1.8f, 1.2f, 0.8f, 0.6f, 0.6f, 0.5f, 0.4f };

    /// <summary>Cars, cyclists, pedestrians and buses at <paramref name="hour"/> (0-24, fractions eased between the
    /// hours' figures, each figure the middle of its hour) against the daytime average.</summary>
    public static (float cars, float cyclists, float pedestrians, float buses) HourlyFactors(float hour)
    {
        float h = ((hour % 24f) + 24f) % 24f - 0.5f;
        int i0 = ((int)Mathf.Floor(h) + 24) % 24, i1 = (i0 + 1) % 24;
        float t = Mathf.SmoothStep(0f, 1f, h - Mathf.Floor(h));
        float L(float[] a) => Mathf.Lerp(a[i0], a[i1], t);
        return (L(CarsByHour), L(CyclistsByHour), L(PedestriansByHour), L(BusesByHour));
    }

    /// <summary>
    /// Fewer people ride and walk in rain and snow: cyclists and pedestrians by the weather, against a dry day. In Montreal's
    /// counts rain took a quarter to a half off cycling by the hour, the heavier the more (Miranda-Moreno and Nosal, 2011),
    /// and snow more than rain (Nordic and Canadian winter counts: half or less on a snowy day); walking falls less, by a
    /// tenth to a third. Cars as on a dry day (drivers' trips change little; some riders take the car).
    /// </summary>
    public static (float cyclists, float pedestrians) WeatherFactors(Weather w) => w switch
    {
        Weather.Overcast => (0.95f, 1f),
        Weather.LightRain => (0.75f, 0.9f),
        Weather.HeavyRain => (0.5f, 0.7f),
        Weather.Fog => (0.9f, 1f),
        Weather.LightSnow => (0.5f, 0.85f),
        Weather.HeavySnow => (0.25f, 0.65f),
        _ => (1f, 1f),
    };

    /// <summary>
    /// The densities for this map: the base figures (per km in an average city by day) times the city's factors
    /// (TrafficDensity: CROWD's cars and pedestrians, the country's cycling) and the hour's (auto, with a time of day:
    /// <see cref="HourlyFactors"/>) or the preset's (rush hour: cars 1.6x,
    /// cyclists 2.5x and more of them near the participants, pedestrians 1.4x, buses 1.8x; quiet 0.5x; night: cars
    /// 0.4x, cyclists 0.3x, pedestrians by CROWD's night footage). A figure set by a parameter is kept as it is.
    /// </summary>
    void ApplyDensities()
    {
        bool known = OsmMap.Current != null;
        var info = known ? OsmMap.Current.Info : default;
        var f = UseCrowd && known ? TrafficDensity.For(info.Country, info.Latitude, info.Longitude)
            : new TrafficDensity.Factors { Cars = 1f, Pedestrians = 1f, Cyclists = 1f, PedestriansAtNight = 0.6f, From = "CROWD off" };
        string preset = PresetNow();
        float cars = 1f, cyc = 1f, peds = 1f, bus = 1f;
        if (TrafficPreset == "auto" && HourOfDay >= 0f)
        {
            // by the hour: a weekday's curves, eased between the hours (HourlyFactors)
            (cars, cyc, peds, bus) = HourlyFactors(HourOfDay);
            // (CROWD's night footage for the pedestrians at night: its share against the default 0.6 of the day's)
            float night = Mathf.Clamp01(Mathf.Max(HourOfDay - 21f, 6f - HourOfDay) / 2f);
            peds *= Mathf.Lerp(1f, f.PedestriansAtNight / 0.6f, night);
            preset = $"{(int)HourOfDay:00}:{(int)((HourOfDay % 1f) * 60f):00} on a weekday's curves";
            // (more of them placed near the participants when the streets are busy: at the peaks)
            if (cyc > 1.5f) MaxCyclists = Mathf.RoundToInt(MaxCyclists * Mathf.Min(1.5f, cyc / 1.6f));
            if (cars > 1.3f) MaxCars = Mathf.RoundToInt(MaxCars * Mathf.Min(1.2f, cars / 1.3f));
        }
        else
            switch (preset)
            {
                case "rush": cars = 1.6f; cyc = 2.5f; peds = 1.4f; bus = 1.8f; MaxCyclists = Mathf.RoundToInt(MaxCyclists * 1.5f); MaxCars = Mathf.RoundToInt(MaxCars * 1.2f); break;
                case "quiet": cars = cyc = peds = bus = 0.5f; break;
                case "night": cars = 0.4f; cyc = 0.3f; peds = f.PedestriansAtNight; bus = 0.5f; break;
            }
        // (a busier city than the average one: more of them placed too, up to 1.5 times the caps, so the density holds
        // further from the participants; in New York 150 vehicles filled only the streets within 270 m)
        if (!_setMax)
        {
            MaxCars = Mathf.RoundToInt(MaxCars * Mathf.Clamp(f.Cars, 1f, 1.5f));
            MaxPedestrians = Mathf.RoundToInt(MaxPedestrians * Mathf.Clamp(f.Pedestrians, 1f, 1.5f));
        }
        if (!_setCars) CarsPerKm *= f.Cars * cars;
        // (the weather: fewer riding and walking in rain and snow)
        var env = EnvironmentController.Instance;
        var (wc, wp) = env != null ? WeatherFactors(env.Weather) : (1f, 1f);
        if (wc < 1f || wp < 1f) preset += $", {env.Weather}: cyclists x{wc:F2}, pedestrians x{wp:F2}";
        if (!_setCyclists) CyclistsPerKm *= f.Cyclists * cyc * wc;
        if (!_setPedestrians) PedestriansPerKm *= f.Pedestrians * peds * wp;
        if (!_setBus) BusShare = Mathf.Clamp(BusShare * bus, 0f, 0.5f);
        Debug.Log($"MapTraffic: densities {CarsPerKm:F1} cars, {CyclistsPerKm:F1} cyclists and {PedestriansPerKm:F1} pedestrians per km, {BusShare * 100f:F0} % buses, at most {MaxCars} vehicles, {MaxCyclists} cyclists, {MaxPedestrians} pedestrians ({preset}; city factors: cars {f.Cars:F2}, pedestrians {f.Pedestrians:F2}, cyclists {f.Cyclists:F2}, from {f.From})");
    }

    protected override IEnumerator SpawnCoroutine()
    {
        while (OsmMap.Current == null || OsmMap.Current.Generator == null || OsmMap.Current.Generator.Roads.Count == 0) yield return null;
        // SUMO gets a few seconds to connect; its traffic takes precedence unless asked otherwise
        var sumo = FindAnyObjectByType<SumoBridge>();
        float t0 = Time.time;
        // (not once it has failed: without SUMO installed the map's traffic came 4 s late, in sight of the participants)
        bool SumoFailed(string s) => s.StartsWith("could not") || s.StartsWith("configuration not found") || s.StartsWith("error");
        while (sumo != null && sumo.isActiveAndEnabled && Time.time - t0 < 4f && !(sumo.Status ?? "").StartsWith("connected") && !SumoFailed(sumo.Status ?? "")) yield return null;
        bool sumoRuns = sumo != null && sumo.isActiveAndEnabled && (sumo.Status ?? "").StartsWith("connected");
        _signPosts = null; RideMoves = 0; Loops = 0; LoopPoints = 0;   // (this map's)
        ApplyDensities();
        // the participants' cars carry the country's plates too, as every car around them does (the models' own are blank)
        var plates = NumberPlates.For(OsmMap.Current.Info);
        if (plates != null)
            foreach (var a in InOrder.All<PlayerAvatar>())
                if (a != null && a.Type == AvatarType.Driver && !a.name.StartsWith("Map ") && a.transform.Find("Number plate rear") == null && a.transform.Find("Number plate front") == null)
                    NumberPlates.Fit(a.gameObject, "participant " + a.name, plates, new System.Random(Seed * 7919 + 101), a.transform.rotation);

        var gen = OsmMap.Current.Generator;
        CoupledSim.Maps.MapRoutes.RoadLine Line(OsmMapGenerator.Road r) => new CoupledSim.Maps.MapRoutes.RoadLine { Line = r.Line.Select(p => new System.Numerics.Vector3(p.x, p.y, p.z)).ToList(), Width = r.Width, OneWay = r.OneWay, ParkLeft = r.ParkLeft, ParkRight = r.ParkRight, BusLeft = r.BusLeft, BusRight = r.BusRight, SpeedKmh = r.SpeedLimitKmh, Lanes = r.Lanes, Shift = r.Shift, TurnLanes = r.TurnLanes };
        var lines = _lines = gen.Roads.Where(r => !r.NoThroughTraffic).Select(Line).ToList();
        // (riders to a destination also along the streets on paving and through buildings: on the TU/e campus, De Zaale
        // through Atlas)
        _rideLines = gen.Roads.Where(r => !r.NoThroughTraffic || r.PavedOver).Concat(gen.PassageStreets).Select(Line).ToList();
        // (a map with corridors along a highway: routes start and end at its area's edge; more of them, as it is longer)
        var area = gen.Area;
        System.Func<System.Numerics.Vector3, float> depth = area == null ? null : p => area.Depth(new System.Numerics.Vector2(p.X, p.Z));
        var lanes = CoupledSim.Maps.MapRoutes.Build(lines, gen.HalfSize, OsmMap.Current.Info.LeftHandTraffic, max: area == null ? 80 : 140, variants: 3, depth: depth)
            .Select(l => l.Select(p => new Vector3(p.X, p.Y, p.Z)).ToList()).ToList();
        if (area != null)
        {
            int outside = 0; float worst = 0f;
            foreach (var lane in lanes) { float m = lane.Min(q => area.Depth(new System.Numerics.Vector2(q.x, q.z))); if (m < -5f) { outside++; worst = Mathf.Min(worst, m); } }
            Debug.Log($"MapTraffic: {lanes.Count} routes in the map's area, {outside} leaving it (by up to {-worst:F0} m)");
        }
        // (and the streets near the participants that no route uses)
        if (!sumoRuns || _forced) lanes.AddRange(LocalRoutes(lanes, lines, OsmMap.Current.Info.LeftHandTraffic));
        Physics.SyncTransforms();
        int moved = 0; _moves.Clear(); ParkedMoves = 0; CornerMoves = 0;
        var someone = FindAnyObjectByType<PlayerAvatar>();
        DebugFocus = someone != null && System.Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0 ? someone.transform.position : (Vector3?)null;
        // (-debugLaneAt x,z or x,y,z: the lane points within 30 m of there instead; y, the ground's height there on a map
        // with terrain, for the ground seen around it)
        int dla = System.Array.IndexOf(CommandLine.Args, "-debugLaneAt");
        if (dla >= 0 && dla + 1 < CommandLine.Args.Length && CommandLine.Args[dla + 1].Split(',') is var xz && (xz.Length == 2 || xz.Length == 3)
            && float.TryParse(xz[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var fx) && float.TryParse(xz[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var fz))
            DebugFocus = new Vector3(fx, xz.Length == 3 && float.TryParse(xz[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var fy) ? fy : 0f, fz);
        if (dla >= 0 && DebugFocus != null)
            foreach (var r in gen.Roads)
                for (int i = 0; i < r.Line.Count; i++)
                    if (Flat(r.Line[i] - DebugFocus.Value).sqrMagnitude < 20f * 20f)
                        Debug.Log($"TrafficDebug: road {r.Type} width {r.Width:F1} one-way {r.OneWay} lanes {r.Lanes} point {i}/{r.Line.Count} at {r.Line[i]}");
        if (dla >= 0 && DebugFocus != null)
        {
            // the ground seen around there, 24 m square every 0.5 m, north up (R road, P pavement, p other paving or bare, C cycle, G green, - none)
            var f = DebugFocus.Value;
            for (int zi = 24; zi >= -24; zi--)
            {
                var row = new System.Text.StringBuilder();
                for (int xi = -24; xi <= 24; xi++)
                {
                    var g = SeenGround(new Vector3(f.x + xi * 0.5f, f.y + 2f, f.z + zi * 0.5f));
                    row.Append(xi == 0 && zi == 0 ? '+' : g == Ground.Road ? 'R' : g == Ground.Cycle ? 'C' : g == Ground.Pavement ? 'P' : g == Ground.Paving ? 'p' : g == Ground.Green ? 'G' : g == Ground.Bare ? 'b' : '-');
                }
                Debug.Log($"TrafficDebug: ground z={f.z + zi * 0.5f,7:F1} {row}");
            }
            // (and the surfaces under a line across there, west to east every 0.5 m: name and height of each)
            for (int xi = -12; xi <= 12; xi++)
            {
                var q = new Vector3(f.x + xi * 0.5f, f.y + 6f, f.z);
                var hs = Physics.RaycastAll(q, Vector3.down, 14f, ~0, QueryTriggerInteraction.Ignore).OrderByDescending(h => h.point.y);
                Debug.Log($"TrafficDebug: across x={q.x:F1}: " + string.Join(", ", hs.Select(h => $"{h.collider.name} {h.point.y:F2}{(h.collider.attachedRigidbody != null ? " (body)" : "")}")));
            }
            foreach (var h in Physics.RaycastAll(new Vector3(f.x, f.y + 6f, f.z), Vector3.down, 12f))
            {
                var mc = h.collider as MeshCollider; string tri = "";
                if (mc != null && mc.sharedMesh != null && h.triangleIndex >= 0)
                {
                    var m = mc.sharedMesh; var t = m.triangles; var v = m.vertices;
                    for (int q = 0; q < 3; q++) tri += " " + mc.transform.TransformPoint(v[t[h.triangleIndex * 3 + q]]).ToString("F1");
                }
                Debug.Log($"TrafficDebug: under the focus: {h.collider.name} at {h.point.y:F2}{tri}");
            }
        }
        BuildOncomingIndex(lanes);
        foreach (var lane in lanes) moved += KeepOnCarriageway(lane);
        _oncoming = null;
        // (the moves bend a lane within a few metres: smoothed again, lightly, so no bend is tighter than a car turns; a
        // car swung 1.8 m wide of such a kink into one waiting beside its lane)
        for (int i = 0; i < lanes.Count; i++) lanes[i] = SmoothMoved(lanes[i]);
        // (and the smoothed lanes checked once more: smoothing can pull a lane back over a corner's kerb)
        BuildOncomingIndex(lanes);
        foreach (var lane in lanes) moved += KeepOnCarriageway(lane);
        // (and the two lanes of a two-way street apart where it has room: where OpenStreetMap's centre line is off the
        // drawn carriageway, one lane ran along the kerb and the oncoming one down the middle, 2 m apart, and the
        // autopilot scraped an oncoming car)
        BuildOncomingIndex(lanes);
        int spread = 0; SpreadMax = 0f;
        foreach (var lane in lanes) spread += SpreadFromOncoming(lane, OsmMap.Current.Info.LeftHandTraffic);
        _oncoming = null;
        // (and clear of what stands beside the road: trees, lamp posts, building fronts, parked cars; a car's side
        // brushed the trees along a lane and a building's corner at a junction)
        BuildOncomingIndex(lanes);
        int cleared = 0, blockedLeft = 0; _unclearedLogged = 0;
        foreach (var lane in lanes) cleared += KeepLaneClear(lane, ref blockedLeft);
        _oncoming = null;
        if (cleared > 0 || blockedLeft > 0) Debug.Log($"MapTraffic: {cleared} lane points moved clear of trees, posts, walls and parked cars ({blockedLeft} could not be cleared)");
        if (spread > 0) Debug.Log($"MapTraffic: {spread} lane points moved away from the oncoming lane (to {OncomingApart:F1} m apart where the carriageway has room; by up to {SpreadMax:F2} m)");
        if (moved > 0) Debug.Log($"MapTraffic: {moved} route points moved off cycle paths, cycle lanes and pavements onto the carriageway ({ParkedMoves} of them off grass verges or clear of parked cars, {CornerMoves} of them only a little, out of a corner)");
        if (moved > 0 && System.Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0)
        {
            var geo = new CoupledSim.Maps.GeoProjection(OsmMap.Current.Info.Latitude, OsmMap.Current.Info.Longitude);
            Debug.Log("TrafficDebug: the largest moves onto the carriageway: " + string.Join("; ", _moves.OrderByDescending(m => Mathf.Abs(m.shift)).Take(8)
                .Select(m => { geo.ToGeo(m.at.x, m.at.z, out var la, out var lo); return $"{m.shift:F2} m at {m.at} ({la.ToString("F6", CultureInfo.InvariantCulture)},{lo.ToString("F6", CultureInfo.InvariantCulture)})"; })));
        }
        BuildJunctions(gen.Roads);
        _correctedLanes = lanes;
        foreach (var lane in lanes) { EaseBends(lane); Routes.Add(MakeCircuit(lane, Routes.Count)); }
        TreesOffLanes(Routes.Select(DrivenLine), 1.05f);
        RoadSpeedLimits.Build(gen.Roads);
        RoadLanes.Build(gen.Roads);
        BusStops.Build(gen.BusStopPoints);
        JunctionPriority.Build(gen.Roads, InOrder.All<TrafficSign>());
        foreach (var r in Routes) r.GetRoutePoint(0f);   // (the circuit works out its length on first use)
        // (the lanes as they are driven, a point a metre: the circuits round their corners)
        var driven = Routes.Select(r => { var l = new List<Vector3>(); for (float d = 0f; d < r.OpenLength; d += 1f) l.Add(r.GetRoutePosition(d)); return l; }).ToList();
        if (LampsOutOfLanes(driven) > 0) gen.RestringWires();
        if (TrafficCar.DebugTraffic) { LogLaneSteps(driven); LogLaneBlocks(driven); }
        // (the signals' detectors where the lanes are: a turn arrow's band where the routes turning its way run)
        if (gen.Signals != null && gen.Signals.LightManagers != null)
        {
            var flat = driven.Select(l => l.Select(q => new Vector2(q.x, q.z)).ToArray()).ToList();
            int fitted = 0;
            foreach (var m in gen.Signals.LightManagers)
                if (m != null && m.Waiting?.Target is JunctionDemand jd)
                {
                    int k = jd.FitToRoutes(flat, out var how);
                    fitted += k;
                    if (k > 0 && DebugFocus != null) Debug.Log($"TrafficDebug: detectors of {m.name} fitted to the routes: {how}");
                }
            DetectorsFitted = fitted;
            if (fitted > 0) Debug.Log($"MapTraffic: {fitted} signal detector bands fitted to the routes");
        }
        Debug.Log($"MapTraffic: {Routes.Count} routes ({Routes.Sum(r => r.OpenLength) / 1000f:F1} km of lanes){(sumoRuns ? ", SUMO runs the traffic" : "")}, {BusStops.Count} bus stops, {JunctionPriority.GiveWaySigns} give-way and stop signs for the junctions' rules");

        if (AutopilotKmh > 0f) Autopilot();
        if ((!sumoRuns || _forced) && CarsPerKm > 0f) yield return SpawnCars();
        if (Cars.Any(c => c != null && c.Delivers)) Debug.Log($"MapTraffic: {Cars.Count(c => c != null && c.Delivers && !c.DropsOff)} delivery vans and {Cars.Count(c => c != null && c.DropsOff)} cars pulling up at the kerb now and then, of {Cars.Count} vehicles");
        if (EmergencyCalls && Cars.Any(c => c != null && c.EmergencyVehicle)) StartCoroutine(SendOnCalls());
        if (area != null && System.Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0) StartCoroutine(WatchArea(area));
    }

    /// <summary>
    /// Emergency calls (EmergencyCalls): now and then one ambulance or police car of the traffic, one 100-600 m from a
    /// participant if there is one, else the nearest, drives to a call for 1.5-3 min (TrafficCar.OnCall); the first call
    /// 1-4 min after the start, then one every 4-8 min. Its own draws: the traffic stays as it was.
    /// </summary>
    IEnumerator SendOnCalls()
    {
        var rng = new System.Random(Seed * 3571 + 7);
        float R() => (float)rng.NextDouble();
        yield return new WaitForSeconds(_firstCall >= 0f ? _firstCall : 60f + 180f * R());
        while (EmergencyCalls)
        {
            var players = InOrder.All<PlayerAvatar>().Where(a => !a.name.StartsWith("Map ") && a.GetComponent<AIPedestrian>() == null).Select(a => a.transform.position).ToList();
            float Dist(TrafficCar c) => players.Count == 0 ? 0f : players.Min(q => Vector3.Distance(q, c.transform.position));
            var ready = Cars.Where(c => c != null && c.isActiveAndEnabled && c.EmergencyVehicle && !c.OnCall).ToList();
            var inRange = ready.Where(c => { float d = Dist(c); return d >= 100f && d <= 600f; }).ToList();
            var pick = inRange.Count > 0 ? inRange[rng.Next(inRange.Count)] : ready.OrderBy(Dist).FirstOrDefault();
            if (pick != null)
            {
                pick.OnCall = true; CallsSent++;
                Debug.Log($"MapTraffic: {pick.name} drives to a call, blue lights and siren on, {Dist(pick):F0} m from the nearest participant, at ({pick.transform.position.x:F0},{pick.transform.position.z:F0})");
                yield return new WaitForSeconds(90f + 90f * R());
                if (pick != null) pick.OnCall = false;
            }
            yield return new WaitForSeconds(240f + 240f * R());
        }
    }

    /// <summary>
    /// The surface a vehicle on a lane at <paramref name="p"/> stands on: of those under and over that place (5 m up, 15 m
    /// down), the one nearest to the lane's height. (The highest was taken: under a footbridge less than 5 m up, cars were
    /// put on its deck, and stood there with a sign's pole before them, in Sao Paulo.)
    /// </summary>
    public static bool SurfaceAt(Vector3 p, out Vector3 on)
    {
        on = p; float best = float.MaxValue;
        int n = Physics.RaycastNonAlloc(p + Vector3.up * 5f, Vector3.down, _surfaceHits, 20f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var h = _surfaceHits[i];
            if (h.collider.attachedRigidbody != null || h.normal.y < 0.5f) continue;
            float d = Mathf.Abs(h.point.y - p.y);
            if (d < best) { best = d; on = h.point; }
        }
        return best < float.MaxValue;
    }
    static readonly RaycastHit[] _surfaceHits = new RaycastHit[32];

    /// <summary>A surface vehicles drive on (the ground, roads, pavements, bridge decks), not something standing on it.</summary>
    public static bool DrivenOn(Collider c)
    {
        var n = c.name;
        foreach (var s in _drivenOn) if (n.StartsWith(s, StringComparison.Ordinal)) return true;
        return false;
    }
    static readonly string[] _drivenOn = { "Ground", "Road", "Bridge decks", "Pavements", "Kerbs", "Cycle", "BGT ", "Green areas", "Zebra", "Paving", "Quay" };

    /// <summary>
    /// -debugTraffic: the places where a lane's surface steps up (over 0.25 m a metre), drops (over 0.6 m) or has a hole:
    /// the surface under the lane followed as a car's wheels would, a point a metre. Cars stand at such a step, or fall
    /// through (LaneSteps lines: the ten largest, their places and the surfaces there).
    /// </summary>
    static void LogLaneSteps(List<List<Vector3>> driven)
    {
        const float up = 0.25f, down = 0.6f;
        var found = new List<(float size, Vector3 at, string text)>();
        var hits = new RaycastHit[32];
        for (int k = 0; k < driven.Count; k++)
        {
            float cur = float.NaN; string on = null;
            foreach (var q in driven[k])
            {
                float from = (float.IsNaN(cur) ? q.y : cur) + 3f;
                int n = Physics.RaycastNonAlloc(new Vector3(q.x, from, q.z), Vector3.down, hits, 12f, ~0, QueryTriggerInteraction.Ignore);
                var under = hits.Take(n).Where(h => h.collider.attachedRigidbody == null && h.normal.y > 0.3f).OrderByDescending(h => h.point.y).ToList();
                if (float.IsNaN(cur))
                {
                    if (under.Count == 0) continue;
                    var near = under.OrderBy(h => Mathf.Abs(h.point.y - q.y)).First();
                    cur = near.point.y; on = near.collider.name; continue;
                }
                string All() => string.Join(", ", under.Select(h => $"{h.collider.name} {h.point.y:F2}"));
                var step = under.LastOrDefault(h => h.point.y > cur + up && h.point.y < cur + 1.6f);
                if (step.collider != null)
                {
                    found.Add((step.point.y - cur, q, $"up {step.point.y - cur:F2} m from {on} {cur:F2} to {step.collider.name}, lane at {q.y:F2}; there: {All()}"));
                    cur = step.point.y; on = step.collider.name; continue;
                }
                var next = under.FirstOrDefault(h => h.point.y <= cur + up);
                if (next.collider == null) { found.Add((99f, q, $"hole after {on} {cur:F2}, lane at {q.y:F2}; there: {All()}")); cur = float.NaN; continue; }
                if (next.point.y < cur - down) found.Add((cur - next.point.y, q, $"down {cur - next.point.y:F2} m from {on} {cur:F2} to {next.collider.name}, lane at {q.y:F2}; there: {All()}"));
                cur = next.point.y; on = next.collider.name;
            }
        }
        // (one line a place: several lanes run over the same one)
        var told = new List<Vector3>(); int places = 0;
        foreach (var f in found.OrderByDescending(f => f.size))
        {
            if (told.Any(t => Flat(t - f.at).sqrMagnitude < 8f * 8f)) continue;
            told.Add(f.at); places++;
            if (places <= 10) Debug.Log($"LaneSteps: at ({f.at.x:F1},{f.at.z:F1}) {f.text}");
        }
        Debug.Log($"LaneSteps: {places} places where a lane's surface steps ({found.Count} lane metres)");
    }

    /// <summary>
    /// -debugTraffic: the places where a car's body on its lane meets something fixed (a parapet, a wall, a building's
    /// corner, a kerb over 0.3 m): a box 1.8 m wide and 4.2 m long, 0.35-1.3 m over the lane's surface, a step a metre.
    /// Cars were held there and driven through it (LaneBlocks lines: the 25 places most lane metres run over).
    /// </summary>
    static int LogLaneBlocks(List<List<Vector3>> driven)
    {
        var found = new List<(Vector3 at, string on, int lane)>();
        var near = new Collider[32]; var slopes = new Dictionary<Vector3, string>();
        // (how far it is from a car's middle there to what stands beside, before, behind and over it)
        string Room(Vector3 p, Vector3 f)
        {
            var fwd = Flat(f).normalized; var right = Vector3.Cross(Vector3.up, fwd); var from = p + Vector3.up * 0.8f;
            return string.Join(", ", new[] { ("left", -right), ("right", right), ("ahead", fwd), ("behind", -fwd), ("up", Vector3.up) }
                .Select(d => $"{d.Item1} {(Physics.Raycast(from, d.Item2, out var h, 8f, ~0, QueryTriggerInteraction.Ignore) ? $"{h.distance:F2} {h.collider.name}" : "free")}"));
        }
        for (int k = 0; k < driven.Count; k++)
            for (int i = 2; i + 2 < driven[k].Count; i++)
            {
                var q = driven[k][i]; var f = driven[k][i + 2] - driven[k][i - 2];
                if (f.sqrMagnitude < 1e-4f || !SurfaceAt(q, out var on)) continue;
                // (the road's surface, not the ground 0.2 m under it)
                if (Physics.Raycast(on + Vector3.up * 0.4f, Vector3.down, out var top, 0.4f, ~0, QueryTriggerInteraction.Ignore) && top.collider.attachedRigidbody == null) on = top.point;
                // (pitched as the road is: a level box ran into the road itself on a hill)
                // (and no steeper than 1 in 3: at a passage through a building the height ahead was its roof's)
                if (SurfaceAt(driven[k][i - 2], out var back) && SurfaceAt(driven[k][i + 2], out var ahead) && Mathf.Abs(ahead.y - back.y) < Flat(ahead - back).magnitude / 3f) f = ahead - back;
                int n = Physics.OverlapBoxNonAlloc(on + Vector3.up * 0.825f, new Vector3(0.9f, 0.475f, 2.1f), near, Quaternion.LookRotation(f, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
                for (int j = 0; j < n; j++)
                    if (near[j].attachedRigidbody == null) { found.Add((on, near[j].name, k)); slopes[on] = $"slope {f.y / Mathf.Max(0.01f, Flat(f).magnitude):F2}, lane {q.y - on.y:F2} m over it, room {Room(on, f)}"; break; }
            }
        var places = new List<(Vector3 at, List<(Vector3 at, string on, int lane)> all)>();
        foreach (var x in found)
        {
            int p = places.FindIndex(y => (y.at - x.at).sqrMagnitude < 10f * 10f);
            if (p < 0) places.Add((x.at, new List<(Vector3, string, int)> { x })); else places[p].all.Add(x);
        }
        // (the surfaces over and under the place)
        string There(Vector3 p) => string.Join(", ", Physics.RaycastAll(p + Vector3.up * 5f, Vector3.down, 8f, ~0, QueryTriggerInteraction.Ignore).Where(h => h.collider.attachedRigidbody == null)
            .OrderByDescending(h => h.point.y).Take(6).Select(h => $"{h.collider.name} {h.point.y:F2}"));
        foreach (var (at, all) in places.OrderByDescending(y => y.all.Count).Take(25))
            Debug.Log($"LaneBlocks: there {There(at)} ({slopes[at]}); at ({at.x:F1},{at.y:F1},{at.z:F1}) {all.Count} m of routes {string.Join(",", all.Select(x => x.lane).Distinct().Take(8))} meet {string.Join(", ", all.GroupBy(x => x.on).OrderByDescending(g => g.Count()).Take(3).Select(g => $"{g.Key} {g.Count()}"))}");
        Debug.Log($"LaneBlocks: {places.Count} places where a car's body on its lane meets something fixed ({found.Count} of {driven.Sum(l => l.Count)} lane metres)");
        return places.Count;
    }

    // -debugTraffic on a map with corridors: the first vehicles that leave its area, and how
    IEnumerator WatchArea(CoupledSim.Maps.MapArea area)
    {
        var told = new HashSet<TrafficCar>();
        while (true)
        {
            yield return new WaitForSeconds(0.5f);
            foreach (var c in Cars)
            {
                if (c == null || told.Contains(c)) continue;
                var p = c.transform.position;
                float dp = area.Depth(new System.Numerics.Vector2(p.x, p.z));
                if (dp > -5f && p.y > -20f) continue;
                told.Add(c);
                var tr = c.GetComponent<WaypointProgressTracker>();
                var rp = tr != null && tr.Circuit != null ? tr.Circuit.GetRoutePoint(tr.ProgressDistance).position : Vector3.zero;
                var rb = c.GetComponent<Rigidbody>();
                Debug.Log($"TrafficDebug: {c.name} left the area ({dp:F0} m) at {p}, speed {c.Speed:F1} m/s, body {(rb != null ? rb.linearVelocity.ToString() : "-")}, progress {(tr != null ? tr.ProgressDistance : -1f):F0} m of {(tr != null && tr.Circuit != null ? tr.Circuit.Length : 0f):F0} at {rp} ({Vector3.Distance(p, rp):F0} m away), {c.LeaderDescription}");
                if (told.Count >= 6) yield break;
            }
        }
    }

    /// <summary>Lane bends tighter than a car can drive (its centre's turning circle, about 4.7 m) eased, a little each pass:
    /// the lane is smoothed to bends of 5 m and more, but the corrections after it (onto the carriageway, apart from the
    /// oncoming lane, clear of what stands beside it) put kinks back, of 2.8 m radius at junctions in São Paulo, and the
    /// cars following them swung a metre out of their lanes. Only those points move, towards their neighbours' middle.</summary>
    public static int BendsEased;
    static void EaseBends(List<Vector3> lane, float minRadius = 5.2f)
    {
        if (lane == null || lane.Count < 5) return;
        var moved = new HashSet<int>();
        for (int pass = 0; pass < 25; pass++)
        {
            bool any = false;
            for (int i = 1; i + 1 < lane.Count; i++)
            {
                var a = Flat(lane[i - 1]); var b = Flat(lane[i]); var c = Flat(lane[i + 1]);
                float twice = Vector3.Cross(b - a, c - a).magnitude;
                if (twice < 1e-4f) continue;
                float r = (b - a).magnitude * (c - b).magnitude * (a - c).magnitude / (2f * twice);
                if (r >= minRadius) continue;
                var mid = (lane[i - 1] + lane[i + 1]) * 0.5f;
                lane[i] = Vector3.Lerp(lane[i], new Vector3(mid.x, lane[i].y, mid.z), 0.5f);
                moved.Add(i); any = true;
            }
            if (!any) break;
        }
        BendsEased += moved.Count;
    }

    WaypointCircuit MakeCircuit(List<Vector3> lane, int index)
    {
        var go = new GameObject($"Map route {index}");
        go.transform.SetParent(transform, false);
        go.SetActive(false);   // the circuit caches its points when it wakes up
        var c = go.AddComponent<WaypointCircuit>();
        c.open = true;
        var items = new Transform[lane.Count];
        for (int i = 0; i < lane.Count; i++)
        {
            var w = new GameObject("w" + i).transform;
            w.SetParent(go.transform, false);
            w.position = lane[i] + Vector3.up * 0.2f;   // (the roads' lines are on the terrain already: TerrainHeight.Apply)
            items[i] = w;
        }
        c.waypointList.circuit = c;
        c.waypointList.items = items;
        go.SetActive(true);
        return c;
    }

    IEnumerator SpawnCars()
    {
        var prefabs = CarPrefabs != null && CarPrefabs.Length > 0 ? CarPrefabs
            : FindAnyObjectByType<SumoBridge>()?.CarPrefabs is AICar[] sp && sp.Length > 0 ? sp
            : _syncSystem.Prefabs.Where(p => p != null && !p.name.Contains("Bicycle") && !p.name.Contains("Scooter") && !p.name.Contains("Moped") && (BusShare > 0f || !p.name.Contains("Bus"))).ToArray();
        if (prefabs.Length == 0) { Debug.LogWarning("MapTraffic: no car prefabs"); yield break; }
        var rng = new System.Random(Seed);
        var players = InOrder.All<PlayerAvatar>().Where(a => !a.name.StartsWith("Map ") && a.GetComponent<AIPedestrian>() == null).Select(a => a.transform.position).ToList();
        // a realistic mix: mostly cars, some vans, few trucks, an occasional bus
        float Base(AICar p) { var n = p.name.ToLowerInvariant(); return n.Contains("truck") || n.Contains("daf") ? 0.5f : n.Contains("van") || n.Contains("delivery") ? 1.2f : n.Contains("ambulance") || n.Contains("police") || n.Contains("taxi") ? 0.6f : 3f; }
        // (buses BusShare of all the vehicles, shared among the bus models)
        bool IsBus(AICar p) => p.name.ToLowerInvariant().Contains("bus");
        float others = prefabs.Where(p => !IsBus(p)).Sum(Base);
        int buses = prefabs.Count(IsBus);
        float busWeight = buses > 0 && BusShare > 0f && BusShare < 1f ? BusShare / (1f - BusShare) * others / buses : 0f;
        float Weight(AICar p) => IsBus(p) ? busWeight : Base(p);
        float total = prefabs.Sum(Weight);
        AICar Pick(System.Random from = null) { double x = (from ?? rng).NextDouble() * total; foreach (var p in prefabs) { x -= Weight(p); if (x <= 0) return p; } return prefabs[prefabs.Length - 1]; }
        // (the picks again for a truck or bus that cannot drive its route from a stream of their own, so the other
        // vehicles keep their models and colours)
        var swapRng = new System.Random(Seed + 7919);
        // trucks and buses only on routes whose bends they can drive (none tighter than their turning circle, by their
        // length as TrafficCar takes it, from the body's box): an articulated bus (8.4 m at its tightest) on a route
        // that turned 155 degrees round a 5 m junction corner swung 6 m off its lane, circled at full lock, its rear
        // section shoving the front, and drove across the junction into the cars and cyclists there
        var turnRadius = new Dictionary<AICar, float>();
        float TurnRadius(AICar prefab)
        {
            if (turnRadius.TryGetValue(prefab, out var r)) return r;
            float len = prefab.TryGetComponent<BoxCollider>(out var box) && !box.isTrigger ? box.size.z * Mathf.Abs(prefab.transform.localScale.z) : 4.5f;
            if (len < 2.5f || len > 25f) len = 4.5f;
            return turnRadius[prefab] = TrafficCar.TurnRadiusFor(len, prefab.GetComponent<ArticulatedTrailer>() != null);   // (as AICar steers)
        }
        var tightest = new Dictionary<WaypointCircuit, float>();
        float Tightest(WaypointCircuit route)
        {
            if (tightest.TryGetValue(route, out var t)) return t;
            // the smallest circle through three points 3 m apart along it (not its closing piece back to the start)
            float best = float.MaxValue, len = route.OpenLength;
            for (float s = 3f; s + 3f < len; s += 1f)
            {
                var a = route.GetRoutePosition(s - 3f); var b = route.GetRoutePosition(s); var c = route.GetRoutePosition(s + 3f);
                a.y = b.y = c.y = 0f;
                float twiceArea = Vector3.Cross(b - a, c - a).magnitude;
                if (twiceArea > 1e-4f) best = Mathf.Min(best, (b - a).magnitude * (c - b).magnitude * (a - c).magnitude / (2f * twiceArea));
            }
            return tightest[route] = best;
        }
        // and only on routes with room for their width: the lanes keep 0.4 m beside a car of 1.8 m from what stands
        // fixed (KeepLaneClear); a lorry of 3.1 m with its mirrors, placed by a row of parked cars in London, stood
        // against them for good
        var halfWidth = new Dictionary<AICar, float>();
        float HalfWidthOf(AICar prefab)
        {
            if (halfWidth.TryGetValue(prefab, out var w)) return w;
            float wid = prefab.TryGetComponent<BoxCollider>(out var box) && !box.isTrigger ? box.size.x * Mathf.Abs(prefab.transform.localScale.x) : 1.9f;
            if (wid < 1.2f || wid > 3.2f) wid = 1.9f;
            return halfWidth[prefab] = wid / 2f;
        }
        var room = new Dictionary<WaypointCircuit, float>();
        float RoomBesideLane(WaypointCircuit route)
        {
            // the half width (m) a vehicle on it can have and keep 0.15 m from everything fixed along it: 0.9 m and the
            // clearance found clear at every point (2 m apart), of 0.9, 0.75, 0.55 and 0.4 m
            if (room.TryGetValue(route, out var r)) return r;
            float len = route.OpenLength;
            foreach (var c in new[] { 0.9f, 0.75f, 0.55f })
            {
                bool clear = true;
                for (float s = 0f; s < len && clear; s += 2f) { var rp = route.GetRoutePoint(s); clear = !FixedBeside(rp.position, Flat(rp.direction), c); }
                if (clear) return room[route] = 0.9f + c - 0.15f;
            }
            return room[route] = 0.9f + 0.4f - 0.15f;
        }
        int keptOff = 0, keptNarrow = 0, moved = 0, busesPlaced = 0;
        // (a truck or bus that cannot drive the route it was drawn for is owed to the next route it can drive, so their
        // share holds: swapped for a car, central Eindhoven, whose routes nearly all turn tighter than a city bus can, had
        // hardly any buses at the default share, though bus lines run along its main roads)
        var owed = new List<AICar>();
        bool Fits(AICar q, WaypointCircuit route) => (TurnRadius(q) <= 5f || TurnRadius(q) <= Tightest(route) + 0.5f) && (HalfWidthOf(q) <= 1.1f || HalfWidthOf(q) <= RoomBesideLane(route));
        AICar PickFor(WaypointCircuit route)
        {
            for (int k = 0; k < owed.Count; k++)
                if (Fits(owed[k], route)) { var o = owed[k]; owed.RemoveAt(k); moved++; return o; }
            var drawn = Pick();
            if (TurnRadius(drawn) > 5f && !Fits(drawn, route) && owed.Count < 20) owed.Add(drawn);
            return PickCar(route, drawn);
        }
        AICar PickCar(WaypointCircuit route, AICar car)
        {
            if (HalfWidthOf(car) > 1.1f && HalfWidthOf(car) > RoomBesideLane(route))
            {
                keptNarrow++;
                for (int k = 0; k < 20 && HalfWidthOf(car) > Mathf.Max(1.1f, RoomBesideLane(route)); k++) car = Pick(swapRng);
                if (HalfWidthOf(car) > Mathf.Max(1.1f, RoomBesideLane(route))) car = prefabs.Where(q => HalfWidthOf(q) <= 1.1f && TurnRadius(q) <= 5f).DefaultIfEmpty(car).First();
            }
            if (TurnRadius(car) <= 5f) return car;
            float bend = Tightest(route);
            if (TurnRadius(car) <= bend + 0.5f) return car;
            keptOff++;
            for (int k = 0; k < 20 && (TurnRadius(car) > bend + 0.5f || (HalfWidthOf(car) > 1.1f && HalfWidthOf(car) > RoomBesideLane(route))); k++) car = Pick(swapRng);
            return TurnRadius(car) <= bend + 0.5f ? car : prefabs.Where(q => TurnRadius(q) <= 5f && HalfWidthOf(q) <= 1.1f).DefaultIfEmpty(car).First();
        }
        var spawn = new GameObject("Map traffic spawn point").transform;
        int count = 0;
        var placed = new List<Vector3>();   // (routes share lanes: no car placed within 10 m of another)
        var placedLane = new List<(Vector3 pos, Vector3 dir)>();
        float laneSpacing = CarsPerKm > 0f ? Mathf.Clamp(1000f / CarsPerKm * 0.8f, 10f, 200f) : 10f;
        // the places along every route at its density; with more than MaxCars of them (a long map, a map with corridors,
        // or a high density: rush hour), those nearest the participants are taken, so the density holds where they are
        // and not only on average over all the routes
        var places = new List<(WaypointCircuit route, int i, float d, Vector3 at)>();
        foreach (var route in Routes)
        {
            float length = route.OpenLength > 0 ? route.OpenLength : 1f;   // (not the circuit's closing piece back to its start)
            int n = Mathf.RoundToInt(length / 1000f * CarsPerKm);
            for (int i = 0; i < n; i++)
            {
                float d = length * (i + 0.5f) / n + (float)rng.NextDouble() * 6f;
                if (d > length - 60f) continue;   // not in the turnaround at the end
                places.Add((route, i, d, route.GetRoutePoint(d).position));
            }
        }
        // (with the participant's car on the autopilot: also along the route it will drive, each point as though it were
        // 0.3 m further for every metre the car has to drive to get there, so the traffic is where the car will be in the
        // next minute too, not only where it starts: a rush hour stays a rush hour along the way)
        float Near(Vector3 q) => NearParticipants(q, players);
        if (places.Count > MaxCars) places = places.OrderBy(x => Near(x.at)).ToList();
        foreach (var (route, i, d, at) in places)
        {
            if (count >= MaxCars) break;
            var rp = route.GetRoutePoint(d);
            if (players.Any(p => (p - rp.position).sqrMagnitude < 15f * 15f)) continue;
            if (placed.Any(q => (q - rp.position).sqrMagnitude < 10f * 10f)) continue;
            // (nor within the density's spacing of one in the same lane going the same way: the density is per lane, and
            // routes share lanes; placed by each route's own length, De Zaale on the TU/e campus, which 15 routes share,
            // had a car every 10 m from the start, and its rush hour stood still within half a minute)
            if (placedLane.Any(q => SameLaneWithin(q.pos, q.dir, rp.position, rp.direction, laneSpacing))) continue;
            // (not on an animal: a car was placed over a cat)
            if (AnimalAgent.All.Any(an => an != null && (an.transform.position - rp.position).sqrMagnitude < 5f * 5f)) continue;
            // (nor against a parked car, a wall or a post: one placed by a parked car stayed stuck to it)
            if (FixedBeside(rp.position, Flat(rp.direction), 0.3f)) continue;
            if (VehicleAt(rp.position, rp.direction, 3.5f, 1.4f)) continue;
            placed.Add(rp.position); placedLane.Add((rp.position, rp.direction));
            var pos = rp.position;
            if (SurfaceAt(pos, out var on)) pos.y = on.y;
            var dir = rp.direction; dir.y = 0;
            spawn.SetPositionAndRotation(pos + Vector3.up * 0.1f, Quaternion.LookRotation(dir.normalized, Vector3.up));
            var p = spawnParams;
            p.SpawnPoint = spawn; p.Track = route; p.Car = PickFor(route);
            if (IsBus(p.Car)) busesPlaced++;
            p.color = Colors[rng.Next(Colors.Length)]; p.SpawnDriver = true;
            var car = Spawn(p, false);
            car.GetComponent<WaypointProgressTracker>().SetProgress(d);
            car.name = $"Map traffic {route.name} {i}";
            NumberPlates.Fit(car.gameObject, p.Car.name, NumberPlates.For(OsmMap.Current.Info), new System.Random(Seed * 7919 + Cars.Count), car.transform.rotation);   // (its own draws: the traffic stays as it was)
            var traffic = car.gameObject.AddComponent<TrafficCar>();
            traffic.FitToBody();
            traffic.CentrePivot();
            float v = (DesiredSpeedKmh + Normal(rng) * DesiredSpeedSdKmh) / 3.6f;
            traffic.Init(CoupledSim.Traffic.CarFollowingModelType.IDM, Mathf.Max(3f, v), new System.Random(rng.Next()));
            // (on fast roads: the limit times the driver's own factor, 0.85-1.12)
            traffic.SpeedLimitFactor = Mathf.Clamp(v * 3.6f / DesiredSpeedKmh, 0.85f, 1.12f);
            traffic.Speed = Mathf.Max(2f, v * 0.6f);
            traffic.VaryDriver(new System.Random(Seed * 6151 + count));   // (its own draws: the traffic's places stay as they were)
            // (a delivery, post or panel van, not a minivan: now and then it stops in town to deliver)
            var model = p.Car.name.ToLowerInvariant();
            traffic.Delivers = DeliveryStops && (model.Contains("delivery") || (model.Contains("van") && !model.Contains("minivan")));
            traffic.EmergencyVehicle = model.Contains("ambulance") || model.Contains("police");
            // (one ordinary car in sixteen pulls up at the kerb now and then: its own draw, the traffic stays as it was)
            if (KerbStops && !traffic.Delivers && !traffic.EmergencyVehicle && traffic.VehicleLength < 5.5f && !model.Contains("bus") && !model.Contains("truck")
                && new System.Random(Seed * 4271 + count).NextDouble() < 1.0 / 16)
                traffic.Delivers = traffic.DropsOff = true;
            car.gameObject.AddComponent<MapRouteRecycler>();
            Cars.Add(traffic);
            count++;
        }
        Destroy(spawn.gameObject);
        if (keptOff > 0 || busesPlaced > 0) Debug.Log($"MapTraffic: {keptOff} trucks or buses swapped for vehicles that turn tighter (their routes bend tighter than they can), {moved} of them placed on other routes instead{(owed.Count > 0 ? $", {owed.Count} on none" : "")}; {busesPlaced} buses in all");
        if (keptNarrow > 0) Debug.Log($"MapTraffic: {keptNarrow} wide vehicles swapped for narrower ones (their routes pass parked cars, posts or walls too near for their width)");
        Debug.Log($"MapTraffic: {count} cars{(places.Count > MaxCars && placed.Count > 0 ? $" (of {places.Count} places at {CarsPerKm} per km: those within {Mathf.Sqrt(placed.Max(Near)):F0} m of the participants{(_wayAhead.Count > 0 ? " and of the autopilot's way ahead" : "")})" : "")}");
        yield return SpawnCyclists();
        yield return SpawnPedestrians();
        if (_walkers.Count > 0) StartCoroutine(WalkOn());
    }

    /// <summary>The pedestrians walking the map's pavements.</summary>
    public readonly List<AIPedestrian> Pedestrians = new List<AIPedestrian>();

    /// <summary>
    /// Pedestrians on the pavements (the map's pavement lines; not its crossings): each walks a stretch of pavement to its
    /// end and back, the stretch cut where the line meets a carriageway or a cycle path (no one steps into the traffic)
    /// and kept 0.65 m clear of posts, trees, benches and walls (0.5 m: walkers brushed benches and posts) (moved aside by up to 1 m, else cut there), at
    /// PedestriansPerKm on the stretches nearest the participants (up to MaxPedestrians, 4 m apart, out of the
    /// participants' way). The pedestrian avatars in everyday clothes (women, men, children), each with its age group's walking speed, gap acceptance and looks
    /// (AIPedestrian's behaviour models); one adult in six walks as an older person. A share of them (CrossingShare) walks
    /// over the road at the crossings nearest the participants and back, deciding when to go by its gap acceptance (or the
    /// pedestrian light); AI cars give way to them at zebras (TrafficCar).
    /// </summary>
    IEnumerator SpawnPedestrians()
    {
        var gen = OsmMap.Current.Generator;
        var assets = Resources.Load<PedestrianAvatars>("PedestrianAvatars");
        // (everyday clothes: not the athletic avatar in swimwear-like sportswear)
        var avatars = assets != null ? assets.Prefabs.Where(p => p != null && !p.name.Contains("Sports")).ToArray() : new GameObject[0];
        if (gen == null || avatars.Length == 0 || PedestriansPerKm <= 0f || MaxPedestrians <= 0) yield break;
        Physics.SyncTransforms();
        var rng = new System.Random(Seed + 29);
        // (the participants: not the map's own traffic, "Map traffic ...", "Map cyclist ...")
        var players = InOrder.All<PlayerAvatar>().Where(a => !a.name.StartsWith("Map ") && a.GetComponent<AIPedestrian>() == null).Select(a => a.transform.position).ToList();
        if (players.Count == 0) players.Add(Vector3.zero);
        float Near(Vector3 q) => NearParticipants(q, players);
        bool Walkable(Vector3 q) { var g = SeenGround(q); return g != Ground.Road && g != Ground.Cycle && g != Ground.None; }
        bool Paved(Vector3 q) { var g = SeenGround(q); return g == Ground.Pavement || g == Ground.Paving; }
        bool Clear(Vector3 q, float clearance = 0.65f)
        {
            int n = Physics.OverlapCapsuleNonAlloc(q + Vector3.up * 0.6f, q + Vector3.up * 1.5f, clearance, _near, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = _near[i];
                if (c.attachedRigidbody != null) continue;
                if (c.GetComponentInParent<AIPedestrian>() != null) continue;   // (a walker placed: the one beside whom another walks)
                var nm = c.name;
                if (nm.StartsWith("Roads") || nm.StartsWith("Road ") || nm.StartsWith("BGT") || nm.StartsWith("Ground") || nm.StartsWith("Terrain") || nm.StartsWith("Kerbs") || nm.StartsWith("Pavements") || nm.StartsWith("Cycle") || nm.StartsWith("Green") || nm.StartsWith("Zebra")) continue;
                if (c.bounds.max.y < q.y + 0.4f) continue;
                return false;
            }
            return true;
        }
        // the stretches: every 2 m along each line, moved clear (up to 1 m aside) or cut
        var stretches = new List<List<Vector3>>();
        // (cut where the line turns back on itself, and only those that lead somewhere: walkers walk each there and back,
        // and on a pavement's outline round a small island in Eindhoven, 32 m within 10, they paced to and fro on the spot
        // as if walking in circles)
        void AddStretch(List<Vector3> pts)
        {
            int from = 0;
            for (int k = 1; k + 1 <= pts.Count; k++)
            {
                bool cut = k + 1 == pts.Count;
                if (!cut)
                {
                    var d0 = Flat(pts[k] - pts[k - 1]); var d1 = Flat(pts[k + 1] - pts[k]);
                    cut = d0.sqrMagnitude > 1e-4f && d1.sqrMagnitude > 1e-4f && Vector3.Angle(d0, d1) > 120f;
                }
                if (!cut) continue;
                int to = k + 1;
                if (to - from >= 15)
                {
                    var piece = pts.GetRange(from, to - from);
                    float len = 0f, ext = 0f;
                    for (int a = 1; a < piece.Count; a++) len += Flat(piece[a] - piece[a - 1]).magnitude;
                    for (int a = 0; a < piece.Count; a += 2) for (int b = a + 2; b < piece.Count; b += 2) ext = Mathf.Max(ext, Flat(piece[a] - piece[b]).magnitude);
                    if (ext >= 0.55f * len) stretches.Add(piece);
                }
                from = k;
            }
        }
        foreach (var line in gen.Pavements)
        {
            if (line == null || line.Count < 2 || gen.CrossingLines.Contains(line)) continue;
            var cur = new List<Vector3>();
            // (every 2 m along the whole line, not from each of its pieces' starts: a line with points every metre gave a
            // point every metre, and the pedestrians, placed at 2 m per point, were given a progress twice as far along
            // their way and walked to it straight over the roads)
            float next = 0f, run = 0f;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                var a = line[i]; var b = line[i + 1]; float len = Vector3.Distance(a, b);
                var side = Vector3.Cross(Vector3.up, Flat(b - a).normalized);
                float first = next - run;
                run += len;
                for (float d = first; d < len; d += 2f, next += 2f)
                {
                    var q = Vector3.Lerp(a, b, d / Mathf.Max(len, 1e-3f));
                    if (SurfaceAt(q, out var on)) q.y = on.y;
                    Vector3? ok = null;
                    // (on paving first, up to 1.5 m aside: a footway mapped a metre beside the drawn path had its
                    // pedestrians walk along the grass verge; on grass only where nothing paved is near, as on a park path)
                    foreach (float off in Offsets)
                    {
                        var t = q + side * off;
                        if (Paved(t) && Clear(t)) { ok = t; break; }
                    }
                    if (!ok.HasValue)
                        foreach (float off in Offsets)
                        {
                            if (Mathf.Abs(off) > 1f) break;
                            var t = q + side * off;
                            if (Walkable(t) && Clear(t)) { ok = t; break; }
                        }
                    // (and the way there from the last point clear too: a tree between two clear points)
                    if (ok.HasValue && cur.Count > 0 && !Clear((cur[cur.Count - 1] + ok.Value) / 2f)) ok = null;
                    if (ok.HasValue) cur.Add(ok.Value);
                    else { AddStretch(cur); cur = new List<Vector3>(); }
                }
            }
            AddStretch(cur);
        }
        // places: along each stretch at the density, the nearest to the participants first
        var places = new List<(List<Vector3> line, int i)>();
        // (the distance along each stretch to each of its points: about 2 m apart, more where one was moved aside)
        var alongOf = new Dictionary<List<Vector3>, float[]>();
        foreach (var st in stretches)
        {
            var al = new float[st.Count];
            for (int k = 1; k < st.Count; k++) al[k] = al[k - 1] + Vector3.Distance(st[k - 1], st[k]);
            alongOf[st] = al;
        }
        foreach (var st in stretches)
        {
            int n = Mathf.Max(0, Mathf.RoundToInt(alongOf[st][st.Count - 1] / 1000f * PedestriansPerKm + (float)rng.NextDouble() - 0.5f));
            for (int k = 0; k < n; k++) places.Add((st, (int)((k + 0.5f) / n * (st.Count - 1))));
        }
        places = places.OrderBy(x => Near(x.line[x.i])).ToList();
        // the walks over the road: at each of the map's crossings (zebras, signal crossings, unmarked ones; PedestrianCrossing
        // with its gap acceptance or wait for green) from the pavement on one side, along it 20-50 m to the crossing, over,
        // 20-50 m along the pavement on the other side and back, over again and back to the start (the circuit closes
        // there); from the walkers' stretch of pavement within 10 m of each kerb, the way to it clear (in Eindhoven a cycle
        // path often lies between the kerb and the pavement; within 4 m, only 11 of 143 crossings, all on quiet streets,
        // had both), or else along the pavement by the kerb itself; not on a central reservation
        var crossLoops = new List<(List<Vector3> loop, List<int> onPavement, Vector3 at, bool zebra)>();
        int noPavement = 0, sameSide = 0, tooShort = 0, kerbLegs = 0, midCount = 0;
        var midLoops = new HashSet<List<Vector3>>();
        if (CrossingShare > 0f)
        {
            bool NearestOn(Vector3 q, out List<Vector3> on, out int idx)
            {
                on = null; idx = -1; float best = 10f * 10f;
                foreach (var st in stretches)
                    for (int k = 0; k < st.Count; k++)
                    {
                        float dx = st[k].x - q.x, dz = st[k].z - q.z, d2 = dx * dx + dz * dz;
                        if (d2 < best && Mathf.Abs(st[k].y - q.y) < 1.5f && Clear((st[k] + q) / 2f)) { best = d2; on = st; idx = k; }
                    }
                return on != null;
            }
            // (from the far end, towards the end of the stretch with more room, to the point by the crossing)
            List<Vector3> Leg(List<Vector3> st, int k)
            {
                int dir = st.Count - 1 - k >= k ? 1 : -1;
                int n = Mathf.Min(dir > 0 ? st.Count - 1 - k : k, 10 + rng.Next(16));
                var leg = new List<Vector3>();
                for (int j = n; j >= 0; j--) leg.Add(st[k + dir * j]);
                return leg;
            }
            Vector3 OnGround(Vector3 q) => SurfaceAt(q, out var h) ? h : q;
            bool PavedAt(Vector3 q, out Vector3 g)
            {
                g = q;
                if (!Physics.Raycast(q + Vector3.up * 3f, Vector3.down, out var h, 6f, ~0, QueryTriggerInteraction.Ignore)) return false;
                g = h.point;
                return Paved(h.point) && Mathf.Abs(h.point.y - q.y) < 0.5f && Clear(h.point);
            }
            // (where the walkers' pavements do not reach the crossing, though there is pavement by its kerb: along that
            // pavement itself, from its point nearest the kerb, as far as it goes (up to 25 m) the way with more of it; in
            // Eindhoven's middle the zebras nearest the participants had the stretches 13-18 m away)
            List<Vector3> KerbLeg(Vector3 kerb, Vector3 other)
            {
                var back = kerb - other; back.y = 0f; back.Normalize();
                var side = Vector3.Cross(Vector3.up, back);
                // (the first pavement back from the kerb, within 8 m: over a cycle path or a verge to it)
                Vector3 start = default; bool found = false;
                for (float off = 1.5f; off <= 8f && !found; off += 1f) found = PavedAt(kerb + back * off, out start);
                if (!found) return null;
                List<Vector3> best = null;
                foreach (var dir in new[] { 1f, -1f })
                {
                    var leg = new List<Vector3> { start };
                    int n = 16 + rng.Next(15);   // (16-30 m: 15 m and more on each side)
                    for (int k = 1; k <= n && PavedAt(start + side * dir * k, out var w); k++) leg.Add(w);
                    if (best == null || leg.Count > best.Count) best = leg;
                }
                best.Reverse();   // (from its far end to the point by the crossing)
                return best;
            }
            // mid-block crossings: on quiet streets (30 km/h and under) people cross where they like between the junctions,
            // not only at the marked crossings; an unmarked crossing each way there (the pedestrian's gap acceptance at one;
            // drivers need not give way and stop only for someone in their path), where a stretch of pavement, 16 m and more
            // from its ends, faces pavement over 5-12 m of carriageway alone (no cycle path, nothing standing on it such as a
            // parked car), the street straight on 8 m either way, 40 m from the map's crossings and 80 m from one another
            var midBlock = new List<PedestrianCrossing>();
            if (MidBlockCrossings)
            {
                var taken = gen.Crossings.Where(pc => pc != null).Select(pc => pc.NearPoint).ToList();
                var mids = new List<Vector3>();
                Transform midRoot = null;
                bool Across(Vector3 from, Vector3 dir, out Vector3 a, out Vector3 b)
                {
                    a = b = from;
                    float roadFrom = -1f, roadEnd = -1f;
                    for (float d = 0.25f; d <= 18f && roadEnd < 0f; d += 0.25f)
                    {
                        var g = SeenGround(from + dir * d);
                        if (g == Ground.Cycle || g == Ground.None) return false;
                        if (g == Ground.Road) { if (roadFrom < 0f) { if (d > 4f) return false; roadFrom = d; } }
                        else if (roadFrom >= 0f) roadEnd = d;
                    }
                    if (roadFrom < 0f || roadEnd < 0f || roadEnd - roadFrom < 5f || roadEnd - roadFrom > 12f) return false;
                    if (!Paved(from + dir * (roadEnd + 0.5f))) return false;
                    a = OnGround(from + dir * (roadFrom - 0.6f)); b = OnGround(from + dir * (roadEnd + 0.6f));
                    return Mathf.Abs(a.y - b.y) < 0.5f;
                }
                foreach (var st in stretches)
                    for (int k = 8; k + 8 < st.Count; k += 5)
                    {
                        var along = Flat(st[k + 1] - st[k - 1]).normalized;
                        var side = Vector3.Cross(Vector3.up, along);
                        foreach (float sd in new[] { 1f, -1f })
                        {
                            if (!Across(st[k], side * sd, out var a, out var b)) continue;
                            var mid = (a + b) / 2f;
                            float kmh = RoadSpeedLimits.At(mid);
                            if (kmh <= 0f || kmh > 30f) continue;
                            if (taken.Any(q => Flat(q - mid).sqrMagnitude < 40f * 40f) || mids.Any(q => Flat(q - mid).sqrMagnitude < 80f * 80f)) continue;
                            if (SeenGround(mid + along * 8f) != Ground.Road || SeenGround(mid - along * 8f) != Ground.Road) continue;
                            bool clear = true;
                            float w = Vector3.Distance(a, b);
                            for (float d = 0f; d <= w && clear; d += 1f) clear = Clear(Vector3.Lerp(a, b, d / w));
                            if (!clear) continue;
                            mids.Add(mid);
                            if (midRoot == null) midRoot = new GameObject("Map mid-block crossings").transform;
                            foreach (var (near, far, ab) in new[] { (a, b, "A"), (b, a, "B") })
                            {
                                var go = new GameObject($"Mid-block crossing {mids.Count} {ab}");
                                go.transform.SetParent(midRoot, false);
                                go.transform.SetPositionAndRotation(near, Quaternion.LookRotation(far - near, Vector3.up));
                                var box = go.AddComponent<BoxCollider>();
                                box.isTrigger = true;
                                box.size = new Vector3(4f, 2f, 1f);
                                box.center = new Vector3(0, 1f, -0.5f);
                                var pc = go.AddComponent<PedestrianCrossing>();
                                var fk = new GameObject("FarKerb").transform;
                                fk.SetParent(go.transform, false);
                                fk.position = far;
                                pc.FarKerb = fk;
                                pc.Zebra = false;
                                midBlock.Add(pc);
                            }
                            break;
                        }
                    }
                if (midBlock.Count > 0) Physics.SyncTransforms();
                midCount = midBlock.Count / 2;
            }
            foreach (var pc in gen.Crossings.Concat(midBlock))
            {
                if (pc == null || !pc.name.EndsWith(" A")) continue;
                Vector3 near = OnGround(pc.NearPoint), far = OnGround(pc.FarPoint);
                bool on1 = NearestOn(near, out var s1, out int i1), on2 = NearestOn(far, out var s2, out int i2);
                var l1 = on1 ? Leg(s1, i1) : KerbLeg(near, far); var l2 = on2 ? Leg(s2, i2) : KerbLeg(far, near);
                if (l1 == null || l2 == null)
                {
                    noPavement++;
                    continue;
                }
                if (on1 && on2 && s1 == s2) { sameSide++; continue; }
                if (!on1 || !on2) kerbLegs++;
                // (each side's walk 15 m and more: on one of 5 m by the kerb (6 points a metre apart) a walker was back at
                // the zebra every 8 s, and the main road's cars gave way to it again and again)
                float LegLength(List<Vector3> l) { float t = 0f; for (int j = 1; j < l.Count; j++) t += Flat(l[j] - l[j - 1]).magnitude; return t; }
                if (l1.Count < 6 || l2.Count < 6 || LegLength(l1) < 15f || LegLength(l2) < 15f) { tooShort++; continue; }
                var loop = new List<Vector3>(); var onPave = new List<int>();
                foreach (var q in l1) { onPave.Add(loop.Count); loop.Add(q); }
                loop.Add(near); loop.Add(far);
                for (int j = l2.Count - 1; j >= 0; j--) { onPave.Add(loop.Count); loop.Add(l2[j]); }
                for (int j = 1; j < l2.Count; j++) { onPave.Add(loop.Count); loop.Add(l2[j]); }
                loop.Add(far); loop.Add(near);
                for (int j = l1.Count - 1; j >= 1; j--) { onPave.Add(loop.Count); loop.Add(l1[j]); }
                crossLoops.Add((loop, onPave, (near + far) / 2f, pc.Zebra && pc.Signal == null));
                if (midBlock.Contains(pc)) midLoops.Add(loop);
            }
            crossLoops = crossLoops.OrderBy(x => Near(x.at)).ToList();
        }
        var sync = FindAnyObjectByType<ExperimentDefinition>()?.AIPedestrians;
        var circuits = new Dictionary<List<Vector3>, WaypointCircuit>();
        var placed = new List<Vector3>();
        var participants = Participants();
        int count = 0, index = 0, crossers = 0, atZebras = 0, atMid = 0, pairs = 0, threes = 0;
        bool Free(Vector3 at) => !placed.Any(q => (q - at).sqrMagnitude < 4f * 4f) && !Cars.Any(c => c != null && (c.transform.position - at).sqrMagnitude < 3f * 3f) && !InParticipantsWay(at, participants);
        WaypointCircuit Circuit(List<Vector3> key, List<Vector3> loop, string label)
        {
            if (circuits.TryGetValue(key, out var made)) return made;
            var c = MakeCircuit(loop.Select(q => q - Vector3.up * 0.2f).ToList(), Routes.Count + 5000 + index++);
            c.name = label + " " + index;
            c.GetRoutePoint(0f);
            circuits[key] = c;
            return c;
        }
        // the walkers over the road first (a share of those the density gives, one at each crossing, the nearest first)
        int crossTarget = Mathf.RoundToInt(Mathf.Min(places.Count, MaxPedestrians) * CrossingShare);
        foreach (var (loop, onPave, _, zebra) in crossLoops)
        {
            if (crossers >= crossTarget || count >= MaxPedestrians) break;
            int k = onPave[rng.Next(onPave.Count)];
            var at = loop[k];
            if (!Free(at)) continue;
            float along = 0f;
            for (int j = 1; j <= k; j++) along += Vector3.Distance(loop[j - 1], loop[j]);
            if (Place(Circuit(loop, loop, "Map crossing walk"), along, at)) { crossers++; if (zebra) atZebras++; if (midLoops.Contains(loop)) atMid++; }
        }
        foreach (var (line, i) in places)
        {
            if (count >= MaxPedestrians) break;
            var at = line[i];
            if (!Free(at)) continue;
            // there and back along the stretch (the circuit closes where it began)
            var back = new List<Vector3>(line);
            for (int k = line.Count - 2; k >= 1; k--) back.Add(line[k]);
            var circuit = Circuit(line, back, "Map pavement");
            // (going one way or the other along it)
            float along = alongOf[line][i];
            float progress = rng.NextDouble() < 0.5 ? circuit.OpenLength - along : along;
            if (Place(circuit, progress, at))
            {
                var lead = Pedestrians[Pedestrians.Count - 1];
                var walker = new Walker { Ped = lead, Half = alongOf[line][line.Count - 1] };
                walker.Group.Add(lead);
                _walkers.Add(walker);
                // (one in five walks as a pair, one in twenty as three, side by side, at the slowest one's pace: in a
                // Dutch street some third of the people walk with someone; all walked alone)
                double g = rng.NextDouble();
                int others = g < 0.05 ? 2 : g < 0.25 ? 1 : 0;
                if (others > 0 && count + others <= MaxPedestrians)
                {
                    var way = Flat(circuit.GetRoutePoint(progress + 2f).position - at);
                    var right = Vector3.Cross(Vector3.up, way.sqrMagnitude > 1e-4f ? way.normalized : Vector3.forward);
                    // (each beside the walk's line, a body's room clear there: a pavement's room for one walker at its
                    // middle, 0.65 m, was not found beside it for 97 of 100; the other way round where one side has none)
                    float[] sides = others == 1 ? new[] { -0.4f, 0.4f } : new[] { -0.7f, 0f, 0.7f };
                    bool RoomAt(float side) { var t = at + right * side; return Walkable(t) && Clear(t, 0.3f); }
                    if (!Enumerable.Range(1, others).All(m => RoomAt(sides[m]))) for (int m = 0; m < sides.Length; m++) sides[m] = -sides[m];
                    lead.Side = sides[0];
                    for (int m = 1; m <= others; m++)
                    {
                        var q = at + right * sides[m];
                        if (!RoomAt(sides[m]) || !Place(circuit, progress, q)) continue;
                        var mate = Pedestrians[Pedestrians.Count - 1];
                        mate.Side = sides[m];
                        mate.WalksWith = lead;
                        if (lead.WalksWith == null) lead.WalksWith = mate;
                        walker.Group.Add(mate);
                    }
                    if (walker.Group.Count > 1)
                    {
                        float pace = walker.Group.Min(x => x.moveSpeed);
                        foreach (var x in walker.Group) x.moveSpeed = pace;
                        if (walker.Group.Count == 2) pairs++; else threes++;
                    }
                    else lead.Side = 0f;
                }
            }
        }
        // the places a walker may walk on to (WalkOn): every 10 m of every stretch, its circuit made when first used
        foreach (var st in stretches)
            for (int k = 2; k + 2 < st.Count; k += 5)
            {
                var line = st; float al = alongOf[st][k];
                _walkPlaces.Add((st[k], al, alongOf[st][st.Count - 1], () =>
                {
                    var back = new List<Vector3>(line);
                    for (int j = line.Count - 2; j >= 1; j--) back.Add(line[j]);
                    return Circuit(line, back, "Map pavement");
                }));
            }
        _walkRng = new System.Random(Seed + 31);
        Debug.Log($"MapTraffic: {count} pedestrians ({pairs} pairs and {threes} threes walking together) on {circuits.Count} stretches of pavement ({stretches.Count} stretches, {places.Count} places at {PedestriansPerKm:F1} per km); {crossers} of them walk over the road and back ({atZebras} at zebras without lights, {atMid} mid-block) at {crossLoops.Count} crossings with pavement at both kerbs ({crossLoops.Count(x => x.zebra)} zebras without lights, {midLoops.Count} of {midCount} mid-block ones on quiet streets, {kerbLegs} with a walk along the kerb's own pavement; of {gen.Crossings.Count / 2}: {noPavement} without pavement at a kerb, {sameSide} with one stretch at both, {tooShort} with too short a stretch)");

        bool Place(WaypointCircuit circuit, float progress, Vector3 at)
        {
            placed.Add(at);
            var prefab = avatars[rng.Next(avatars.Length)];
            var rp = circuit.GetRoutePoint(progress);
            var dir = Flat(rp.direction); if (dir.sqrMagnitude < 1e-4f) dir = Vector3.forward;
            var go = Instantiate(prefab, at, Quaternion.LookRotation(dir.normalized, Vector3.up));
            go.name = $"Map pedestrian {count} ({prefab.name.Replace("Pedestrian_", "")})";
            var ped = go.GetComponentInChildren<AIPedestrian>(true);
            if (ped == null) { Destroy(go); return false; }
            ped.Behaviour = AIPedestrian.BehaviourMode.BehaviourModels;
            ped.SampleWalkingSpeed = true;
            ped.Seed = Seed * 7919 + count;
            if (prefab.name.Contains("Child")) ped.AgeGroup = CoupledSim.Pedestrians.AgeGroup.Child;
            else if (rng.NextDouble() < 1.0 / 6.0) ped.AgeGroup = CoupledSim.Pedestrians.AgeGroup.Older;
            // (no slower than people in a city street walk: adults 1.0 m/s, children 0.9, older people 0.8; the 0.6 m/s the
            // model's distribution allows, 2.7 standard deviations under an adult's mean, looked like loitering)
            ped.MinWalkingSpeed = ped.AgeGroup == CoupledSim.Pedestrians.AgeGroup.Older ? 0.8f : ped.AgeGroup == CoupledSim.Pedestrians.AgeGroup.Child ? 0.9f : 1.0f;
            var anim = go.GetComponentInChildren<Animator>();
            if (anim != null) anim.enabled = true;
            // (walking from motion capture: a man's or a woman's walk, one of several normal walks, its own step phase)
            var walk = WalkController(prefab.name, rng);
            if (anim != null && walk != null) anim.runtimeAnimatorController = walk;
            // (posed whether a camera is known to see it or not: with the prefabs' culling, a video's camera did not count,
            // and pedestrians slid along in a standing pose in the README's rush-hour clip)
            if (anim != null) anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            ped.Init(circuit);
            ped.VaryGait(rng);
            var tracker = go.GetComponent<WaypointProgressTracker>();
            if (tracker != null) tracker.SetProgress(progress);
            var avatar = go.GetComponent<PlayerAvatar>();
            if (avatar != null) sync?.Register(avatar);
            Pedestrians.Add(ped);
            count++;
            return true;
        }
    }

    class Walker { public AIPedestrian Ped; public float Half; public bool Decided; public readonly List<AIPedestrian> Group = new List<AIPedestrian>(); }
    readonly List<Walker> _walkers = new List<Walker>();
    readonly List<(Vector3 at, float along, float half, Func<WaypointCircuit> circuit)> _walkPlaces = new List<(Vector3, float, float, Func<WaypointCircuit>)>();
    System.Random _walkRng;
    /// <summary>-debugTraffic's summary: walkers who came to the end of their stretch of pavement out of the participants'
    /// sight and walked on (were moved to another stretch, out of sight too), and those who turned there in sight.</summary>
    public static int WalkedOn, TurnedInSight;

    /// <summary>
    /// A walker at the end of its stretch of pavement (where it meets a road or a cycle path, or something in the way)
    /// turns and walks back; out of the participants' sight it walks on instead, as people go round a corner, over the
    /// road or into a door: it is moved to another stretch, out of their sight too, 35-180 m from them (ahead of them
    /// where it can), walking on. In Eindhoven 7 in 10 of the walkers near the participants turned at an end of their
    /// stretch and walked back the way they came; and the walkers stayed where they were placed while a car drove on.
    /// </summary>
    IEnumerator WalkOn()
    {
        var wait = new WaitForSeconds(0.25f);
        var participants = Participants(); float participantsAt = Time.time;
        while (true)
        {
            yield return wait;
            if (Time.time - participantsAt > 5f) { participants = Participants(); participantsAt = Time.time; }
            foreach (var w in _walkers)
            {
                var ped = w.Ped;
                if (ped == null || !ped.isActiveAndEnabled || ped.IsCrossing) continue;
                var tracker = ped.GetComponent<WaypointProgressTracker>();
                if (tracker == null || w.Half < 1f) continue;
                // (the stretch there and back: its ends at Half and at 0, twice Half)
                float p = Mathf.Repeat(tracker.ProgressDistance, 2f * w.Half);
                float toEnd = p < w.Half ? w.Half - p : 2f * w.Half - p;
                // (within 14 m of it: the tracker moves a walker's progress to the nearest point up to 25 m on, which on a
                // way there and back is the way back, up to half that short of the end; at 4 m short only 1 in 150 s was seen)
                if (toEnd > 14f) { w.Decided = false; continue; }
                if (w.Decided) continue;
                w.Decided = true;
                if (InSight(ped.transform.position, participants)) { TurnedInSight++; continue; }
                if (WalkOnTo(w, participants)) WalkedOn++;
            }
        }
    }

    bool WalkOnTo(Walker w, List<Transform> participants)
    {
        var ped = w.Ped;
        if (_walkPlaces.Count == 0 || participants.Count == 0) return false;
        // (ahead of a participant first, where they will come; then anywhere out of sight)
        for (int pass = 0; pass < 2; pass++)
            for (int tries = 0; tries < 60; tries++)
            {
                var (at, along, half, circuit) = _walkPlaces[_walkRng.Next(_walkPlaces.Count)];
                float near = float.MaxValue; Transform who = null;
                foreach (var t in participants)
                {
                    if (t == null) continue;
                    var r = at - t.position; r.y = 0f;
                    if (r.magnitude < near) { near = r.magnitude; who = t; }
                }
                if (who == null || near < 35f || near > 180f) continue;
                if (pass == 0 && Vector3.Dot(at - who.position, who.forward) < 0f) continue;
                if (InSight(at, participants) || InParticipantsWay(at, participants)) continue;
                bool taken = false;
                foreach (var other in AIPedestrian.Active)
                    if (other != null && !w.Group.Contains(other) && (other.transform.position - at).sqrMagnitude < 5f * 5f) { taken = true; break; }
                if (taken || Cars.Any(car => car != null && (car.transform.position - at).sqrMagnitude < 3f * 3f)) continue;
                var walk = circuit();
                if (walk == null) continue;
                // (one way or the other along it; the others with it beside it)
                float progress = _walkRng.NextDouble() < 0.5 ? along : 2f * half - along;
                ped.WalkOn(walk, progress, at);
                var way = Flat(walk.GetRoutePoint(progress + 2f).position - at);
                var right = Vector3.Cross(Vector3.up, way.sqrMagnitude > 1e-4f ? way.normalized : Vector3.forward);
                foreach (var mate in w.Group)
                    if (mate != null && mate != ped) mate.WalkOn(walk, progress, at + right * (mate.Side - ped.Side));
                w.Half = half; w.Decided = false;
                return true;
            }
        return false;
    }

    /// <summary>Whether a participant may see a place: within 20 m all round (mirrors, a turn of the head), within 90 m in the
    /// 75° to either side of their heading.</summary>
    static bool InSight(Vector3 q, List<Transform> participants)
    {
        foreach (var t in participants)
        {
            if (t == null) continue;
            var rel = q - t.position; rel.y = 0f;
            float d = rel.magnitude;
            if (d < 20f) return true;
            var f = t.forward; f.y = 0f;
            if (d < 90f && Vector3.Angle(f, rel) < 75f) return true;
        }
        return false;
    }

    /// <summary>Cyclists along the routes: on a cycle path or cycle track beside the road where there is one, else on the
    /// carriageway near its kerb (RideLine), not on roads over 60 km/h (motorways, trunk roads). The routes nearest the
    /// participants first, and on them the places nearest the participants (up to MaxCyclists), so the cyclists ride
    /// where they are seen, also on a map with long corridors.</summary>
    static readonly Dictionary<string, RuntimeAnimatorController> _walks = new Dictionary<string, RuntimeAnimatorController>();
    static readonly string[] WalkStyles = { "walk_neutral_01", "walk_neutral_02", "walk_neutral_03", "walk_stroll_01" };

    /// <summary>The walk controller for a pedestrian avatar (Resources/Pedestrians/Walk_Male or Walk_Female, built from the
    /// Rocketbox motion-capture clips by RocketboxWalkControllers), with its normal walk replaced by one of several
    /// (people walk differently: a stroll, a brisker step); null if the controllers are not there.</summary>
    /// <summary>A footway's points moved aside (up to 3 m: the drawn path can lie that far from OpenStreetMap's line) onto
    /// paving where they lie on grass or bare ground (never onto a cycle path or road).</summary>
    static List<Vector3> OntoPaving(List<Vector3> line)
    {
        var outLine = new List<Vector3>(line.Count);
        int moved = 0;
        for (int i = 0; i < line.Count; i++)
        {
            var q = line[i];
            var dir = line[Mathf.Min(i + 1, line.Count - 1)] - line[Mathf.Max(i - 1, 0)]; dir.y = 0f;
            var side = dir.sqrMagnitude > 1e-6f ? Vector3.Cross(Vector3.up, dir.normalized) : Vector3.right;
            var g = SeenGround(q);
            if (g != Ground.Pavement && g != Ground.Paving)
                for (int k = 1; k <= 24; k++)
                {
                    var t = q + side * ((k % 2 == 1 ? 1f : -1f) * 0.25f * ((k + 1) / 2));
                    var gt = SeenGround(t);
                    if (gt == Ground.Pavement || gt == Ground.Paving) { q = t; moved++; break; }
                }
            outLine.Add(q);
        }
        if (moved > 0 && Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0) Debug.Log($"TrafficDebug: the walker's footway: {moved} of {line.Count} points moved onto the paving");
        return outLine;
    }

    static readonly float[] Offsets = { 0f, 0.25f, -0.25f, 0.5f, -0.5f, 0.75f, -0.75f, 1f, -1f, 1.25f, -1.25f, 1.5f, -1.5f };

    static RuntimeAnimatorController WalkController(string avatar, System.Random rng)
    {
        bool female = avatar.Contains("Female") || avatar.Contains("Claudia");
        string style = WalkStyles[rng.Next(WalkStyles.Length)];
        string key = (female ? "f_" : "m_") + style;
        if (_walks.TryGetValue(key, out var cached)) return cached;
        var baseController = Resources.Load<RuntimeAnimatorController>(female ? "Pedestrians/Walk_Female" : "Pedestrians/Walk_Male");
        RuntimeAnimatorController result = baseController;
        if (baseController != null)
        {
            var neutral = baseController.animationClips.FirstOrDefault(c => c.name.EndsWith("walk_neutral_01"));
            var clip = baseController.animationClips.FirstOrDefault(c => c.name == key);
            if (neutral != null && clip != null && clip != neutral)
            {
                var o = new AnimatorOverrideController(baseController) { name = "Walk " + key };
                o[neutral] = clip;
                result = o;
            }
        }
        _walks[key] = result;
        return result;
    }

    /// <summary>Whether a place is in a participant's way now: within 8 m of one, or in the 25 m in front of one (3 m to
    /// either side). Cyclists and pedestrians are placed after the participants have started (in New York a cyclist was
    /// placed in front of the autopilot's bonnet, and it drove into it).</summary>
    static bool InParticipantsWay(Vector3 q, List<Transform> participants)
    {
        foreach (var t in participants)
        {
            if (t == null) continue;
            var rel = q - t.position; rel.y = 0f;
            if (rel.sqrMagnitude < 8f * 8f) return true;
            var f = t.forward; f.y = 0f; f.Normalize();
            float along = Vector3.Dot(rel, f), across = Mathf.Abs(Vector3.Dot(rel, Vector3.Cross(Vector3.up, f)));
            if (along > 0f && along < 25f && across < 3f) return true;
        }
        return false;
    }

    static List<Transform> Participants() => InOrder.All<PlayerAvatar>().Where(a => !a.name.StartsWith("Map ") && a.GetComponent<AIPedestrian>() == null).Select(a => a.transform).ToList();

    IEnumerator SpawnCyclists()
    {
        var sumo = FindAnyObjectByType<SumoBridge>();
        var bikes = sumo != null && sumo.BicyclePrefabs != null && sumo.BicyclePrefabs.Length > 0 ? sumo.BicyclePrefabs : _syncSystem.Prefabs.Where(p => p != null && p.name.Contains("Bicycle") && !p.name.Contains("Race")).ToArray();
        var raceBike = _syncSystem.Prefabs.FirstOrDefault(p => p != null && p.name.Contains("RaceBicycle"));
        if (bikes.Length == 0 || CyclistsPerKm <= 0f || MaxCyclists <= 0) yield break;
        var country = OsmMap.Current.Info.Country ?? "";
        float perKm = CyclistsPerKm;   // (the country's cycling in it already: ApplyDensities)
        bool lht = OsmMap.Current.Info.LeftHandTraffic;
        var rng = new System.Random(Seed + 11);
        var players = InOrder.All<PlayerAvatar>().Where(a => !a.name.StartsWith("Map ") && a.GetComponent<AIPedestrian>() == null).Select(a => a.transform.position).ToList();
        if (players.Count == 0) players.Add(Vector3.zero);
        float Near(Vector3 q) => NearParticipants(q, players);
        // each route's stretch for cyclists: the one nearest the participants without a road over 60 km/h
        var stretches = new List<(WaypointCircuit route, float from, float to, float near)>();
        foreach (var route in Routes.ToList())
        {
            float from = -1f, near = float.MaxValue;
            (float from, float to, float near) best = (0f, 0f, float.MaxValue);
            for (float d = 0f; d <= route.OpenLength; d += 10f)
            {
                var q = route.GetRoutePoint(d).position;
                bool town = d < route.OpenLength - 10f && RoadSpeedLimits.At(q) <= 60f;
                if (town) { if (from < 0f) { from = d; near = float.MaxValue; } near = Mathf.Min(near, Near(q)); }
                else if (from >= 0f) { if (d - from >= 150f && near < best.near) best = (from, d, near); from = -1f; }
            }
            if (best.near < float.MaxValue) stretches.Add((route, best.from, best.to, best.near));
        }
        stretches.Sort((x, y) => x.near.CompareTo(y.near));
        var places = new List<(WaypointCircuit bike, int i, float d, Vector3 at)>();
        var stretchOf = new Dictionary<WaypointCircuit, (WaypointCircuit route, float from, float to, List<Vector3> line)>();
        int index = 0;
        foreach (var (route, from, to, near) in stretches)
        {
            // (enough places near the participants: the further routes would not get any)
            if (places.Count >= MaxCyclists * 2 && near > places.Select(x => Near(x.at)).OrderBy(x => x).ElementAt(MaxCyclists - 1)) break;
            var kerb = RideLine(route, from, to, 4f, lht, true);
            if (kerb.Count < 10) continue;
            var before = DebugRide ? new List<Vector3>(kerb) : null;
            KeepRideClear(kerb, lht, 0.7f);   // (posts, lamps, trees and walls: a cyclist rode into a street lamp)
            if (DebugRide)
                for (int i = 0; i < kerb.Count; i++)
                    if (Flat(kerb[i] - before[i]).magnitude > 0.2f) Debug.Log($"RideLine: route {index + 1} point {i} moved {Flat(kerb[i] - before[i]).magnitude:F2} m from ({before[i].x:F1},{before[i].z:F1}): {SeenGround(before[i])}, near {string.Join(", ", Physics.OverlapCapsule(before[i] + Vector3.up * 0.4f, before[i] + Vector3.up * 1.6f, 1f, ~0, QueryTriggerInteraction.Ignore).Where(c => c.attachedRigidbody == null && !DrivenOn(c)).Select(c => $"{c.transform.root.name}/{c.transform.parent?.name}/{c.name} {Flat(c.ClosestPoint(before[i] + Vector3.up) - before[i]).magnitude:F2} m").Take(4))}, signs {string.Join(", ", (_signPosts ?? new List<Vector3>()).Where(q => Flat(q - before[i]).magnitude < 1.5f).Select(q => $"{Flat(q - before[i]).magnitude:F2} m"))}");
            var ridden = new List<Vector3>(kerb); KeepOnBanks(ridden);
            var bikeRoute = MakeCircuit(ridden, Routes.Count + 1000 + index++);
            bikeRoute.centripetal = true;   // (see WaypointCircuit.centripetal; the cars' lanes keep the uniform spline, which they followed closer)
            bikeRoute.name = "Map cycle route " + index;
            bikeRoute.GetRoutePoint(0f);
            stretchOf[bikeRoute] = (route, from, to, kerb);
            float bikeLength = bikeRoute.OpenLength;
            int n = Mathf.RoundToInt(bikeLength / 1000f * perKm);
            for (int i = 0; i < n; i++)
            {
                float d = bikeLength * (i + 0.3f) / n;
                if (d <= bikeLength - 60f) places.Add((bikeRoute, i, d, bikeRoute.GetRoutePoint(d).position));
            }
        }
        // race cyclists: their own line on the carriageway (where the road is up to 50 km/h), made for a stretch when one
        // rides there; preferably a stretch whose cyclists are on a cycle path beside the road (where the race cyclist
        // overtakes no one on its line), on a map without cycle paths any
        var raceLines = new Dictionary<WaypointCircuit, WaypointCircuit>();
        bool cyclingCountry = country == "Netherlands" || country == "Belgium" || country == "Denmark";
        bool anyCyclePaths = OsmMap.Current.Generator != null && OsmMap.Current.Generator.CyclePaths.Count > 0;
        int raceCount = 0, raceIndex = 0;
        WaypointCircuit RaceRoute(WaypointCircuit bikeRoute)
        {
            if (raceLines.TryGetValue(bikeRoute, out var rr)) return rr;
            var (route, from, to, kerb) = stretchOf[bikeRoute];
            // (in the Netherlands, Belgium and Denmark a race cyclist takes the cycle path too wherever there is one: it is
            // compulsory there, and one on the road beside it is a sight one does not see)
            var line = RideLine(route, from, to, 4f, lht, cyclingCountry, RaceOnRoadUpToKmh, 1.0f);
            KeepRideClear(line, lht);
            rr = null;
            if (line.Count >= 10)
            {
                // (apart from the cyclists' line: more than 1.5 m on average, where both are)
                float apart = 0f; int m = Mathf.Min(line.Count, kerb.Count);
                for (int k = 0; k < m; k++) apart += Vector3.Distance(line[k], kerb[k]);
                if (!anyCyclePaths || cyclingCountry || apart / Mathf.Max(1, m) > 1.5f)
                {
                    KeepOnBanks(line);
                    rr = MakeCircuit(line, Routes.Count + 3000 + raceIndex++);
                    rr.centripetal = true;
                    rr.name = "Map race route " + raceIndex;
                    rr.GetRoutePoint(0f);
                    if (Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0)
                    {
                        int onCycle = line.Count(q => SeenGround(q) == Ground.Cycle), fast = line.Count(q => RoadSpeedLimits.At(q) > RaceOnRoadUpToKmh);
                        Debug.Log($"TrafficDebug: {rr.name}: {line.Count} points from ({line[0].x:F0},{line[0].z:F0}), {onCycle} of them on a cycle path or lane, {fast} beside roads over {RaceOnRoadUpToKmh:F0} km/h, {apart / Mathf.Max(1, m):F1} m from the cyclists' line");
                    }
                }
            }
            return raceLines[bikeRoute] = rr;
        }
        var spawn = new GameObject("Map cyclists spawn point").transform;
        int count = 0, pairs = 0;
        var placed = Cars.Select(c => c.transform.position).ToList();   // (6 m from every car and cyclist placed)
        var placedLane = new List<(Vector3 pos, Vector3 dir)>();   // (the cyclists placed, for their density per lane)
        float bikeSpacing = perKm > 0f ? Mathf.Clamp(1000f / perKm * 0.8f, 6f, 200f) : 6f;
        var participants = Participants();
        var used = new HashSet<WaypointCircuit>();
        foreach (var (bikeRoute, i, d, at) in places.OrderBy(x => Near(x.at)))
        {
            if (count >= MaxCyclists) break;
            // (every so often a race cyclist, on its line on the carriageway beside this stretch)
            bool race = raceBike != null && RaceCyclistShare > 0f && raceCount < Mathf.CeilToInt(MaxCyclists * RaceCyclistShare)
                && (count + 1) * RaceCyclistShare >= raceCount + 1f;
            var ride = bikeRoute; float rd = d;
            if (race)
            {
                var rr = RaceRoute(bikeRoute);
                if (rr == null) race = false;
                else { ride = rr; rd = Mathf.Min(d, rr.OpenLength - 60f); if (rd < 0f) race = false; }
                if (!race) { ride = bikeRoute; rd = d; }
            }
            var rp = ride.GetRoutePoint(rd);
            if (placed.Any(q => (q - rp.position).sqrMagnitude < 6f * 6f)) continue;
            // (and the density per lane, as the cars': the routes they ride share paths and roads)
            if (placedLane.Any(q => SameLaneWithin(q.pos, q.dir, rp.position, rp.direction, bikeSpacing))) continue;
            if (InParticipantsWay(rp.position, participants)) continue;
            if (VehicleAt(rp.position, rp.direction, 1.4f, 0.8f)) continue;
            if (AnimalAgent.All.Any(an => an != null && (an.transform.position - rp.position).sqrMagnitude < 3f * 3f)) continue;
            // (its bicycle clear of what stands beside its line: placed on a bend of a campus path, a cyclist stood 15 s with its
            // front wheel 15-30 cm into a hedge, in Eindhoven)
            if (!RiderClear(rp.position, rp.direction)) continue;
            placed.Add(rp.position); placedLane.Add((rp.position, rp.direction));
            // (the lanes a car keeps clear of, built again with it: the cyclists come over some seconds while the cars drive,
            // and without their routes a car moved up onto a cycle crossing and kept a rider waiting 70 s, in Eindhoven)
            if (used.Add(ride)) { CycleRoutes.Add(ride); _laneCells = null; TreesOffLanes(new[] { DrivenLine(ride) }, 0.4f); }
            var pos = rp.position;
            if (SurfaceAt(pos, out var on)) pos.y = on.y;
            var dir = rp.direction; dir.y = 0;
            spawn.SetPositionAndRotation(pos + Vector3.up * 0.05f, Quaternion.LookRotation(dir.normalized, Vector3.up));
            var p = spawnParams;
            p.SpawnPoint = spawn; p.Track = ride; p.Car = race ? raceBike : bikes[rng.Next(bikes.Length)]; p.color = Colors[rng.Next(Colors.Length)]; p.SpawnDriver = true;
            var bike = Spawn(p, false);
            bike.GetComponent<WaypointProgressTracker>().SetProgress(rd);
            bike.name = race ? $"Map race cyclist {ride.name.Substring("Map race route ".Length)} {i}" : $"Map cyclist {bikeRoute.name.Substring("Map cycle route ".Length)} {i}";
            var t = bike.gameObject.AddComponent<TrafficCar>();
            t.VehicleLength = 1.8f; t.LaneHalfWidth = 0.8f;
            // (the rider pedals and looks round whether a camera is known to see it or not, as the pedestrians)
            foreach (var an in bike.GetComponentsInChildren<Animator>(true)) an.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            if (!race) t.InitRideLane(new System.Random(rng.Next()), OsmMap.Current.Info.LeftHandTraffic);
            // city cyclists about 16 km/h; race cyclists about 32 km/h (28-38), quicker off the mark
            float v = race ? (32f + Normal(rng) * 2.5f) / 3.6f : (16f + Normal(rng) * 3f) / 3.6f;
            t.Init(CoupledSim.Traffic.CarFollowingModelType.IDM, race ? Mathf.Clamp(v, 7.8f, 10.5f) : Mathf.Clamp(v, 2.5f, 7f), new System.Random(rng.Next()));
            if (race && t.Model is CoupledSim.Traffic.IntelligentDriverModel idm) { idm.MaxAcceleration = Mathf.Max(idm.MaxAcceleration, 1.6f); t.VehicleLength = 1.75f; raceCount++; }
            t.Speed = v * 0.7f;
            bike.gameObject.AddComponent<MapRouteRecycler>().KeepNear = true;
            Cars.Add(t);
            count++;
            // (one in seven on a cycle path with another beside it, two abreast, as the Dutch ride, legally: towards the
            // middle of the path, 0.9 m out, where there is room for both; not race cyclists)
            if (!race && count < MaxCyclists && rng.NextDouble() < 1.0 / 7.0)
            {
                var right = Vector3.Cross(Vector3.up, dir.normalized);
                var q = pos + right * ((OsmMap.Current.Info.LeftHandTraffic ? 1f : -1f) * 0.9f);
                if (SeenGround(q) == Ground.Cycle && !AtDrop(q, right) && RiderClear(q, rp.direction) && !VehicleAt(q, rp.direction, 1.4f, 0.35f) && !InParticipantsWay(q, participants))
                {
                    spawn.SetPositionAndRotation(q + Vector3.up * 0.05f, Quaternion.LookRotation(dir.normalized, Vector3.up));
                    var p2 = spawnParams;
                    p2.SpawnPoint = spawn; p2.Track = ride; p2.Car = bikes[rng.Next(bikes.Length)]; p2.color = Colors[rng.Next(Colors.Length)]; p2.SpawnDriver = true;
                    var mateBike = Spawn(p2, false);
                    mateBike.GetComponent<WaypointProgressTracker>().SetProgress(rd);
                    mateBike.name = $"Map cyclist {bikeRoute.name.Substring("Map cycle route ".Length)} {i}b";
                    var m = mateBike.gameObject.AddComponent<TrafficCar>();
                    m.VehicleLength = 1.8f; m.LaneHalfWidth = 0.8f;
                    foreach (var an in mateBike.GetComponentsInChildren<Animator>(true)) an.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    m.RideBeside(t);
                    m.Init(CoupledSim.Traffic.CarFollowingModelType.IDM, t.DesiredSpeed, new System.Random(rng.Next()));
                    m.Speed = t.Speed;
                    mateBike.gameObject.AddComponent<MapRouteRecycler>().KeepNear = true;
                    Cars.Add(m);
                    placed.Add(q);
                    count++; pairs++;
                }
            }
        }
        // (the cycle routes without a cyclist)
        int withCyclists = used.Count;
        foreach (var (bikeRoute, _, _, _) in places) if (used.Add(bikeRoute)) Destroy(bikeRoute.gameObject);
        foreach (var rr in raceLines.Values) if (rr != null && used.Add(rr)) Destroy(rr.gameObject);
        _laneCells = null;   // (built again with the cycle routes)
        Destroy(spawn.gameObject);
        Debug.Log($"MapTraffic: {count} cyclists on {withCyclists} cycle routes ({pairs} pairs riding two abreast; {raceCount} of them race cyclists{(cyclingCountry ? ", on the cycle path where there is one" : " on the carriageway")}){(BankMoves > 0 ? $"; {BankMoves} riding-line points kept on paths on banks" : "")}{(Loops > 0 ? $"; {Loops} loops at corners cut out of their lines ({LoopPoints} points), {RideBendsEased} points eased out of bends under 4 m" : "")}");
    }

    List<List<Vector3>> _correctedLanes;

    /// <summary>One more lane (the autopilot's route to a destination) given the traffic routes' corrections, against
    /// their lanes: KeepOnCarriageway, smoothed, KeepOnCarriageway again, SpreadFromOncoming, KeepLaneClear.</summary>
    List<Vector3> CorrectLane(List<Vector3> lane)
    {
        var all = new List<List<Vector3>>(_correctedLanes ?? new List<List<Vector3>>()) { lane };
        Physics.SyncTransforms();
        BuildOncomingIndex(all);
        KeepOnCarriageway(lane);
        lane = SmoothMoved(lane);
        all[all.Count - 1] = lane;
        BuildOncomingIndex(all);
        KeepOnCarriageway(lane);
        BuildOncomingIndex(all);
        SpreadFromOncoming(lane, OsmMap.Current.Info.LeftHandTraffic);
        BuildOncomingIndex(all);
        int left = 0;
        KeepLaneClear(lane, ref left);
        _oncoming = null;
        return lane;
    }

    /// <summary>
    /// Routes for the streets near the participants that the map's through routes (edge to edge) leave out: every road
    /// stretch within 300 m of a participant without a route lane on it (none within 6 m, the same way) gets a route from
    /// there, the quickest some 500 m on (MapRoutes.ShortestPath), at most 16 per participant, 40 m apart; they then
    /// get the routes' corrections and their share of the traffic like the others. On the TU/e campus, none of the 140
    /// routes used De Zaale, and the participant drove alone through the rush hour.
    /// </summary>
    List<List<Vector3>> LocalRoutes(List<List<Vector3>> lanes, List<CoupledSim.Maps.MapRoutes.RoadLine> lines, bool lht)
    {
        var result = new List<List<Vector3>>();
        var participants = InOrder.All<PlayerAvatar>().Where(a => !a.name.StartsWith("Map ") && a.GetComponent<AIPedestrian>() == null).Select(a => a.transform.position).ToList();
        if (participants.Count == 0 || lines == null) return result;
        // the lanes' points every 2 m with their headings, in 6 m cells
        var cells = new Dictionary<long, List<(Vector3 p, Vector3 d)>>();
        long Cell(Vector3 q) => ((long)Mathf.FloorToInt(q.x / 6f) << 32) ^ (uint)Mathf.FloorToInt(q.z / 6f);
        void AddLane(List<Vector3> l)
        {
            for (int i = 0; i + 1 < l.Count; i++)
            {
                var d = Flat(l[i + 1] - l[i]); if (d.sqrMagnitude < 1e-4f) continue;
                var k = Cell(l[i]); if (!cells.TryGetValue(k, out var c)) cells[k] = c = new List<(Vector3, Vector3)>();
                c.Add((l[i], d.normalized));
            }
        }
        foreach (var l in lanes) AddLane(l);
        bool Covered(Vector3 q, Vector3 dir)
        {
            int cx = Mathf.FloorToInt(q.x / 6f), cz = Mathf.FloorToInt(q.z / 6f);
            for (int x = cx - 1; x <= cx + 1; x++) for (int z = cz - 1; z <= cz + 1; z++)
                if (cells.TryGetValue(((long)x << 32) ^ (uint)z, out var c))
                    foreach (var (p, d) in c) if (Flat(p - q).sqrMagnitude < 36f && Vector3.Dot(d, dir) > 0.5f) return true;
            return false;
        }
        var done = new HashSet<long>();
        foreach (var who in participants)
        {
            int made = 0;
            var candidates = new List<(Vector3 at, Vector3 dir, float dist)>();
            foreach (var r in lines)
            {
                if (r.Line == null || r.Line.Count < 2 || r.SpeedKmh > 70f) continue;
                for (int i = 0; i + 1 < r.Line.Count; i++)
                {
                    var a = new Vector3(r.Line[i].X, r.Line[i].Y, r.Line[i].Z); var b = new Vector3(r.Line[i + 1].X, r.Line[i + 1].Y, r.Line[i + 1].Z);
                    float len = Vector3.Distance(a, b);
                    for (float t = 0f; t < len; t += 20f)
                    {
                        var q = Vector3.Lerp(a, b, t / Mathf.Max(len, 1e-3f));
                        float dist = Flat(q - who).magnitude;
                        if (dist > 300f) continue;
                        var dir = Flat(b - a).normalized;
                        candidates.Add((q, dir, dist));
                        if (!r.OneWay) candidates.Add((q, -dir, dist));
                    }
                }
            }
            foreach (var (at, dir, dist) in candidates.OrderBy(c => c.dist))
            {
                if (made >= 16) break;
                var key = ((long)Mathf.FloorToInt(at.x / 40f) << 32) ^ (uint)Mathf.FloorToInt(at.z / 40f);
                // (the lane is to the driver's side of the road's centre line: looked for there)
                var side = Vector3.Cross(Vector3.up, dir) * (lht ? -1f : 1f);
                if (Covered(at + side * 1.5f, dir) || Covered(at, dir) || !done.Add(key * 2 + (dir.x + dir.z > 0f ? 1 : 0))) continue;
                var to = at + dir * 500f;
                var path = CoupledSim.Maps.MapRoutes.ShortestPath(lines, new System.Numerics.Vector3(at.x, at.y, at.z), new System.Numerics.Vector3(dir.x, 0f, dir.z),
                    new System.Numerics.Vector3(to.x, 0f, to.z), lht);
                if (path.Count < 2) continue;
                var lane = path.Select(q => new Vector3(q.X, q.Y, q.Z)).ToList();
                // (up to where it turns back: the quickest way to a point 500 m on went round a street's end loop and
                // back, a U-turn 3.3 m across that no car can drive, and the cars on it swung 1-5 m off their lane, in
                // Eindhoven; through traffic does not go round them)
                int back = TurnsBackAt(lane);
                if (back >= 0) { lane.RemoveRange(back + 1, lane.Count - back - 1); LocalUTurnsCut++; }
                float length = 0f; for (int i = 1; i < lane.Count; i++) length += Vector3.Distance(lane[i - 1], lane[i]);
                if (length < 150f) continue;
                result.Add(lane);
                AddLane(lane);
                made++;
            }
        }
        if (result.Count > 0) Debug.Log($"MapTraffic: {result.Count} local routes for the streets near the participants that the through routes leave out{(LocalUTurnsCut > 0 ? $" ({LocalUTurnsCut} ended before they turned back)" : "")}");
        return result;
    }
    static int LocalUTurnsCut;

    /// <summary>The first point of a lane after which it turns back (its heading reversed, more than 150 degrees, within
    /// 25 m along it), or -1.</summary>
    static int TurnsBackAt(List<Vector3> lane)
    {
        for (int i = 0; i + 1 < lane.Count; i++)
        {
            var d0 = Flat(lane[i + 1] - lane[i]);
            if (d0.sqrMagnitude < 1e-4f) continue;
            float along = 0f;
            for (int j = i + 1; j + 1 < lane.Count && along < 25f; j++)
            {
                along += Flat(lane[j] - lane[j - 1]).magnitude;
                var d1 = Flat(lane[j + 1] - lane[j]);
                if (d1.sqrMagnitude > 1e-4f && Vector3.Angle(d0, d1) > 150f) return i;
            }
        }
        return -1;
    }

    /// <summary>The participant's car drives itself along the route nearest to it (where it points).</summary>
    void Autopilot()
    {
        var ps = NetworkingManager.Instance != null ? NetworkingManager.Instance.PlayerSystem : null;
        var me = ps != null ? ps.LocalPlayer : null;
        if (me == null) return;
        if (me.GetComponent<TwoWheelerController>() != null || me.GetComponent<KeyboardPlayerMovement>() != null) { WalkOrRide(me); return; }
        if (me.Type != AvatarType.Driver || Routes.Count == 0) { Debug.LogWarning("MapTraffic: no autopilot for this role"); return; }
        var tracker = me.GetComponent<WaypointProgressTracker>();
        var aiCar = me.GetComponent<AICar>();
        if (tracker == null || aiCar == null) { Debug.LogWarning("MapTraffic: this car has no automation"); return; }
        WaypointCircuit best = null; float bestD = 0f, bestScore = float.MaxValue;
        var at = me.transform.position; var fwd = me.transform.forward;
        // destination=lat,lon (-destination): the quickest route there through the road network
        best = RouteToDestination(at, fwd, out bestD);
        if (best != null) bestScore = 0f;
        // (a route whose lane runs over unpaved ground in the next 300 m, where OpenStreetMap's road crosses a verge or a
        // median the topography has as grass, counts as 20 m further away: of the routes along the participant's street, one
        // that keeps to the road is taken, then one that goes straight on)
        var unpaved = new Dictionary<WaypointCircuit, List<float>>();
        List<float> Unpaved(WaypointCircuit r)
        {
            if (unpaved.TryGetValue(r, out var u)) return u;
            u = new List<float>();
            for (float d = 0; d < r.OpenLength; d += 2f) if (SeenGround(r.GetRoutePoint(d).position) is var g && (g == Ground.Green || g == Ground.Bare)) u.Add(d);
            return unpaved[r] = u;
        }
        if (best == null)
        foreach (var r in Routes)
            for (float d = 0; d < r.OpenLength - 150f; d += 4f)
            {
                var rp = r.GetRoutePoint(d);
                float score = (rp.position - at).sqrMagnitude + (Vector3.Dot(rp.direction, fwd) < 0.5f ? 400f : 0f);
                if (score >= bestScore || (rp.position - at).sqrMagnitude > 900f) { if (score < bestScore) { bestScore = score; best = r; bestD = d; } continue; }
                if (Unpaved(r).Exists(x => x >= d && x <= d + 300f)) score += 400f;
                // (of routes running together along the street, the one that goes straight on rather than turning off at
                // the next junction: as 2 m further for every 90° it turns in the next 150 m)
                if ((rp.position - at).sqrMagnitude < 25f)
                {
                    float turn = 0f; var prevDir = rp.direction;
                    for (float k = 10f; k <= 150f && d + k < r.OpenLength; k += 10f) { var dir = r.GetRoutePoint(d + k).direction; turn += Vector3.Angle(Flat(prevDir), Flat(dir)); prevDir = dir; }
                    score += 4f * turn / 90f;
                }
                if (score < bestScore) { bestScore = score; best = r; bestD = d; }
            }
        if (System.Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0)
        {
            var near = Routes.Select(r => { float bd = float.MaxValue, dd = 0f; for (float d = 0; d < r.OpenLength; d += 4f) { var q = r.GetRoutePoint(d); float x = (q.position - at).sqrMagnitude; if (x < bd) { bd = x; dd = d; } } return (r, Mathf.Sqrt(bd), dd, Vector3.Dot(r.GetRoutePoint(dd).direction, fwd)); })
                .OrderBy(t => t.Item2).Take(6).Select(t => $"{t.r.name} {t.Item2:F0} m at {t.dd:F0} of {t.r.OpenLength:F0} m, heading {t.Item4:F2}");
            Debug.Log("TrafficDebug: routes near the participant: " + string.Join("; ", near));
        }
        if (best == null)
        {
            foreach (var r in Routes)
                if (r != null && (best == null || r.OpenLength > best.OpenLength)) { best = r; bestD = 0f; }
        }
        if (best == null) { Debug.LogWarning("MapTraffic: no suitable route for autopilot"); return; }
        var start = best.GetRoutePoint(bestD);
        if (System.Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0)
        {
            // the ground across the lane where the autopilot starts, as seen (left to right, every 0.5 m)
            var across = Vector3.Cross(Vector3.up, new Vector3(start.direction.x, 0f, start.direction.z).normalized);
            var sb = new System.Text.StringBuilder();
            for (int k = -10; k <= 10; k++) { var g = SeenGround(start.position + across * (k * 0.5f)); sb.Append(k == 0 ? "[" : "").Append(g == Ground.Road ? 'R' : g == Ground.Cycle ? 'C' : g == Ground.Pavement ? 'P' : g == Ground.Paving ? 'p' : g == Ground.Green ? 'G' : g == Ground.Bare ? 'b' : '-').Append(k == 0 ? "]" : ""); }
            Debug.Log($"TrafficDebug: the ground across the autopilot's lane at its start, every 0.5 m from 5 m left (R road, C cycle, P pavement, p other paving, - none): {sb}");
            var path = new System.Text.StringBuilder();
            for (float d = bestD; d < Mathf.Min(best.OpenLength, bestD + 400f); d += 2f) { var q = best.GetRoutePoint(d).position; path.Append($" {q.x:F1},{q.z:F1}"); }
            Debug.Log($"TrafficDebug: the autopilot's route every 2 m:{path}");
            // the ground across the lane every 10 m along it (K: a parked car)
            // (every 2 m over the first 120 m, where the videos turn; then every 10 m)
            for (float d = bestD; d < Mathf.Min(best.OpenLength, bestD + 400f); d += d - bestD < 120f ? 2f : 10f)
            {
                var rp = best.GetRoutePoint(d);
                var ac = Vector3.Cross(Vector3.up, new Vector3(rp.direction.x, 0f, rp.direction.z).normalized);
                var row = new System.Text.StringBuilder();
                for (int k = -10; k <= 10; k++)
                {
                    var q = rp.position + ac * (k * 0.5f);
                    bool parked = false;
                    int n = Physics.OverlapSphereNonAlloc(q + Vector3.up * 0.7f, 0.2f, _near, ~0, QueryTriggerInteraction.Ignore);
                    for (int j = 0; j < n && !parked; j++) for (var t = _near[j].transform; t != null; t = t.parent) if (t.name == "Parked car") { parked = true; break; }
                    var g = SeenGround(q);
                    row.Append(k == 0 ? "[" : "").Append(parked ? 'K' : g == Ground.Road ? 'R' : g == Ground.Cycle ? 'C' : g == Ground.Pavement ? 'P' : g == Ground.Paving ? 'p' : g == Ground.Green ? 'G' : g == Ground.Bare ? 'b' : '-').Append(k == 0 ? "]" : "");
                }
                var under = new System.Text.StringBuilder();
                int nh = Physics.RaycastNonAlloc(rp.position + Vector3.up * 4f, Vector3.down, _groundHits, 10f, ~0, QueryTriggerInteraction.Ignore);
                for (int j = 0; j < nh; j++) under.Append($" {_groundHits[j].collider.name}@{_groundHits[j].point.y:F2}");
                Debug.Log($"TrafficDebug: across the autopilot's lane at {d - bestD:F0} m ({rp.position.x:F1},{rp.position.z:F1}): {row} (under it:{under})");
            }
        }
        // (facing along the route ahead: a closed circuit's direction at its start points back along its closing piece,
        // and the autopilot stood facing into the TU/e's Atlas, its route running the other way)
        var ahead = best.GetRoutePoint(Mathf.Min(bestD + 3f, best.OpenLength)).position - start.position; ahead.y = 0f;
        if (ahead.sqrMagnitude < 0.25f) { ahead = start.direction; ahead.y = 0f; }
        if ((start.position - at).sqrMagnitude > 9f || Vector3.Angle(Flat(fwd), ahead) > 45f)
        {
            var p = start.position;
            if (MapTraffic.SurfaceAt(p, out var on)) p.y = on.y + 0.1f;
            var rb = me.GetComponent<Rigidbody>();
            var rot = Quaternion.LookRotation(ahead.normalized, Vector3.up);
            if (rb != null) { rb.position = p; rb.rotation = rot; rb.linearVelocity = Vector3.zero; }
            me.transform.SetPositionAndRotation(p, rot);
        }
        tracker.Init(best);
        tracker.SetProgress(bestD);
        _autopilotRoute = best; _autopilotFrom = bestD;
        _wayAhead.Clear();
        for (float w = 20f; w <= 1200f && bestD + w < best.OpenLength; w += 20f) _wayAhead.Add((best.GetRoutePoint(bestD + w).position, 0.3f * w));
        aiCar.target = tracker.target;
        if (!me.TryGetComponent<AutomatedDriving>(out var automation)) automation = me.gameObject.AddComponent<AutomatedDriving>();
        automation.Mode = AutomatedDriving.DrivingMode.TrafficModel;
        automation.DesiredSpeedKmh = AutopilotKmh;
        automation.SpeedLimitFactor = AutopilotFixed ? 0f : 1f;
        ps.ActivatePlayerAICar();
        me.gameObject.AddComponent<MapRouteRecycler>().Recycle = false;   // (it stops at its route's end)
        if (!best.name.StartsWith("Route to ")) StartCoroutine(CarryOnAtRouteEnd(tracker));
        Debug.Log($"MapTraffic: autopilot at {AutopilotKmh} km/h{(AutopilotFixed ? "" : " in town, the speed limit on faster roads")} on {best.name} from {bestD:F0} m, at {start.position} (the participant was at {at})");
    }

    /// <summary>
    /// The participant's car drives on where its route ends: before the end it changes over to another of the map's routes
    /// that runs along the same lane there and goes on (<see cref="CarryOn"/>). Most routes near the participants go some
    /// 500 m (LocalRoutes) and the car starts part of the way along one: of the benchmark's 40 drives, 24 started with under
    /// 500 m left (45 s at 40 km/h), and in three the car stood at its route's end, in the middle of a street, for the
    /// rest of the drive. Where none of them goes on, it takes a way through the streets themselves (<see cref="WaysOn"/>).
    /// Where there is none either (in Delft a one-way street along a canal leaves the map with no turn before it) it
    /// stops. A destination (RouteToDestination) is an end.
    /// </summary>
    IEnumerator CarryOnAtRouteEnd(WaypointProgressTracker tracker)
    {
        // (AutomatedDriving adds the traffic model when it starts)
        TrafficCar car = null;
        while (tracker != null && !(tracker.TryGetComponent(out car) && car.Model != null)) yield return null;
        const float lift = 0.2f;   // (MakeCircuit's: the lanes' points are that much lower)
        List<Vector3> Line(WaypointCircuit r) => r.waypointList.items.Select(w => w.position - Vector3.up * lift).ToList();
        var routes = Routes.Where(r => r != null && r.waypointList?.items != null).ToList();
        var lines = routes.Select(Line).ToList();
        int changes = 0;
        while (tracker != null && car != null && tracker.Circuit != null)
        {
            var now = tracker.Circuit; var way = Line(now);
            // (standing, as at the start, it can take a turn right ahead: in Cairo the only one before its route left the map was
            // 19 m on)
            float From() => tracker.ProgressDistance + (car.Speed < 1f ? 3f : 20f);
            var on = CarryOn(way, From(), lines, out int which, out float joinAt);
            if (on == null && _lines != null)
            {
                // (none of the routes goes on: a way through the streets themselves, with the traffic routes' corrections, off
                // its own as late as there is one)
                float left = now.OpenLength - From();
                for (float back = 60f; on == null && back < left + 60f; back += 60f)
                {
                    foreach (var l in WaysOn(way, Mathf.Min(back, left), _lines, OsmMap.Current.Info.LeftHandTraffic)) lines.Add(CorrectLane(l));
                    on = CarryOn(way, From(), lines, out which, out joinAt);
                    yield return null;   // (some 60 ms each)
                    if (tracker == null || car == null || tracker.Circuit != now) yield break;
                }
            }
            if (on == null)
            {
                Debug.Log($"MapTraffic: the autopilot's {now.name} ends {now.OpenLength - tracker.ProgressDistance:F0} m on and no way goes on from it");
                yield break;
            }
            // (as late as it can: on its own route up to 50 m before the place)
            while (tracker != null && tracker.Circuit == now && tracker.ProgressDistance < joinAt - 50f) yield return new WaitForSeconds(0.5f);
            if (tracker == null || car == null || tracker.Circuit != now) yield break;
            EaseBends(on);
            var route = MakeCircuit(on, 950 + changes);
            route.name = $"{now.name.Split(" and on")[0]} and on {++changes}";
            route.GetRoutePoint(0f);
            car.ChangeRoute(route);
            Debug.Log($"MapTraffic: the autopilot's {now.name} ends {now.OpenLength - tracker.ProgressDistance:F0} m on: it goes on along {(which < routes.Count ? routes[which].name : "the streets")} from {joinAt - tracker.ProgressDistance:F0} m ahead, {route.OpenLength - tracker.ProgressDistance:F0} m to drive");
            yield return null;
        }
    }

    /// <summary>
    /// Lanes through the street network that go on where a way ends, for a car whose route ends in the middle of a street
    /// that itself goes on, or could have turned off before it: the quickest ways from <paramref name="back"/> m before its
    /// end to places up to 600 m from there, straight ahead and to either side, each up to where it turns back. A route can end
    /// like that because it was cut where the way to its own goal turned back (LocalRoutes): one of the benchmark's
    /// drives in Eindhoven stood at such an end for its last 30 s, before a bridge over which the street goes on.
    /// </summary>
    public static List<List<Vector3>> WaysOn(List<Vector3> way, float back, IList<CoupledSim.Maps.MapRoutes.RoadLine> roads, bool lht)
    {
        var result = new List<List<Vector3>>();
        if (way == null || way.Count < 3 || roads == null) return result;
        static System.Numerics.Vector3 N(Vector3 v) => new System.Numerics.Vector3(v.x, v.y, v.z);
        int from = way.Count - 1;
        for (float d = 0f; from > 0 && d < back || from == way.Count - 1; from--) d += Vector3.Distance(way[from], way[from - 1]);
        var ahead = Flat(way[from + 1] - way[from]).normalized;
        foreach (float turn in new[] { 0f, 60f, -60f, 120f, -120f })
        {
            // (nearer the edge of a map no street reaches as far as 600 m: then a place less far off)
            List<System.Numerics.Vector3> path = null;
            for (float far = 600f; far > 100f && (path == null || path.Count < 2); far *= 0.5f)
                path = CoupledSim.Maps.MapRoutes.ShortestPath(roads, N(way[from]), N(ahead), N(way[from] + Quaternion.Euler(0f, turn, 0f) * ahead * far), lht);
            if (path.Count < 2) continue;
            var lane = path.Select(q => new Vector3(q.X, q.Y, q.Z)).ToList();
            int cut = TurnsBackAt(lane);
            if (cut >= 0) lane.RemoveRange(cut + 1, lane.Count - cut - 1);
            if (lane.Count > 1) result.Add(lane);
        }
        return result;
    }

    /// <summary>
    /// A way that goes on past its end along one of <paramref name="routes"/>: up to a point where that route runs in the same
    /// lane (within 0.6 m, the same way) and then along it, moved over onto it in 10 m. The one that goes furthest is
    /// taken, its further way counted up to 600 m, so that as much as possible of the way itself is kept
    /// (<paramref name="joinAt"/>: how far along it the change is; not before <paramref name="from"/> m). Null when none goes
    /// on 100 m further than the way itself.
    /// </summary>
    public static List<Vector3> CarryOn(List<Vector3> way, float from, IReadOnlyList<List<Vector3>> routes, out int which, out float joinAt)
    {
        which = -1; joinAt = 0f;
        if (way == null || way.Count < 2) return null;
        static float[] Along(List<Vector3> l)
        {
            var a = new float[l.Count];
            for (int i = 1; i < l.Count; i++) a[i] = a[i - 1] + Vector3.Distance(l[i - 1], l[i]);
            return a;
        }
        static Vector3 Way(List<Vector3> l, int i) => Flat(l[Mathf.Min(i + 1, l.Count - 1)] - l[Mathf.Max(i - 1, 0)]).normalized;
        const float cell = 3f;
        static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
        var along = Along(way);
        var cells = new Dictionary<long, List<int>>();
        for (int i = 0; i < way.Count; i++)
        {
            if (along[i] < from) continue;
            var k = Key(Mathf.FloorToInt(way[i].x / cell), Mathf.FloorToInt(way[i].z / cell));
            if (!cells.TryGetValue(k, out var l)) cells[k] = l = new List<int>();
            l.Add(i);
        }
        float best = along[way.Count - 1] + 100f; int bi = -1, bj = -1; var beside = Vector3.zero;
        for (int r = 0; r < routes.Count; r++)
        {
            var o = routes[r];
            if (o == null || o.Count < 2) continue;
            var ao = Along(o);
            for (int j = 0; j < o.Count; j++)
            {
                float further = Mathf.Min(600f, ao[o.Count - 1] - ao[j]);
                if (further < 100f) break;
                int cx = Mathf.FloorToInt(o[j].x / cell), cz = Mathf.FloorToInt(o[j].z / cell);
                for (int x = cx - 1; x <= cx + 1; x++)
                    for (int z = cz - 1; z <= cz + 1; z++)
                    {
                        if (!cells.TryGetValue(Key(x, z), out var l)) continue;
                        foreach (int i in l)
                        {
                            if (along[i] + further <= best || Mathf.Abs(way[i].y - o[j].y) > 1f) continue;
                            var d = Way(way, i); var gap = Flat(way[i] - o[j]);
                            float ahead = Vector3.Dot(gap, d); var side = gap - d * ahead;
                            if (Mathf.Abs(ahead) > 1.2f || side.magnitude > 0.6f || Vector3.Dot(d, Way(o, j)) < 0.97f) continue;
                            best = along[i] + further; which = r; bi = i; bj = j; beside = side;
                        }
                    }
            }
        }
        if (bi < 0) return null;
        joinAt = along[bi];
        var on = way.GetRange(0, bi + 1);
        var ab = Along(routes[which]);
        for (int j = bj + 1; j < routes[which].Count; j++)
        {
            // (not a point level with the last one, or behind it)
            if (on.Count == bi + 1 && Vector3.Dot(Flat(routes[which][j] - way[bi]), Way(way, bi)) < 0.5f) continue;
            on.Add(routes[which][j] + beside * Mathf.Clamp01(1f - (ab[j] - ab[bj]) / 10f));
        }
        return on;
    }

    /// <summary>The route from <paramref name="at"/> to destination=lat,lon (-destination) by the quickest way through the
    /// road network, with the distance along it nearest <paramref name="at"/>; null without a destination or a way there.</summary>
    WaypointCircuit RouteToDestination(Vector3 at, Vector3 fwd, out float startD, bool rider = false)
    {
        startD = 0f;
        var dest = Destination != null ? Destination.Split(',') : null;
        var roads = rider && _rideLines != null ? _rideLines : _lines;
        if (dest == null || dest.Length < 2 || roads == null || !double.TryParse(dest[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var dla)
            || !double.TryParse(dest[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var dlo)) return null;
        new CoupledSim.Maps.GeoProjection(OsmMap.Current.Info.Latitude, OsmMap.Current.Info.Longitude).ToLocal(dla, dlo, out var dx, out var dz);
        // (a rider from the requested start and its bearing: the second participant's spawn point is on the next road, on
        // the TU/e campus 20 m away on Den Dolech; the rider is then put at the beginning of the path)
        if (rider && OsmMap.Current.RequestedStartPose(out var sp, out var sh) && (new Vector2(sp.x - at.x, sp.z - at.z)).sqrMagnitude < 100f * 100f)
        {
            at = new Vector3(sp.x, at.y, sp.z);
            if (sh != Vector3.zero) fwd = sh;
        }
        var path = CoupledSim.Maps.MapRoutes.ShortestPath(roads, new System.Numerics.Vector3(at.x, at.y, at.z), new System.Numerics.Vector3(fwd.x, 0f, fwd.z),
            new System.Numerics.Vector3((float)dx, 0f, (float)dz), OsmMap.Current.Info.LeftHandTraffic);
        if (path.Count < 2)
        {
            Debug.LogWarning($"MapTraffic: no route from here to {Destination} ({CoupledSim.Maps.MapRoutes.Why}); the autopilot takes the nearest route");
            if (Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0)
                foreach (var r in OsmMap.Current.Generator.Roads)
                {
                    float m = r.Line.Min(q => (new Vector2(q.x - at.x, q.z - at.z)).magnitude);
                    if (m < 50f) Debug.Log($"TrafficDebug: road {r.Type} {m:F0} m away, from ({r.Line[0].x:F0},{r.Line[0].z:F0}) to ({r.Line[r.Line.Count - 1].x:F0},{r.Line[r.Line.Count - 1].z:F0}){(r.OneWay ? " one-way" : "")}{(r.NoThroughTraffic ? " no through traffic" : "")}{(r.PavedOver ? " on paving" : "")}");
                }
            return null;
        }
        // (the traffic's corrections: on the carriageway, smoothed, on it again, apart from the oncoming lane, clear of what
        // stands beside the road; with one pass, smoothed, it cut a corner over a lawn on the TU/e campus)
        var lane = CorrectLane(path.Select(q => new Vector3(q.X, q.Y, q.Z)).ToList());
        EaseBends(lane);
        var route = MakeCircuit(lane, 900);
        route.name = "Route to " + Destination;
        route.GetRoutePoint(0f);
        // (from the point of it nearest the participant: the path begins at the road's node behind them)
        float nearest = float.MaxValue;
        for (float d = 0f; d <= Mathf.Min(40f, route.OpenLength - 5f); d += 0.5f)
        {
            float e = (route.GetRoutePoint(d).position - at).sqrMagnitude;
            if (e < nearest) { nearest = e; startD = d; }
        }
        Debug.Log($"MapTraffic: the autopilot goes to {Destination}: {route.OpenLength / 1000f:F1} km");
        return route;
    }

    /// <summary>Pedestrians walk along the nearest long pavement; riders follow the route to their destination, else the nearest lane route, on its riding line (RideLine).</summary>
    void WalkOrRide(PlayerAvatar me)
    {
        var gen = OsmMap.Current.Generator;
        var at = me.transform.position; var fwd = me.transform.forward;
        List<Vector3> path = null;
        if (me.GetComponent<KeyboardPlayerMovement>() != null)
        {
            float best = float.MaxValue;
            foreach (var l in gen.Pavements)
            {
                if (l.Count < 2 || CoupledSim.Maps.MapRoutes.Length(l.Select(q => new System.Numerics.Vector3(q.x, q.y, q.z)).ToList()) < 40f) continue;
                foreach (var q in l) { float d = (q - at).sqrMagnitude; if (d < best) { best = d; path = l; } }
            }
        }
        else if (Routes.Count > 0)
        {
            // (to a destination by the quickest way there, as a driver; else the nearest route pointing the rider's way)
            var bestR = RouteToDestination(at, fwd, out float bestD, rider: true); float bestScore = float.MaxValue;
            bool toDestination = bestR != null;
            if (bestR == null)
            foreach (var r in Routes)
                for (float d = 0; d < r.OpenLength - 100f; d += 4f)
                {
                    var rp = r.GetRoutePoint(d);
                    // (near, pointing the rider's way, and with at least 300 m to go: the ride does not end round the corner)
                    float score = (rp.position - at).sqrMagnitude + (Vector3.Dot(rp.direction, fwd) < 0.3f ? 900f : 0f) + (r.OpenLength - d < 350f ? 2500f : 0f);
                    if (score < bestScore) { bestScore = score; bestR = r; bestD = d; }
                }
            if (bestR == null)
                foreach (var r in Routes)
                    if (r != null && (bestR == null || r.OpenLength > bestR.OpenLength)) { bestR = r; bestD = 0f; }
            if (bestR != null)
            {
                // bicycles, e-scooters and 25 km/h mopeds on the cycle path or track beside the road where there is one;
                // 45 km/h mopeds on the road; race cyclists on the road up to 50 km/h, on the cycle path beside faster roads
                var tw = me.GetComponent<TwoWheelerController>();
                bool moped = tw != null && tw.Type == CoupledSim.TwoWheelers.TwoWheelerType.Moped45;
                bool racer = tw != null && tw.Type == CoupledSim.TwoWheelers.TwoWheelerType.RaceBike;
                // (to the destination itself; a traffic route's last 50 m left out, where it leaves the map)
                float end = Mathf.Max(bestD + 6f, toDestination ? bestR.OpenLength - 1f : bestR.OpenLength - 50f);
                path = racer ? RideLine(bestR, bestD, end, 3f, OsmMap.Current.Info.LeftHandTraffic, false, RaceOnRoadUpToKmh, 1.0f)
                    : RideLine(bestR, bestD, end, 3f, OsmMap.Current.Info.LeftHandTraffic, !moped);
                KeepRideClear(path, OsmMap.Current.Info.LeftHandTraffic);
                KeepOnBanks(path);
                TreesOffLanes(new[] { path }, 0.4f);   // (the participant's own riding line too: one rode into a trunk on De Zaale)
                if (Array.IndexOf(CommandLine.Args, "-debugTraffic") >= 0 && _signPosts != null)
                {
                    // the sign posts nearest the riding line (its first 150 m), on the ground
                    var near = new List<(float d, Vector3 at)>();
                    foreach (var sp in _signPosts)
                    {
                        float best = float.MaxValue; float run = 0f;
                        for (int i = 0; i + 1 < path.Count && run < 150f; i++)
                        {
                            var a = path[i]; var b = path[i + 1]; run += Vector3.Distance(a, b);
                            var ab = b - a; ab.y = 0f; var aq = sp - a; aq.y = 0f;
                            float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector3.Dot(aq, ab) / ab.sqrMagnitude) : 0f;
                            best = Mathf.Min(best, (aq - ab * t).magnitude);
                        }
                        if (best < 3f) near.Add((best, sp));
                    }
                    Debug.Log($"TrafficDebug: {_signPosts.Count} sign posts; nearest to the rider's line: " + string.Join("; ", near.OrderBy(x => x.d).Take(5).Select(x => $"{x.d:F2} m at ({x.at.x:F1},{x.at.z:F1})")));
                }
            }
        }
        // (a walker's footway on the paving: OpenStreetMap's line can lie a metre beside the drawn path, on the verge)
        if (path != null && me.GetComponent<KeyboardPlayerMovement>() != null) path = OntoPaving(path);
        if (path == null || path.Count < 2) { Debug.LogWarning("MapTraffic: no path for the autopilot"); return; }
        // start on the path, facing along it
        int i0 = 0; float bd = float.MaxValue;
        for (int i = 0; i < path.Count - 1; i++) { float d = (path[i] - at).sqrMagnitude; if (d < bd) { bd = d; i0 = i; } }
        if (bd > 1f)
        {
            var p0 = path[i0]; var dir = path[Mathf.Min(i0 + 1, path.Count - 1)] - p0; dir.y = 0;
            if (SurfaceAt(p0, out var on)) p0.y = on.y + 0.05f;
            var rot = Quaternion.LookRotation(dir.sqrMagnitude > 1e-4f ? dir.normalized : me.transform.forward, Vector3.up);
            var rb = me.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = p0; rb.rotation = rot; rb.linearVelocity = Vector3.zero; }
            me.transform.SetPositionAndRotation(p0, rot);
            var tw = me.GetComponent<TwoWheelerController>();
            if (tw != null) tw.Teleport(p0, rot.eulerAngles.y);
        }
        me.gameObject.AddComponent<ParticipantAutopilot>().Init(path);
        SetWayAhead(path, i0);
        Debug.Log($"MapTraffic: autopilot for the {(me.GetComponent<KeyboardPlayerMovement>() != null ? "pedestrian" : "rider")} along {path.Count} points{(RideMoves > 0 ? $" ({RideMoves} of them moved clear of posts and pavement)" : "")}");
    }

    /// <summary>
    /// The lane routes come from OpenStreetMap's centre lines and widths; where the carriageway really is narrower or lies
    /// a little to the side (as the Dutch topography's surfaces show it), or has a painted cycle lane at its edge, a car on
    /// the lane would drive partly or wholly on the cycle path, cycle lane, pavement or parking strip beside it (and into the benches
    /// and posts there), or where the lanes of a junction cut across a grass verge or median (the Dutch topography's green
    /// areas), the corner of a canal's quay, or a bend's inside corner over the kerb (moved however short the stretch). Each point where the car's middle or either side (0.8 m out) is over a cycle path, cycle lane, pavement or
    /// such grass, as it is seen (<see cref="SeenGround"/>), is moved across by the least that keeps all three off them, at
    /// most 4.5 m (a lane on the far half of a two-way cycle path); the moves are smoothed (a median over 24 m, then an average over 12 m), so a lone point does not bend
    /// the lane and it does not zigzag. A cycle path or pavement that crosses the road (no clear carriageway beside it) is
    /// left alone. Returns how many points moved.
    /// </summary>
    static int KeepOnCarriageway(List<Vector3> lane)
    {
        if (lane.Count < 2) return 0;
        var shift = new float[lane.Count];
        var side = new Vector3[lane.Count];
        var grassOnly = new bool[lane.Count];
        bool any = false;
        bool Off(Ground g) => g == Ground.Cycle || g == Ground.Pavement || g == Ground.Green;
        // (and the car's middle over no drawn road at all: the map's bare ground or other paving, as at a corner where a
        // narrower street's road begins further over)
        bool Clear(Vector3 p, Vector3 s) => SeenGround(p) is var g && !Off(g) && g != Ground.Paving && g != Ground.None && g != Ground.Bare
            && !Off(SeenGround(p + s * 0.8f)) && !Off(SeenGround(p - s * 0.8f));
        for (int i = 0; i < lane.Count; i++)
        {
            var d = lane[Mathf.Min(i + 1, lane.Count - 1)] - lane[Mathf.Max(i - 1, 0)]; d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) continue;
            side[i] = Vector3.Cross(Vector3.up, d.normalized);   // (to the right)
            if (Clear(lane[i], side[i])) continue;
            // (only grass or a quay in the way: a junction's lane cutting across a verge, a median or a canal's corner: moved
            // also for a short stretch)
            grassOnly[i] = !(SeenGround(lane[i]) is var g0 && (g0 == Ground.Cycle || g0 == Ground.Pavement))
                && !(SeenGround(lane[i] + side[i] * 0.8f) is var g1 && (g1 == Ground.Cycle || g1 == Ground.Pavement))
                && !(SeenGround(lane[i] - side[i] * 0.8f) is var g2 && (g2 == Ground.Cycle || g2 == Ground.Pavement));
            // the least move either way that clears the car of it
            for (int k = 1; k <= 18 && shift[i] == 0f; k++)   // (up to 4.5 m: a two-way cycle path is up to 4 m wide)
                foreach (int sgn in new[] { -1, 1 })
                    if (shift[i] == 0f && SeenGround(lane[i] + side[i] * (sgn * k * 0.25f)) == Ground.Road && Clear(lane[i] + side[i] * (sgn * k * 0.25f), side[i]))
                    { shift[i] = sgn * k * 0.25f; any = true; }
            // (the road within 3 m beside: a lane cutting a corner over the kerb and the pavement, as where it enters a
            // narrower street or rounds a bend; moved also for a short stretch, in a bend 0.3 m more for the vehicles' own
            // cut inside it; a pavement or cycle path that crosses the road leaves no road that near beside it)
            if (shift[i] != 0f && Mathf.Abs(shift[i]) <= 3f)
            {
                grassOnly[i] = true; CornerMoves++;
                if (i >= 2 && i + 2 < lane.Count)
                {
                    var a = lane[i] - lane[i - 2]; var b = lane[i + 2] - lane[i]; a.y = 0f; b.y = 0f;
                    if (Vector3.Angle(a, b) > 20f) shift[i] += Mathf.Sign(shift[i]) * 0.3f;
                }
            }
        }
        int moved = 0;
        // a median over 24 m (a lone point over a cycle path, as where one crosses the road, or a small patch, does
        // not bend the lane: only a stretch of some 15 m and more moves), then an average over 12 m, so the lane eases
        // across (the lanes' points are LaneSpacing, 2 m, apart)
        int mh = Mathf.Max(1, Mathf.RoundToInt(12f / CoupledSim.Maps.MapRoutes.LaneSpacing)), ah = Mathf.Max(1, Mathf.RoundToInt(6f / CoupledSim.Maps.MapRoutes.LaneSpacing));
        var median = new float[lane.Count];
        for (int i = 0; i < lane.Count; i++)
        {
            var w = new List<float>();
            for (int k = Mathf.Max(0, i - mh); k <= Mathf.Min(lane.Count - 1, i + mh); k++) w.Add(grassOnly[k] ? 0f : shift[k]);
            w.Sort(); median[i] = w[w.Count / 2];
        }
        var smooth = new float[lane.Count];
        for (int i = 0; i < lane.Count; i++)
        {
            float sum = 0f; int n = 0;
            for (int k = Mathf.Max(0, i - ah); k <= Mathf.Min(lane.Count - 1, i + ah); k++) { sum += median[k]; n++; }
            smooth[i] = sum / n;
        }
        // grass or a quay a junction's lane cuts across (moved by the least that clears it, as below), and parked cars (along the kerb, in parking bays and strips beside the road that OpenStreetMap maps as parking areas,
        // not as the road's own parking: its lane did not leave room for them): each point where a car on the lane (its
        // middle after the moves above) would come within 0.25 m of one is moved away from it by the least that clears it,
        // at most 2.5 m, onto the road; every move holds 6 m before and after the point (the gaps in a row of parked cars
        // do not bend the lane towards the kerb), and they are averaged as above
        var park = new float[lane.Count];
        for (int i = 0; i < lane.Count; i++)
        {
            if (side[i] == Vector3.zero) continue;
            if (grassOnly[i] && median[i] == 0f) { park[i] = shift[i]; continue; }
            var p = lane[i] + side[i] * median[i];
            var dir = Vector3.Cross(side[i], Vector3.up);
            if (!ParkedCarNear(p, dir)) continue;
            float before = OncomingDist(p, dir);   // (the move does not bring it closer to the oncoming lane than 2.3 m)
            for (int k = 1; k <= 10 && park[i] == 0f; k++)
                foreach (int sgn in new[] { -1, 1 })
                {
                    var q = p + side[i] * (sgn * k * 0.25f);
                    if (park[i] == 0f && !ParkedCarNear(q, dir) && SeenGround(q) == Ground.Road && Clear(q, side[i]) && OncomingDist(q, dir) >= Mathf.Min(2.3f, before)) park[i] = sgn * k * 0.25f;
                }
        }
        int ph = Mathf.Max(1, Mathf.RoundToInt(6f / CoupledSim.Maps.MapRoutes.LaneSpacing));
        var held = new float[lane.Count];
        for (int i = 0; i < lane.Count; i++)
            for (int k = Mathf.Max(0, i - ph); k <= Mathf.Min(lane.Count - 1, i + ph); k++)
                if (Mathf.Abs(park[k]) > Mathf.Abs(held[i])) held[i] = park[k];
        var total = new float[lane.Count];
        for (int i = 0; i < lane.Count; i++)
        {
            float sum = 0f; int n = 0;
            for (int k = Mathf.Max(0, i - ah); k <= Mathf.Min(lane.Count - 1, i + ah); k++) { sum += held[k]; n++; }
            total[i] = smooth[i] + sum / n;
        }
        if (DebugFocus != null)
            for (int i = 0; i < lane.Count; i++)
                if (Flat(lane[i] - DebugFocus.Value).sqrMagnitude < 12f * 12f)
                    Debug.Log($"TrafficDebug: lane point {i}/{lane.Count} at {lane[i]}: shift found {shift[i]:F2} (short {grassOnly[i]}), median {median[i]:F2}, applied {smooth[i]:F2}, parked cars {park[i]:F2}, in all {total[i]:F2}");
        // (no move brings the lane nearer than 2.3 m to the oncoming one, nor nearer than it was: two lanes of a two-way
        // street moved towards its middle came within 1.8 m, and a pickup and a tow truck met head-on)
        for (int i = 0; i < lane.Count; i++)
        {
            if (Mathf.Abs(total[i]) < 0.01f || side[i] == Vector3.zero) continue;
            var dir = Vector3.Cross(side[i], Vector3.up);
            // (a short move out of a corner or off a kerb may come to 1.9 m, as the narrowest streets' lanes: in a narrow
            // street entered round a corner a car keeps to its middle rather than to the pavement)
            float limit = Mathf.Min(grassOnly[i] ? 1.9f : 2.3f, OncomingDist(lane[i], dir));
            while (Mathf.Abs(total[i]) > 0.01f && OncomingDist(lane[i] + side[i] * total[i], dir) < limit - 0.01f)
                total[i] = Mathf.MoveTowards(total[i], 0f, 0.1f);
        }
        for (int i = 0; i < lane.Count; i++)
            if (Mathf.Abs(total[i]) > 0.01f) { _moves.Add((lane[i], total[i])); if (Mathf.Abs(park[i]) > 0f) ParkedMoves++; lane[i] += side[i] * total[i]; moved++; }
        return moved;
    }

    /// <summary>The ground at a point as it is seen: the highest surfaces under it that are drawn (on the maps with the
    /// national topography's surfaces, OpenStreetMap's roads are invisible driving surfaces under or over the topography's
    /// cycle paths and pavements, so the first collider is not always the surface one sees; and the topography's cycle
    /// paths can lie on its carriageway at the same height).</summary>
    /// <summary>Whether the surface one sees at a point is a carriageway (SeenGround; the collision audit's pedestrians on
    /// the road).</summary>
    public static bool OnCarriageway(Vector3 p) => SeenGround(p) == Ground.Road;

    static Ground SeenGround(Vector3 p) => SeenGround(p, out _);

    /// <summary>
    /// Whether a rider at <paramref name="p"/> is at a drop: on a road or cycle path within 0.35 m of an edge over 0.25 m high
    /// (<paramref name="side"/>: across its way), or beside one, at its foot. A cycle path in Boulder runs on a bank 1 m above
    /// the grass; the riding line cut the inside of its bend there, and two cyclists rode off its edge and stood against it.
    /// </summary>
    public static bool AtDrop(Vector3 p, Vector3 side)
    {
        static bool Ridden(Ground g) => g == Ground.Road || g == Ground.Cycle;
        var here = SeenGround(p, out float at);
        if (here == Ground.None) return false;
        if (Ridden(here))
        {
            foreach (float s in new[] { -0.35f, 0.35f })
                if (SeenGround(p + side * s, out float beside) is var g && g != Ground.None && !Ridden(g) && beside < at - 0.25f) return true;
            return false;
        }
        for (float off = 0.25f; off <= 2f; off += 0.25f)
            foreach (float s in new[] { -off, off })
                // (not a bridge high over it, nor a road far above or below the line's)
                if (Ridden(SeenGround(p + side * s, out float edge)) && edge > at + 0.25f && edge < at + 3f && Mathf.Abs(edge - p.y) < 1.5f) return true;
        return false;
    }

    static Ground SeenGround(Vector3 p, out float top)
    {
        int n = Physics.RaycastNonAlloc(p + Vector3.up * 4f, Vector3.down, _groundHits, 10f, ~0, QueryTriggerInteraction.Ignore);
        top = float.MinValue;
        for (int i = 0; i < n; i++) if (Seen(_groundHits[i]) && _groundHits[i].point.y > top) top = _groundHits[i].point.y;
        if (top == float.MinValue) return MapTraffic.Ground.None;
        // the surfaces at the top (within 5 cm: the topography's polygons overlap, a cycle path or cycle lane lies on the
        // carriageway's polygon at the same height, and the one drawn over it is what one sees): a cycle path or pavement
        // among them counts
        var g = MapTraffic.Ground.Paving; bool road = false, bare = false;
        for (int i = 0; i < n; i++)
        {
            var h = _groundHits[i];
            if (!Seen(h) || h.point.y < top - 0.05f) continue;
            var name = h.collider.name;
            if (name.IndexOf("ycle", StringComparison.Ordinal) >= 0) return MapTraffic.Ground.Cycle;
            // (and the topography's parking strips and bays beside the road: a lane over them ran through the parked cars)
            if (name.StartsWith("BGT pavements") || name.StartsWith("Pavements") || name.StartsWith("Kerbs") || name.StartsWith("BGT parking")) g = MapTraffic.Ground.Pavement;
            // (the Dutch topography's verges and medians, at their exact outlines, never under a carriageway; a canal's quay
            // and water)
            // (and OpenStreetMap's green areas: grass, parks, meadows; they counted as paving, and pedestrians were placed on
            // the grass beside a footway mapped a metre off the drawn path)
            else if ((name.StartsWith("BGT green") || name.StartsWith("Green areas") || name.StartsWith("Quay") || name.StartsWith("Water")) && g != MapTraffic.Ground.Pavement) g = MapTraffic.Ground.Green;
            else if (name.StartsWith("Roads") || name.StartsWith("BGT roads") || name.StartsWith("Zebra") || name.StartsWith("Road ")) road = true;
            // (the map's own ground, grass, seen where no drawn surface covers it: on a map with the national topography,
            // where OpenStreetMap's invisible road runs over a verge or median the topography has as unpaved, or beyond the
            // topography's reach; not moved off, but a route over it is not the autopilot's first choice; on other maps
            // the ground beside a narrow road)
            else if (name.StartsWith("Ground")) bare = true;
        }
        bool topography = OsmMap.Current != null && OsmMap.Current.Generator != null && OsmMap.Current.Generator.TopographyGround;
        // (a road over OpenStreetMap's green, a park drawn under its roads, is still road: only a pavement drawn over it wins;
        // read as green, pedestrians were placed in its lanes in Nairobi and Ho Chi Minh City and nothing kept them off it)
        return g == MapTraffic.Ground.Pavement ? g : road ? MapTraffic.Ground.Road : g == MapTraffic.Ground.Green ? g : bare && topography ? MapTraffic.Ground.Bare : g;
        // ground one sees: not a vehicle, not an invisible driving surface, not a wall or pole
        static bool Seen(RaycastHit h) => h.collider.attachedRigidbody == null && h.normal.y >= 0.7f
            && !(h.collider.TryGetComponent<MeshRenderer>(out var mr) && !mr.enabled);
    }
    static readonly RaycastHit[] _groundHits = new RaycastHit[16];
    static readonly Collider[] _near = new Collider[16];
    /// <summary>Lane points moved away from parked cars; out of a bend's inside corner.</summary>
    static int ParkedMoves, CornerMoves;

    // the lanes' points before the moves, in 4 m cells, with their directions: the oncoming lane beside a lane
    static Dictionary<long, List<(Vector3 p, Vector3 dir, Vector3 next)>> _oncoming;
    static void BuildOncomingIndex(List<List<Vector3>> lanes)
    {
        _oncoming = new Dictionary<long, List<(Vector3, Vector3, Vector3)>>();
        foreach (var l in lanes)
            for (int i = 0; i + 1 < l.Count; i++)
            {
                var d = l[i + 1] - l[i]; d.y = 0f; if (d.sqrMagnitude < 1e-6f) continue;
                var k = ((long)Mathf.FloorToInt(l[i].x / 4f) << 32) ^ (uint)Mathf.FloorToInt(l[i].z / 4f);
                if (!_oncoming.TryGetValue(k, out var c)) _oncoming[k] = c = new List<(Vector3, Vector3, Vector3)>();
                c.Add((l[i], d.normalized, l[i + 1]));
            }
    }

    /// <summary>How far a lane point at p (heading dir) is from the nearest oncoming lane's line (up to 4 m; more:
    /// infinity). A lane moved clear of parked cars comes no nearer than 2.3 m to the oncoming one (nor nearer than it
    /// was), so two vehicles of 2 m and more (a pickup, a tow truck) still pass each other: moved towards the road's middle,
    /// one came within 1.8 m of it, and they met head-on.</summary>
    static float OncomingDist(Vector3 p, Vector3 dir)
    {
        if (_oncoming == null) return float.PositiveInfinity;
        var f = new Vector3(dir.x, 0f, dir.z).normalized;
        float best = float.PositiveInfinity;
        int cx = Mathf.FloorToInt(p.x / 4f), cz = Mathf.FloorToInt(p.z / 4f);
        for (int x = cx - 1; x <= cx + 1; x++)
            for (int z = cz - 1; z <= cz + 1; z++)
            {
                if (!_oncoming.TryGetValue(((long)x << 32) ^ (uint)z, out var c)) continue;
                foreach (var (q, qd, qn) in c)
                {
                    if (Vector3.Dot(qd, f) >= -0.7f || Mathf.Abs(q.y - p.y) >= 3f) continue;
                    // (to the segment to its next point: the points are 2 m apart)
                    float ax = qn.x - q.x, az = qn.z - q.z, l2 = ax * ax + az * az;
                    float t = l2 > 1e-6f ? Mathf.Clamp01(((p.x - q.x) * ax + (p.z - q.z) * az) / l2) : 0f;
                    float dx = p.x - (q.x + ax * t), dz = p.z - (q.z + az * t);
                    best = Mathf.Min(best, Mathf.Sqrt(dx * dx + dz * dz));
                }
            }
        return best;
    }

    /// <summary>How far apart (m) the two lanes of a two-way street are put, line to line, where the carriageway has room:
    /// two cars of 2 m pass each other with 0.6 m between them.</summary>
    const float OncomingApart = 2.6f;
    static float SpreadMax;

    /// <summary>The nearest oncoming lane's line from a lane point (as <see cref="OncomingDist"/>): its distance, and the
    /// point on it.</summary>
    static float OncomingNearest(Vector3 p, Vector3 dir, out Vector3 at)
    {
        at = p;
        if (_oncoming == null) return float.PositiveInfinity;
        var f = new Vector3(dir.x, 0f, dir.z).normalized;
        float best = float.PositiveInfinity;
        int cx = Mathf.FloorToInt(p.x / 4f), cz = Mathf.FloorToInt(p.z / 4f);
        for (int x = cx - 1; x <= cx + 1; x++)
            for (int z = cz - 1; z <= cz + 1; z++)
            {
                if (!_oncoming.TryGetValue(((long)x << 32) ^ (uint)z, out var c)) continue;
                foreach (var (q, qd, qn) in c)
                {
                    if (Vector3.Dot(qd, f) >= -0.7f || Mathf.Abs(q.y - p.y) >= 3f) continue;
                    float ax = qn.x - q.x, az = qn.z - q.z, l2 = ax * ax + az * az;
                    float t = l2 > 1e-6f ? Mathf.Clamp01(((p.x - q.x) * ax + (p.z - q.z) * az) / l2) : 0f;
                    var on = new Vector3(q.x + ax * t, q.y, q.z + az * t);
                    float dx = p.x - on.x, dz = p.z - on.z, d = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d < best) { best = d; at = on; }
                }
            }
        return best;
    }

    /// <summary>How far (m, up to 2 m in steps of 0.25 m) a car on a lane at p could move towards <paramref name="s"/> and
    /// stay on the drawn carriageway, its side (1.1 m out) still over it and clear of parked cars.</summary>
    static float RoomBeside(Vector3 p, Vector3 s, Vector3 dir)
    {
        float room = -1f;
        for (float t = 0f; t <= 2.001f; t += 0.25f)
        {
            var c = p + s * t;
            if (SeenGround(c) != Ground.Road || SeenGround(c + s * 1.1f) != Ground.Road || ParkedCarNear(c, dir)) break;
            room = t;
        }
        return Mathf.Max(0f, room);
    }

    /// <summary>
    /// The lanes of a two-way street nearer to each other than <see cref="OncomingApart"/> (line to line) are moved apart
    /// where the drawn carriageway has room beside them: each point moves towards its kerb by its share of what is
    /// missing (half, or more where the oncoming lane has less room: all of it where that one runs along its kerb), at
    /// most by the room beside it. Both lanes are measured against the lanes before this pass, so their moves agree. The
    /// moves are smoothed (a median over 24 m, then an average over 12 m), so a junction's mouth or a gap between parked
    /// cars does not bend the lane. Returns the points moved.
    /// </summary>
    static int SpreadFromOncoming(List<Vector3> lane, bool lht)
    {
        if (lane.Count < 2) return 0;
        var move = new float[lane.Count];
        var side = new Vector3[lane.Count];
        for (int i = 0; i < lane.Count; i++)
        {
            var d = lane[Mathf.Min(i + 1, lane.Count - 1)] - lane[Mathf.Max(i - 1, 0)]; d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) continue;
            d.Normalize();
            side[i] = Vector3.Cross(Vector3.up, d) * (lht ? -1f : 1f);   // (towards the kerb)
            float dist = OncomingNearest(lane[i], d, out var on);
            if (dist >= OncomingApart) continue;
            // (the oncoming lane on the side of the road's middle, not on the kerb's: a lane of another street)
            if (Vector3.Dot(Flat(lane[i] - on), side[i]) < dist * 0.7f) continue;
            float need = OncomingApart - dist;
            float mine = RoomBeside(lane[i], side[i], d);
            if (mine <= 0f) continue;
            float theirs = RoomBeside(on, -side[i], -d);
            move[i] = Mathf.Min(mine, Mathf.Max(need / 2f, need - theirs));
        }
        int mh = Mathf.Max(1, Mathf.RoundToInt(12f / CoupledSim.Maps.MapRoutes.LaneSpacing)), ah = Mathf.Max(1, Mathf.RoundToInt(6f / CoupledSim.Maps.MapRoutes.LaneSpacing));
        var median = new float[lane.Count];
        for (int i = 0; i < lane.Count; i++)
        {
            var w = new List<float>();
            for (int k = Mathf.Max(0, i - mh); k <= Mathf.Min(lane.Count - 1, i + mh); k++) w.Add(move[k]);
            w.Sort(); median[i] = w[w.Count / 2];
        }
        int moved = 0;
        var before = new List<Vector3>(lane);
        for (int i = 0; i < lane.Count; i++)
        {
            float sum = 0f; int n = 0;
            for (int k = Mathf.Max(0, i - ah); k <= Mathf.Min(lane.Count - 1, i + ah); k++) { sum += median[k]; n++; }
            float m = sum / n;
            if (m < 0.05f || side[i] == Vector3.zero) continue;
            // (no further than the room beside this point: the smoothing carries a move on past where it was wanted)
            var dir = Vector3.Cross(side[i], Vector3.up) * (lht ? -1f : 1f);
            m = Mathf.Min(m, RoomBeside(before[i], side[i], dir));
            if (m < 0.05f) continue;
            if (DebugFocus != null && Flat(before[i] - DebugFocus.Value).sqrMagnitude < 12f * 12f)
                Debug.Log($"TrafficDebug: lane point {i}/{lane.Count} at {before[i]}: {m:F2} m away from the oncoming lane (wanted {move[i]:F2})");
            lane[i] = before[i] + side[i] * m;
            SpreadMax = Mathf.Max(SpreadMax, m);
            moved++;
        }
        return moved;
    }

    /// <summary>Whether a vehicle placed already (its body or an articulated vehicle's rear section, which reaches 8 m
    /// behind its pivot) stands within <paramref name="halfLength"/> along and <paramref name="halfWidth"/> across of p:
    /// two cyclists were placed inside an articulated bus's rear section in Ghent and stood against it for good.</summary>
    static bool VehicleAt(Vector3 p, Vector3 dir, float halfLength, float halfWidth)
    {
        dir.y = 0f; if (dir.sqrMagnitude < 1e-6f) dir = Vector3.forward;
        Physics.SyncTransforms();
        int n = Physics.OverlapBoxNonAlloc(p + Vector3.up * 1.0f, new Vector3(halfWidth, 0.8f, halfLength), _near, Quaternion.LookRotation(dir.normalized, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (_near[i].attachedRigidbody != null || _near[i].name.StartsWith("Rear section", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Whether something fixed (not the ground, a kerb or a road's surface; not a vehicle) stands within
    /// <paramref name="clearance"/> of a car (5.2 by 1.8 m) at p heading along f, from 0.4 to 1.6 m above the road.</summary>
    static bool FixedBeside(Vector3 p, Vector3 f, float clearance) => FixedBeside(p, f, clearance, out _);
    static bool FixedBeside(Vector3 p, Vector3 f, float clearance, out string what)
    {
        what = null;
        if (f.sqrMagnitude < 1e-6f) return false;
        int n = Physics.OverlapBoxNonAlloc(p + Vector3.up * 1.0f, new Vector3(0.9f + clearance, 0.6f, 2.6f), _near, Quaternion.LookRotation(f, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = _near[i];
            if (c.attachedRigidbody != null) continue;
            var nm = c.name;
            if (nm.StartsWith("Bridge decks", StringComparison.Ordinal) || nm.StartsWith("Ground", StringComparison.Ordinal))
            {
                // (a deck and its parapets are one surface, as are the ground and the bank of a street lowered under a
                // bridge: only what stands upright counts)
                if (!UprightBeside(p, f, 0.9f + clearance)) continue;
                what = nm + " (upright)";
                return true;
            }
            if (nm.StartsWith("Roads") || nm.StartsWith("Road ") || nm.StartsWith("BGT") || nm.StartsWith("Ground") || nm.StartsWith("Terrain") || nm.StartsWith("Zebra") || nm.StartsWith("Kerbs") || nm.StartsWith("Pavements") || nm.StartsWith("Cycle") || nm.StartsWith("Bridge decks") || nm.StartsWith("Water")) continue;
            if (c.bounds.max.y < p.y + 0.4f) continue;   // (a surface under it)
            what = (c.transform.parent != null ? c.transform.parent.name + "/" : "") + nm;
            return true;
        }
        return false;
    }
    /// <summary>Whether a bridge's parapet (part of its deck's surface) or a steep bank of the ground stands within
    /// <paramref name="reach"/> m to either side of a car at p heading along f, or across its way: the lanes were moved
    /// clear of walls and posts but not of these, and cars were held by them and driven through them in São Paulo, London
    /// and Tokyo, and by the bank of Market Street in Sydney.</summary>
    static bool UprightBeside(Vector3 p, Vector3 f, float reach)
    {
        f.y = 0f; f.Normalize(); var side = Vector3.Cross(Vector3.up, f);
        if (SurfaceAt(p, out var on)) p.y = on.y;
        bool Wall(Vector3 from, Vector3 way, float length)
        {
            int n = Physics.RaycastNonAlloc(from, way, _surfaceHits, length, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (Mathf.Abs(_surfaceHits[i].normal.y) < 0.5f && (_surfaceHits[i].collider.name.StartsWith("Bridge decks", StringComparison.Ordinal) || _surfaceHits[i].collider.name.StartsWith("Ground", StringComparison.Ordinal))) return true;
            return false;
        }
        for (float along = -2f; along <= 2f; along += 1f)
        {
            var from = p + f * along + Vector3.up * 0.7f;
            if (Wall(from, side, reach) || Wall(from, -side, reach)) return true;
        }
        return Wall(p - f * 2f + Vector3.up * 0.7f, f, 4f);
    }

    static int _unclearedLogged;

    /// <summary>Whether a rider's bicycle (1.8 by 0.7 m, 0.2 m to spare) placed at p heading along f stands clear of
    /// anything fixed from 0.3 to 1.6 m above the ground (a hedge, a post, a wall; not the ground, a kerb or a vehicle).</summary>
    static bool RiderClear(Vector3 p, Vector3 f)
    {
        f.y = 0f;
        if (f.sqrMagnitude < 1e-6f) return true;
        int n = Physics.OverlapBoxNonAlloc(p + Vector3.up * 0.95f, new Vector3(0.55f, 0.65f, 1.1f), _near, Quaternion.LookRotation(f, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = _near[i];
            if (c.attachedRigidbody != null) continue;
            var nm = c.name;
            if (nm.StartsWith("Roads") || nm.StartsWith("Road ") || nm.StartsWith("BGT") || nm.StartsWith("Ground") || nm.StartsWith("Terrain") || nm.StartsWith("Zebra") || nm.StartsWith("Kerbs") || nm.StartsWith("Pavements") || nm.StartsWith("Cycle") || nm.StartsWith("Bridge decks") || nm.StartsWith("Water")) continue;
            if (c.bounds.max.y < p.y + 0.3f) continue;
            return false;
        }
        return true;
    }

    /// <summary>
    /// A car lane clear of what stands beside the road (trees, lamp and sign posts, building fronts, walls, parked cars):
    /// where a car on it would come within 0.4 m of one, the point moves by the least that clears it (up to 2 m either
    /// way, on the carriageway, no nearer the oncoming lane than 2.3 m, nor nearer than it was); each move holds the two
    /// points either side (4 m) and the moves are averaged over 3 points, so the lane eases past. Points that cannot be
    /// cleared (a gap narrower than the car) are counted in <paramref name="left"/>. Returns the points moved.
    /// </summary>
    /// <summary>
    /// Street lamps still standing in a lane once the lanes are moved clear of what they can (a lamp from the register or
    /// the map's own, which the map's check left in the road at a junction, where its step away from the road found no
    /// end of the drawn road within 6 m: on a three-lane road in Eindhoven a lamp stood 0.34 m beside a lane's middle, and
    /// a car stopped from 42 km/h for it): one within 2 m of a lane's middle (half a bus, 1.5 m with its mirrors, the 0.15 m the
    /// last check keeps, the pole and the tail's swing: at 1.65 m a lamp on Boulcott Street in Wellington held a bus for good,
    /// and the street behind it; 2.6 m where the lane
    /// bends tighter than 15 m round) moves 0.3 m beyond that, on its own side; if that is still too near a lane, it is taken away.
    /// </summary>
    static int LampsOutOfLanes(List<List<Vector3>> lanes)
    {
        // (where the lane bends tighter than 15 m round, the corners of a turning car's body sweep wider than its path: a
        // car turning at 5 km/h stopped for a lamp 1.9 m beside it)
        const float Near = 2f, NearInBend = 2.6f, Further = 0.3f, Cell = 4f;
        var grid = new Dictionary<(int, int), List<(Vector3 a, Vector3 b, bool bend)>>();
        (int, int) CellOf(Vector3 q) => (Mathf.FloorToInt(q.x / Cell), Mathf.FloorToInt(q.z / Cell));
        foreach (var lane in lanes)
            for (int i = 0; i + 1 < lane.Count; i++)
            {
                var a = lane[i]; var b = lane[i + 1];
                // (the circle through the points 3 before and 3 after: a metre apart)
                var u = Flat(lane[Math.Max(0, i - 3)]); var w = Flat(lane[Math.Min(lane.Count - 1, i + 4)]); var m = Flat(a);
                float twice = Vector3.Cross(m - u, w - u).magnitude;
                bool bend = twice > 1e-3f && (m - u).magnitude * (w - m).magnitude * (u - w).magnitude / (2f * twice) < 15f;
                int n = Mathf.Max(1, Mathf.CeilToInt(Flat(b - a).magnitude / Cell));
                var cells = new HashSet<(int, int)>();
                for (int k = 0; k <= n; k++) cells.Add(CellOf(Vector3.Lerp(a, b, k / (float)n)));
                foreach (var c in cells) { if (!grid.TryGetValue(c, out var l)) grid[c] = l = new List<(Vector3, Vector3, bool)>(); l.Add((a, b, bend)); }
            }
        // (whether the point is too near a lane's middle: the nearest point on the lane that it is too near)
        bool TooNear(Vector3 q, out Vector3 at, out float need)
        {
            var (cx, cz) = CellOf(q); float best = float.MaxValue; at = q; need = 0f;
            for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                if (grid.TryGetValue((cx + dx, cz + dz), out var segs))
                    foreach (var (a, b, bend) in segs)
                    {
                        var ab = Flat(b - a); float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector3.Dot(Flat(q - a), ab) / ab.sqrMagnitude) : 0f;
                        var c = a + (b - a) * t; float d = Flat(q - c).magnitude, nd = bend ? NearInBend : Near;
                        if (Mathf.Abs(c.y - q.y) < 3f && d < nd && d - nd < best) { best = d - nd; at = c; need = nd; }
                    }
            return best < 0f;
        }
        int moved = 0, removed = 0;
        foreach (var root in new[] { "Street furniture", "Street furniture (OSM)" })
        {
            var parent = GameObject.Find(root);
            if (parent == null) continue;
            foreach (Transform lamp in parent.transform)
            {
                if (!lamp.gameObject.activeSelf || !lamp.name.StartsWith("StreetLamp", StringComparison.Ordinal)) continue;
                var q = lamp.position;
                if (!TooNear(q, out var at, out var need)) continue;
                var away = Flat(q - at);
                if (away.sqrMagnitude < 1e-4f) { lamp.gameObject.SetActive(false); removed++; continue; }
                var to = at + away.normalized * (need + Further); to.y = q.y;
                if (TooNear(to, out _, out _)) { lamp.gameObject.SetActive(false); removed++; continue; }
                lamp.position = to; moved++;
            }
        }
        if (moved + removed > 0) { Physics.SyncTransforms(); Debug.Log($"MapTraffic: {moved} street lamps moved out of lanes, {removed} taken away (no room beside the lane)"); }
        return moved + removed;
    }

    static int KeepLaneClear(List<Vector3> lane, ref int left)
    {
        // (0.4 m beside a 1.8 m car: 0.3 m beside a 2 m SUV or van)
        const float Clearance = 0.4f;
        if (lane.Count < 2) return 0;
        var shift = new float[lane.Count];
        var side = new Vector3[lane.Count];
        int found = 0;
        for (int i = 0; i < lane.Count; i++)
        {
            var f = lane[Mathf.Min(i + 1, lane.Count - 1)] - lane[Mathf.Max(i - 1, 0)]; f.y = 0f;
            if (f.sqrMagnitude < 1e-6f) continue;
            f.Normalize();
            side[i] = Vector3.Cross(Vector3.up, f);
            if (!FixedBeside(lane[i], f, Clearance, out var what)) continue;
            float before = OncomingDist(lane[i], f);
            for (int k = 1; k <= 8 && shift[i] == 0f; k++)
                foreach (float sgn in new[] { -1f, 1f })
                {
                    var q = lane[i] + side[i] * (sgn * k * 0.25f);
                    if (shift[i] == 0f && SeenGround(q) == Ground.Road && OncomingDist(q, f) >= Mathf.Min(2.3f, before) && !FixedBeside(q, f, Clearance))
                        shift[i] = sgn * k * 0.25f;
                }
            // (a street too narrow for that, house fronts on one side and the oncoming lane on the other: towards the
            // middle, down to 1 m from the oncoming lane; the cars then take turns there, TrafficCar.NarrowWait, rather
            // than one standing against a building's front for good)
            for (int k = 1; k <= 8 && shift[i] == 0f; k++)
                foreach (float sgn in new[] { -1f, 1f })
                {
                    var q = lane[i] + side[i] * (sgn * k * 0.25f);
                    if (shift[i] == 0f && SeenGround(q) == Ground.Road && OncomingDist(q, f) >= Mathf.Min(1.0f, before) && !FixedBeside(q, f, 0.25f))
                        shift[i] = sgn * k * 0.25f;
                }
            if (shift[i] != 0f) found++;
            else
            {
                left++;
                if (DebugFocus != null && _unclearedLogged++ < 25)
                {
                    // (what is in the way, and on which sides: 0.1 m clear to the left and right of the car)
                    bool l = FixedBeside(lane[i] - side[i] * 0.5f, f, 0.1f), r = FixedBeside(lane[i] + side[i] * 0.5f, f, 0.1f);
                    Debug.Log($"TrafficDebug: lane point at ({lane[i].x:F1},{lane[i].z:F1}) not clear of {what} (ground {SeenGround(lane[i])}, oncoming lane {before:F1} m away; 0.5 m left {(l ? "blocked" : "clear")}, right {(r ? "blocked" : "clear")})");
                }
            }
        }
        if (found == 0) return 0;
        var held = new float[lane.Count];
        for (int i = 0; i < lane.Count; i++)
            for (int k = Mathf.Max(0, i - 2); k <= Mathf.Min(lane.Count - 1, i + 2); k++)
                if (Mathf.Abs(shift[k]) > Mathf.Abs(held[i])) held[i] = shift[k];
        int moved = 0;
        for (int i = 0; i < lane.Count; i++)
        {
            float sum = 0f; int n = 0;
            for (int k = Mathf.Max(0, i - 1); k <= Mathf.Min(lane.Count - 1, i + 1); k++) { sum += held[k]; n++; }
            if (Mathf.Abs(sum / n) < 0.01f) continue;
            if (DebugFocus != null && Flat(lane[i] - DebugFocus.Value).sqrMagnitude < 12f * 12f)
                Debug.Log($"TrafficDebug: lane point {i}/{lane.Count} at {lane[i]}: {sum / n:F2} m clear of something fixed");
            lane[i] += side[i] * (sum / n);
            moved++;
        }
        return moved;
    }

    // the map's road junctions (points shared by three or more road ends or ways), in 10 m cells: where a turn is a turn
    // off the road, which drivers indicate, and not the road's own bend (TrafficCar's indicators)
    static Dictionary<long, List<Vector3>> _junctions;
    static void BuildJunctions(IList<OsmMapGenerator.Road> roads)
    {
        var degree = new Dictionary<long, (Vector3 p, int n)>();
        long Key(Vector3 q) => ((long)Mathf.RoundToInt(q.x * 2f) << 32) ^ (uint)Mathf.RoundToInt(q.z * 2f);
        foreach (var r in roads)
        {
            if (r.Line == null || r.Line.Count < 2) continue;
            for (int i = 0; i < r.Line.Count; i++)
            {
                var k = Key(r.Line[i]);
                int add = i == 0 || i == r.Line.Count - 1 ? 1 : 2;
                degree[k] = degree.TryGetValue(k, out var d) ? (d.p, d.n + add) : (r.Line[i], add);
            }
        }
        _junctions = new Dictionary<long, List<Vector3>>();
        foreach (var (p, n) in degree.Values)
        {
            if (n < 3) continue;
            var c = ((long)Mathf.FloorToInt(p.x / 10f) << 32) ^ (uint)Mathf.FloorToInt(p.z / 10f);
            if (!_junctions.TryGetValue(c, out var l)) _junctions[c] = l = new List<Vector3>();
            l.Add(p);
        }
    }

    /// <summary>Whether a road junction lies within <paramref name="r"/> m of p (null: the map's junctions are not known,
    /// as in a scene without a map).</summary>
    public static bool? JunctionNear(Vector3 p, float r)
    {
        if (_junctions == null) return null;
        int cx = Mathf.FloorToInt(p.x / 10f), cz = Mathf.FloorToInt(p.z / 10f), span = Mathf.CeilToInt(r / 10f);
        for (int x = cx - span; x <= cx + span; x++)
            for (int z = cz - span; z <= cz + span; z++)
                if (_junctions.TryGetValue(((long)x << 32) ^ (uint)z, out var l))
                    foreach (var q in l) { float dx = q.x - p.x, dz = q.z - p.z; if (dx * dx + dz * dz <= r * r) return true; }
        return false;
    }

    /// <summary>Whether a car (4.6 m by 1.8 m) at p heading along dir would come within 0.25 m of a parked car.</summary>
    static bool ParkedCarNear(Vector3 p, Vector3 dir)
    {
        if (dir.sqrMagnitude < 1e-6f) return false;
        int n = Physics.OverlapBoxNonAlloc(p + Vector3.up * 0.9f, new Vector3(0.9f + 0.25f, 0.6f, 2.3f + 0.25f), _near, Quaternion.LookRotation(dir, Vector3.up), ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            if (_near[i].attachedRigidbody != null) continue;
            for (var t = _near[i].transform; t != null; t = t.parent) if (t.name == "Parked car") return true;
        }
        return false;
    }
    static readonly List<(Vector3 at, float shift)> _moves = new List<(Vector3, float)>();
    /// <summary>-debugTraffic: the lane points within 30 m of here (the participant) log their moves.</summary>
    static Vector3? DebugFocus;
    /// <summary>Signal detector bands moved or widened to where the routes run (<see cref="JunctionDemand.FitToRoutes"/>).</summary>
    public static int DetectorsFitted;

    public enum Ground { None, Road, Cycle, Paving, Pavement, Green, Bare, Air }
    /// <summary>The ground one sees at a point (a cyclist's room to overtake: a cycle path or cycle lane).</summary>
    public static Ground SeenGroundAt(Vector3 p) => SeenGround(p);

    static Ground GroundAt(Vector3 p)
    {
        // (a sphere 0.7 m across, not a thin ray: a lamp or sign post standing in a cycle path is found, and ends it there)
        // (nothing there: past the edge of a bridge. It counted as unknown ground, which may be road: on a slip road's
        // bridge in New York a cyclist's line ran out over the edge, through the parapet, and the cyclist fell 10 m)
        if (!Physics.SphereCast(p + Vector3.up * 4f, 0.35f, Vector3.down, out var hit, 10f, ~0, QueryTriggerInteraction.Ignore)) return Ground.Air;
        if (hit.collider.attachedRigidbody != null) return Ground.None;   // a vehicle: unknown ground
        var n = hit.collider.name;
        if (n.IndexOf("ycle", StringComparison.Ordinal) >= 0) return Ground.Cycle;
        // ("BGT parking" is paving: cars park there; a bridge's asphalt between its parapets is driven on where roads join on it)
        if (n.StartsWith("Roads") || n.StartsWith("BGT roads") || n.StartsWith("Bridge decks asphalt")) return Ground.Road;
        return Ground.Paving;
    }

    /// <summary>
    /// Where a rider rides along a car route, every <paramref name="step"/> m: across the road towards its kerb (to the right,
    /// to the left in left-hand traffic) the ground is read every 0.5 m. A cycle path or cycle track within a few metres of
    /// the carriageway (up to 14 m beyond its edge) is taken (its kerb-side half when it is wide enough for two directions) when
    /// <paramref name="preferCycle"/>; otherwise the carriageway 0.8 m from its edge (in a painted cycle lane, if the road
    /// has one), never the pavement, 1 m clear of parked cars. The offsets are smoothed (a median over 7 points, then an average over 3), so short
    /// gaps (junctions, driveways, parked vehicles) do not make the line jump.
    /// </summary>
    public static bool DebugRide = Array.IndexOf(CommandLine.Args, "-debugRide") >= 0;

    /// <param name="cycleAboveKmh">With <paramref name="preferCycle"/> off: still the cycle path where the road's speed limit is
    /// over this (a race cyclist: on the road up to 50 km/h, the cycle path beside faster roads).</param>
    /// <param name="edge">How far from the carriageway's edge (m) a rider on it rides (a race cyclist a little further out).</param>
    static List<Vector3> RideLine(WaypointCircuit route, float from, float to, float step, bool lht, bool preferCycle, float cycleAboveKmh = float.MaxValue, float edge = 0.8f)
    {
        Physics.SyncTransforms();
        var pts = new List<(Vector3 p, Vector3 side)>();
        for (float d = from; d < to; d += step)
        {
            var rp = route.GetRoutePoint(d);
            var side = Vector3.Cross(Vector3.up, new Vector3(rp.direction.x, 0f, rp.direction.z)).normalized * (lht ? -1f : 1f);
            pts.Add((rp.position, side));
        }
        var off = new float[pts.Count];
        var road = new float[pts.Count]; var roadLimit = new float[pts.Count]; var onPath = new bool[pts.Count];   // (LeavePathsBeforeParapets)
        var limit = new float[pts.Count];   // on the carriageway: no closer than 1 m to what ends it (a parked car, a kerb)
        for (int i = 0; i < pts.Count; i++)
        {
            var (p, side) = pts[i];
            // the ground across the road, every 0.5 m from 3 m towards the road's centre to 6 m towards the kerb; the stretch
            // of open carriageway nearest the lane's centre (a parked car, a kerb or paving ends a stretch)
            const int inner = 6, outer = 12;
            var g = new Ground[inner + outer + 1];
            for (int k = -inner; k <= outer; k++) g[k + inner] = GroundAt(p + side * (k * 0.5f));
            int bestA = 0, bestB = -1, bestDist = int.MaxValue;
            for (int k = 0; k < g.Length; )
            {
                if (g[k] != Ground.Road && g[k] != Ground.None) { k++; continue; }
                int a = k; while (k < g.Length && (g[k] == Ground.Road || g[k] == Ground.None)) k++;
                int b2 = k - 1, dist = a > inner ? a - inner : b2 < inner ? inner - b2 : 0;
                if (b2 - a >= 2 && dist < bestDist) { bestDist = dist; bestA = a; bestB = b2; }
            }
            float roadEdge = bestB >= 0 ? (bestB - inner) * 0.5f : 0f, roadStart = bestB >= 0 ? (bestA - inner) * 0.5f : 0f;
            float pick = bestB >= 0 ? Mathf.Max(roadStart + 0.5f, Mathf.Min(roadEdge - edge, 4f)) : 0.5f;
            bool farSide = false;
            road[i] = pick; roadLimit[i] = roadEdge - 1.0f;
            if (preferCycle || (cycleAboveKmh < float.MaxValue && RoadSpeedLimits.At(p) > cycleAboveKmh))
            {
                // a cycle path starting within 14 m of the carriageway's edge, at least 1 m wide (6 m missed the Dutch
                // two-way paths beyond a verge and a row of trees, and 10 m those beyond a parking strip too: the cyclists
                // rode on the road beside them)
                float start = -1f, end = -1f;
                for (int k = Mathf.Max(1, Mathf.RoundToInt(roadEdge / 0.5f)); k <= Mathf.RoundToInt((Mathf.Min(roadEdge, 6f) + 14f) / 0.5f); k++)
                {
                    bool cyc = GroundAt(p + side * (k * 0.5f)) == Ground.Cycle;
                    if (cyc && start < 0f) start = k * 0.5f;
                    if (cyc) end = k * 0.5f; else if (start >= 0f) break;
                }
                if (start >= 0f && end - start >= 0.9f) { pick = end - start >= 2.4f ? start + 0.7f * (end - start) : (start + end) / 2f; onPath[i] = true; }
                else
                {
                    // none on this side: a two-way cycle path (2.4 m and wider) on the far side, within 14 m beyond the
                    // carriageway's far edge; the rider keeps to its right, the half towards the road
                    int k0 = Mathf.RoundToInt(roadStart / 0.5f) - 1;
                    while (k0 > -60 && GroundAt(p + side * (k0 * 0.5f)) is var gk && (gk == Ground.Road || gk == Ground.None)) k0--;
                    float fs = 1f, fe = 1f;
                    for (int k = k0; k >= k0 - 28; k--)
                    {
                        bool cyc = GroundAt(p + side * (k * 0.5f)) == Ground.Cycle;
                        if (cyc && fs > 0f) fs = k * 0.5f;
                        if (cyc) fe = k * 0.5f; else if (fs <= 0f) break;
                    }
                    if (fs <= 0f && fs - fe >= 2.4f) { pick = fs - 0.3f * (fs - fe); farSide = onPath[i] = true; }
                }
            }
            limit[i] = farSide || pick > roadEdge + 0.4f ? float.MaxValue : roadEdge - 1.0f;   // (a cycle path beside the road: no limit)
            off[i] = pick;
            if (DebugRide && i % 10 == 0)
            {
                var sb = new System.Text.StringBuilder();
                for (int k = 0; k <= 24; k++) { var h = Physics.Raycast(p + side * (k * 0.5f) + Vector3.up * 4f, Vector3.down, out var hh, 10f, ~0, QueryTriggerInteraction.Ignore); sb.Append(h ? hh.collider.name.Substring(0, Math.Min(6, hh.collider.name.Length)) : "-").Append('|'); }
                Debug.Log($"RideLine {i} at ({p.x:F1},{p.z:F1}) along {Vector3.Cross(side, Vector3.up) * (lht ? -1f : 1f):F2}: carriageway {roadStart}..{roadEdge}, {(onPath[i] ? farSide ? "far-side path" : "path" : "road")}, pick {pick:F2}: {sb}");
            }
        }
        LeavePathsBeforeParapets(pts, off, limit, road, roadLimit, onPath);
        // smoothing: median over 7 points, the clearance kept, then an average over 3
        var med = new float[off.Length];
        for (int i = 0; i < off.Length; i++)
        {
            var w = new List<float>();
            for (int k = Math.Max(0, i - 3); k <= Math.Min(off.Length - 1, i + 3); k++) w.Add(off[k]);
            w.Sort(); med[i] = w[w.Count / 2];
        }
        // keep the clearance of the points around (the median would let the line brush past the parked cars between gaps)
        for (int i = 0; i < med.Length; i++)
        {
            if (limit[i] == float.MaxValue) continue;   // (on a cycle path)
            float lim = float.MaxValue;
            for (int k = Math.Max(0, i - 3); k <= Math.Min(med.Length - 1, i + 3); k++) lim = Math.Min(lim, limit[k]);
            if (lim != float.MaxValue) med[i] = Math.Min(med[i], Math.Max(lim, -2.5f));
        }
        var line = new List<Vector3>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            float sum = 0f; int n = 0;
            for (int k = Math.Max(0, i - 1); k <= Math.Min(med.Length - 1, i + 1); k++) { sum += med[k]; n++; }
            line.Add(pts[i].p + pts[i].side * (sum / n));
        }
        // (and its bends no tighter than a rider takes them, 4 m: offset to the inside of a car route's corner, the points
        // bunch up and kinks are left that Unloop does not take out; in Eindhoven cycle route 4 turned from -53 to -104 and
        // back to -15 degrees within 3 m at a junction, riders two abreast there touched, and the queue at its light stood
        // on the verge)
        var unlooped = Unloop(line);
        int before = BendsEased;
        EaseBends(unlooped, 4f);
        RideBendsEased += BendsEased - before; BendsEased = before;
        return unlooped;
    }
    /// <summary>Riding-line points eased out of bends tighter than 4 m.</summary>
    public static int RideBendsEased;

    /// <summary>
    /// A riding line without the loops it makes at a corner: read square to the route there, the points beside a turn land
    /// on different cycle paths and pavements, and the line went out and back across itself (in Eindhoven a 28 m loop with
    /// a spike onto the pavement, where the riders rode back across the cycle path, stopped at a street lamp and met the
    /// ones coming the other way). Where the line between two points within 12 of each other is over twice as long as the
    /// straight way between them and 4 m, the points between are left out (a right-angled corner is 1.4 times as long,
    /// half a roundabout 1.6 times).
    /// </summary>
    static List<Vector3> Unloop(List<Vector3> line)
    {
        if (line.Count < 3) return line;
        var outLine = new List<Vector3>(line.Count) { line[0] };
        int i = 0, cut = 0;
        while (i < line.Count - 1)
        {
            int next = i + 1;
            for (int j = Math.Min(line.Count - 1, i + 12); j >= i + 2; j--)
            {
                float along = 0f;
                for (int k = i; k < j; k++) along += Flat(line[k + 1] - line[k]).magnitude;
                if (along > 2f * Flat(line[j] - line[i]).magnitude + 4f) { next = j; break; }
            }
            cut += next - i - 1;
            if (next > i + 1) Loops++;
            outLine.Add(line[next]);
            i = next;
        }
        if (cut > 0) LoopPoints += cut;
        return outLine;
    }
    /// <summary>Loops cut out of riding lines on this map, and the points left out.</summary>
    public static int Loops, LoopPoints;

    /// <summary>
    /// Where a riding line goes over between a cycle path beside the road and the carriageway, no bridge's parapet stands
    /// between the two, from 3 points (12 m) before to 3 after: else it stays on the carriageway from before the parapet on.
    /// A line on the path all the way past a bridge stays there. In New York a cyclist left the Hudson River Greenway for
    /// the ramp beside it half-way along the ramp's parapet, and stood against it.
    /// </summary>
    static void LeavePathsBeforeParapets(List<(Vector3 p, Vector3 side)> pts, float[] off, float[] limit, float[] road, float[] roadLimit, bool[] onPath)
    {
        int n = pts.Count;
        // (on the path as the median over 7 points has it: a gap of up to 3 points at a junction is ridden across)
        var path = new bool[n];
        for (int i = 0; i < n; i++)
        {
            int yes = 0, all = 0;
            for (int k = Math.Max(0, i - 3); k <= Math.Min(n - 1, i + 3); k++) { all++; if (onPath[k]) yes++; }
            path[i] = yes * 2 > all;
        }
        bool Parapet(int i, float a, float b)
        {
            var (p, side) = pts[i];
            var from = p + side * a + Vector3.up * 0.4f; var way = side * (b - a);
            int c = Physics.RaycastNonAlloc(from, way.normalized, _surfaceHits, way.magnitude, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < c; k++) if (_surfaceHits[k].collider.name.StartsWith("Bridge decks", StringComparison.Ordinal)) return true;
            return false;
        }
        for (int start = 0; start < n; start++)
        {
            if (!path[start]) continue;
            int end = start; while (end + 1 < n && path[end + 1]) end++;
            // (how far across the path runs at a point of this stretch, or at its nearest one that has it)
            float Across(int i) { for (int d = 0; d < n; d++) { if (i - d >= start && i - d <= end && onPath[i - d]) return off[i - d]; if (i + d >= start && i + d <= end && onPath[i + d]) return off[i + d]; } return off[start]; }
            bool Walled(int at) { for (int k = Math.Max(0, at - 3); k <= Math.Min(n - 1, at + 3); k++) if (Parapet(k, road[k], Across(k))) return true; return false; }
            int a = start, b = end;
            if (start > 0) while (a <= b && Walled(a)) a++;
            if (end < n - 1) while (b >= a && Walled(b)) b--;
            for (int i = Math.Max(0, start - 3); i <= Math.Min(n - 1, end + 3); i++)
                if ((i < a && a > start) || (i > b && b < end)) { off[i] = road[i]; limit[i] = roadLimit[i]; }
            start = end;
        }
    }

    /// <summary>
    /// The participant's riding line (the autopilot of a rider) clear of what stands in its way: the line is read across the road only every few metres, so a
    /// sign post, a lamp post or a bollard between two readings (one at the end of a zebra crossing, at a junction's
    /// corner) and a pavement corner the smoothed line cuts were ridden through. Every half metre along the line, a rider
    /// that would come within 1 m of a sign post or 0.6 m of anything else fixed (from 0.4 to 1.6 m above the ground; not the
    /// ground, not a vehicle), or ride on the pavement or grass, is moved across by the least that clears it, at most 2 m
    /// (towards the road's middle first); each move holds two points before and after (6-8 m), and they are averaged over 3
    /// points, so the line keeps the whole move past the obstacle and eases out and back.
    /// </summary>
    /// <param name="onPaths">How close (m) a rider on a cycle path passes a post. The traffic's cyclists 0.7 m: at 1 m each
    /// lamp post beside a two-way path moved their line up to 0.75 m towards its middle for 12 m, and two riders meeting
    /// there stood nose to nose (the path along Avenida Paulista in São Paulo, 4 m wide).</param>
    static void KeepRideClear(List<Vector3> line, bool lht, float onPaths = 1f)
    {
        // (a handlebar is 0.3 m to either side of the rider's middle, and the rider follows its line within some 0.3-0.4 m:
        // a post a metre from the line, other things 0.6 m)
        // (and a metre from a building's wall: cyclists keep off house fronts, where doors open and people step out; in
        // Ghent the rider rode half a metre from the façades)
        const float Clearance = 0.6f, PostClearance = 1f, WallClearance = 1f;
        if (line.Count < 2) return;
        // (towards the kerb: to the right, to the left in left-hand traffic)
        var side = new List<Vector3>(line.Count);
        for (int i = 0; i < line.Count; i++)
        {
            var d = line[Math.Min(i + 1, line.Count - 1)] - line[Math.Max(i - 1, 0)]; d.y = 0f;
            side.Add(d.sqrMagnitude > 1e-6f ? Vector3.Cross(Vector3.up, d.normalized) * (lht ? -1f : 1f) : Vector3.zero);
        }
        // (where the line runs on paving or grass already, a path the ground map does not know: only what stands there
        // counts; else no move cleared the ground, and riders on three lines in Eindhoven stood at a conifer 0.3 m from
        // theirs, across the grass)
        bool onBare = false;
        bool Bare(Vector3 p) { var g = SeenGround(p); return g == Ground.Pavement || g == Ground.Green; }
        bool Blocked(Vector3 p)
        {
            var g = SeenGround(p);
            if (!onBare && (g == Ground.Pavement || g == Ground.Green)) return true;
            if (FixedNear(p, Clearance, g == Ground.Cycle ? onPaths : PostClearance)) return true;
            int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.4f, p + Vector3.up * 1.6f, WallClearance, _near, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (_near[i].attachedRigidbody == null && _near[i].name.StartsWith("Building", StringComparison.Ordinal)) return true;
            return false;
        }
        var shift = new float[line.Count];
        int moved = 0;
        if (DebugFocus != null)
            for (int i = 0; i < line.Count; i++)
                if (Flat(line[i] - DebugFocus.Value).sqrMagnitude < 12f * 12f)
                    Debug.Log($"TrafficDebug: riding line point {i}/{line.Count} at {line[i]}: ground {SeenGround(line[i])}, blocked {Blocked(line[i])}");
        for (int i = 0; i < line.Count; i++)
        {
            // (this point, and halfway to the next one)
            var a = line[i]; var b = line[Math.Min(i + 1, line.Count - 1)];
            int steps = Math.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / 0.5f));
            // (the point and those either side of it, 4 m away: a line cutting a pavement's corner is still moved off it)
            onBare = Bare(line[Math.Max(i - 1, 0)]) && Bare(a) && Bare(line[Math.Min(i + 1, line.Count - 1)]);
            bool blocked = false;
            for (int k = 0; k < steps && !blocked; k++) blocked = Blocked(Vector3.Lerp(a, b, k / (float)steps));
            if (!blocked) continue;
            for (int k = 1; k <= 8 && shift[i] == 0f; k++)
                foreach (float sgn in new[] { -1f, 1f })   // (-: away from the kerb)
                {
                    float off = sgn * k * 0.25f;
                    bool clear = SeenGround(a) == Ground.None || SeenGround(a + side[i] * off) != Ground.None;   // (not off a bridge)
                    for (int j = 0; j < steps && clear; j++) clear = !Blocked(Vector3.Lerp(a, b, j / (float)steps) + side[i] * off);
                    if (clear && shift[i] == 0f) shift[i] = off;
                }
            if (shift[i] != 0f) moved++;
        }
        if (moved == 0) return;
        var held = new float[line.Count];
        for (int i = 0; i < line.Count; i++)
            for (int k = Math.Max(0, i - 2); k <= Math.Min(line.Count - 1, i + 2); k++)
                if (Math.Abs(shift[k]) > Math.Abs(held[i])) held[i] = shift[k];
        for (int i = 0; i < line.Count; i++)
        {
            float sum = 0f; int n = 0;
            for (int k = Math.Max(0, i - 1); k <= Math.Min(line.Count - 1, i + 1); k++) { sum += held[k]; n++; }
            line[i] += side[i] * (sum / n);
        }
        RideMoves += moved;
    }
    /// <summary>
    /// A riding line kept on a road or cycle path that runs on a bank (<see cref="AtDrop"/>): where it comes to the edge or
    /// leaves it, across the inside of a bend, it gets a point every metre and each goes to the nearest place on the path.
    /// (Each on its own: KeepRideClear's moves, held over 12 m, put the line off the other side of the path.)
    /// </summary>
    static void KeepOnBanks(List<Vector3> line)
    {
        if (line.Count < 2) return;
        static Vector3 Across(Vector3 d) { d.y = 0f; return d.sqrMagnitude > 1e-6f ? Vector3.Cross(Vector3.up, d.normalized) : Vector3.right; }
        static bool Drop(Vector3 p, Vector3 side) => AtDrop(p, side) || AtDrop(p, Vector3.Cross(Vector3.up, side));
        var at = new bool[line.Count - 1]; bool any = false;
        for (int i = 0; i < at.Length; i++)
        {
            var side = Across(line[i + 1] - line[i]); int steps = Math.Max(1, Mathf.CeilToInt(Flat(line[i + 1] - line[i]).magnitude));
            for (int k = 0; k <= steps && !at[i]; k++) at[i] = AtDrop(Vector3.Lerp(line[i], line[i + 1], k / (float)steps), side);
            any |= at[i];
        }
        if (!any) return;
        var dense = new List<(Vector3 p, bool moves)>();
        for (int i = 0; i < line.Count; i++)
        {
            dense.Add((line[i], (i > 0 && at[i - 1]) || (i < at.Length && at[i])));
            if (i >= at.Length || !at[i]) continue;
            int steps = Math.Max(1, Mathf.RoundToInt(Flat(line[i + 1] - line[i]).magnitude));
            for (int k = 1; k < steps; k++) dense.Add((Vector3.Lerp(line[i], line[i + 1], k / (float)steps), true));
        }
        for (int i = 0; i < dense.Count; i++)
        {
            if (!dense[i].moves) continue;
            var p = dense[i].p; var side = Across(dense[Math.Min(i + 1, dense.Count - 1)].p - dense[Math.Max(i - 1, 0)].p);
            if (Drop(p, side) && OntoPath(p, side) is Vector3 q) { dense[i] = (q, true); BankMoves++; }
        }
        // the nearest place on the path, 0.35 m from its edges
        static Vector3? OntoPath(Vector3 p, Vector3 side)
        {
            for (float r = 0.25f; r <= 3f; r += 0.25f)
                for (int k = 0; k < 16; k++)
                {
                    var q = p + Quaternion.Euler(0f, k * 22.5f, 0f) * side * r;
                    if (SeenGround(q) is var g && (g == Ground.Road || g == Ground.Cycle) && !Drop(q, side)) return q;
                }
            return null;
        }
        line.Clear();
        for (int i = 0; i < dense.Count; i++)
        {
            var p = dense[i].p;
            if (dense[i].moves && i > 0 && i < dense.Count - 1)
            {
                var even = (dense[i - 1].p + p + dense[i + 1].p) / 3f;
                if (!Drop(even, Across(dense[i + 1].p - dense[i - 1].p))) p = even;
                if (line.Count > 0 && Flat(p - line[line.Count - 1]).sqrMagnitude < 0.5f * 0.5f) continue;
            }
            line.Add(p);
        }
        // (and round a corner's inside between two points)
        for (int round = 0; round < 2; round++)
            for (int i = line.Count - 2; i >= 0; i--)
            {
                var d = line[i + 1] - line[i]; if (Flat(d).magnitude is < 0.7f or > 4.5f) continue;
                var mid = (line[i] + line[i + 1]) / 2f; var side = Across(d);
                if (AtDrop(mid, side) && OntoPath(mid, side) is Vector3 q) line.Insert(i + 1, q);
            }
    }
    /// <summary>Riding-line points moved back onto a path on a bank.</summary>
    public static int BankMoves;

    /// <summary>Riding-line points moved clear of posts, pavement corners and the like.</summary>
    public static int RideMoves;
    static List<Vector3> _signPosts;

    /// <summary>Whether something fixed stands within <paramref name="clearance"/> of a rider at <paramref name="p"/> (from 0.4 to
    /// 1.6 m above the ground; not the ground, not a vehicle), or a traffic sign's post within <paramref name="postClearance"/>
    /// (the signs have no colliders: their posts, where they stand).</summary>
    public static bool FixedNear(Vector3 p, float clearance, float postClearance)
    {
        if (_signPosts == null) _signPosts = InOrder.All<TrafficSign>().Select(t => t.transform.position).ToList();
        foreach (var sp in _signPosts) { float dx = sp.x - p.x, dz = sp.z - p.z; if (dx * dx + dz * dz < postClearance * postClearance && Mathf.Abs(sp.y - p.y) < 2f) return true; }
        int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.4f, p + Vector3.up * 1.6f, clearance, _near, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = _near[i];
            if (c.attachedRigidbody != null) continue;
            var nm = c.name;
            if (nm.StartsWith("Roads") || nm.StartsWith("Road ") || nm.StartsWith("BGT") || nm.StartsWith("Ground") || nm.StartsWith("Terrain") || nm.StartsWith("Zebra") || nm.StartsWith("Kerbs") || nm.StartsWith("Pavements") || nm.StartsWith("Cycle")) continue;
            return true;
        }
        return false;
    }

    static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
    /// <summary>Whether b lies within `spacing` of a along a's lane (under 2 m beside its line, heading within 40 degrees of
    /// its way).</summary>
    static bool SameLaneWithin(Vector3 a, Vector3 aDir, Vector3 b, Vector3 bDir, float spacing)
    {
        var d = Flat(b - a); var f = Flat(aDir);
        if (d.sqrMagnitude > spacing * spacing || f.sqrMagnitude < 1e-6f) return false;
        f.Normalize();
        if (Vector3.Dot(f, Flat(bDir).normalized) < 0.77f) return false;
        return Mathf.Abs(Vector3.Cross(f, d).y) < 2f;
    }

    static List<Vector3> SmoothMoved(List<Vector3> lane) =>
        CoupledSim.Maps.MapRoutes.Smooth(lane.Select(q => new System.Numerics.Vector3(q.x, q.y, q.z)).ToList(), 2.5f).Select(q => new Vector3(q.X, q.Y, q.Z)).ToList();

    // the car and cycle routes' points every 2 m, in 4 m cells: which lanes cross a car's path (TrafficCar.KeepLanesClear)
    Dictionary<long, List<(Vector3 p, Vector3 dir, WaypointCircuit route, bool cycle)>> _laneCells;
    /// <summary>The cycle routes that have cyclists.</summary>
    public readonly List<WaypointCircuit> CycleRoutes = new List<WaypointCircuit>();

    /// <summary>Street trees moved off the traffic's lanes, and those hidden (still in one after the move).</summary>
    public static int TreesMovedOffLanes, TreesHiddenInLanes;
    Dictionary<(int, int), List<(Transform t, Collider c)>> _treeCells;
    /// <summary>A piece of a lane whose vehicles a trunk keeps clear of: its ends, its direction and length, how far the
    /// lane turns there (degrees, positive to the right) and the vehicles' half width.</summary>
    struct TreeSeg { public Vector3 A, Dir, Side; public float Len, Turn, Half; }
    // (every lane cleared so far, in 4 m cells: the car lanes when the traffic is built, each cycle route when its first
    // cyclists come, the participant's riding line)
    Dictionary<(int, int), List<TreeSeg>> _treeSegCells;
    const float TreeCell = 4f;
    static (int, int) TreeKey(Vector3 q) => (Mathf.FloorToInt(q.x / TreeCell), Mathf.FloorToInt(q.z / TreeCell));

    /// <summary>The line a route's vehicles follow: its spline every 2 m (between its points it bends away from the straight
    /// lines through them: a trunk 0.9 m beside a car's way north of De Zaale had stood clear of those).</summary>
    static List<Vector3> DrivenLine(WaypointCircuit c)
    {
        var line = new List<Vector3>();
        if (c == null) return line;
        float len = c.OpenLength > 0f ? c.OpenLength : c.Length;
        for (float d = 0f; d < len; d += 2f) line.Add(c.GetRoutePoint(d).position);
        if (len > 0f) line.Add(c.GetRoutePoint(len).position);
        return line;
    }

    /// <summary>How much nearer than it may (m; 0 or less: clear) a trunk (its middle, its collider's reach) stands to a
    /// lane's piece, and the way straight off the piece's line through it.</summary>
    static float TreeLack(in TreeSeg g, Vector3 mid, float r, out Vector3 away)
    {
        var am = mid - g.A; am.y = 0f;
        // (from the piece's nearest point, its ends included: a trunk by the outside of a bend lies beyond the ends of both
        // pieces there)
        float u = Mathf.Clamp(Vector3.Dot(am, g.Dir), 0f, g.Len);
        away = am - g.Dir * u; float dist = away.magnitude;
        float need = g.Half + 0.15f + r + 0.2f;
        // (more on the inside of a bend: up to 1 m at 45 degrees and more; turning right, positive, the inside is on the
        // right, the side vector's way)
        if (Mathf.Abs(g.Turn) > 5f && Vector3.Dot(am, g.Side) * g.Turn > 0f) need += Mathf.Clamp01(Mathf.Abs(g.Turn) / 45f);
        // (and a car's on the outside, where its front corner swings out: 0.8 m at 45 degrees; one turning right on the TU/e
        // campus stopped 2.4 m short of a trunk 1.95 m outside its line)
        else if (g.Half > 0.9f && Mathf.Abs(g.Turn) > 5f) need += 0.8f * Mathf.Clamp01(Mathf.Abs(g.Turn) / 45f);
        away = dist > 0.05f ? away / dist : (Vector3.Dot(am, g.Side) >= 0f ? g.Side : -g.Side);
        return need - dist;
    }

    /// <summary>The most a trunk lacks against any lane cleared so far, near it.</summary>
    float TreeWorstLack(Vector3 mid, float r, float y)
    {
        float worst = float.NegativeInfinity;
        var k = TreeKey(mid);
        for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!_treeSegCells.TryGetValue((k.Item1 + dx, k.Item2 + dz), out var list)) continue;
                foreach (var g in list) if (Mathf.Abs(g.A.y - y) <= 3f) worst = Mathf.Max(worst, TreeLack(g, mid, r, out _));
            }
        return worst;
    }

    /// <summary>
    /// The trunks of the street trees (and the poles of the street lamps) clear of these lanes' vehicles (half a body's width, `half`, and the traffic's 0.15 m
    /// beside it): moved straight off the lane to that distance, or across it to its other side where that puts them in
    /// another lane cleared before, or hidden where both do. The map moves trees out of the carriageway by OpenStreetMap's
    /// width of the road, and the register's trees stand where the city measured them; where the lanes run wider, a trunk
    /// (its collider 0.5 m round, scaled with the tree up to twice that) stood in a car's way: in Eindhoven's rush hour a car
    /// stopped 0.0 m short of one for good, and the main road's traffic queued behind it 450 m back. Each cycle route is
    /// cleared when its first cyclists come, after the car lanes: a trunk moved off a cycle path beside De Zaale stood 0.6 m
    /// from a car's line, and one moved off a car lane stood on a cycle route's line, each holding a queue; riders were held
    /// 10 s by register lamps 0.7-1 m beside a cycle route's line.
    /// </summary>
    void TreesOffLanes(IEnumerable<List<Vector3>> lanes, float half)
    {
        var gen = OsmMap.Current != null ? OsmMap.Current.Generator : null;
        if (gen == null) return;
        if (_treeCells == null)
        {
            _treeCells = new Dictionary<(int, int), List<(Transform, Collider)>>();
            // (the trees by their trunks; the lamps by their poles, the only part of them with a collider low down)
            foreach (var (t, c) in gen.TreeTransforms.Where(t => t != null).Select(t => (t, (Collider)t.GetComponentInChildren<CapsuleCollider>()))
                .Concat(gen.LampTransforms.Where(t => t != null).Select(t => (t, t.GetComponentsInChildren<Collider>().FirstOrDefault(x => x.enabled && !x.isTrigger)))))
            {
                if (c == null || c.isTrigger) continue;
                var k = TreeKey(t.position);
                if (!_treeCells.TryGetValue(k, out var l)) _treeCells[k] = l = new List<(Transform, Collider)>();
                l.Add((t, c));
            }
        }
        if (_treeSegCells == null) _treeSegCells = new Dictionary<(int, int), List<TreeSeg>>();
        // the trunk's middle and its collider's reach about it, flat
        float Reach(Collider c, out Vector3 mid)
        {
            if (c is CapsuleCollider cc) { mid = cc.transform.TransformPoint(cc.center); var ls = cc.transform.lossyScale; return Mathf.Min(1.2f, cc.radius * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.z))); }
            var b = c.bounds; mid = b.center; return Mathf.Min(1.2f, Mathf.Max(b.extents.x, b.extents.z));
        }
        // this call's lanes in pieces, each also in the cells it passes (with 4 m round it: a trunk's reach and the margin)
        var segs = new List<TreeSeg>();
        foreach (var lane in lanes.Where(l => l != null && l.Count > 1))
            for (int i = 0; i + 1 < lane.Count; i++)
            {
                Vector3 a = lane[i], b = lane[i + 1];
                var ab = b - a; ab.y = 0f; float len = ab.magnitude;
                if (len < 1e-3f) continue;
                var dir = ab / len;
                // (how far the lane turns over some 5 m either way, and to which side: a vehicle turning keeps inside the
                // line, its body sweeping further in; in Eindhoven a car turning right stopped for good 0.0 m short of a
                // trunk 1.95 m inside the lane's line)
                var dIn = Flat(lane[Mathf.Min(i + 1, lane.Count - 1)] - lane[Mathf.Max(0, i - 2)]);
                var dOut = Flat(lane[Mathf.Min(i + 4, lane.Count - 1)] - lane[Mathf.Min(i + 1, lane.Count - 1)]);
                float turn = dIn.sqrMagnitude > 1e-4f && dOut.sqrMagnitude > 1e-4f ? Vector3.SignedAngle(dIn, dOut, Vector3.up) : 0f;
                var g = new TreeSeg { A = a, Dir = dir, Side = new Vector3(dir.z, 0f, -dir.x), Len = len, Turn = turn, Half = half };
                segs.Add(g);
                int x0 = Mathf.FloorToInt((Mathf.Min(a.x, b.x) - 4f) / TreeCell), x1 = Mathf.FloorToInt((Mathf.Max(a.x, b.x) + 4f) / TreeCell);
                int z0 = Mathf.FloorToInt((Mathf.Min(a.z, b.z) - 4f) / TreeCell), z1 = Mathf.FloorToInt((Mathf.Max(a.z, b.z) + 4f) / TreeCell);
                for (int cx = x0; cx <= x1; cx++)
                    for (int cz = z0; cz <= z1; cz++)
                    {
                        if (!_treeSegCells.TryGetValue((cx, cz), out var l)) _treeSegCells[(cx, cz)] = l = new List<TreeSeg>();
                        l.Add(g);
                    }
            }
        int moved = 0, hidden = 0;
        // the trees near this call's lanes (found once: a moved trunk stays in its old cell, within a few metres)
        var near = new HashSet<(Transform t, Collider c)>();
        foreach (var g in segs)
        {
            var b = g.A + g.Dir * g.Len;
            int x0 = Mathf.FloorToInt((Mathf.Min(g.A.x, b.x) - 4f) / TreeCell), x1 = Mathf.FloorToInt((Mathf.Max(g.A.x, b.x) + 4f) / TreeCell);
            int z0 = Mathf.FloorToInt((Mathf.Min(g.A.z, b.z) - 4f) / TreeCell), z1 = Mathf.FloorToInt((Mathf.Max(g.A.z, b.z) + 4f) / TreeCell);
            for (int cx = x0; cx <= x1; cx++)
                for (int cz = z0; cz <= z1; cz++)
                    if (_treeCells.TryGetValue((cx, cz), out var list))
                        foreach (var tc in list) if (tc.t != null && tc.t.gameObject.activeSelf && Mathf.Abs(tc.t.position.y - g.A.y) <= 3f) near.Add(tc);
        }
        foreach (var (t, c) in near)
        {
            // off each of this call's pieces it stands too near, in turn, checking the place against every lane cleared so far
            for (int step = 0; step < 4 && t.gameObject.activeSelf; step++)
            {
                float r = Reach(c, out var mid);
                float lack = float.NegativeInfinity; Vector3 away = Vector3.zero; TreeSeg worst = default;
                var k = TreeKey(mid);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (_treeSegCells.TryGetValue((k.Item1 + dx, k.Item2 + dz), out var list))
                            foreach (var g in list)
                            {
                                if (Mathf.Abs(g.A.y - t.position.y) > 3f) continue;
                                float l = TreeLack(g, mid, r, out var aw);
                                if (l > lack) { lack = l; away = aw; worst = g; }
                            }
                if (lack <= 0f) break;
                // straight off that lane; else across it to its other side (as far beyond its line as it must be)
                var tryOff = away * (lack + 0.05f);
                var am = Flat(mid - worst.A); float u = Mathf.Clamp(Vector3.Dot(am, worst.Dir), 0f, worst.Len);
                var across = -away * (2f * (am - worst.Dir * u).magnitude + lack + 0.05f);
                var p0 = t.position;
                t.position = p0 + tryOff;
                if (TreeWorstLack(mid + tryOff, r, t.position.y) <= 0f) { moved++; break; }
                t.position = p0 + across;
                if (TreeWorstLack(mid + across, r, t.position.y) <= 0f) { moved++; break; }
                t.position = p0 + tryOff;
                if (step == 3) { t.gameObject.SetActive(false); hidden++; }
            }
            if (t.gameObject.activeSelf)
            {
                float r = Reach(c, out var mid);
                if (TreeWorstLack(mid, r, t.position.y) > 0f) { t.gameObject.SetActive(false); hidden++; }
            }
        }
        if (moved + hidden > 0) Physics.SyncTransforms();
        TreesMovedOffLanes += moved; TreesHiddenInLanes += hidden;
        if (half > 0.9f || TrafficCar.DebugTraffic) Debug.Log($"MapTraffic: {moved} street trees and lamps moved off {(half > 0.9f ? "the car lanes" : "a cycle route")}, {hidden} hidden (in a lane however moved)");
    }

    /// <summary>Whether a car lane (another route) or a cycle route that crosses the direction <paramref name="dir"/> (at
    /// more than 45°) runs where a car's body (<paramref name="halfWidth"/> to either side of p) would overlap it: within
    /// 1.2 m of a car lane's line, 1 m of a cycle route's (a rider rides up to half a metre beside its route's line, and is
    /// 0.8 m wide); <paramref name="lane"/>: the one it found. <paramref name="carSameRoad"/>, <paramref name="cycleSameRoad"/>: a car lane, a
    /// cycle route closer to this direction than that (the cosine of the angle) runs along the same road (0.7: 45°).</summary>
    public bool CrossingLaneNear(Vector3 p, Vector3 dir, float halfWidth, WaypointCircuit mine, out WaypointCircuit lane, float carSameRoad = 0.7f, float cycleSameRoad = 0.7f)
    {
        lane = null;
        if (_laneCells == null)
        {
            _laneCells = new Dictionary<long, List<(Vector3, Vector3, WaypointCircuit, bool)>>();
            foreach (var (r, cycle) in Routes.Select(r => (r, false)).Concat(CycleRoutes.Where(r => r != null).Select(r => (r, true))))
                for (float d = 0f; d < r.OpenLength; d += 2f)
                {
                    var rp = r.GetRoutePoint(d);
                    var k = ((long)Mathf.FloorToInt(rp.position.x / 4f) << 32) ^ (uint)Mathf.FloorToInt(rp.position.z / 4f);
                    if (!_laneCells.TryGetValue(k, out var l)) _laneCells[k] = l = new List<(Vector3, Vector3, WaypointCircuit, bool)>();
                    l.Add((rp.position, rp.direction, r, cycle));
                }
        }
        var f = Flat(dir).normalized;
        float radius = halfWidth + 1.2f;
        int cx = Mathf.FloorToInt(p.x / 4f), cz = Mathf.FloorToInt(p.z / 4f), reach = Mathf.CeilToInt(radius / 4f);
        for (int x = cx - reach; x <= cx + reach; x++)
            for (int z = cz - reach; z <= cz + reach; z++)
            {
                if (!_laneCells.TryGetValue(((long)x << 32) ^ (uint)z, out var l)) continue;
                foreach (var (q, qd, route, cycle) in l)
                {
                    if (route == mine || Mathf.Abs(q.y - p.y) > 3f) continue;
                    if (Mathf.Abs(Vector3.Dot(Flat(qd).normalized, f)) > (cycle ? cycleSameRoad : carSameRoad)) continue;   // (along the same road)
                    float r = cycle ? halfWidth + 1f : radius;
                    float dx = q.x - p.x, dz = q.z - p.z;
                    if (dx * dx + dz * dz < r * r) { lane = route; return true; }
                }
            }
        return false;
    }

    /// <summary>The distance from <paramref name="p"/> to the nearest car lane's line (not a cycle route's), up to
    /// <paramref name="within"/> m; <paramref name="within"/> when none is nearer (a pedestrian waiting at the kerb keeps
    /// clear of the lanes, AIPedestrian).</summary>
    public float CarLaneDistance(Vector3 p, float within)
    {
        CrossingLaneNear(p, Vector3.forward, 0f, null, out _);   // (builds the cells)
        float best = within;
        int cx = Mathf.FloorToInt(p.x / 4f), cz = Mathf.FloorToInt(p.z / 4f), reach = Mathf.CeilToInt(within / 4f);
        for (int x = cx - reach; x <= cx + reach; x++)
            for (int z = cz - reach; z <= cz + reach; z++)
            {
                if (!_laneCells.TryGetValue(((long)x << 32) ^ (uint)z, out var l)) continue;
                foreach (var (q, qd, route, cycle) in l)
                {
                    if (cycle || Mathf.Abs(q.y - p.y) > 3f) continue;
                    // (from the lane's line, not only its points 2 m apart: across it within a point's metre either way)
                    var d = Flat(qd).normalized; var r = Flat(p - q);
                    float along = Mathf.Clamp(Vector3.Dot(r, d), -1f, 1f);
                    best = Mathf.Min(best, (r - d * along).magnitude);
                }
            }
        return best;
    }

    static float Normal(System.Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }
}

/// <summary>A map-traffic car at the end of its route (at the map's edge) starts again at its beginning, when that
/// is clear of other cars.</summary>
public class MapRouteRecycler : MonoBehaviour
{
    /// <summary>False: the vehicle stays at its route's end (the participant's autopilot).</summary>
    public bool Recycle = true;
    WaypointProgressTracker _tracker;
    Rigidbody _rb;
    float _nextCheck;
    static readonly List<(Vector3 pos, float time)> _recent = new List<(Vector3, float)>();

    void Start() { _tracker = GetComponent<WaypointProgressTracker>(); _rb = GetComponent<Rigidbody>(); }

    /// <summary>
    /// A cyclist: when it has ridden over FarMetres from every participant, away from them, it is moved back along its own
    /// route to where it is 150-220 m from the nearest participant and riding towards them (out of sight in a town, clear of
    /// others), so a busy street stays busy: placed nearest the participants, the cyclists all rode out of the stretch
    /// round the participant in under a minute, and nothing came after them (at rush hour on De Zaale in Eindhoven).
    /// </summary>
    public bool KeepNear;
    public const float FarMetres = 260f;
    /// <summary>Cyclists moved back near the participants so far (-debugTraffic's summary).</summary>
    public static int KeptNear;
    float _nextKeep = -1f;
    System.Random _rng;
    /// <summary>A random number between two, from the vehicle's own draws, seeded by its name: UnityEngine.Random, which is
    /// seeded by the clock and shared with the sounds, put a cyclist at another place of its route in every run, and two runs
    /// of one drive in Auckland parted there at t=2.7 s.</summary>
    float Draw(float from, float to) => Mathf.Lerp(from, to, (float)(_rng ??= new System.Random(Mathf.Abs(name.GetHashCode()))).NextDouble());
    static readonly List<Transform> _participants = new List<Transform>();
    static float _participantsAt = -10f;

    static float NearestParticipant(Vector3 q, out Transform who)
    {
        if (Time.time - _participantsAt > 5f)
        {
            _participantsAt = Time.time;
            _participants.Clear();
            foreach (var a in InOrder.All<PlayerAvatar>())
                if (!a.name.StartsWith("Map ") && a.GetComponent<AIPedestrian>() == null) _participants.Add(a.transform);
        }
        float b = float.MaxValue; who = null;
        foreach (var t in _participants)
        {
            if (t == null) continue;
            var r = t.position - q; r.y = 0f;
            float d = r.magnitude;
            if (d < b) { b = d; who = t; }
        }
        return b;
    }

    void KeepNearParticipants(WaypointCircuit c)
    {
        var p = transform.position;
        float near = NearestParticipant(p, out var who);
        if (who == null || near < FarMetres) return;
        var v = _rb != null ? _rb.linearVelocity : transform.forward; v.y = 0f;
        var rel = p - who.position; rel.y = 0f;
        if (Vector3.Dot(v, rel) <= 0f) return;   // (riding towards them: on its way)
        // (the places of its route from a random point on, so the cyclists moved do not all come to the same one)
        float span = c.OpenLength - 70f; if (span < 20f) return;
        float offset = Draw(0f, span);
        for (float k = 0f; k < span; k += 10f)
        {
            float d = 4f + Mathf.Repeat(offset + k, span);
            var q = c.GetRoutePoint(d).position;
            float dq = NearestParticipant(q, out _);
            if (dq < 150f || dq > 220f) continue;
            if (NearestParticipant(c.GetRoutePoint(d + 20f).position, out _) >= dq) continue;   // (then towards them)
            var rp = c.GetRoutePoint(d);
            if (!StartClear(rp)) continue;
            if (!Free(q)) continue;
            _recent.RemoveAll(r => Time.time - r.time > 3f);
            if (_recent.Exists(r => (r.pos - q).sqrMagnitude < 8f * 8f)) continue;
            _recent.Add((q, Time.time));
            MoveTo(rp, d);
            KeptNear++;
            return;
        }
    }

    /// <summary>Whether a place is free for a cyclist moved there: no vehicle, rider, person or animal within 12 m, and none
    /// that would get there in the next 5 s (moving towards it, passing within 3 m of it): put in front of a car that came on
    /// at 13 km/h, a cyclist was driven into (London).</summary>
    bool Free(Vector3 q)
    {
        foreach (var other in Physics.OverlapSphere(q, 40f, ~0, QueryTriggerInteraction.Ignore))
        {
            var rb = other.attachedRigidbody;
            if (rb == null || rb == _rb) continue;
            var rel = q - rb.position; rel.y = 0f;
            if (rel.sqrMagnitude < 12f * 12f) return false;
            var v = rb.linearVelocity;
            // (a kinematic body, a cyclist of the traffic: its model's speed along its heading)
            if (rb.isKinematic && rb.TryGetComponent<TrafficCar>(out var tc)) v = rb.transform.forward * tc.Speed;
            v.y = 0f;
            float speed = v.magnitude;
            if (speed < 0.5f) continue;
            float along = Vector3.Dot(rel, v / speed);
            if (along <= 0f || along / speed > 5f) continue;
            if ((rel - v / speed * along).magnitude < 3f) return false;
        }
        foreach (var a in AnimalAgent.All) if (a != null && (a.transform.position - q).sqrMagnitude < 12f * 12f) return false;
        return true;
    }

    /// <summary>Vehicles and riders moved on past something fixed so far (-debugTraffic's summary).</summary>
    public static int MovedOn;
    float _nextMoveOn;

    float HeldByFixedFor()
    {
        if (_tc == null) TryGetComponent(out _tc);
        return _tc != null ? _tc.HeldByFixedFor : 0f;
    }

    /// <summary>
    /// Held for over 10 s by something fixed it cannot get past (a building passage narrower than a cyclist's line keeps
    /// clear, a post or a wall corner its route passes too near; a cyclist stood 35 s against a passage's wall in Ho Chi Minh
    /// City), with no participant within 40 m: moved on along its route to the first place 6-40 m ahead where it stands
    /// clear, so it does not stand there for the rest of the session.
    /// </summary>
    void MoveOnPast(WaypointCircuit c, float at)
    {
        if (NearestParticipant(transform.position, out _) < 40f) return;
        for (float s = at + 6f; s <= at + 40f && s < c.OpenLength - 15f; s += 2f)
        {
            var rp = c.GetRoutePoint(s);
            if (NearestParticipant(rp.position, out _) < 40f || !StartClear(rp)) continue;
            if (Taken(rp.position, _tc != null ? _tc.VehicleLength : 4.5f, _rb)) continue;
            MoveTo(rp, s);
            MovedOn++;
            return;
        }
    }

    /// <summary>Whether another vehicle, rider or person is where a vehicle of this length is to be put: within 6 m of its
    /// middle, or 3 m of its ends where it is longer. (Within 6 m for all, an 18 m bus was put on a cyclist 7 m from its
    /// middle, in Stellenbosch and in Boulder.)</summary>
    public static bool Taken(Vector3 middle, float length, Rigidbody self)
    {
        foreach (var other in Physics.OverlapSphere(middle, Mathf.Max(6f, length / 2f + 3f), ~0, QueryTriggerInteraction.Ignore))
            if (other.attachedRigidbody != null && other.attachedRigidbody != self) return true;
        return false;
    }

    void MoveTo(WaypointCircuit.RoutePoint start, float progress)
    {
        var p = start.position;
        if (MapTraffic.SurfaceAt(p, out var on)) p.y = on.y + 0.1f;
        var rot = Quaternion.LookRotation(new Vector3(start.direction.x, 0, start.direction.z), Vector3.up);
        float speed = _rb != null ? _rb.linearVelocity.magnitude : 0f;
        if (_rb != null) { _rb.position = p; _rb.rotation = rot; _rb.linearVelocity = rot * Vector3.forward * speed; }
        transform.SetPositionAndRotation(p, rot);
        _tracker.SetProgress(progress);
        if (_tc != null || TryGetComponent(out _tc)) _tc.BackInLane();
    }

    void FixedUpdate()
    {
        if (_tracker == null || _tracker.Circuit == null || Time.time < _nextCheck) return;
        _nextCheck = Time.time + 0.5f;
        var c = _tracker.Circuit;
        float d = Mathf.Repeat(_tracker.ProgressDistance, c.Length);
        // (well under its lane: it fell through the ground, at a step or a hole in a map's surface; to its route's start, or,
        // the participant's or with no start free, back on its lane)
        var lane = c.GetRoutePoint(d);
        if (transform.position.y < lane.position.y - BelowLane)
        {
            Fallen++;
            if (TrafficCar.DebugTraffic && Fallen <= 20) Debug.Log($"TrafficDebug: {name} fell under its lane at {transform.position} (the lane at {lane.position.y:F1})");
            if (_rb != null) _rb.linearVelocity = Vector3.zero;
            if (!Recycle || !Restart(c, false)) MoveTo(lane, d);
            return;
        }
        if (Recycle && Time.time >= _nextMoveOn && HeldByFixedFor() > 10f) { _nextMoveOn = Time.time + 5f; MoveOnPast(c, d); }
        if (_tc == null) TryGetComponent(out _tc);
        if (Recycle && Time.time >= _nextMoveOn && _tc != null && _tc.StandoffFor > 12f) { _nextMoveOn = Time.time + 3f; if (TakeAnotherWay(c)) return; }
        if (KeepNear && Recycle && Time.time >= _nextKeep)
        {
            _nextKeep = Time.time + Draw(2f, 3f);
            KeepNearParticipants(c);
        }
        // at the end of its route (TrafficCar stops there; a circuit's closing piece back to the start, straight across the
        // map, is never driven)
        if (d < c.OpenLength - 15f || !Recycle) return;
        Restart(c, false);
    }

    /// <summary>Vehicles that fell under their lane and were put back, and vehicles lifted over a step in the road
    /// (-debugTraffic's summary).</summary>
    public static int Fallen, Lifted;
    const float BelowLane = 6f;

    /// <summary>Held at a step in the road's surface (where a map's surfaces do not meet): put on its lane at the first place
    /// 3-12 m further on with no one within its length of it. False: none is free, it waits.</summary>
    public bool OverStep(float length)
    {
        if (_tracker == null || _tracker.Circuit == null) return false;
        var c = _tracker.Circuit;
        for (float s = _tracker.ProgressDistance + 3f; s <= _tracker.ProgressDistance + 12f; s += 1.5f)
        {
            var rp = c.GetRoutePoint(s);
            if (!SurfaceFree(rp.position, length / 2f + 2.5f)) continue;
            MoveTo(rp, s);
            _recent.Add((rp.position, Time.time));
            Lifted++;
            return true;
        }
        return false;
    }

    bool SurfaceFree(Vector3 at, float radius)
    {
        foreach (var other in Physics.OverlapSphere(at, radius, ~0, QueryTriggerInteraction.Ignore))
            if (other.attachedRigidbody != null && other.attachedRigidbody != _rb) return false;
        foreach (var a in AnimalAgent.All) if (a != null && (a.transform.position - at).sqrMagnitude < radius * radius) return false;
        _recent.RemoveAll(r => Time.time - r.time > 3f);
        return !_recent.Exists(r => (r.pos - at).sqrMagnitude < 4f * radius * radius);
    }

    /// <summary>Standoffs left out of sight so far (-debugTraffic's summary).</summary>
    public static int OtherWay;

    /// <summary>
    /// In a standoff for over 12 s (vehicles each waiting for the next, round to the first: two cars nose to nose in a narrow
    /// street that backing up did not free, stood 29 s in London; cyclists each held by the next one's body at rush hour in
    /// Eindhoven, 24 s), with no participant within 40 m: the one of them placed last that no participant is near goes
    /// another way, as a driver who turns round does: it is moved to its route's start, out of sight, and the others go on.
    /// </summary>
    bool TakeAnotherWay(WaypointCircuit c)
    {
        var ring = _tc.Standoff();
        TrafficCar go = null;
        foreach (var t in ring)
            if (t != null && t.GetComponent<MapRouteRecycler>() is MapRouteRecycler r && r.Recycle && NearestParticipant(t.transform.position, out _) >= 40f && (go == null || t.Rank > go.Rank))
                go = t;
        if (go != _tc) return false;
        if (!Restart(c, true)) return false;
        OtherWay++;
        if (TrafficCar.DebugTraffic) Debug.Log($"TrafficDebug: {name} leaves a standoff of {ring.Count} out of sight: {string.Join(", ", ring.Select(t => t.name))}");
        return true;
    }

    /// <summary>Moves it to its route's start, where its body stands clear and no other vehicle is near (and, when
    /// <paramref name="unseen"/>, no participant within 40 m): the first such place in the route's first 40 m, else further
    /// on, where no participant is within 80 m (a queue at the route's start, every place in its first 40 m within 12 m of a
    /// car, kept a car standing at its route's end for 90 s in Eindhoven), up to 60 m short of the route's end (the
    /// participant waiting within 80 m of the whole first 160 m of a route whose start was queued kept a car and two
    /// cyclists at their routes' ends for 96 s, and the queue behind them).</summary>
    bool Restart(WaypointCircuit c, bool unseen)
    {
        _recent.RemoveAll(r => Time.time - r.time > 3f);
        for (float from = 4f; from < c.OpenLength - 60f; from += from < 160f ? 3f : 10f)
        {
            var start = c.GetRoutePoint(from);
            float seen = NearestParticipant(start.position, out _);
            if (from >= 40f && seen < 80f) continue;
            if (unseen && seen < 40f) continue;
            // (a start where its body stands clear of walls, posts and parked cars: a cyclist recycled to its route's start
            // was put into a building's front)
            if (!StartClear(start)) continue;
            if (!StartFree(start.position)) continue;
            _recent.Add((start.position, Time.time));
            MoveTo(start, from);
            if (from >= 40f) FurtherStarts++;
            return true;
        }
        return false;
    }
    /// <summary>Vehicles restarted beyond their route's first 40 m, its start taken (-debugTraffic's summary).</summary>
    public static int FurtherStarts;

    bool StartFree(Vector3 at)
    {
        // (nor onto an animal or a person: a car put back at its route's start stood 3 s over a cat, in Eindhoven)
        foreach (var a in AnimalAgent.All) { if (a == null) continue; var r = a.transform.position - at; r.y = 0f; if (r.sqrMagnitude < 5f * 5f) return false; }
        foreach (var other in Physics.OverlapSphere(at, 5f, ~0, QueryTriggerInteraction.Ignore))
            if (other.attachedRigidbody != null && other.attachedRigidbody != _rb && !other.transform.IsChildOf(transform)) return false;
        foreach (var other in Physics.OverlapSphere(at, 12f, ~0, QueryTriggerInteraction.Ignore))
            if (other.attachedRigidbody != null && other.attachedRigidbody != _rb && other.attachedRigidbody.GetComponent<AICar>() != null) return false;
        // (cars moved to a start in this physics step are not in the overlap test yet)
        return !_recent.Exists(r => (r.pos - at).sqrMagnitude < 12f * 12f);
    }

    TrafficCar _tc;
    bool StartClear(WaypointCircuit.RoutePoint rp)
    {
        if (_tc == null) TryGetComponent(out _tc);
        bool rider = _tc != null && _tc.IsRider;
        float hl = rider ? 0.9f : (_tc != null ? _tc.VehicleLength / 2f : 2.3f), hw = rider ? 0.35f : (_tc != null ? _tc.VehicleWidth / 2f : 0.9f);
        var f = new Vector3(rp.direction.x, 0f, rp.direction.z);
        if (f.sqrMagnitude < 1e-6f) return true;
        foreach (var c in Physics.OverlapBox(rp.position + Vector3.up * 1.0f, new Vector3(hw + 0.2f, 0.6f, hl + 0.2f), Quaternion.LookRotation(f, Vector3.up), ~0, QueryTriggerInteraction.Ignore))
        {
            if (c.attachedRigidbody != null || c.transform.IsChildOf(transform)) continue;
            var nm = c.name;
            if (nm.StartsWith("Roads") || nm.StartsWith("Road ") || nm.StartsWith("BGT") || nm.StartsWith("Ground") || nm.StartsWith("Terrain") || nm.StartsWith("Zebra") || nm.StartsWith("Kerbs") || nm.StartsWith("Pavements") || nm.StartsWith("Cycle") || nm.StartsWith("Bridge decks") || nm.StartsWith("Water")) continue;
            if (c.bounds.max.y < rp.position.y + 0.4f) continue;
            return false;
        }
        return true;
    }
}
