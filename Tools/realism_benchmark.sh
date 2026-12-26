#!/bin/bash
# Realism benchmark, images: renders the dashcam views of every map (Tools/realism_views.py) on this workstation, on
# GitHub's master, and compares them with the real frames (Tools/realism_images.py) here or on another machine.
#   bash Tools/realism_benchmark.sh [--maps Ghent,Tokyo] [other options of realism_views.py render]
#   LIGHT=night bash Tools/realism_benchmark.sh ...      (the night drives, against the real night frames)
# env: LIGHT (day, the default, or night), BRANCH (default master), BENCH (checkout, default ~/repos/coupled-sim-bench), UNITY (editor), OUT (default ~/realism-views),
#      REALISM_LOCKS=1 to share the GPU locks of lin5080 (~/lin5080-gate.lock, ~/lin5080-editor.lock),
#      METRICS (ssh name of the machine with the real frames and the Python environment; empty: this one),
#      METRICS_DIR (there: real/ with the day frames, real-night/ with the night ones, .venv, hf; default ~/realism-bench)
# The report of a day is OUT/DATE/report.md (and report.json), with the changes since the report before it. Night runs
# are kept apart (OUT/night/DATE, runs-night/DATE where the frames are), each report compared with the night before's.
BENCH=${BENCH:-$HOME/repos/coupled-sim-bench}; OUT=${OUT:-$HOME/realism-views}
UNITY=${UNITY:-$HOME/unity/6000.6.9f1/Editor/Unity}; DIR=${METRICS_DIR:-realism-bench}
LIGHT=${LIGHT:-day}
case $LIGHT in day) SUF="";; night) SUF="-night";; *) echo "LIGHT is day or night"; exit 2;; esac
mkdir -p "$OUT"; cd "$BENCH" || exit 1
# (one lock for both: they drive the same checkout)
exec 7>"$OUT/.running"; flock -n 7 || { echo "$(date) still running"; exit 0; }
videos=$OUT
[ "$LIGHT" = night ] && OUT=$OUT/night && mkdir -p "$OUT"
git fetch -q https://github.com/bazilinskyy/coupled-sim.git "${BRANCH:-master}" && git checkout -q -f --detach FETCH_HEAD || exit 1
git clean -qfd Assets >/dev/null
export DISPLAY=${DISPLAY:-:1} XAUTHORITY=${XAUTHORITY:-/run/user/$(id -u)/gdm/Xauthority} XDG_RUNTIME_DIR=${XDG_RUNTIME_DIR:-/run/user/$(id -u)}
locks=(); [ -n "$REALISM_LOCKS" ] && locks=(--lock-gate "$HOME/lin5080-gate.lock" --lock-editor "$HOME/lin5080-editor.lock")
day=$(date +%F)
echo "$(date) realism views ($LIGHT) of $(git log --oneline -1)"
python3 Tools/realism_views.py render --project "$BENCH" --unity "$UNITY" --out "$OUT" "${locks[@]}" --light "$LIGHT" "$@"
echo "$(date) rendered, exit $?"
[ -d "$OUT/$day/views" ] || { echo "no views"; exit 1; }

# the comparison: where the real frames are. The report before this one is the newest earlier day's with a report.
before=$(ls -d "$OUT"/20*/ 2>/dev/null | sort | while read -r d; do [ "$(basename "$d")" \< "$day" ] && [ -f "$d/report.json" ] && echo "$d"; done | tail -1)
if [ -n "$METRICS" ]; then
  run() { ssh -o BatchMode=yes "$METRICS" "$@"; }
  run "mkdir -p $DIR/sim/$day$SUF $DIR/runs$SUF/$day" && rsync -a --delete "$OUT/$day/views/" "$METRICS:$DIR/sim/$day$SUF/" || exit 1
  rsync -a Tools/realism_images.py "$METRICS:$DIR/" || exit 1
  [ -n "$before" ] && rsync -a "$before/report.json" "$METRICS:$DIR/runs$SUF/previous.json"
  run "cd $DIR && HF_HOME=\$PWD/hf nice .venv/bin/python realism_images.py --real real$SUF --sim sim/$day$SUF --out runs$SUF/$day ${before:+--previous runs$SUF/previous.json}" > "$OUT/$day/compare.log" 2>&1
  status=$?
  rsync -a "$METRICS:$DIR/runs$SUF/$day/report.md" "$METRICS:$DIR/runs$SUF/$day/report.json" "$OUT/$day/" 2>/dev/null
else
  cd "$HOME/$DIR" 2>/dev/null || cd "$DIR" || exit 1
  HF_HOME=$PWD/hf nice .venv/bin/python "$BENCH/Tools/realism_images.py" --real "real$SUF" --sim "$OUT/$day/views" --out "runs$SUF/$day" ${before:+--previous "$before/report.json"} > "$OUT/$day/compare.log" 2>&1
  status=$?
  cp "runs$SUF/$day/report.md" "runs$SUF/$day/report.json" "$OUT/$day/" 2>/dev/null
fi
# the drives' videos: a month (the frames and reports stay)
find "$videos" -mindepth 3 -path '*/video/*.mp4' -mtime +30 -delete 2>/dev/null
echo "$(date) compared, exit $status"; [ -f "$OUT/$day/report.md" ] && cat "$OUT/$day/report.md"
exit $status
