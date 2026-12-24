using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>Traffic lights on city maps: a signalised crossroads from OpenStreetMap gets a head per approach in two phases.</summary>
    public class TrafficSignalTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        GameObject _root;
        [TearDown] public void TearDown() { BuiltMap.Free(ref _root); }

        // a crossroads 0.001° (about 70-110 m) per arm, the centre node tagged as signals (and a signalised crossing on the east arm)
        static string CrossroadsXml(string centreTags) =>
            "<osm><bounds minlat=\"51.439\" minlon=\"5.469\" maxlat=\"51.441\" maxlon=\"5.471\"/>" +
            $"<node id=\"1\" lat=\"51.44\" lon=\"5.47\">{centreTags}</node>" +
            "<node id=\"2\" lat=\"51.441\" lon=\"5.47\"/><node id=\"3\" lat=\"51.439\" lon=\"5.47\"/>" +
            "<node id=\"4\" lat=\"51.44\" lon=\"5.471\"/><node id=\"5\" lat=\"51.44\" lon=\"5.469\"/>" +
            "<node id=\"6\" lat=\"51.44\" lon=\"5.4703\"><tag k=\"highway\" v=\"crossing\"/><tag k=\"crossing\" v=\"traffic_signals\"/></node>" +
            "<way id=\"10\"><nd ref=\"2\"/><nd ref=\"1\"/><nd ref=\"3\"/><tag k=\"highway\" v=\"secondary\"/></way>" +
            "<way id=\"11\"><nd ref=\"5\"/><nd ref=\"1\"/><nd ref=\"6\"/><nd ref=\"4\"/><tag k=\"highway\" v=\"residential\"/></way></osm>";

        object Build(string xml, string country = "Netherlands")
        {
            var infoType = TypeNamed("MapInfo");
            object info = Activator.CreateInstance(infoType);
            void Set(string f, object v) => infoType.GetField(f).SetValue(info, v);
            Set("Name", "SignalTest"); Set("City", "SignalTest"); Set("Country", country); Set("Latitude", 51.44); Set("Longitude", 5.47);
            var dataType = TypeNamed("CoupledSim.Maps.OsmData") ?? AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == "OsmData");
            var data = dataType.GetMethod("Parse").Invoke(null, new object[] { xml });
            var assets = TypeNamed("MapAssets").GetProperty("Instance").GetValue(null);
            var gen = Activator.CreateInstance(TypeNamed("OsmMapGenerator"), info, data, assets);
            _root = new GameObject("SignalTest");
            gen.GetType().GetMethod("Build").Invoke(gen, new object[] { _root.transform });
            return gen;
        }

        static int Field(object o, string name) => (int)o.GetType().GetField(name).GetValue(o);

        [Test]
        public void SignalisedCrossroadsHasAHeadPerApproachInTwoPhases()
        {
            var gen = Build(CrossroadsXml("<tag k=\"highway\" v=\"traffic_signals\"/>"));
            Assert.AreEqual(1, Field(gen, "SignalJunctions"), "one controller: the crossing is within 40 m");
            Assert.AreEqual(4, Field(gen, "SignalHeads"));
            Assert.AreEqual(2, Field(gen, "PedestrianSignalHeads"), "both kerbs of the crossing");
            var sections = _root.GetComponentsInChildren(TypeNamed("CarSection"));
            Assert.AreEqual(2, sections.Length);
            foreach (var s in sections)
                Assert.AreEqual(2, ((Array)s.GetType().GetField("carStreetLights").GetValue(s)).Length, s.name + ": the two opposite approaches");
            // every head shines towards its traffic: along the road, at the junction
            foreach (var h in _root.GetComponentsInChildren(TypeNamed("CarTrafficLight")))
            {
                var p = h.transform.position; var right = h.transform.right;
                Assert.Less(Mathf.Abs(right.y), 0.01f);
                Assert.Greater(Vector3.Dot(right, new Vector3(p.x, 0, p.z).normalized), 0.5f, h.name + " faces away from the junction");
            }
        }

        [Test]
        public void SignalBeforeAJunctionServesOnlyTheTrafficTowardsIt()
        {
            // the signal 20 m north of the junction, on the north arm: only southbound traffic
            var xml = CrossroadsXml("").Replace("<node id=\"2\" lat=\"51.441\" lon=\"5.47\"/>",
                "<node id=\"2\" lat=\"51.441\" lon=\"5.47\"/><node id=\"7\" lat=\"51.44018\" lon=\"5.47\"><tag k=\"highway\" v=\"traffic_signals\"/></node>")
                .Replace("<nd ref=\"2\"/><nd ref=\"1\"/>", "<nd ref=\"2\"/><nd ref=\"7\"/><nd ref=\"1\"/>");
            var gen = Build(xml);
            Assert.AreEqual(1, Field(gen, "SignalHeads"));
            var h = _root.GetComponentInChildren(TypeNamed("CarTrafficLight"));
            Assert.Greater(h.transform.right.z, 0.9f, "shines north, at the southbound traffic");
            // the signalised crossing of the side road (east arm): its pedestrians walk beside the southbound traffic, with
            // its green, so their heads (which face along the main road, towards its drivers) do not show red to them
            Assert.AreEqual(2, PedestrianLightsIn("Pedestrians with phase A"), "the side road's crossing walks with the main road's green");
            Assert.AreEqual(0, PedestrianLightsIn("Pedestrians with phase B"));
        }

        [Test]
        public void PedestriansCrossingTheSignalledRoadWaitForItsRed()
        {
            // a signalised crossing on the north arm, 20 m from the junction (its pedestrians cross the main road)
            var xml = CrossroadsXml("<tag k=\"highway\" v=\"traffic_signals\"/>")
                .Replace("<node id=\"6\" lat=\"51.44\" lon=\"5.4703\">", "<node id=\"6\" lat=\"51.44018\" lon=\"5.47\">")
                .Replace("<nd ref=\"2\"/><nd ref=\"1\"/>", "<nd ref=\"2\"/><nd ref=\"6\"/><nd ref=\"1\"/>")
                .Replace("<nd ref=\"1\"/><nd ref=\"6\"/><nd ref=\"4\"/>", "<nd ref=\"1\"/><nd ref=\"4\"/>");
            Build(xml);
            // the main road (secondary, north-south) is phase A: its crossing walks in phase B, and its heads face across it
            Assert.AreEqual(2, PedestrianLightsIn("Pedestrians with phase B"));
            Assert.AreEqual(0, PedestrianLightsIn("Pedestrians with phase A"));
            foreach (var h in _root.GetComponentsInChildren(TypeNamed("PedestrianTrafficLight")))
            {
                Assert.Greater(Mathf.Abs(h.transform.right.x), 0.95f, h.name + " shines across the road, at the other kerb");
                Assert.AreEqual(2, h.GetComponentsInChildren<MeshRenderer>().Count(r => r.name.EndsWith("figure")), h.name + ": a standing and a walking figure");
            }
            // the lenses are flat, lit towards the front only (not seen from the side by the drivers on the road they cross)
            foreach (var h in _root.GetComponentsInChildren(TypeNamed("PedestrianTrafficLight")).Concat(_root.GetComponentsInChildren(TypeNamed("CarTrafficLight"))))
                foreach (var r in (MeshRenderer[])h.GetType().GetProperty("Lenses").GetValue(h))
                {
                    var right = h.transform.right;
                    float depth = Mathf.Abs(r.bounds.size.x * right.x) + Mathf.Abs(r.bounds.size.z * right.z);
                    Assert.Less(depth, 0.03f, h.name + "/" + r.name + ": a flat lens");
                }
        }

        [Test]
        public void StopLineBeforeACrossingOnTheApproach()
        {
            // a signalised junction with a crossing 6 m north of it, on the stop line's place (5.5 m: half the secondary
            // road's 7 m and 2 m): the southbound traffic waits before its stripes (2 m either side), at 8.5 m
            var xml = CrossroadsXml("<tag k=\"highway\" v=\"traffic_signals\"/>")
                .Replace("<node id=\"6\" lat=\"51.44\" lon=\"5.4703\">", "<node id=\"6\" lat=\"51.4400539\" lon=\"5.47\">")
                .Replace("<nd ref=\"2\"/><nd ref=\"1\"/>", "<nd ref=\"2\"/><nd ref=\"6\"/><nd ref=\"1\"/>")
                .Replace("<nd ref=\"1\"/><nd ref=\"6\"/><nd ref=\"4\"/>", "<nd ref=\"1\"/><nd ref=\"4\"/>");
            Build(xml);
            var southbound = _root.GetComponentsInChildren(TypeNamed("CarTrafficLight")).Single(h => h.transform.right.z > 0.9f);
            Assert.That(southbound.transform.position.z, Is.InRange(8.2f, 9f), "the head over the stop line, 2.5 m before the crossing's node");
            var northbound = _root.GetComponentsInChildren(TypeNamed("CarTrafficLight")).Single(h => h.transform.right.z < -0.9f);
            Assert.That(northbound.transform.position.z, Is.InRange(-6f, -5f), "no crossing on the south arm: the stop line where it was");
        }

        [Test]
        public void ActuatedJunctionRestsInTheMainGreenAndServesWhoWaits()
        {
            Build(CrossroadsXml("<tag k=\"highway\" v=\"traffic_signals\"/>"));
            var mgr = _root.GetComponentInChildren(TypeNamed("TrafficLightsManager"));
            var mt = mgr.GetType();
            var waitingField = mt.GetField("Waiting"); var comingField = mt.GetField("Coming");
            Assert.IsNotNull(waitingField.GetValue(mgr), "the map's junctions have detectors");
            // the stages: A, the secondary road (north-south), and B, the residential one (east-west)
            var waiting = new bool[2]; var coming = new bool[2];
            waitingField.SetValue(mgr, new Func<int, bool>(s => waiting[s]));
            comingField.SetValue(mgr, new Func<int, bool>(s => coming[s]));
            var step = mt.GetMethod("StepActuated");
            int Stage() => (int)mt.GetProperty("Stage").GetValue(mgr);
            int Target() => (int)mt.GetProperty("Target").GetValue(mgr);
            var list = new List<int>();
            float now = 0f;
            void Run(float seconds) { for (float t = 0f; t < seconds; t += 0.1f) { now += 0.1f; step.Invoke(mgr, new object[] { 0.1f, now, list }); } }
            string StateOf(string section)
            {
                var sec = _root.GetComponentsInChildren(TypeNamed("CarSection")).Single(x => x.name == section);
                var heads = (Array)sec.GetType().GetField("carStreetLights").GetValue(sec);
                return string.Join(",", heads.Cast<object>().Select(h => h.GetType().GetField("State").GetValue(h).ToString()).Distinct());
            }

            Run(120f);
            Assert.AreEqual(0, Stage(), "no one waits: the main road keeps its green");
            Assert.AreEqual(-1, Target());
            Assert.AreEqual(0, list.Count);

            // a car waits on the side road, and the main road's traffic has gone: the main road's green ends
            waiting[1] = true;
            Run(11f);
            Assert.AreEqual(1, Stage(), "the side road has green after amber and all-red");
            Assert.AreEqual("GREEN", StateOf("Phase B"));
            Assert.AreEqual("RED", StateOf("Phase A"));

            // it has gone, and no one waits: back to the main road after the side road's minimum green
            waiting[1] = false;
            Run(20f);
            Assert.AreEqual(0, Stage());
            Assert.AreEqual("GREEN", StateOf("Phase A"));

            // traffic keeps coming on the main road while a car waits on the side road: it gets green at the maximum (40 s
            // on a secondary road), not before
            waiting[1] = true; coming[0] = true;
            Run(25f);
            Assert.AreEqual(0, Stage(), "the main road's traffic keeps coming");
            Run(25f);
            Assert.AreEqual(1, Stage(), "the side road's car gets green at the main road's maximum");
        }

        [Test]
        public void JunctionDetectorsSeeTheCarsWaitingOnTheirApproach()
        {
            Build(CrossroadsXml("<tag k=\"highway\" v=\"traffic_signals\"/>"));
            var mgr = _root.GetComponentInChildren(TypeNamed("TrafficLightsManager"));
            var demand = ((Delegate)mgr.GetType().GetField("Waiting").GetValue(mgr)).Target;
            var dt = demand.GetType();
            bool Waits(int stage) { dt.GetMethod("Forget").Invoke(null, null); dt.GetMethod("Reset").Invoke(demand, null); return (bool)dt.GetMethod("Waiting").Invoke(demand, new object[] { stage }); }
            Assert.IsFalse(Waits(0)); Assert.IsFalse(Waits(1));

            var car = new GameObject("Waiting car");
            car.transform.SetParent(_root.transform, false);
            var avatar = car.AddComponent(TypeNamed("PlayerAvatar"));
            var typeField = avatar.GetType().GetField("Type");
            typeField.SetValue(avatar, Enum.Parse(typeField.FieldType, "Driver"));
            // southbound on the secondary road, 30 m north of the junction, in its lane (west of the centre line)
            car.transform.SetPositionAndRotation(new Vector3(-1.75f, 0.5f, 30f), Quaternion.LookRotation(Vector3.back));
            Assert.IsTrue(Waits(0), "a car on the main road's approach");
            Assert.IsFalse(Waits(1));
            // the same place, driving away from the junction (northbound, the other lane's way): no one waits
            car.transform.SetPositionAndRotation(new Vector3(1.75f, 0.5f, 30f), Quaternion.LookRotation(Vector3.forward));
            Assert.IsFalse(Waits(0), "a car leaving the junction");
            // westbound on the residential road, 30 m east of the junction (its lane north of the centre line)
            car.transform.SetPositionAndRotation(new Vector3(30f, 0.5f, 1.5f), Quaternion.LookRotation(Vector3.left));
            Assert.IsTrue(Waits(1), "a car on the side road's approach");
            Assert.IsFalse(Waits(0));
            // past the stop line, in the junction: not waiting any more
            car.transform.SetPositionAndRotation(new Vector3(0.5f, 0.5f, 1.5f), Quaternion.LookRotation(Vector3.left));
            Assert.IsFalse(Waits(1), "a car in the junction");
            UnityEngine.Object.DestroyImmediate(car);
            dt.GetMethod("Forget").Invoke(null, null);
        }

        [Test]
        public void AnAICarAtAHeadCallsItsStage()
        {
            // (wherever it stands in the lanes: a car at a left arrow in Eindhoven stood outside the arrow's detector band)
            Build(CrossroadsXml("<tag k=\"highway\" v=\"traffic_signals\"/>"));
            var mgr = _root.GetComponentInChildren(TypeNamed("TrafficLightsManager"));
            var demand = ((Delegate)mgr.GetType().GetField("Waiting").GetValue(mgr)).Target;
            var dt = demand.GetType();
            bool Waits(int stage) { dt.GetMethod("Forget").Invoke(null, null); dt.GetMethod("Reset").Invoke(demand, null); return (bool)dt.GetMethod("Waiting").Invoke(demand, new object[] { stage }); }
            Assert.IsFalse(Waits(0)); Assert.IsFalse(Waits(1));
            var heads = _root.GetComponentsInChildren(TypeNamed("CarSection"))
                .Select(sec => (Array)sec.GetType().GetField("carStreetLights").GetValue(sec)).First(a => a.Length > 0);
            var head = (Component)heads.GetValue(0);
            var called = head.GetType().GetField("CalledAt");
            called.SetValue(head, Time.time);
            Assert.AreEqual(1, (Waits(0) ? 1 : 0) + (Waits(1) ? 1 : 0), "the stage of the head the car stands at, and only it");
            called.SetValue(head, Time.time - 5f);
            Assert.IsFalse(Waits(0) || Waits(1), "no longer once the car has left");
            // and one driving on to it at green still comes on its stage
            bool Comes(int stage) { dt.GetMethod("Forget").Invoke(null, null); dt.GetMethod("Reset").Invoke(demand, null); return (bool)dt.GetMethod("Coming").Invoke(demand, new object[] { stage }); }
            var coming = head.GetType().GetField("ComingAt");
            Assert.IsFalse(Comes(0) || Comes(1));
            coming.SetValue(head, Time.time);
            Assert.AreEqual(1, (Comes(0) ? 1 : 0) + (Comes(1) ? 1 : 0), "a car coming on to the head");
            Assert.IsFalse(Waits(0) || Waits(1), "coming is not waiting");
            coming.SetValue(head, Time.time - 5f);
            dt.GetMethod("Forget").Invoke(null, null);
        }

        int PedestrianLightsIn(string section)
        {
            foreach (var s in _root.GetComponentsInChildren(TypeNamed("PedestrianSection")))
                if (s.name == section) return ((Array)s.GetType().GetField("pedestrianLights").GetValue(s)).Length;
            return 0;
        }

        static Dictionary<long, long> Controllers(params (long id, float x, float y)[] nodes)
        {
            var pos = nodes.ToDictionary(n => n.id, n => new System.Numerics.Vector2(n.x, n.y));
            var m = TypeNamed("OsmMapGenerator").GetMethod("SignalControllers", BindingFlags.NonPublic | BindingFlags.Static);
            return (Dictionary<long, long>)m.Invoke(null, new object[] { nodes.Select(n => n.id).OrderBy(i => i).ToList(), pos });
        }

        [Test]
        public void SignalsNearEachOtherShareAController()
        {
            // a crossroads: four heads 12-20 m apart, and a signalised crossing 60 m along one arm
            var c = Controllers((1, 0, 0), (2, 12, 0), (3, 0, 12), (4, 12, 12), (5, 66, 6));
            Assert.That(new long[] { 1, 2, 3, 4, 5 }.Select(i => c[i]).Distinct().Count(), Is.EqualTo(1));
            // two crossroads 200 m apart work apart
            c = Controllers((1, 0, 0), (2, 12, 0), (3, 200, 0), (4, 212, 0));
            Assert.That(c[1], Is.EqualTo(c[2])); Assert.That(c[3], Is.EqualTo(c[4])); Assert.That(c[1], Is.Not.EqualTo(c[3]));
        }

        [Test]
        public void AChainOfCrossingsIsNotOneController()
        {
            // signalised crossings every 30 m along a high street, 330 m: each joins its neighbours, but no controller is
            // wider than 100 m (they were once all one, 224 m wide in Sydney, with long reds for lights far apart)
            var nodes = Enumerable.Range(0, 12).Select(i => ((long)(i + 1), i * 30f, 0f)).ToArray();
            var c = Controllers(nodes);
            foreach (var g in nodes.GroupBy(n => c[n.Item1]))
                Assert.That(g.Max(n => n.Item2) - g.Min(n => n.Item2), Is.LessThanOrEqualTo(100f), $"controller {g.Key}");
            Assert.That(nodes.Select(n => c[n.Item1]).Distinct().Count(), Is.InRange(3, 6));
        }

        static float CycleScale(float cycle, params (float green, bool kept, float change)[] stages)
        {
            var m = TypeNamed("OsmMapGenerator").GetMethod("CycleScale", BindingFlags.NonPublic | BindingFlags.Static);
            return (float)m.Invoke(null, new object[] { cycle, stages.ToList() });
        }

        [TestCase("Brazil", 7)]        // stripes: one every metre of the residential street's width
        [TestCase("New Zealand", 12)]   // two solid lines, in pieces of a metre
        public void ASignalThatIsACrossingTooIsCrossed(string country, int least)
        {
            // the crossing on the east arm mapped as a signal (highway=traffic_signals with crossing=traffic_signals, as on
            // Avenida Paulista): it had its lights, but no stripes and no place to cross
            var gen = Build(CrossroadsXml("").Replace("<tag k=\"highway\" v=\"crossing\"/>", "<tag k=\"highway\" v=\"traffic_signals\"/>"), country);
            var crossings = _root.GetComponentsInChildren(TypeNamed("PedestrianCrossing"));
            Assert.AreEqual(2, crossings.Length, "from both kerbs");
            foreach (var c in crossings) Assert.IsNotNull(c.GetType().GetField("Signal").GetValue(c), c.name + " waits for its light");
            var stripes = _root.GetComponentsInChildren<MeshFilter>().Single(m => m.name.StartsWith("Zebra crossings")).sharedMesh;
            int quads = stripes.triangles.Length / 6;
            Assert.That(quads, Is.InRange(least - 3, least + 4), "its markings");
            float along = stripes.bounds.size.x, across = stripes.bounds.size.z;
            Assert.That(along, Is.InRange(3.9f, 4.4f)); Assert.Greater(across, 4f);
        }

        [Test]
        public void ASideStreetGetsLessOfAFixedCycle()
        {
            var side = TypeNamed("OsmMapGenerator").GetMethod("SideGreenFor", BindingFlags.Static | BindingFlags.Public);
            float Of(int main, int cross) => (float)side.Invoke(null, new object[] { main, cross });
            Assert.That(Of(2, 2), Is.EqualTo(16f).Within(0.01f), "roads alike");
            Assert.That(Of(4, 1), Is.EqualTo(11.5f).Within(0.01f), "a residential street over a primary road");
            Assert.That(Of(1, 4), Is.EqualTo(16f).Within(0.01f), "never more than the main road's share");
        }

        [Test]
        public void AFixedCycleLastsItsLength()
        {
            // two directions with pedestrians: each change 5 s of blinking green, 3 s amber, 2 s all-red
            float s = CycleScale(90f, (24f, false, 10f), (16f, false, 10f));
            Assert.That(24f * s + 16f * s + 20f, Is.EqualTo(90f).Within(0.01f));
            // turn arrows keep their 7 s
            s = CycleScale(100f, (18f, false, 10f), (7f, true, 5f), (13f, false, 10f), (7f, true, 5f));
            Assert.That(18f * s + 7f + 13f * s + 7f + 30f, Is.EqualTo(100f).Within(0.01f));
            // a cycle too short for the stages: greens as they stand
            Assert.That(CycleScale(30f, (24f, false, 10f), (16f, false, 10f)), Is.EqualTo(1f));
        }
    }
}
