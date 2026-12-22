#!/bin/bash
# Nightly realism check (Tools/realism_check.py) on a workstation, on GitHub's master, in a checkout of its own.
# cron (a copy, as the checkout changes under a running script), e.g.:
#   30 2 * * * cp ~/repos/coupled-sim-night/Tools/realism_nightly.sh ~/realism/nightly.sh && REALISM_LOCKS=1 bash ~/realism/nightly.sh >> ~/realism/cron.log 2>&1
# env: BRANCH (default master), NIGHT (checkout, default ~/repos/coupled-sim-night), UNITY (editor), OUT (reports, default ~/realism),
#      REALISM_LOCKS=1 to share the GPU locks of lin5080 (~/lin5080-gate.lock, ~/lin5080-editor.lock)
NIGHT=${NIGHT:-$HOME/repos/coupled-sim-night}; OUT=${OUT:-$HOME/realism}
UNITY=${UNITY:-$HOME/unity/6000.6.9f1/Editor/Unity}
mkdir -p "$OUT"; cd "$NIGHT" || exit 1
exec 7>"$OUT/.running"; flock -n 7 || { echo "$(date) still running"; exit 0; }
git fetch -q https://github.com/bazilinskyy/coupled-sim.git "${BRANCH:-master}" && git checkout -q -f --detach FETCH_HEAD || exit 1
git clean -qfd Assets >/dev/null
export DISPLAY=${DISPLAY:-:1} XAUTHORITY=${XAUTHORITY:-/run/user/$(id -u)/gdm/Xauthority} XDG_RUNTIME_DIR=${XDG_RUNTIME_DIR:-/run/user/$(id -u)}
locks=(); [ -n "$REALISM_LOCKS" ] && locks=(--lock-gate "$HOME/lin5080-gate.lock" --lock-editor "$HOME/lin5080-editor.lock")
echo "$(date) realism check of $(git log --oneline -1)"
python3 Tools/realism_check.py run --project "$NIGHT" --unity "$UNITY" --out "$OUT" "${locks[@]}" "$@"
status=$?
# the smoke runs' own logs and videos in the checkout: a week; the check's logs: a month (the reports stay)
find "$NIGHT/ExperimentLogs" -type f -mtime +7 -delete 2>/dev/null
find "$OUT" -mindepth 2 -name '*.log' -mtime +30 -delete; find "$OUT" -mindepth 2 -maxdepth 2 -type d -mtime +30 -exec rm -rf {} + 2>/dev/null
echo "$(date) done, exit $status"
exit $status
