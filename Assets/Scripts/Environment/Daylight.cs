using UnityEngine;

/// <summary>
/// How bright the day is drawn, as a fixed function of the sun's height and the weather (no auto exposure: in a headset
/// it pumps, and every participant of every run has to see the same picture). A camera or an eye opens up as the light
/// goes; a screen does not, and with the screen's tone mapping (ACES) a street under an overcast sky came out nearly
/// black. So the daytime sun and sky light are brighter than the night's lamps and headlights would suggest; the
/// post-processing is left as it is, so that eHMIs, displays and everything else that gives its own light look as
/// before. The daytime values fade out as the sun goes down: with the sun on the horizon and at night nothing differs.
/// </summary>
public static class Daylight
{
    /// <summary>The sun's height (degrees) from which the daytime values apply, and below which the night's.</summary>
    public const float LowSun = 0f, HighSun = 25f;

    /// <summary>The factors (in linear light) on the sun under a clear and under an overcast sky.</summary>
    public const float ClearSun = 1.7f, CloudSun = 0.5f;

    /// <summary>The sky's light (linear) by day: the blue sky's, with the light back from sunlit walls and roads, and the
    /// overcast sky's, which is all there is under cloud.</summary>
    static readonly Color ClearSkyLight = new Color(0.75f, 0.87f, 1.15f), CloudSkyLight = new Color(1.65f, 1.75f, 2f);

    /// <summary>0 with the sun on the horizon or below, 1 from <see cref="HighSun"/> degrees up, rising smoothly.</summary>
    public static float Factor(float elevation) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LowSun, HighSun, elevation));

    /// <summary>The sun's intensity as a factor on the clear-sky base: stronger by day, mostly hidden by clouds.</summary>
    public static float Sun(float elevation, float clouds)
    {
        float day = Factor(elevation);
        return Mathf.Lerp(Mathf.Lerp(1f, ClearSun, day), Mathf.Lerp(0.15f, CloudSun, day), clouds);
    }

    /// <summary>The colour and strength of the sky's light (as RenderSettings takes it): <paramref name="low"/> (the light
    /// of night and twilight) with the sun on the horizon or below, the daytime values with the sun up. <paramref name="wet"/>: rain or snowfall 0..1.</summary>
    public static Color SkyLight(Color low, float elevation, float clouds, float wet)
    {
        var day = Color.Lerp(ClearSkyLight, Color.Lerp(CloudSkyLight, CloudSkyLight * 0.6f, Mathf.Clamp01(wet)), clouds);
        var light = Color.Lerp(low.linear, day, Factor(elevation)).gamma;
        light.a = 1f;
        return light;
    }

    /// <summary>The grey of an overcast sky and of the haze under it: a bright grey under a dry sky by day, duller under
    /// rain and snow, and at dusk as <paramref name="low"/>.</summary>
    public static Color OvercastGrey(Color low, float elevation, float wet)
    {
        var bright = new Color(0.85f, 0.86f, 0.875f);
        return Color.Lerp(low, Color.Lerp(bright, Color.Lerp(low, bright, 0.5f), Mathf.Clamp01(wet)), Factor(elevation));
    }

    /// <summary>The factor on the exposure of the procedural clear sky, which the sun's and sky's light do not
    /// brighten: a clear sky is brighter than most of what it lights.</summary>
    public static float ClearSkyGain(float elevation, float clouds) => Mathf.Lerp(1f, 1.9f, Factor(elevation) * (1f - clouds));
}
