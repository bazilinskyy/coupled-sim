using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    public class NumberPlateTests
    {
        static Type TypeNamed(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        [Test]
        public void EveryMapsCountryHasItsPlates()
        {
            var style = TypeNamed("NumberPlateStyle");
            foreach (var m in (Array)TypeNamed("MapCatalog").GetField("Maps").GetValue(null))
            {
                string Of(string f) => (string)m.GetType().GetField(f).GetValue(m);
                Assert.IsNotNull(style.GetMethod("For").Invoke(null, new object[] { Of("Country"), Of("City") }), Of("City"));
            }
            Assert.IsNull(style.GetMethod("For").Invoke(null, new object[] { "Atlantis", "Atlantis" }));
        }

        [Test]
        public void EveryPlateShowsItsRegistration()
        {
            var style = TypeNamed("NumberPlateStyle");
            foreach (string name in (IEnumerable)style.GetProperty("Names").GetValue(null))
            {
                var st = style.GetMethod("Of").Invoke(null, new object[] { name });
                T Get<T>(string f) => (T)style.GetField(f).GetValue(st);
                for (int seed = 0; seed < 20; seed++)
                {
                    var text = (string)style.GetMethod("Registration").Invoke(st, new object[] { new System.Random(seed) });
                    foreach (var c in text) Assert.IsTrue((bool)style.GetMethod("Draws").Invoke(null, new object[] { c }), $"{name}: {text}: no '{c}' in the font");
                    var args = new object[] { text, seed % 2 == 0, 0, 0 };
                    var px = (Color32[])style.GetMethod("Face").Invoke(st, args);
                    int w = (int)args[2], h = (int)args[3];
                    Assert.AreEqual(w * h, px.Length);
                    Assert.AreEqual(Get<float>("Width") / Get<float>("Height"), w / (float)h, 0.05f, name + ": its proportions");
                    var ink = Get<Color32>("Ink");
                    bool Ink(int x, int y) { var q = px[y * w + x]; return q.r == ink.r && q.g == ink.g && q.b == ink.b; }
                    int inside = 0;
                    for (int y = 3; y < h - 3; y++)
                    {
                        // (the characters end before the plate does)
                        Assert.IsFalse(Ink(2, y) || Ink(w - 3, y), $"{name}: {text} runs off the plate");
                        for (int x = 3; x < w - 3; x++) if (Ink(x, y)) inside++;
                    }
                    Assert.Greater(inside, 0.08f * w * h, $"{name}: {text} fills too little of the plate");
                }
            }
        }
    }
}
