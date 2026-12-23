using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>A route that is not a loop runs straight to its last point (its curve turned towards its first point there,
    /// up to 35 m off the road in Wellington).</summary>
    public class RouteEndTests
    {
        GameObject _root;
        [TearDown] public void TearDown() { if (_root != null) UnityEngine.Object.DestroyImmediate(_root); }

        [TestCase(false), TestCase(true)]
        public void AnOpenRouteStaysOnItsLineAtBothEnds(bool centripetal)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => a.GetTypes()).First(t => t.Name == "WaypointCircuit");
            _root = new GameObject("Route"); _root.SetActive(false);
            var c = _root.AddComponent(type);
            // 200 points 2 m apart along x, a point closer to the last one at the end, as the lanes have
            var points = Enumerable.Range(0, 200).Select(i => new Vector3(i * 2f, 0f, 0f)).Append(new Vector3(398.7f, 0f, 0f)).ToArray();
            points[0] = new Vector3(0f, 0f, 0f);
            var items = points.Select((p, i) => { var g = new GameObject("w" + i).transform; g.SetParent(_root.transform, false); g.position = p; return g; }).ToArray();
            var list = type.GetField("waypointList").GetValue(c);
            list.GetType().GetField("items").SetValue(list, items);
            type.GetField("open").SetValue(c, true); type.GetField("centripetal").SetValue(c, centripetal);
            float length = (float)type.GetProperty("OpenLength").GetValue(c);
            Assert.AreEqual(398.7f, length, 0.01f);
            var at = type.GetMethod("GetRoutePosition"); float before = -1f;
            for (float d = 0f; d < length; d += 0.25f)
            {
                var p = (Vector3)at.Invoke(c, new object[] { d });
                Assert.AreEqual(d, p.x, 0.3f, $"at {d} m"); Assert.Greater(p.x, before, $"forwards at {d} m"); before = p.x;
            }
        }
    }
}
