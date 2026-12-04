using System;
using System.Collections.Generic;
using System.Linq;
using CoupledSim.Maps;
using UnityEngine;
using V2 = System.Numerics.Vector2;

/// <summary>
/// The small furniture along motorways that OpenStreetMap does not map: posts on the verge (Dutch and Belgian hectometre
/// posts every 100 m, a green plate on a short post; elsewhere white delineator posts every 50 m), and on Dutch motorways
/// of two lanes or more a light portal with a matrix sign over each lane every 700 m or so (blank, as they are most of the
/// time). Along one-way motorway carriageways on the ground (not on bridges), on the verge beyond the hard shoulder;
/// nothing where the spot lies in another carriageway (a slip road leaving), and no portal near an exit's sign gantry.
/// The spacing runs on from a phase taken from where each way starts, so the posts of a motorway split into many short
/// ways are as frequent as on one long way.
/// </summary>
public partial class OsmMapGenerator
{
    public int MarkerPostCount, MatrixPortalCount;
    readonly List<V2> _gantrySpots = new List<V2>();
    V2? _postExample, _portalExample;   // the ones nearest the map's middle, for the log

    /// <summary>A post's spot moved out (along <paramref name="outward"/>, 6 m at most) until it is off the drawn road and
    /// 0.5 m beyond it: the topography's paved shoulders are wider than OpenStreetMap's width, and the posts stood on them.</summary>
    V2 OffPaving(V2 p, V2 outward)
    {
        for (int k = 0; k < 12 && OnDrawnRoad(p); k++) p += outward * 0.5f;
        return OnDrawnRoad(p) ? p : p + outward * 0.5f;
    }

    void MotorwayFurniture(Transform parent, MeshBuilder steel)
    {
        bool lht = _map.LeftHandTraffic;
        bool hectometre = _map.Country == "Netherlands" || _map.Country == "Belgium";
        bool portals = _map.Country == "Netherlands";
        float spacing = hectometre ? 100f : 50f, portalSpacing = 700f;
        MeshBuilder posts = new MeshBuilder(), plates = new MeshBuilder(), signs = new MeshBuilder(), bands = new MeshBuilder();
        foreach (var r in Roads)
        {
            if (r.Type != "motorway" || !r.OneWay || r.Bridge) continue;
            var line = r.Middle().Select(p => new V2(p.x, p.z)).ToList();
            if (line.Count < 2) continue;
            // (a phase from where the way starts: the same on every agent)
            float Phase(float every) => (float)(((long)Math.Round(line[0].X * 7.0) * 92821L + (long)Math.Round(line[0].Y * 7.0) * 68917L) & 0xFFFF) / 65536f * every;
            float nextPost = Phase(spacing), nextPortal = Phase(portalSpacing), run = 0f;
            float half = r.Width / 2f;
            int lanes = r.Lanes > 0 ? r.Lanes : Math.Max(2, (int)Math.Round(r.Width / 3.5f));
            for (int i = 0; i + 1 < line.Count; i++)
            {
                float seg = V2.Distance(line[i], line[i + 1]);
                if (seg < 1e-3f) continue;
                var dir = (line[i + 1] - line[i]) / seg;
                var right = new V2(dir.Y, -dir.X);
                var verge = lht ? -right : right;
                float yaw = Yaw(dir);
                while (nextPost <= run + seg)
                {
                    var c = V2.Lerp(line[i], line[i + 1], (nextPost - run) / seg);
                    nextPost += spacing;
                    var p = c + verge * (half + 1.8f);
                    if (!Inside(p) || InCarriageway(p, 0.6f, 0f, out _)) continue;
                    p = OffPaving(p, verge);
                    if (hectometre)
                    {
                        // a green plate (0.45 x 0.32 m) facing the traffic on a 0.9 m post
                        posts.Box(new Vector3(p.X, -0.1f, p.Y), new Vector3(0.07f, 1.05f, 0.07f), yaw);
                        plates.Box(new Vector3(p.X - dir.X * 0.05f, 0.9f, p.Y - dir.Y * 0.05f), new Vector3(0.45f, 0.32f, 0.03f), yaw);
                    }
                    else
                    {
                        // a white post 1 m high with a black band near its top
                        posts.Box(new Vector3(p.X, -0.1f, p.Y), new Vector3(0.12f, 0.88f, 0.1f), yaw);
                        bands.Box(new Vector3(p.X, 0.78f, p.Y), new Vector3(0.125f, 0.22f, 0.105f), yaw);
                    }
                    if (_postExample == null || p.LengthSquared() < _postExample.Value.LengthSquared()) _postExample = p;
                    MarkerPostCount++;
                }
                while (portals && lanes >= 2 && nextPortal <= run + seg)
                {
                    var c = V2.Lerp(line[i], line[i + 1], (nextPortal - run) / seg);
                    nextPortal += portalSpacing;
                    float span = r.Width + 3f;
                    var postL = c - right * (span / 2f); var postR = c + right * (span / 2f);
                    if (!Inside(c) || _gantrySpots.Any(g => V2.DistanceSquared(g, c) < 120f * 120f)) continue;
                    if (InCarriageway(postL, 0.5f, 0f, out _) || InCarriageway(postR, 0.5f, 0f, out _)) continue;
                    postL = OffPaving(postL, -right); postR = OffPaving(postR, right);
                    span = V2.Distance(postL, postR); var beam = (postL + postR) / 2f;
                    // two posts 1.5 m outside the edges (beyond the drawn paving) and a beam 6.5 m up, the matrix signs under it over the lanes
                    const float top = 6.5f;
                    foreach (var p in new[] { postL, postR }) steel.BoxMetres(new Vector3(p.X, -0.2f, p.Y), new Vector3(0.35f, top + 0.8f, 0.35f), yaw);
                    steel.BoxMetres(new Vector3(beam.X, top, beam.Y), new Vector3(span + 0.35f, 0.5f, 0.4f), yaw);
                    float laneW = r.Width / lanes;
                    for (int k = 0; k < lanes; k++)
                    {
                        var s = c + right * (-half + laneW * (k + 0.5f)) - dir * 0.3f;
                        signs.Box(new Vector3(s.X, top - 1.25f, s.Y), new Vector3(1.2f, 1.25f, 0.35f), yaw);
                    }
                    _gantrySpots.Add(c);
                    if (_portalExample == null || c.LengthSquared() < _portalExample.Value.LengthSquared()) _portalExample = c;
                    MatrixPortalCount++;
                }
                run += seg;
            }
        }
        if (MarkerPostCount > 0)
        {
            Emit(parent, hectometre ? "Hectometre posts" : "Delineator posts", posts, hectometre ? Mat("Hectometre post", new Color(0.55f, 0.57f, 0.58f), 0.4f)
                : Mat("Delineator post", new Color(0.92f, 0.92f, 0.9f), 0.35f), false);
            Emit(parent, "Hectometre plates", plates, Mat("Hectometre plate", new Color(0.05f, 0.36f, 0.2f), 0.45f), false);
            Emit(parent, "Delineator bands", bands, Mat("Delineator band", new Color(0.06f, 0.06f, 0.06f), 0.3f), false);
        }
        if (MatrixPortalCount > 0) Emit(parent, "Matrix signs", signs, Mat("Matrix sign", new Color(0.07f, 0.075f, 0.08f), 0.5f), true);
        if (MarkerPostCount + MatrixPortalCount > 0)
            Debug.Log($"OsmMap: {MarkerPostCount} {(hectometre ? "hectometre" : "delineator")} posts{Example(_postExample)} and {MatrixPortalCount} matrix sign portals{Example(_portalExample)} along motorways");
        string Example(V2? q) => q.HasValue ? $" (e.g. at {q.Value.X:F0}, {q.Value.Y:F0})" : "";
    }
}
