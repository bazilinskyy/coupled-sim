using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>
    /// What makes an unattended drive repeat (issue 770): the traffic draws from its own seeded random numbers, an
    /// unattended drive has a fixed step per frame, and -debugRepeat's checksum tells two states apart. The classes are in
    /// the game's own assembly (Assembly-CSharp): called by reflection.
    /// </summary>
    public class RepeatableDriveTests
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        static Type Game(string name) => Type.GetType(name + ", Assembly-CSharp", true);

        [Test]
        public void ARidersDrawsAreItsOwnWhateverUnitysRandomNumbersAre()
        {
            var type = Game("MapRouteRecycler");
            float[] Draws(string name, int unity)
            {
                UnityEngine.Random.InitState(unity);
                var go = new GameObject(name);
                try
                {
                    var c = go.AddComponent(type);
                    return Enumerable.Range(0, 5).Select(_ => (float)type.GetMethod("Draw", Any).Invoke(c, new object[] { 0f, 300f })).ToArray();
                }
                finally { UnityEngine.Object.DestroyImmediate(go); }
            }
            CollectionAssert.AreEqual(Draws("Map cyclist 34 3", 1), Draws("Map cyclist 34 3", 2), "the same in every run");
            CollectionAssert.AreNotEqual(Draws("Map cyclist 34 3", 1), Draws("Map cyclist 34 4", 1), "not the same for every rider");
        }

        /// <summary>UnityEngine.Random is seeded by the clock and shared with the sounds: nothing that moves an agent may draw
        /// from it.</summary>
        [Test]
        public void NothingThatMovesAnAgentDrawsFromUnitysRandomNumbers()
        {
            var shared = new Regex(@"(^|[^.\w])(UnityEngine\.)?Random\.(value|Range|insideUnit|onUnitSphere|rotation)|new (System\.)?Random\(\)");
            foreach (var folder in new[] { "Traffic", "TwoWheelers", "AIPedestrians", "TrafficLights", "Animals" })
                foreach (var file in Directory.GetFiles(Path.Combine(Application.dataPath, "Scripts", folder), "*.cs", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(file) == "EmergencyBeacons.cs") continue;   // (when a beacon flashes and its siren's start)
                    var lines = File.ReadAllLines(file);
                    for (int i = 0; i < lines.Length; i++)
                        Assert.IsFalse(!lines[i].TrimStart().StartsWith("//") && shared.IsMatch(lines[i]), $"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                }
        }

        [Test]
        public void AnUnattendedDriveHasAFixedStepAndAParticipantsSessionHasNot()
        {
            int For(string args) => (int)Game("UnattendedStep").GetMethod("For", Any).Invoke(null, new object[] { args.Split(' ') });
            const string drive = "Unity -executeMethod SmokeTest.Run -autopilot 40";
            Assert.Greater(For(drive), 0);
            Assert.AreEqual(0, For("CoupledSim.exe -autopilot 40"), "a participant's session");
            Assert.AreEqual(0, For("Unity -executeMethod SmokeTest.Run"), "a smoke test that drives nowhere");
            Assert.AreEqual(0, For(drive + " -connect 127.0.0.1"), "one of two agents");
            Assert.AreEqual(0, For(drive + " -clients 1"), "the other");
            Assert.AreEqual(0, For(drive + " -realTime"));
        }

        [Test]
        public void TheChecksumTellsAMillimetreAndNotTheOrder()
        {
            var type = Game("RepeatLog").GetNestedType("Checksum", Any);
            string Sum(params (string name, float x)[] agents)
            {
                object c = Activator.CreateInstance(type);
                foreach (var (name, x) in agents) type.GetMethod("Add", Any).Invoke(c, new object[] { name, new Vector3(x, 0f, 5f), 3f, 0 });
                return c.ToString();
            }
            Assert.AreEqual(Sum(("a", 1f), ("b", 2f)), Sum(("b", 2f), ("a", 1f)));
            Assert.AreNotEqual(Sum(("a", 1f), ("b", 2f)), Sum(("a", 1.002f), ("b", 2f)));
            Assert.AreNotEqual(Sum(("a", 1f), ("b", 2f)), Sum(("a", 2f), ("b", 1f)));
        }
    }
}
