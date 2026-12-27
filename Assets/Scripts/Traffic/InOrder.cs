using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The scene's objects of one kind, always in the same order: agents in the order they were made, everything else by where
/// it stands. FindObjectsByType gives them in an order that differs from run to run, and what moves the agents takes the
/// first one that fits (the vehicle to give way to, the person to run away from): two runs of one drive in Auckland parted
/// at t=9.6 s, where a cat ran from another person. Everything that moves agents looks for objects through this
/// (RepeatableDriveTests).
/// </summary>
public static class InOrder
{
    struct Entry { public Component Object; public int Made; public Vector3 At; }

    static readonly Comparison<Entry> Order = (a, b) =>
    {
        int c = a.Made.CompareTo(b.Made);
        if (c == 0) c = a.At.x.CompareTo(b.At.x);
        if (c == 0) c = a.At.z.CompareTo(b.At.z);
        if (c == 0) c = a.At.y.CompareTo(b.At.y);
        return c != 0 || a.Object == b.Object ? c : string.CompareOrdinal(a.Object.name, b.Object.name);
    };

    static readonly List<Entry> _entries = new List<Entry>();

    public static T[] All<T>() where T : Component => Sort(UnityEngine.Object.FindObjectsByType<T>());

    /// <summary>These objects put in that order (in the same array).</summary>
    public static T[] Sort<T>(T[] all) where T : Component
    {
        if (all.Length < 2) return all;
        _entries.Clear();
        foreach (var o in all) _entries.Add(new Entry { Object = o, Made = o is PlayerAvatar a ? a.Order : 0, At = o.transform.position });
        _entries.Sort(Order);
        for (int i = 0; i < all.Length; i++) all[i] = (T)_entries[i].Object;
        _entries.Clear();
        return all;
    }
}
