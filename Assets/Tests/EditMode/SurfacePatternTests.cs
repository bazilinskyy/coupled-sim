using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// OsmMapGenerator is in Assembly-CSharp, which test assemblies cannot reference: used by reflection
public class SurfacePatternTests
{
    static readonly Type Generator = Type.GetType("OsmMapGenerator, Assembly-CSharp", true);
    static readonly Type Pattern = Generator.GetNestedType("PavingPattern");

    static object Call(string method, params object[] args) =>
        Generator.GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, args);

    static float[] Field(string name)
    {
        switch (name)
        {
            case "road": return (float[])Call("RoadWear", 128, 256);
            case "paint": return (float[])Call("PaintLeft", 128);
            default: return (float[])Call("PavingWear", Enum.Parse(Pattern, name), 512);
        }
    }

    /// <summary>What the shader multiplies the surface's colour by: two times the texture's value in linear light.</summary>
    static float MeanFactor(Texture2D t)
    {
        var rt = RenderTexture.GetTemporary(t.width, t.height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var old = RenderTexture.active;
        Graphics.Blit(t, rt);
        RenderTexture.active = rt;
        var read = new Texture2D(t.width, t.height, TextureFormat.RGBAFloat, false, true);
        read.ReadPixels(new Rect(0, 0, t.width, t.height), 0, 0);
        RenderTexture.active = old;
        RenderTexture.ReleaseTemporary(rt);
        float mean = 2f * read.GetPixels().Average(c => c.r);
        UnityEngine.Object.DestroyImmediate(read);
        return mean;
    }

    [TestCase("road")]
    [TestCase("Slabs")]
    [TestCase("Flags")]
    [TestCase("Tiles")]
    [TestCase("paint")]
    public void PatternsAreTheSameEveryTime(string name) => CollectionAssert.AreEqual(Field(name), Field(name));

    [TestCase("road", 128)]
    [TestCase("Slabs", 512)]
    [TestCase("Flags", 512)]
    [TestCase("Tiles", 512)]
    public void PatternsVaryButStayMild(string name, int width)
    {
        var f = Field(name);
        Assert.AreEqual(0, f.Length % width);
        float mean = f.Average(), sd = Mathf.Sqrt(f.Average(v => (v - mean) * (v - mean)));
        Assert.AreEqual(1f, mean, 0.12f);
        Assert.Greater(sd, 0.03f, "flat");
        Assert.Less(sd, 0.2f, "noise rather than a surface");
    }

    [Test]
    public void WheelTracksLieInEveryLane()
    {
        const int w = 128, h = 256;
        var f = (float[])Call("RoadWear", w, h);
        float Column(int x) { float s = 0f; for (int y = 0; y < h; y++) s += f[y * w + x]; return s / h; }
        for (int lane = 0; lane < 4; lane++)
        {
            float middle = Column(lane * 32 + 16), track = (Column(lane * 32 + 8) + Column(lane * 32 + 24)) / 2f;
            Assert.Less(middle, track - 0.05f, $"lane {lane}: no oil between the wheel tracks");
        }
    }

    [TestCase("United States", "Flags")]
    [TestCase("Vietnam", "Tiles")]
    [TestCase("Netherlands", "Slabs")]
    [TestCase(null, "Slabs")]
    public void PavementsByCountry(string country, string pattern) => Assert.AreEqual(pattern, Call("PavingOf", country).ToString());
}
