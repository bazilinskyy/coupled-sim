using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

// The asphalt between a road and the pavement mapped beside it (OsmMapGenerator.KerbToKerb, by reflection)
public class RoadMarginTests
{
    static readonly MethodInfo Even = Type.GetType("OsmMapGenerator, Assembly-CSharp", true).GetMethod("EvenMargins", BindingFlags.Static | BindingFlags.NonPublic);

    static float[] Run(float[] at, out bool[] measured)
    {
        measured = new bool[at.Length];
        return (float[])Even.Invoke(null, new object[] { at, measured });
    }

    static float[] Row(params (int n, float gap)[] parts) => parts.SelectMany(p => Enumerable.Repeat(p.gap, p.n)).ToArray();

    [Test]
    public void AsphaltRunsPastASideStreetWithoutAKerb()
    {
        var g = Run(Row((10, 3f), (6, -1f), (10, 4f)), out var measured);
        Assert.IsTrue(g.All(v => v >= 2.9f && v <= 4.1f), "a hole of 12 m is filled between the margins on both sides of it");
        Assert.IsFalse(measured.Skip(10).Take(6).Any(m => m), "no kerb across the side street");
    }

    [Test]
    public void NoAsphaltWhereThePavementIsGone()
    {
        var g = Run(Row((10, 3f), (30, -1f), (10, 3f)), out _);
        Assert.IsTrue(g.Skip(10).Take(30).All(v => v < 0f));
    }

    [Test]
    public void AStrayPieceIsLeftOut() => Assert.IsTrue(Run(Row((20, -1f), (2, 3f), (20, -1f)), out _).All(v => v < 0f));

    [Test]
    public void AnOddPointIsEvenedOut()
    {
        var at = Row((21, 3f)); at[10] = 6.5f;
        Assert.AreEqual(3f, Run(at, out _)[10], 1e-4f);
    }

    [Test]
    public void ARoadWithoutPavementsHasNone() => Assert.IsTrue(Run(Row((25, -1f)), out _).All(v => v < 0f));
}
