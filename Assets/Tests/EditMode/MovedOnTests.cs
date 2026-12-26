using System;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>A vehicle held by something fixed is moved on along its route only to a place where its whole length is free
    /// (MapRouteRecycler.Taken).</summary>
    public class MovedOnTests
    {
        GameObject _cyclist;
        [TearDown] public void TearDown() { if (_cyclist != null) UnityEngine.Object.DestroyImmediate(_cyclist); Physics.SyncTransforms(); }

        [Test]
        public void ABusIsNotPutOnACyclistWithinItsLength()
        {
            // (far from anything else in the open scene)
            var at = new Vector3(6000f, 0f, 6000f);
            _cyclist = new GameObject("Cyclist"); _cyclist.transform.position = at + Vector3.forward * 7f;
            _cyclist.AddComponent<BoxCollider>().size = new Vector3(0.6f, 1.8f, 1.8f);
            var body = _cyclist.AddComponent<Rigidbody>(); body.isKinematic = true;
            Physics.SyncTransforms();
            var m = Type.GetType("MapRouteRecycler, Assembly-CSharp", true).GetMethod("Taken");
            Assert.IsNotNull(m, "MapRouteRecycler.Taken");
            bool Taken(float length, Rigidbody self) => (bool)m.Invoke(null, new object[] { at, length, self });
            Assert.IsTrue(Taken(18f, null), "a bus 18 m long");
            Assert.IsFalse(Taken(4.5f, null), "a car, its end 4 m short of the cyclist");
            Assert.IsFalse(Taken(18f, body), "itself");
        }
    }
}
