using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using UnityEngine.UI;
using V2 = System.Numerics.Vector2;

/// <summary>
/// Sign gantries over motorways before their exits, from OpenStreetMap's destination tags. Where a motorway_link leaves a
/// one-way motorway (an exit), a steel gantry spans the motorway 150 m before it (less where the motorway's way is
/// shorter, 60 m at least) with a panel over the exit lane: the exit's number (the motorway_junction node's ref), the
/// roads it leads to (destination:ref) and up to three places (destination); and, where the motorway after the exit has
/// a destination, a panel over the through lanes with it. Blue panels, or green where the country's motorway signs are
/// green (the Americas, Japan, Italy, Switzerland, Australia, New Zealand). The text is a world-space canvas (the eHMI's
/// way), white on the panel; the panel's box hides it from behind.
/// </summary>
public partial class OsmMapGenerator
{
    public int GantryCount;

    /// <summary>Whether the country's motorway direction signs are green (else blue).</summary>
    public static bool GreenMotorwaySigns(string country)
    {
        switch (country)
        {
            case "United States": case "Canada": case "Mexico": case "Japan": case "Italy": case "Switzerland":
            case "Australia": case "New Zealand": case "Chile": case "Brazil": case "Argentina": case "Peru": case "Colombia":
                return true;
            default: return false;
        }
    }

    /// <summary>The lines of a direction panel: the exit number, the road numbers, up to three places (OSM's ;-lists).</summary>
    public static List<string> PanelLines(string exitRef, string roadRefs, string places)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(roadRefs)) lines.Add(string.Join("  ", roadRefs.Split(';').Select(r => r.Trim()).Where(r => r.Length > 0).Distinct().Take(3)));
        if (!string.IsNullOrWhiteSpace(places)) lines.AddRange(places.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).Distinct().Take(3));
        if (lines.Count > 0 && !string.IsNullOrWhiteSpace(exitRef)) lines.Insert(0, "exit " + exitRef.Trim());
        return lines;
    }

    void Gantries(Transform parent, MeshBuilder steel, Material steelMat)
    {
        bool lht = _map.LeftHandTraffic;
        // the motorways' nodes: which one-way motorway passes each, and where along it (in its direction of travel)
        var onMotorway = new Dictionary<long, (OsmWay w, int i)>();
        var endingAt = new Dictionary<long, List<long>>();   // the motorway ways (their nodes as the traffic goes) by their last node
        foreach (var w in _data.Ways)
        {
            if (w.Tag("highway") != "motorway" || OneWayDir(w) == 0) continue;
            var ids = OneWayDir(w) < 0 ? Enumerable.Reverse(w.NodeIds).ToList() : w.NodeIds;
            for (int i = 0; i < ids.Count; i++) onMotorway[ids[i]] = (w, i);
            endingAt[ids[ids.Count - 1]] = ids;
        }
        if (onMotorway.Count == 0) return;
        var panelMat = Mat("Direction sign", GreenMotorwaySigns(_map.Country) ? new Color(0.0f, 0.38f, 0.2f) : new Color(0.02f, 0.25f, 0.6f), 0.35f);
        var panels = new MeshBuilder();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var done = new HashSet<long>();
        foreach (var link in _data.Ways)
        {
            if (link.Tag("highway") != "motorway_link" || OneWayDir(link) == 0) continue;
            var lids = OneWayDir(link) < 0 ? Enumerable.Reverse(link.NodeIds).ToList() : link.NodeIds;
            if (lids.Count < 2 || !onMotorway.TryGetValue(lids[0], out var at) || !done.Add(lids[0])) continue;
            if (!_pos.ContainsKey(lids[0]) || !_pos.ContainsKey(lids[1])) continue;
            _data.Nodes.TryGetValue(lids[0], out var junction);
            string exitRef = junction != null && junction.Tags.TryGetValue("ref", out var jr) ? jr : link.Tag("junction:ref");
            var exitLines = PanelLines(exitRef, link.Tag("destination:ref"), link.Tag("destination") ?? link.Tag("exit_to"));
            if (exitLines.Count == 0) continue;

            // 150 m back along the motorway (as far as its way goes, 60 m at least)
            var mids = OneWayDir(at.w) < 0 ? Enumerable.Reverse(at.w.NodeIds).ToList() : at.w.NodeIds;
            // (on through the ways before it where the exit is at a way's start: OSM splits motorways at junctions)
            var back = new List<V2>();
            var cur = mids; int from = at.i;
            for (int hop = 0; hop < 8 && cur != null; hop++)
            {
                for (int i = from; i >= 0; i--) if (_pos.TryGetValue(cur[i], out var q) && (back.Count == 0 || V2.DistanceSquared(back[back.Count - 1], q) > 1e-4f)) back.Add(q);
                if (!endingAt.TryGetValue(cur[0], out var before) || before == cur) break;
                cur = before; from = before.Count - 2;
            }
            if (back.Count < 2) continue;
            float want = 150f, run = 0f; V2 g = back[0], dir = V2.Zero;
            for (int i = 1; i < back.Count; i++)
            {
                float seg = V2.Distance(back[i - 1], back[i]);
                dir = V2.Normalize(back[i - 1] - back[i]);   // the way the traffic goes
                if (run + seg >= want) { g = V2.Lerp(back[i - 1], back[i], (want - run) / seg); run = want; break; }
                run += seg; g = back[i];
            }
            if (run < 60f || !Inside(g)) continue;
            float width = RoadWidth(at.w);
            var right = new V2(dir.Y, -dir.X);   // to the right of the traffic
            var exitSide = lht ? -right : right;
            int lanes = int.TryParse(at.w.Tag("lanes"), out var nl) && nl > 0 ? nl : Math.Max(2, (int)Math.Round(width / 3.5f));
            float laneW = width / lanes, yaw = Yaw(dir);

            // the gantry: a post 1.5 m outside each edge and a lattice beam 6.5 m up
            float span = width + 3f;
            var postL = g - right * (span / 2f); var postR = g + right * (span / 2f);
            float top = 6.5f;
            foreach (var p in new[] { postL, postR })
            {
                float gy = GroundAt(p, 0f);
                steel.BoxMetres(new Vector3(p.X, gy - 0.2f, p.Y), new Vector3(0.45f, top - gy + 0.9f, 0.45f), yaw);
            }
            steel.BoxMetres(new Vector3(g.X, top, g.Y), new Vector3(span, 0.7f, 0.6f), yaw);

            // the panels hang in front of the beam (towards the traffic), their tops at the beam's top
            void Panel(V2 c, float w, List<string> lines)
            {
                float h = 0.5f + 0.42f * lines.Count, y = top + 0.7f - h;
                var front = c - dir * 0.45f;
                panels.BoxMetres(new Vector3(front.X, y, front.Y), new Vector3(w, h, 0.12f), yaw);
                var go = new GameObject("Direction sign " + lines.Last());
                go.transform.SetParent(parent, false);
                var face = front - dir * 0.07f;
                go.transform.SetPositionAndRotation(new Vector3(face.X, y + h / 2f, face.Y), Quaternion.LookRotation(new Vector3(dir.X, 0f, dir.Y)));
                go.transform.localScale = Vector3.one * 0.01f;   // 100 canvas units a metre
                var canvas = go.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                ((RectTransform)go.transform).sizeDelta = new Vector2(w * 100f - 30f, h * 100f - 20f);
                var tgo = new GameObject("Text", typeof(RectTransform));
                tgo.transform.SetParent(go.transform, false);
                var rt = (RectTransform)tgo.transform; rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = rt.offsetMax = Vector2.zero;
                var txt = tgo.AddComponent<Text>();
                txt.font = font; txt.fontStyle = FontStyle.Bold; txt.color = new Color(0.97f, 0.97f, 0.97f);
                txt.alignment = TextAnchor.MiddleLeft; txt.lineSpacing = 0.95f;
                txt.horizontalOverflow = HorizontalWrapMode.Wrap; txt.verticalOverflow = VerticalWrapMode.Truncate;
                txt.resizeTextForBestFit = true; txt.resizeTextMinSize = 10; txt.resizeTextMaxSize = 34; txt.fontSize = 34;
                txt.text = string.Join("\n", lines);
            }
            // over the exit lane (the outermost one), and over the through lanes where the motorway after the exit has a destination
            var exitC = g + exitSide * (width / 2f - laneW / 2f);
            Panel(exitC, Math.Max(3.2f, laneW), exitLines);
            // (the way the exit is on goes on past it, or the next motorway way starts at the exit)
            var after = at.i < mids.Count - 1 ? at.w : _data.Ways.FirstOrDefault(w => w != at.w && w.Tag("highway") == "motorway" && OneWayDir(w) != 0 &&
                (OneWayDir(w) < 0 ? w.NodeIds[w.NodeIds.Count - 1] : w.NodeIds[0]) == mids[mids.Count - 1]);
            var through = after == null ? new List<string>() : PanelLines(null, after.Tag("destination:ref"), after.Tag("destination"));
            if (through.Count > 0 && lanes >= 2)
            {
                // the through lanes' middle: half a lane from the motorway's centre, away from the exit
                var thruC = g - exitSide * (laneW / 2f);
                Panel(thruC, Math.Max(3.2f, Math.Min(2f, lanes - 1) * laneW * 0.9f), through);
            }
            _gantrySpots.Add(g);
            GantryCount++;
        }
        if (GantryCount == 0) return;
        Emit(parent, "Direction signs", panels, panelMat, true);
        Debug.Log($"OsmMap: {GantryCount} sign gantries before motorway exits");
    }
}
