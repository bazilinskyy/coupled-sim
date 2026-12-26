#!/usr/bin/env python3
"""Realism benchmark, a critic's look: shows a few rendered frames of each map (Tools/realism_views.py) to a Claude
model, which lists what breaks the impression of a real street (people in the carriageway, floating cars, untextured
ground, light that does not fit the weather) and marks buildings, street clutter, traffic and light from 1 to 5. The
numbers of Tools/realism_images.py say how far the picture is from real ones; this says what is wrong in it.

    python3 Tools/realism_critic.py --views OUT/DATE/views --out OUT/DATE [--previous OUT/BEFORE/critic.json]
        [--maps Ghent,Tokyo] [--per-drive 3] [--model sonnet] [--claude claude] [--jobs 2]
    python3 Tools/realism_critic.py selftest                    (the parts that need no model)

Writes OUT/DATE/critic.md and critic.json. It needs Claude Code signed in on this machine (`claude -p`; run it from
the login session, as cron cannot read the login). The model is told what to look for by
.claude/agents/picture-critic.md. Only rendered frames are shown to it, never the real ones. A map's mark is a whole number
from six frames and moves by a point between two runs of the same drives (7 of 20 marks did, for the five maps whose
drives were the same in both runs of 26 December 2026), while the mean over all maps stayed within 0.1: read the row
of all maps, a map that moves by two points, or the same fault found twice.
"""
import argparse, concurrent.futures, datetime, json, re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import realism_views  # noqa: E402  (the drives' time and weather)

MARKS = ("buildings", "clutter", "traffic", "light")
ASK = """
The files below are frames of one unattended drive each through the simulator's map of {city}, seen from a dashcam's
place on the car, in the order they were taken. {drives}

Read every file, then answer as told above, and end your answer with one fenced json block of this shape and nothing
after it (marks are whole numbers 1 to 5 for the map as a whole; "faults" has one entry per fault you saw, the most
disturbing first, at most 12, each with the file's name without its folder; an empty list when you found none):

```json
{{"marks": {{"buildings": 3, "clutter": 2, "traffic": 3, "light": 3}},
 "faults": [{{"file": "Name-s0_07.jpg", "where": "left third, on the pavement", "what": "a car stands on the pavement"}}]}}
```

Files:
{files}
"""


def instructions():
    """What the critic looks for: the body of the picture-critic agent."""
    text = (HERE.parent / ".claude" / "agents" / "picture-critic.md").read_text(encoding="utf-8")
    return text.split("---", 2)[2].strip() if text.startswith("---") else text.strip()


def conditions(light):
    c = realism_views.CONDITIONS
    return c[light] if isinstance(c, dict) else c


def chosen(folder, per_drive):
    """{drive: [frames]} of a map's folder: per_drive frames of each drive, spread evenly over it."""
    drives = {}
    for f in sorted(folder.glob("*.jpg")):
        m = re.match(r".+-(s\d+)_\d+\.jpg$", f.name)
        if m:
            drives.setdefault(m.group(1), []).append(f)
    out = {}
    for run, frames in sorted(drives.items()):
        n = min(per_drive, len(frames))
        out[run] = [frames[round((i + 0.5) * len(frames) / n - 0.5)] for i in range(n)]
    return out


def parse(answer):
    """The marks and faults of an answer, or None when it has no usable json block."""
    blocks = re.findall(r"```json\s*(\{.*?\})\s*```", answer, re.S)
    if not blocks:
        return None
    try:
        d = json.loads(blocks[-1])
        marks = {k: int(d["marks"][k]) for k in MARKS}
        faults = [{k: str(f.get(k, "")) for k in ("file", "where", "what")} for f in d.get("faults", [])][:12]
    except (ValueError, KeyError, TypeError, AttributeError):
        return None
    return {"marks": marks, "faults": faults} if all(1 <= v <= 5 for v in marks.values()) else None


def look(name, folder, a, light):
    """One map: its frames shown to the model. {"marks", "faults", "frames"} or {"error"}."""
    drives = chosen(folder, a.per_drive)
    files = [f for frames in drives.values() for f in frames]
    if not files:
        return {"error": "no frames"}
    cond = conditions(light)
    said = " ".join("Files with -%s_ in the name: %s." % (run, cond[int(run[1:]) % len(cond)].replace(";", ", ").replace("=", " "))
                    for run in drives)
    prompt = instructions() + "\n" + ASK.format(city=name, drives=said, files="\n".join(str(f) for f in files))
    cmd = [a.claude, "-p", "--model", a.model, "--permission-mode", "dontAsk", "--no-session-persistence",
           "--tools", "Read", "--allowedTools", "Read", "--add-dir", str(folder)]
    last = ""
    for _ in range(2):      # (an answer without the json block is asked for once more)
        try:
            r = subprocess.run(cmd, input=prompt, capture_output=True, text=True, cwd=folder, timeout=a.timeout)
        except subprocess.TimeoutExpired:
            last = "timed out"
            continue
        except OSError as e:    # (the model's program is not there or cannot be run: the map is listed as not looked at)
            return {"error": "%s: %s" % (a.claude, e)}
        last = (r.stdout or r.stderr).strip()
        got = parse(r.stdout)
        if got:
            return dict(got, frames=len(files))
        if "session limit" in last or "Not logged in" in last:
            break
    return {"error": last[-300:] or "no answer"}


def fmt(now, before):
    return "%.1f" % now + ("" if before is None or abs(now - before) < 0.05 else " (%+.1f)" % (now - before))


def markdown(report, previous):
    old = (previous or {}).get("maps", {})
    maps = report["maps"]
    done = {m: e for m, e in maps.items() if "marks" in e}
    lines = ["# Realism, a critic's look at the rendered frames", "",
             "%s. %d maps, %d frames, model %s. Marks from 1 (a game from 2005) to 5 (could pass for a dashcam frame)%s."
             % (report["date"], len(done), sum(e["frames"] for e in done.values()), report["model"],
                ", with the change since " + previous["date"] if previous else ""), "",
             "| map | %s | faults |" % " | ".join(MARKS), "|---" * (len(MARKS) + 2) + "|"]
    for m in sorted(done, key=lambda m: (sum(done[m]["marks"].values()), m)):
        e, b = done[m], old.get(m, {}).get("marks", {})
        lines.append("| %s | %s | %d |" % (m, " | ".join(fmt(e["marks"][k], b.get(k)) for k in MARKS), len(e["faults"])))
    if done:
        # the change of the mean over the maps marked in both runs only: a map that is new, gone or failed in one of
        # them would move the mean without any picture having changed
        both = [m for m in done if all(k in old.get(m, {}).get("marks", {}) for k in MARKS)]

        def change(k):
            if not both:
                return None
            return report["mean"][k] - sum(done[m]["marks"][k] - old[m]["marks"][k] for m in both) / len(both)

        lines.append("| **all maps** | %s | %d |" % (" | ".join(fmt(report["mean"][k], change(k)) for k in MARKS),
                                                    sum(len(e["faults"]) for e in done.values())))
        if previous and len(both) < len(done):
            lines += ["", "The change of all maps is over the %d maps marked in both runs." % len(both)]
    for m in sorted(done):
        if done[m]["faults"]:
            lines += ["", "## " + m, ""] + ["- `%s`, %s: %s" % (f["file"], f["where"], f["what"]) for f in done[m]["faults"]]
    failed = {m: e["error"] for m, e in maps.items() if "error" in e}
    if failed:
        lines += ["", "## Not looked at", ""] + ["- %s: %s" % (m, " ".join(e.split())[:200]) for m, e in sorted(failed.items())]
    return "\n".join(lines) + "\n"


def selftest():
    import tempfile
    ok = True

    def check(name, good):
        nonlocal ok
        ok &= bool(good)
        print(("OK    " if good else "FAIL  ") + name)

    with tempfile.TemporaryDirectory() as t:
        folder = Path(t)
        for i in range(1, 11):
            (folder / ("Ghent-s0_%02d.jpg" % i)).write_bytes(b"")
        (folder / "Ghent-s1_01.jpg").write_bytes(b"")
        c = chosen(folder, 3)
        check("frames spread over each drive, a short drive whole",
              [f.name for f in c["s0"]] == ["Ghent-s0_02.jpg", "Ghent-s0_05.jpg", "Ghent-s0_09.jpg"] and len(c["s1"]) == 1)
    good = 'text\n```json\n{"marks": {"buildings": 3, "clutter": 2, "traffic": 4, "light": 3},\n "faults": [{"file": "a.jpg", "where": "left", "what": "x"}]}\n```\n'
    check("an answer is read", parse(good) == {"marks": {"buildings": 3, "clutter": 2, "traffic": 4, "light": 3},
                                               "faults": [{"file": "a.jpg", "where": "left", "what": "x"}]})
    check("an answer without marks, with a mark out of range or without json is refused",
          parse("no json") is None and parse('```json\n{"marks": {"buildings": 3}}\n```') is None
          and parse(good.replace('"traffic": 4', '"traffic": 9')) is None)
    check("the critic's instructions are found", "carriageway" in instructions())
    check("each drive's time and weather is known", all("time=" in c and "weather=" in c for c in conditions("day")))
    report = {"date": "2026-12-26", "model": "m", "maps": {"A": dict(parse(good), frames=6), "B": {"error": "timed out"}},
              "mean": {"buildings": 3.0, "clutter": 2.0, "traffic": 4.0, "light": 3.0}}
    text = markdown(report, {"date": "2026-12-19", "maps": {"A": {"marks": {"buildings": 2, "clutter": 2, "traffic": 4, "light": 3}}},
                             "mean": {"buildings": 2.0, "clutter": 2.0, "traffic": 4.0, "light": 3.0}})
    check("the report has marks, changes, faults and what failed",
          "| A | 3.0 (+1.0) | 2.0 | 4.0 | 3.0 | 1 |" in text and "- `a.jpg`, left: x" in text and "- B: timed out" in text)
    same = {"date": "d", "model": "m", "maps": {"A": dict(parse(good), frames=6)},
            "mean": {"buildings": 3.0, "clutter": 2.0, "traffic": 4.0, "light": 3.0}}
    before = {"date": "c", "maps": {"A": {"marks": parse(good)["marks"]},
                                    "T": {"marks": {"buildings": 5, "clutter": 4, "traffic": 4, "light": 5}}},
              "mean": {"buildings": 4.0, "clutter": 3.0, "traffic": 4.0, "light": 4.0}}
    check("a map only in the run before does not move the change of all maps",
          "| **all maps** | 3.0 | 2.0 | 4.0 | 3.0 | 1 |" in markdown(same, before))
    import argparse as ap
    with tempfile.TemporaryDirectory() as t:
        (Path(t) / "A-s0_01.jpg").write_bytes(b"")
        gone = look("A", Path(t), ap.Namespace(per_drive=1, claude="no-such-program-for-the-critic", model="m", timeout=5), "day")
    check("a model program that is not there is that map's error, not the run's end", "error" in gone and "no-such-program" in gone["error"])
    print("selftest passed" if ok else "selftest FAILED")
    return 0 if ok else 1


def main():
    if sys.argv[1:2] == ["selftest"]:
        return selftest()
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--views", required=True, type=Path, help="the folder with a folder of frames per map")
    p.add_argument("--out", required=True, type=Path)
    p.add_argument("--previous", type=Path, help="critic.json of the run to compare with")
    p.add_argument("--maps", default="")
    p.add_argument("--per-drive", type=int, default=3, help="frames shown of each drive")
    p.add_argument("--model", default="sonnet")
    p.add_argument("--claude", default="claude")
    p.add_argument("--jobs", type=int, default=2, help="maps looked at at the same time")
    p.add_argument("--timeout", type=int, default=600, help="seconds allowed per map")
    a = p.parse_args()
    wanted = {m for m in a.maps.split(",") if m}
    folders = sorted(d for d in a.views.iterdir() if d.is_dir() and (not wanted or d.name in wanted))
    if not folders:
        sys.exit("no map folders in %s" % a.views)
    light = "day"
    try:
        light = json.loads((a.views.parent / "views.json").read_text()).get("light", "day")
    except (OSError, ValueError):
        pass
    with concurrent.futures.ThreadPoolExecutor(a.jobs) as pool:
        results = dict(zip((d.name for d in folders), pool.map(lambda d: look(d.name, d.resolve(), a, light), folders)))
    for name, e in results.items():
        print("%s: %s" % (name, "marks %s, %d faults" % (" ".join(str(e["marks"][k]) for k in MARKS), len(e["faults"]))
                          if "marks" in e else "FAILED: " + " ".join(e["error"].split())[:160]), flush=True)
    done = [e for e in results.values() if "marks" in e]
    report = {"date": datetime.datetime.now().strftime("%Y-%m-%d %H:%M"), "views": str(a.views), "model": a.model,
              "light": light, "maps": results,
              "mean": {k: sum(e["marks"][k] for e in done) / len(done) for k in MARKS} if done else {}}
    previous = None
    if a.previous and a.previous.exists():
        previous = json.loads(a.previous.read_text())
    a.out.mkdir(parents=True, exist_ok=True)
    (a.out / "critic.json").write_text(json.dumps(report, indent=1))
    (a.out / "critic.md").write_text(markdown(report, previous))
    print(a.out / "critic.md")
    return 0 if done else 1


if __name__ == "__main__":
    sys.exit(main())
