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
        static readonly string[] Folders = { "Traffic", "TwoWheelers", "AIPedestrians", "Pedestrians", "TrafficLights", "Animals" };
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
            foreach (var folder in Folders)
                foreach (var file in Directory.GetFiles(Path.Combine(Application.dataPath, "Scripts", folder), "*.cs", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(file) == "EmergencyBeacons.cs") continue;   // (when a beacon flashes and its siren's start)
                    var lines = File.ReadAllLines(file);
                    for (int i = 0; i < lines.Length; i++)
                        Assert.IsFalse(!lines[i].TrimStart().StartsWith("//") && shared.IsMatch(lines[i]), $"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                }
        }

        /// <summary>The scene's objects come in the same order whatever order Unity gives them in.</summary>
        [Test]
        public void ObjectsAreLookedAtInTheSameOrder()
        {
            var avatar = Game("PlayerAvatar");
            var made = Enumerable.Range(0, 6).Select(i => new GameObject("walker " + (5 - i))).ToArray();
            try
            {
                Array Agents(int[] order)
                {
                    var all = Array.CreateInstance(avatar, order.Length);
                    for (int i = 0; i < order.Length; i++) all.SetValue(made[order[i]].GetComponent(avatar), i);
                    return all;
                }
                for (int i = 0; i < made.Length; i++)
                {
                    avatar.GetField("Order").SetValue(made[i].AddComponent(avatar), i < 3 ? i + 1 : 9);
                    made[i].transform.position = new Vector3(10f - i, 0f, 0f);
                }
                string Names(Array all) => string.Join(",", ((Array)Game("InOrder").GetMethod("Sort", Any).MakeGenericMethod(avatar).Invoke(null, new object[] { all })).Cast<Component>().Select(c => c.name));
                // (the first three in the order they were made, the others, made at once here, by where they stand)
                Assert.AreEqual("walker 5,walker 4,walker 3,walker 0,walker 1,walker 2", Names(Agents(new[] { 0, 1, 2, 3, 4, 5 })));
                Assert.AreEqual(Names(Agents(new[] { 0, 1, 2, 3, 4, 5 })), Names(Agents(new[] { 4, 2, 5, 0, 3, 1 })));
            }
            finally { foreach (var g in made) UnityEngine.Object.DestroyImmediate(g); }
        }

        [Test]
        public void WhatMovesAgentsLooksForObjectsInOrder()
        {
            foreach (var folder in Folders)
                foreach (var file in Directory.GetFiles(Path.Combine(Application.dataPath, "Scripts", folder), "*.cs", SearchOption.AllDirectories))
                    if (Path.GetFileName(file) != "InOrder.cs")
                        Assert.IsFalse(Regex.IsMatch(File.ReadAllText(file), @"FindObjectsByType|FindObjectsOfType"), Path.GetFileName(file) + ": use InOrder.All");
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
