using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Videos of a trial from fixed cameras, e.g. the same scenario as stimuli for an online
/// (crowdsourced) study, in the editor, in builds and in batch mode: each camera renders offscreen
/// at a fixed frame rate (the simulation runs in step with the frames: Time.captureFramerate) to
/// JPEG frames, which ffmpeg (on the PATH) joins into ExperimentLogs/Videos/{prefix}{camera}.mp4.
/// Cameras: "name=x,y,z,yaw,pitch[,fov]" in the world, or "name=chase" / "name=front" / "name=driver"
/// relative to the participant (behind, ahead looking back, the participant's own view; "driver:45" with a 45°
/// vertical field of view).
/// "name=rel:x,y,z,yaw,pitch[,fov]" relative to the participant (its heading only, so a drone's tilt does not shake
/// the picture; smoothed), "name=grid" (the participants' own views in a 2x2 grid, in a replay or with several
/// participants), and the sound at the listener, rendered offline in step with the frames (AudioRenderer), so the
/// video has the simulator's sound in sync however slowly the frames render; -videoAudio 0 leaves it out. A grid of a
/// replay is heard at the first participant's place (the first quarter: the driver's seat), as one listener; rain and
/// snow fall around the first camera.
/// Command line: -videoCams "street=0,1.6,-20,0,0;chase" -videoSeconds 10 -videoStart 2 -videoFps 30
/// -videoSize 1280x720 [-videoCrf 18] [-videoAudio 0] [-videoQuit] [-videoKeepFrames] [-ffmpeg path/to/ffmpeg].
/// While it records, the physics runs a whole number of steps per frame (at 30 fps: 60 Hz instead of 50 Hz), so moving
/// things move smoothly in the video. -videoDebug writes the participant's pose, its body's and the first camera's per
/// frame (video-debug-*.csv beside the videos), to tell a shaking car from a shaking camera.
/// </summary>
public class VideoExport : MonoBehaviour
{
    public string Cameras = "";
    public float Start = 0f, Seconds = 10f;
    public int Fps = 30;
    public Vector2Int Size = new Vector2Int(1280, 720);
    public bool QuitWhenDone, KeepFrames;
    public bool Audio = true;
    [Tooltip("Hear the scene at the first video camera (e.g. a chase view) instead of at the participant's ears.")]
    public bool ListenAtCamera;
    [Tooltip("x264 quality (18: nearly lossless, 28: small files for the web).")]
    public int Crf = 18;

    /// <summary>A video is being made (the smoke test waits for it).</summary>
    public static bool Busy { get; private set; }

    public static VideoExport Ensure()
    {
        var args = CommandLine.Args;
        int i = Array.IndexOf(args, "-videoCams");
        if (i < 0 || i + 1 >= args.Length) return null;
        var go = new GameObject("Video export");
        var v = go.AddComponent<VideoExport>();
        v.Cameras = args[i + 1];
        var ci = CultureInfo.InvariantCulture;
        string A(string k) { int j = Array.IndexOf(args, k); return j >= 0 && j + 1 < args.Length ? args[j + 1] : null; }
        if (float.TryParse(A("-videoSeconds"), NumberStyles.Float, ci, out var s)) v.Seconds = s;
        if (float.TryParse(A("-videoStart"), NumberStyles.Float, ci, out var st)) v.Start = st;
        if (int.TryParse(A("-videoFps"), out var f)) v.Fps = f;
        var size = A("-videoSize");
        if (size != null && size.Split('x') is var wh && wh.Length == 2 && int.TryParse(wh[0], out var w) && int.TryParse(wh[1], out var h)) v.Size = new Vector2Int(w, h);
        v.QuitWhenDone = Array.IndexOf(args, "-videoQuit") >= 0;
        if (int.TryParse(A("-videoCrf"), out var crf)) v.Crf = crf;
        if (A("-videoAudio") == "0") v.Audio = false;
        v.ListenAtCamera = A("-videoListener") == "1";
        Busy = true;
        v.KeepFrames = Array.IndexOf(args, "-videoKeepFrames") >= 0;
        return v;
    }

    sealed class Shot { public string Name, Spec; public Camera Cam; public string Dir; public int Frames; public Camera[] Grid; public Transform Target; public float NextSearch; }

    IEnumerator Start_()
    {
        yield return null;
        var ci = CultureInfo.InvariantCulture;
        float t0 = Time.time;
        while (Time.time - t0 < Start) yield return null;
        var shots = new List<Shot>();
        var root = Path.Combine("ExperimentLogs", "Videos");
        string stamp = DateTime.Now.ToString("yyyy_MM_dd_HH_mm_ss");
        int k = 0;
        foreach (var part in Cameras.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var nv = part.Split('=');
            string name = nv.Length > 1 ? nv[0].Trim() : (++k == 1 ? "camera" : "camera" + k);
            string spec = (nv.Length > 1 ? nv[1] : nv[0]).Trim();
            var go = new GameObject("Video camera " + name);
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.targetTexture = new RenderTexture(Size.x, Size.y, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            UrpCameraSetup.LikeTheScreen(cam);
            var dir = Path.Combine(root, $"{NetworkingManager.LogPrefix}{name}-{stamp}");
            Directory.CreateDirectory(dir);
            var shot = new Shot { Name = name, Spec = spec, Cam = cam, Dir = dir };
            if (spec.ToLowerInvariant() == "grid")
            {
                shot.Grid = new Camera[4];
                for (int g = 0; g < 4; g++)
                {
                    var gc = new GameObject($"Video camera {name} {g + 1}").AddComponent<Camera>();
                    gc.enabled = false; gc.nearClipPlane = 0.05f; gc.fieldOfView = 70f;
                    gc.targetTexture = new RenderTexture(Size.x / 2, Size.y / 2, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
                    UrpCameraSetup.LikeTheScreen(gc);
                    shot.Grid[g] = gc;
                }
            }
            shots.Add(shot);
        }
        // -videoListener 1: the sound as heard at the (first) video camera instead of at the participant's ears
        if (ListenAtCamera && shots.Count > 0)
        {
            foreach (var l in FindObjectsByType<AudioListener>()) l.enabled = false;
            shots[0].Cam.gameObject.AddComponent<AudioListener>();
        }
        // a grid of a replay: one listener, at the first quarter's participant (the replay's own camera hears the scene
        // from behind the car); sitting in a car, it hears the car's body and its own engine as the driver does
        Camera gridEar = null;
        if (!ListenAtCamera && ReplayPlayer.Active != null && shots.Count > 0 && shots[0].Grid != null)
        {
            foreach (var l in FindObjectsByType<AudioListener>()) l.enabled = false;
            gridEar = shots[0].Grid[0];
            gridEar.gameObject.AddComponent<AudioListener>();
        }
        // rain and snow fall around the first video camera (a grid: around the main camera)
        if (shots.Count > 0 && shots[0].Grid == null) EnvironmentController.PrecipitationAnchor = shots[0].Cam.transform;
        int step = Time.captureFramerate;   // (an unattended drive's own fixed step: UnattendedStep)
        Time.captureFramerate = Fps;
        // the physics in step with the frames: a whole number of physics steps per frame (at 30 fps two of 1/60 s), not
        // 50 Hz's 2, 2, 1, 2, 2, 1 steps, with which every vehicle moved a third less in every third frame and judders at
        // 10 Hz against the camera (a car seen from behind seemed to shake; from the driver's seat, the whole street)
        _fixedBefore = Time.fixedDeltaTime;
        Time.fixedDeltaTime = 1f / (Fps * Mathf.Max(1, Mathf.RoundToInt(1f / (Fps * _fixedBefore))));
        _tex = new Texture2D(Size.x, Size.y, TextureFormat.RGB24, false);
        // the sound, rendered offline: each frame the audio of exactly 1/Fps s
        int channels = AudioSettings.speakerMode == AudioSpeakerMode.Mono ? 1 : 2, rate = AudioSettings.outputSampleRate;
        var samples = new List<float>();
        _audioStarted = Audio && rate > 0 && AudioRenderer.Start();
#if UNITY_EDITOR
        // (tests mute the editor's sound; while AudioRenderer records, Unity sends silence to the loudspeakers)
        bool wasMuted = UnityEditor.EditorUtility.audioMasterMute;
        if (_audioStarted) UnityEditor.EditorUtility.audioMasterMute = false;
#endif
        int frames = Mathf.RoundToInt(Seconds * Fps);
        // -videoDebug: per frame, the participant's pose, its body's and the first camera's (shaking: which of them)
        StreamWriter debug = null;
        if (Array.IndexOf(CommandLine.Args, "-videoDebug") >= 0 && shots.Count > 0)
        {
            debug = new StreamWriter(Path.Combine(root, $"{NetworkingManager.LogPrefix}video-debug-{stamp}.csv"));
            debug.WriteLine("frame,time,fixed_steps,x,y,z,yaw,pitch,roll,body_pitch,body_roll,body_y,cam_x,cam_y,cam_z,cam_yaw,cam_pitch");
        }
        Debug.Log($"VideoExport: {shots.Count} cameras, {frames} frames at {Fps} fps, {Size.x}x{Size.y}");
        for (int f = 0; f < frames; f++)
        {
            yield return null;   // (WaitForEndOfFrame never comes in batch mode; the cameras render on demand)
            if (_audioStarted)
            {
                int n = AudioRenderer.GetSampleCountForCaptureFrame() * channels;
                if (!_buffer.IsCreated || _buffer.Length != n) { if (_buffer.IsCreated) _buffer.Dispose(); _buffer = new Unity.Collections.NativeArray<float>(n, Unity.Collections.Allocator.Persistent); }
                if (n > 0 && AudioRenderer.Render(_buffer)) samples.AddRange(_buffer);
            }
            foreach (var s in shots)
            {
                var prev = RenderTexture.active;
                if (s.Grid != null)
                {
                    var people = Participants();
                    for (int g = 0; g < 4; g++)
                    {
                        var gc = s.Grid[g];
                        bool used = g < people.Count && people[g] != null;
                        if (used && gc == gridEar && Soundscape.ListenerAvatar != people[g])
                        {
                            // (in the participant's car: the sound model hears it from inside)
                            Soundscape.ListenerAvatar = people[g];
                            bool car = people[g].Type == AvatarType.Driver && people[g].GetComponent<TwoWheelerController>() == null;
                            gc.transform.SetParent(car ? people[g].transform : null, true);
                        }
                        if (used) Eye(people[g], gc.transform, s.Frames == 0);
                        gc.cullingMask = used ? ~0 : 0;   // (an unused quarter stays black)
                        gc.clearFlags = used ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                        gc.backgroundColor = Color.black;
                        // (the participant's own figure hidden: from the eyes one would see the inside of the head)
                        var hidden = used ? HideFigure(people[g]) : null;
                        if (PlanarWaterReflection.Instance != null && used) PlanarWaterReflection.Instance.RenderFor(gc);
                        gc.Render();
                        if (hidden != null) foreach (var r in hidden) if (r != null) r.enabled = true;
                        RenderTexture.active = gc.targetTexture;
                        // top left, top right, bottom left, bottom right (texture rows start at the bottom)
                        _tex.ReadPixels(new Rect(0, 0, Size.x / 2, Size.y / 2), (g % 2) * (Size.x / 2), g < 2 ? Size.y / 2 : 0, false);
                    }
                }
                else
                {
                    Place(s);
                    if (s == shots[0]) EnvironmentController.ViewerOverride = s.Cam.transform;
                    var cleared = ClearView(s);
                    if (PlanarWaterReflection.Instance != null) PlanarWaterReflection.Instance.RenderFor(s.Cam);
                    if (debug != null && s == shots[0]) DebugFrame(debug, f, s.Cam.transform);
                    s.Cam.Render();
                    foreach (var (r, mode) in cleared) if (r != null) r.shadowCastingMode = mode;
                    RenderTexture.active = s.Cam.targetTexture;
                    _tex.ReadPixels(new Rect(0, 0, Size.x, Size.y), 0, 0, false);
                }
                RenderTexture.active = prev;
                File.WriteAllBytes(Path.Combine(s.Dir, $"frame_{f:D6}.jpg"), _tex.EncodeToJPG(92));
                s.Frames++;
            }
        }
        debug?.Dispose();
        Time.captureFramerate = step;
        EnvironmentController.ViewerOverride = null;
        if (_fixedBefore > 0f) { Time.fixedDeltaTime = _fixedBefore; _fixedBefore = 0f; }
        Soundscape.ListenerAvatar = null;
        EnvironmentController.PrecipitationAnchor = null;
        if (_tex != null) { Destroy(_tex); _tex = null; }
        string wav = null;
        if (_audioStarted)
        {
            AudioRenderer.Stop();
#if UNITY_EDITOR
            UnityEditor.EditorUtility.audioMasterMute = wasMuted;
#endif
            _audioStarted = false;
            if (_buffer.IsCreated) { _buffer.Dispose(); _buffer = default; }
            if (samples.Count > 0) { wav = Path.Combine(root, $"{NetworkingManager.LogPrefix}sound-{stamp}.wav"); WriteWav(wav, samples, channels, rate); }
            Debug.Log($"VideoExport: sound {samples.Count / Mathf.Max(1, channels) / (float)Mathf.Max(1, rate):F1} s at {rate} Hz, {channels} channels");
        }
        foreach (var s in shots)
        {
            var mp4 = s.Dir + ".mp4";
            if (Encode(s.Dir, mp4, wav))
            {
                Debug.Log($"VideoExport: {mp4} ({s.Frames} frames)");
                if (!KeepFrames) Directory.Delete(s.Dir, true);
            }
            else Debug.Log($"VideoExport: frames in {s.Dir} (ffmpeg not found; join them with: ffmpeg -framerate {Fps} -i frame_%06d.jpg -pix_fmt yuv420p {s.Name}.mp4)");
            Destroy(s.Cam.targetTexture); Destroy(s.Cam.gameObject);
            if (s.Grid != null) foreach (var gc in s.Grid) { Destroy(gc.targetTexture); Destroy(gc.gameObject); }
        }
        if (wav != null && !KeepFrames) File.Delete(wav);
        Busy = false;
        if (QuitWhenDone) Application.Quit();
    }

    static void WriteWav(string path, List<float> data, int channels, int rate)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = data.Count * 2;
        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write(System.Text.Encoding.ASCII.GetBytes("data")); w.Write(bytes);
        foreach (var x in data) w.Write((short)Mathf.Clamp(Mathf.RoundToInt(x * 32767f), -32768, 32767));
    }

    Texture2D _tex;
    float _fixedBefore;
    bool _audioStarted;
    Unity.Collections.NativeArray<float> _buffer;

    void Awake() => StartCoroutine(Start_());

    void OnDestroy()
    {
        if (Busy) Time.captureFramerate = UnattendedStep.Fps;
        if (_fixedBefore > 0f) { Time.fixedDeltaTime = _fixedBefore; _fixedBefore = 0f; }
        Busy = false;
        if (_audioStarted) { AudioRenderer.Stop(); _audioStarted = false; }
        if (_buffer.IsCreated) { _buffer.Dispose(); _buffer = default; }
        if (_tex != null) { Destroy(_tex); _tex = null; }
    }

    /// <summary>The participants: those of a replay, else every participant's avatar (the local one first).</summary>
    static List<PlayerAvatar> Participants()
    {
        if (ReplayPlayer.Active != null) return ReplayPlayer.Active.ReplayParticipants;
        var list = new List<PlayerAvatar>();
        var ps = NetworkingManager.Instance != null ? NetworkingManager.Instance.PlayerSystem : null;
        if (ps != null && ps.LocalPlayer != null) list.Add(ps.LocalPlayer);
        foreach (var a in FindObjectsByType<PlayerAvatar>()) if (!list.Contains(a) && a.GetComponent<AICar>() is var ai && (ai == null || !ai.enabled || a.cameras != null && a.cameras.Length > 0)) list.Add(a);
        return list;
    }

    /// <summary>A participant's own view: their camera (cars, two-wheelers, drones) or their head (pedestrians), level, smoothed.</summary>
    void Eye(PlayerAvatar p, Transform t, bool first)
    {
        if (!OwnView(p, out var pos, out var rot)) return;
        // (a vehicle's own view sits fixed in it: smoothing would let the camera trail behind the seat)
        if (first || p.Type == AvatarType.Driver && p.GetComponent<TwoWheelerController>() == null) t.SetPositionAndRotation(pos, rot);
        else { float k = 1f - Mathf.Exp(-14f / Fps); t.SetPositionAndRotation(Vector3.Lerp(t.position, pos, 0.8f), Quaternion.Slerp(t.rotation, rot, k)); }
    }

    /// <summary>Hides the person figures (pedestrian, rider, driver) of a participant; returns the renderers to show again.</summary>
    public static List<Renderer> HideFigure(PlayerAvatar p)
    {
        var hidden = new List<Renderer>();
        if (p == null) return hidden;
        foreach (var an in p.GetComponentsInChildren<Animator>())
        {
            if (an == null || !an.isHuman) continue;
            foreach (var r in an.GetComponentsInChildren<Renderer>())
                if (r.enabled) { r.enabled = false; hidden.Add(r); }
        }
        return hidden;
    }

    /// <summary>
    /// A participant's own view: in front of the face of a person on foot or on a two-wheeler (facing where the
    /// shoulders face: in a replay the body turns, not the avatar's root; and not inside the head, which a camera at
    /// the head bone would show from within), the car's own camera, or just behind a drone.
    /// </summary>
    public static bool OwnView(PlayerAvatar p, out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero; rot = Quaternion.identity;
        if (p == null) return false;
        var eye = p.cameras != null && p.cameras.Length > 0 && p.cameras[0] != null ? p.cameras[0].transform : null;
        var an = p.GetComponentInChildren<Animator>();
        bool person = p.Type != AvatarType.Drone && (p.Type == AvatarType.Pedestrian || p.GetComponent<TwoWheelerController>() != null);
        var head = person && an != null && an.isHuman ? an.GetBoneTransform(HumanBodyBones.Head) : null;
        if (head != null)
        {
            var fwd = Vector3.ProjectOnPlane(p.transform.forward, Vector3.up).normalized;
            var l = an.GetBoneTransform(HumanBodyBones.LeftUpperArm); var r = an.GetBoneTransform(HumanBodyBones.RightUpperArm);
            if (p.Type == AvatarType.Pedestrian && l != null && r != null)
            {
                var across = Vector3.ProjectOnPlane(r.position - l.position, Vector3.up);
                if (across.sqrMagnitude > 0.01f) fwd = Vector3.Cross(across.normalized, Vector3.up);
            }
            pos = head.position + Vector3.up * 0.09f + fwd * 0.22f;
            rot = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(8f, 0f, 0f);
            return true;
        }
        if (p.TryGetComponent<ReplayEye>(out var re))
        {
            pos = p.transform.TransformPoint(re.LocalPosition);
            rot = Quaternion.Euler(4f, p.transform.eulerAngles.y + re.LocalYaw, 0f);
            return true;
        }
        pos = eye != null ? eye.position
            : p.Type == AvatarType.Drone ? p.transform.position - Quaternion.Euler(0, p.transform.eulerAngles.y, 0) * Vector3.forward * 1.4f + Vector3.up * 0.45f   // a drone: from just behind
            : p.transform.position + Vector3.up * 1.6f;
        rot = Quaternion.Euler(4f, p.transform.eulerAngles.y, 0f);
        return true;
    }

    // the thin things that stand right in front of a following camera (a pole, a signal head, a sign): drawn as their
    // shadows only while it renders, as a film crew would have framed the shot past them. Not trees: a crown's bounds
    // reach over the street, so whole trees vanished as the car drove under them; leaves right at the lens are cut by
    // the camera's near plane instead (FollowNearPlane).
    Renderer[] _small;
    const float FollowNearPlane = 1.5f;
    readonly List<(Renderer r, UnityEngine.Rendering.ShadowCastingMode mode)> _cleared = new List<(Renderer, UnityEngine.Rendering.ShadowCastingMode)>();

    List<(Renderer r, UnityEngine.Rendering.ShadowCastingMode mode)> ClearView(Shot s)
    {
        _cleared.Clear();
        var spec = s.Spec.ToLowerInvariant();
        if (!(spec == "chase" || spec == "front" || spec.StartsWith("rel:"))) return _cleared;
        var ps = NetworkingManager.Instance != null ? NetworkingManager.Instance.PlayerSystem : null;
        var me = ps != null ? ps.LocalPlayer : null;
        if (me == null) return _cleared;
        if (_small == null)
        {
            var all = FindObjectsByType<Renderer>(FindObjectsInactive.Exclude);
            var list = new List<Renderer>();
            foreach (var r in all)
            {
                if (r == null || r is ParticleSystemRenderer || r.transform.IsChildOf(me.transform)) continue;
                var b = r.bounds;
                if (Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) > 25f) continue;   // (combined meshes, buildings)
                if (Mathf.Max(b.size.x, b.size.z) > 3f) continue;                          // (trees, shelters, parked cars)
                list.Add(r);
            }
            _small = list.ToArray();
        }
        var cam = s.Cam.transform.position;
        var focus = me.transform.position + Vector3.up * 1.2f;
        var dir = focus - cam; float len = dir.magnitude;
        // leaves and twigs within a metre and a half of the lens are not drawn (never the participant, at least 3 m away)
        s.Cam.nearClipPlane = Mathf.Clamp(Mathf.Min(FollowNearPlane, len - 1.5f), 0.1f, FollowNearPlane);
        var ray = new Ray(cam, len > 1e-3f ? dir / len : Vector3.forward);
        float near = Mathf.Min(len - 1.5f, 5f);
        foreach (var r in _small)
        {
            if (r == null || !r.enabled || r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;
            var b = r.bounds; b.Expand(0.6f);
            if (b.Contains(cam) || (b.IntersectRay(ray, out var d) && d < near))
            {
                _cleared.Add((r, r.shadowCastingMode));
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
            }
        }
        return _cleared;
    }

    int _fixedSteps;
    void FixedUpdate() => _fixedSteps++;

    void DebugFrame(StreamWriter w, int f, Transform cam)
    {
        var ps = NetworkingManager.Instance != null ? NetworkingManager.Instance.PlayerSystem : null;
        var me = ps != null ? ps.LocalPlayer : null;
        if (me == null) return;
        var t = me.transform; var e = t.eulerAngles;
        // the car's body (the model the automation pitches), else the first child with a renderer
        var ai = me.GetComponent<AICar>();
        var body = ai != null && ai.modelElements != null && ai.modelElements.Length > 0 && ai.modelElements[0] != null ? ai.modelElements[0] : null;
        var be = body != null ? body.localEulerAngles : Vector3.zero;
        float A(float a) => a > 180f ? a - 360f : a;
        var ci = CultureInfo.InvariantCulture;
        string F(float v) => v.ToString("F4", ci);
        w.WriteLine(string.Join(",", f.ToString(ci), F(Time.time), _fixedSteps.ToString(ci), F(t.position.x), F(t.position.y), F(t.position.z), F(e.y), F(A(e.x)), F(A(e.z)),
            F(A(be.x)), F(A(be.z)), F(body != null ? body.localPosition.y : 0f), F(cam.position.x), F(cam.position.y), F(cam.position.z), F(cam.eulerAngles.y), F(A(cam.eulerAngles.x))));
    }

    /// <summary>A following camera kept in front of the walls, ceilings and roofs between it and the participant: moved in
    /// along the line from <paramref name="pivot"/> (where it sits on the screen stays the same), as a crane's boom. In the
    /// passage under Atlas on the TU/e campus the camera behind the rider was against the passage's wall.</summary>
    static Vector3 Boom(Vector3 pivot, Vector3 cam)
    {
        var d = cam - pivot; float len = d.magnitude;
        if (len < 1.6f) return cam;
        d /= len;
        float best = len;
        foreach (var h in Physics.SphereCastAll(pivot, 0.3f, d, len, ~0, QueryTriggerInteraction.Ignore))
        {
            if (h.distance <= 0f || h.collider == null) continue;
            var n = h.collider.name;
            if (n.StartsWith("Building", StringComparison.Ordinal) || n.StartsWith("Roofs", StringComparison.Ordinal) || n == "Cornices")
                best = Mathf.Min(best, h.distance);
        }
        return best < len ? pivot + d * Mathf.Max(best - 0.2f, 1.5f) : cam;
    }

    void Place(Shot s)
    {
        var t = s.Cam.transform;
        var ps = NetworkingManager.Instance != null ? NetworkingManager.Instance.PlayerSystem : null;
        var me = ps != null ? ps.LocalPlayer : null;
        // "driver:45": the participant's own view with that vertical field of view (degrees) instead of the camera's own
        // (a car's 60° shows a narrow band of road between the headliner and the dashboard in a 16:9 clip)
        var key = s.Spec.ToLowerInvariant(); float fov = 0f;
        if (key.StartsWith("driver:"))
        {
            float.TryParse(key.Substring(7), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fov);
            key = "driver";
        }
        switch (key)
        {
            case "chase" when me != null:
                t.position = me.transform.position - me.transform.forward * 5f + Vector3.up * 2.2f;
                t.LookAt(me.transform.position + Vector3.up * 0.9f + me.transform.forward * 2f);
                s.Cam.fieldOfView = 60f;
                return;
            case "front" when me != null:
                t.position = me.transform.position + me.transform.forward * 9f + me.transform.right * 1.2f + Vector3.up * 1.6f;
                t.LookAt(me.transform.position + Vector3.up * 0.8f);
                s.Cam.fieldOfView = 50f;
                return;
            case "driver" when me != null:
                Camera own = null;
                foreach (var c in me.GetComponentsInChildren<Camera>()) if (c.isActiveAndEnabled && c.targetTexture == null && (own == null || c.depth > own.depth)) own = c;
                if (own != null) { t.SetPositionAndRotation(own.transform.position, own.transform.rotation); s.Cam.fieldOfView = fov > 1f ? fov : own.fieldOfView; }
                return;
        }
        var ci = CultureInfo.InvariantCulture;
        // "follow:<name>:x,y,z,yaw,pitch[,fov[,hold]]": relative to the AI agent nearest the participant whose name starts
        // with <name> (e.g. "Map race cyclist"); hold 1: the camera stays where it was put until the agent is 12 m past it
        // (a roadside camera it rides past), then is put ahead of it again
        if (s.Spec.StartsWith("follow:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = s.Spec.Split(':');
            var r = parts.Length > 2 ? parts[2].Split(',') : new string[0];
            float G(int i, float d) => i < r.Length && float.TryParse(r[i], NumberStyles.Float, ci, out var x) ? x : d;
            if (s.Target == null || !s.Target.gameObject.activeInHierarchy)
            {
                var from = me != null ? me.transform.position : t.position; float best = float.MaxValue;
                foreach (var a in FindObjectsByType<PlayerAvatar>())
                    if (a != me && a.name.StartsWith(parts[1]) && (a.transform.position - from).sqrMagnitude < best) { best = (a.transform.position - from).sqrMagnitude; s.Target = a.transform; }
                // (and the animals: "follow:Cat")
                foreach (var a in AnimalAgent.All)
                    if (a != null && a.name.StartsWith(parts[1]) && (a.transform.position - from).sqrMagnitude < best) { best = (a.transform.position - from).sqrMagnitude; s.Target = a.transform; }
                // (and, when no agent has that name, the map's other things: "follow:Parked car")
                if (s.Target == null && Time.time >= s.NextSearch)
                {
                    s.NextSearch = Time.time + 2f;
                    foreach (var tr in FindObjectsByType<Transform>())
                        if (tr.name.StartsWith(parts[1]) && (tr.position - from).sqrMagnitude < best) { best = (tr.position - from).sqrMagnitude; s.Target = tr; }
                }
                if (s.Target != null) Debug.Log($"VideoExport: camera {s.Name} follows {s.Target.name}");
            }
            if (s.Target == null) return;
            var yaw = Quaternion.Euler(0, s.Target.eulerAngles.y, 0);
            var target = Boom(s.Target.position + Vector3.up * 1.2f, s.Target.position + yaw * new Vector3(G(0, 0), G(1, 1.6f), G(2, -5f)));
            var rot = yaw * Quaternion.Euler(G(4, 10), G(3, 0), 0);
            bool hold = G(6, 0f) > 0.5f;
            if (hold)
            {
                if (s.Frames == 0 || Vector3.Dot(s.Target.position - t.position, s.Target.forward) > 12f) t.SetPositionAndRotation(target, rot);
            }
            else if (s.Frames == 0) t.SetPositionAndRotation(target, rot);
            else { float k = 1f - Mathf.Exp(-10f / Fps); t.SetPositionAndRotation(Vector3.Lerp(t.position, target, k), Quaternion.Slerp(t.rotation, rot, k)); }
            s.Cam.fieldOfView = G(5, 60f);
            return;
        }
        if (s.Spec.StartsWith("rel:", StringComparison.OrdinalIgnoreCase) && me != null)
        {
            var r = s.Spec.Substring(4).Split(',');
            float G(int i, float d) => i < r.Length && float.TryParse(r[i], NumberStyles.Float, ci, out var x) ? x : d;
            var yaw = Quaternion.Euler(0, me.transform.eulerAngles.y, 0);
            var pivot = me.transform.position + Vector3.up * 1.2f;
            var target = Boom(pivot, me.transform.position + yaw * new Vector3(G(0, 0), G(1, 1.6f), G(2, -5f)));
            var rot = yaw * Quaternion.Euler(G(4, 10), G(3, 0), 0);
            if (s.Frames == 0) t.SetPositionAndRotation(target, rot);
            else { float k = 1f - Mathf.Exp(-10f / Fps); t.SetPositionAndRotation(Boom(pivot, Vector3.Lerp(t.position, target, k)), Quaternion.Slerp(t.rotation, rot, k)); }
            s.Cam.fieldOfView = G(5, 60f);
            return;
        }
        var v = s.Spec.Split(',');
        float F(int i, float d) => i < v.Length && float.TryParse(v[i], NumberStyles.Float, ci, out var x) ? x : d;
        t.SetPositionAndRotation(new Vector3(F(0, 0), F(1, 1.6f), F(2, 0)), Quaternion.Euler(F(4, 0), F(3, 0), 0));
        s.Cam.fieldOfView = F(5, 60f);
    }

    bool Encode(string dir, string mp4, string wav)
    {
        var args = CommandLine.Args;
        int a = Array.IndexOf(args, "-ffmpeg");
        var candidates = new List<string>();
        if (a >= 0 && a + 1 < args.Length) candidates.Add(args[a + 1]);
        candidates.AddRange(new[] { "ffmpeg", "/usr/local/bin/ffmpeg", "/opt/homebrew/bin/ffmpeg", @"C:\ffmpeg\bin\ffmpeg.exe" });
        foreach (var exe in candidates)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(exe, $"-y -loglevel error -framerate {Fps} -i \"{Path.Combine(dir, "frame_%06d.jpg")}\" " + (wav != null ? $"-i \"{wav}\" -c:a aac -b:a 192k -shortest " : "") + $"-c:v libx264 -preset slow -pix_fmt yuv420p -crf {Crf} -movflags +faststart \"{mp4}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
                p.WaitForExit(600000);
                if (p.ExitCode == 0 && File.Exists(mp4)) return true;
            }
            catch (Exception) { }
        }
        return false;
    }
}
