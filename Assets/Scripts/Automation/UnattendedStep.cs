using System;
using UnityEngine;

/// <summary>
/// An unattended drive (the smoke test with -autopilot) goes on by the same step of game time every frame, a tenth of a
/// second, from its first frame on, however fast the machine renders. Without it the frames before a video starts took as
/// long as the machine needed for them, and as vehicles, riders and walkers move on along their routes once per frame, a
/// busy machine gave another drive than an idle one. A video has its own step while it is made (VideoExport). Not for a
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
