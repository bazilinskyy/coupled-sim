using System;
using UnityEngine;

/// <summary>
/// An unattended drive (the smoke test with -autopilot) goes on by the same step of game time every frame, a tenth of a
/// second, from its first frame on, however fast the machine renders. Vehicles, riders and walkers move on along their
/// routes once per frame, so frames that take as long as the machine needs for them can give another drive on a busy
/// machine than on an idle one: only where every frame before the video takes longer than Unity's cap (0.333 s) are the
/// clocks of two runs the same without this. A video has its own step while it is made (VideoExport). Not for a
/// session with more than one participant, whose machines must keep the same time, nor with -realTime (to measure the
/// frame rate as a participant would have it).
/// </summary>
public static class UnattendedStep
{
    /// <summary>The frames per second of game time of this run (0: real time).</summary>
    public static int Fps { get; private set; }

    /// <summary>The step for a command line, in frames per second of game time (0: real time).</summary>
    public static int For(string[] args)
    {
        bool Has(string name) => Array.IndexOf(args, name) >= 0;
        return Has("SmokeTest.Run") && Has("-autopilot") && !Has("-connect") && !Has("-clients") && !Has("-realTime") ? 10 : 0;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Begin()
    {
        Fps = For(Environment.GetCommandLineArgs());
        if (Fps > 0) Time.captureFramerate = Fps;
    }
}
