#!/usr/bin/env python3
"""Realism check: runs the scenes of the README's clips (docs/readme-videos.md), and a drive on each map no clip shows,
as smoke tests with -debugTraffic and reports what went wrong in each: cars overlapping or falling under their lane, the participant standing long, signal controllers wider than
100 m, exceptions, and the signals' greens, waits and cycles. Meant to run every night on a workstation, on master,
so that a change that makes the traffic worse is seen before it reaches a clip or an experiment.

    python3 Tools/realism_check.py run --project ~/repos/coupled-sim-night --unity ~/unity/6000.6.9f1/Editor/Unity \\
        --out ~/realism [--scenes dusk_sydney,rain_london] [--port 7795] [--lock-gate F --lock-editor F]
    python3 Tools/realism_check.py report LOG [LOG ...]      (the measures of existing smoke-test logs)

`run` writes OUT/DATE/<scene>.log, OUT/DATE/report.json and OUT/DATE/report.md (with the change from the night
before), and prints the report. It exits 1 when a scene fails one of the limits below.
"""
import argparse, datetime, fcntl, json, os, re, shlex, subprocess, sys, time
from pathlib import Path

# limits a scene fails on
MAX_OVERLAP_FRAMES = 0          # frames in which two vehicles' bodies overlap
MAX_STAND_STRETCH = 60          # longest the participant stands still at a time (s)
MAX_CONTROLLER_SPAN = 100       # widest signal controller (m), as OsmMapGenerator's ClusterSpan
MIN_SECONDS = 60               # game seconds a scene runs at least (a clip's window is shorter than a long red)
PEDESTRIAN = 1                 # the role that walks (no autopilot log)
IGNORED_EXCEPTIONS = ("DllNotFoundException: UnityOpenXR",)

# the maps no clip shows, so that every map is driven each night: a car on the autopilot for a minute, at a time of day of
# its own (name, map, time)
MAPS_WITHOUT_CLIP = (("day_auckland", "Auckland", "08:30"), ("day_cairo", "Cairo", "13:00"), ("day_cusco", "Cusco", "10:00"),
                     ("day_delft", "Delft", "17:00"), ("day_luangprabang", "LuangPrabang", "09:00"),
                     ("day_montevideo", "Montevideo", "18:00"), ("day_wellington", "Wellington", "08:00"))

ROW = re.compile(r"^\| (\w+) \| (\d+) \| `([^`]*)` \| `([^`]*)` \| (\d+) / (\d+) \| [^|]* \|(.*)\|\s*$")


def scenes(doc):
    """The README's clips from the recipe table: name, role, smoke parameters, game seconds, extra arguments (drone
    flights are left out: no traffic of their own to judge)."""
    out = []
    for line in Path(doc).read_text(encoding="utf-8").splitlines():
        m = ROW.match(line)
        if not m:
            continue
        name, role, params, _cam, start, secs, extra = m.groups()
        extra = shlex.split(extra.strip().strip("`"))
        if "-smokeFly" in extra:
            continue
        out.append({"name": name, "role": int(role), "params": params, "seconds": max(MIN_SECONDS, int(start) + int(secs)), "extra": extra})
    return out


def map_scenes():
    """The scenes of the maps without a clip, as scenes() gives them."""
    return [{"name": n, "role": 0, "params": f"map={m};time={t};weather=Clear", "seconds": MIN_SECONDS, "extra": ["-autopilot", "40"]}
            for n, m, t in MAPS_WITHOUT_CLIP]


def measures(log_text):
    """What a smoke-test log with -debugTraffic says about the run."""
    m = {}
    reports = re.findall(r"TrafficDebug: t=(\d+) s, \d+ frames, car-overlap frames (\d+)", log_text)
    m["game_seconds"] = int(reports[-1][0]) if reports else None
    m["overlap_frames"] = int(reports[-1][1]) if reports else None
    for key, words in (("over_step", "put over a step in the road"), ("fell", "fell under their lane")):
        n = re.findall(words + r" (\d+)", log_text)
        m[key] = int(n[-1]) if n else None
    # (since the start: the last report's; driven through something fixed after it held them, and slid sideways)
    for key, words in (("freed", "freed from obstacles"), ("slides", "sideways slides")):
        n = re.findall(words + r" (\d+)", log_text)
        m[key] = int(n[-1]) if n else None
    # (once a second: a car's autopilot as "participant", a two-wheeler's as "rider")
    moves = re.findall(r"TrafficDebug: (participant|rider) t=[\d.]+ .*? v=([\d.]+)", log_text)
    speeds = [float(v) for _, v in moves]
    m["participant"] = {"participant": "car", "rider": "rider"}[moves[0][0]] if moves else None
    m["samples"] = len(speeds)
    m["mean_kmh"] = round(3.6 * sum(speeds) / len(speeds), 1) if speeds else None
    m["standing_s"] = sum(1 for v in speeds if v < 0.5)
    longest = run = 0
    for v in speeds:
        run = run + 1 if v < 0.5 else 0
        longest = max(longest, run)
    m["longest_stand_s"] = longest
    spans = [float(s) for s in re.findall(r"SignalSpan: junction \d+ span (\d+) m", log_text)]
    m["controllers"] = len(spans)
    m["widest_controller_m"] = max(spans) if spans else None
    times = re.findall(r"SignalTimes: t=\d+ s, (.*)", log_text)
    m["signal_times"] = times[-1].strip() if times else None
    lines = log_text.splitlines()
    exc = [l for i, l in enumerate(lines) if re.match(r"^\w+Exception\b", l) and not l.startswith(IGNORED_EXCEPTIONS)
           and not editor_only(lines[i + 1:i + 6])]
    m["exceptions"] = len(exc)
    m["first_exception"] = exc[0][:200] if exc else None
    m["compile_errors"] = log_text.count("error CS")
    return m


def editor_only(stack):
    """An exception the editor throws on its own (its search index at start-up), not the simulator's code."""
    text = "\n".join(stack)
    return "UnityEditor." in text and "Assets/" not in text


def problems(m, role=None):
    """What a scene fails on; with its role, also a car or rider whose speed was not logged (a pedestrian's never is)."""
    p = []
    if role is not None and role != PEDESTRIAN and m["game_seconds"] is not None and m["participant"] is None:
        p.append("the participant's speed was not logged")
    if m["game_seconds"] is None:
        p.append("no traffic report (did not run?)")
    if m["compile_errors"]:
        p.append(f"{m['compile_errors']} compile errors")
    if (m["overlap_frames"] or 0) > MAX_OVERLAP_FRAMES:
        p.append(f"{m['overlap_frames']} overlap frames")
    if m.get("fell"):
        p.append(f"{m['fell']} vehicles fell under their lane")
    if m["longest_stand_s"] > MAX_STAND_STRETCH:
        p.append(f"participant stood {m['longest_stand_s']} s at a time")
    if (m["widest_controller_m"] or 0) > MAX_CONTROLLER_SPAN:
        p.append(f"a signal controller {m['widest_controller_m']:.0f} m wide")
    if m["exceptions"]:
        p.append(f"{m['exceptions']} exceptions ({m['first_exception']})")
    return p


def run_scene(sc, args, outdir):
    log = outdir / f"{sc['name']}.log"
    extra = list(sc["extra"])
    if "-autopilot" not in extra:
        extra = ["-autopilot"] + extra
    cmd = [args.unity, "-batchmode", "-projectPath", str(args.project), "-executeMethod", "SmokeTest.Run",
           "-netPort", str(args.port), "-smokeStartTimeout", "2400", "-smokeOut", str(outdir / sc["name"]),
           "-logFile", str(log), "-smokeGameSeconds", str(sc["seconds"]), "-smokeSeconds", "6000",
           "-smokeExperiment", "4", "-smokeRole", str(sc["role"]), "-smokeParams", sc["params"], "-debugTraffic"] + extra
    gate = open(args.lock_gate, "w") if args.lock_gate else None
    editor = open(args.lock_editor, "w") if args.lock_editor else None
    try:
        # (the GPU is shared: hold the editor lock shared, taken through the gate, as the other runs on the machine do)
        if gate: fcntl.flock(gate, fcntl.LOCK_EX)
        if editor: fcntl.flock(editor, fcntl.LOCK_SH)
        if gate: fcntl.flock(gate, fcntl.LOCK_UN); gate.close(); gate = None
        # (Unity now and then crashes within seconds of starting, in its licensing thread: such a start is tried again)
        for attempt in range(3):
            for f in ("Temp/UnityLockfile", "Library/EditorInstance.json"):
                try: os.remove(Path(args.project) / f)
                except FileNotFoundError: pass
            start = time.monotonic()
            code = subprocess.run(cmd, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=7200).returncode
            if code >= 0 or time.monotonic() - start > 60: break
            print(f"{sc['name']}: Unity crashed while starting (signal {-code}, attempt {attempt + 1})", flush=True)
    except subprocess.TimeoutExpired:
        pass
    finally:
        if editor: editor.close()
        if gate: gate.close()
    return log.read_text(encoding="utf-8", errors="replace") if log.exists() else ""


def table(results, before):
    lines = ["| Scene | Overlap frames | Fell / put over a step | Held by something fixed / slides | Mean speed | Standing (longest) | Widest controller | Exceptions | Problems |", "|---|---|---|---|---|---|---|---|---|"]
    for name, m in results.items():
        b = before.get(name, {})
        def d(k, fmt="{}"):
            v, w = m.get(k), b.get(k)
            s = "-" if v is None else fmt.format(v)
            return s + (f" (was {fmt.format(w)})" if w is not None and v is not None and w != v else "")
        lines.append(f"| {name} | {d('overlap_frames')} | {d('fell')} / {d('over_step')} | {d('freed')} / {d('slides')} | {d('mean_kmh')} km/h | {d('standing_s')} s ({d('longest_stand_s')} s) | "
                     f"{d('widest_controller_m', '{:.0f}')} m | {d('exceptions')} | {'; '.join(m['problems']) or 'none'} |")
    return "\n".join(lines)


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    r = sub.add_parser("run")
    r.add_argument("--project", required=True, type=Path)
    r.add_argument("--unity", required=True)
    r.add_argument("--out", required=True, type=Path)
    r.add_argument("--scenes", help="comma-separated clip names (default: all)")
    r.add_argument("--port", type=int, default=7795)
    r.add_argument("--lock-gate"); r.add_argument("--lock-editor")
    p = sub.add_parser("report")
    p.add_argument("logs", nargs="+")
    args = ap.parse_args()

    if args.cmd == "report":
        for f in args.logs:
            m = measures(Path(f).read_text(encoding="utf-8", errors="replace"))
            m["problems"] = problems(m)
            print(f, json.dumps(m, indent=1))
        return 0

    todo = scenes(args.project / "docs" / "readme-videos.md") + map_scenes()
    if args.scenes:
        want = set(args.scenes.split(","))
        todo = [s for s in todo if s["name"] in want]
    day = datetime.date.today().isoformat()
    outdir = args.out / day
    outdir.mkdir(parents=True, exist_ok=True)
    commit = subprocess.run(["git", "-C", str(args.project), "log", "--oneline", "-1"], capture_output=True, text=True).stdout.strip()
    results = {}
    for sc in todo:
        m = measures(run_scene(sc, args, outdir))
        m["problems"] = problems(m, sc["role"])
        results[sc["name"]] = m
        print(f"{sc['name']}: {'; '.join(m['problems']) or 'fine'}", flush=True)
    earlier = sorted(d for d in args.out.iterdir() if d.is_dir() and d.name < day and (d / "report.json").exists())
    before = json.loads((earlier[-1] / "report.json").read_text())["scenes"] if earlier else {}
    (outdir / "report.json").write_text(json.dumps({"date": day, "commit": commit, "scenes": results}, indent=1))
    md = f"# Realism check {day}\n\n{commit}" + (f", compared with {earlier[-1].name}" if earlier else "") + "\n\n" + table(results, before) + "\n\n"
    md += "\n".join(f"- {n}: signals {m['signal_times']}" for n, m in results.items() if m.get("signal_times")) + "\n"
    (outdir / "report.md").write_text(md)
    print(md)
    return 1 if any(m["problems"] for m in results.values()) else 0


if __name__ == "__main__":
    sys.exit(main())
