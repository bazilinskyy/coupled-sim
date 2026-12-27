using System;
using System.IO;
using System.IO.Compression;
using CoupledSim.Maps;
using UnityEngine;

/// <summary>
/// Buildings that OpenStreetMap lacks, in cities where few are mapped: StreamingAssets/Maps/{map}.footprints.osm.gz, made by
/// Tools/open_footprints.py from Overture Maps' buildings (footprints that Google and Microsoft read from satellite and aerial
/// pictures). The file has OpenStreetMap's own format, so its buildings join the map's data as closed ways and are built like
/// mapped ones; they are told apart by their ids below zero and their source tag. <c>-noOpenFootprints</c> leaves them out, as
/// does <c>-noRealData</c>.
/// </summary>
public static class OpenFootprints
{
    public const string Credit = "Overture Maps Foundation, with footprints by Google (CC BY 4.0) and Microsoft (ODbL)";
    static readonly bool _off = Array.IndexOf(CommandLine.Args, "-noOpenFootprints") >= 0 || MapExtras.Disabled;

    public static string PathFor(string map) => Path.Combine(Application.streamingAssetsPath, "Maps", map + ".footprints.osm.gz");

    /// <summary>Adds the map's footprints to its data; returns how many (0: the map has none, or they are left out).</summary>
    public static int AddTo(OsmData data, string map)
    {
        if (_off || string.IsNullOrEmpty(map) || !File.Exists(PathFor(map))) return 0;
        try
        {
            using var gz = new GZipStream(File.OpenRead(PathFor(map)), CompressionMode.Decompress);
            using var reader = new StreamReader(gz, System.Text.Encoding.UTF8);
            int n = Join(data, OsmData.Parse(reader.ReadToEnd()));
            Debug.Log($"OsmMap: {n} buildings that OpenStreetMap lacks added: {Credit}");
            return n;
        }
        catch (Exception e) { Debug.LogWarning("OpenFootprints: " + e.Message); return 0; }
    }

    /// <summary>The buildings of one set of data into another, whose square and streets stay as they are.</summary>
    public static int Join(OsmData data, OsmData more)
    {
        int n = 0;
        foreach (var w in more.Ways)
        {
            if (!w.IsClosed || w.Tag("building") == null) continue;
            foreach (var id in w.NodeIds) if (more.Nodes.TryGetValue(id, out var node)) data.Nodes[id] = node;
            data.Ways.Add(w);
            n++;
        }
        return n;
    }
}
