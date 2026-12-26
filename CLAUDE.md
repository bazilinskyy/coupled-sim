# Working on the coupled simulator with Claude

A Unity 6000.6.9f1 (URP 17, Forward+) simulator for studies with several people in one street: drivers, pedestrians,
riders, automated cars. City maps are built at load time from OpenStreetMap and national data
(`Assets/StreamingAssets/Maps`, catalogue in `Assets/Scripts/Maps/MapCatalog.cs`). The README is the reference for
every feature and option; `docs/` has the guides.

## How a change lands

1. One GitHub issue per feature or fix, one branch from `master` (`feature/…`, `fix/…`, `docs/…`), one pull request
   with "Closes #n". Work in a git worktree of your own when another session may use the main checkout.
2. A change with logic gets an EditMode test that fails without it. A change that shows gets a picture: look at it
   yourself before the pull request (the checklist is below).
3. The README or `docs/` say what the change does, in the same plain words as the text around it.
4. Merge when the tests pass. Never force-push or rewrite history on `master`; no file over 100 MB; no footage or
   pictures that are other people's (the benchmark's real frames stay on the workstations).

## Where things are

| Path | What |
|---|---|
| `Assets/Scripts/Maps` | the map generator (`OsmMapGenerator.*.cs`: roads, lanes, buildings, roofs, trees, signals, bridges), terrain, data per place |
| `Assets/Scripts/Traffic`, `TwoWheelers`, `AIPedestrians`, `TrafficLights` | built-in traffic, riders, crowds and signals; `TrafficCar.cs` holds the driving rules |
| `Assets/Scripts/Environment` | daylight, weather, sound, quality tiers (`EnvironmentController`, `AutoQuality`) |
| `Assets/Scripts/Logging` | data logs, `VideoExport`, replay |
| `Assets/Scripts/Automation` (and `SmokeTest`) | unattended runs from the command line |
| `Assets/Tests/EditMode` | the tests (445); they cannot reference `Assembly-CSharp`, so game classes are called by reflection |
| `Tools/` | Python: map data (`city_data.py`, `terrain_height.py`, …), the nightly check, the realism benchmark |

## Running without the editor window

    Unity -batchmode -projectPath . -executeMethod SmokeTest.Run -smokeExperiment 4 -smokeRole 0 \
      -smokeParams "map=Ghent;time=11:00;weather=Clear" -smokeGameSeconds 60 -smokeSeconds 6000 -autopilot 40 \
      -driverCar ToyotaCorolla -debugTraffic -smokeOut DIR -logFile DIR.log [-smokeShot "chase"] \
      [-videoCams "cam=rel:0,1.3,2.2,0,2,70" -videoStart 8 -videoSeconds 20 -videoAudio 0]

- Of a repeated option the first one counts. `-smokeSeconds` is wall-clock time, `-smokeGameSeconds` game time.
- `start=lat,lon,heading` snaps to the nearest car road and ignores the heading; grep the log for "no route from here".
- The sun is that of 21 June unless `date=MM-DD`: maps south of 25° S need `date=01-20` for trees in leaf.
- `-debugTraffic`, `-debugCar "name,name"`, `-debugCollisions`, `-debugLaneAt x,z` explain what traffic does
  (`docs/traffic-and-crowds.md`). Runs of one commit on one machine give the same counters: a changed counter is the
  code's. Compare two branches on the same machine only.
- Exceptions from `UnityEditor.Search` or OpenXR in a batch log are the editor's, not the simulator's.
- A test that builds a map frees it with `BuiltMap.Free` (memory on the test runner). After a rebase with conflicts,
  compile before pushing.
- Randomness in generated maps is seeded per map and feature, so every run draws the same street.

## Checks that exist

- `Tools/realism_check.py` (nightly): overlaps, falls, long stands, exceptions per scene.
- `Tools/realism_benchmark.sh`: rendered dashcam views against real frames of the same cities; lower KID, a higher
  share of frames that look like their city. Use it to judge a change to the picture, on the maps it touches.
- GitHub runs the EditMode tests for changes to the project (not for documents, `Tools/` or pictures). A red run
  without a failed test is usually the runner (exit code 137, lost communication, a licence clash): read the log,
  run it again.
- `Tools/realism_critic.py`: a model looks at a few rendered frames of each map of a benchmark run, lists what is
  wrong in them and marks buildings, clutter, traffic and light from 1 to 5 (`critic.md`). A single map's
  mark moves by a point between runs of the same drives: read the row of all maps, a map that moves by two points,
  or a fault found twice.

## Looking at a picture or clip before it ships

People in the carriageway or inside walls and poles; vehicles sunk, floating, overlapping, on pavements or against
the lane arrows; holes in the ground, white or untextured surfaces, thin slabs across the view (the camera inside a
building?); the camera against a trunk or pole; wrong-side traffic; the same figure or shopfront many times in one
view; a caption that does not match.

## Dividing work among models

- The session that plans keeps the conclusions; searches, picture audits and well-specified pieces go to subagents,
  which do not need the strongest model: name the model when starting one.
- Pictures: `picture-critic` (Sonnet) agrees with a stronger model on what is wrong in a frame. Haiku raises false
  alarms on pictures: use it for logs and lists only (`log-triage`).
- Python tools and features with a clear specification: Sonnet. Finding the cause of a fault in the traffic rules or
  the map generator: the strongest model, with the debug options above before any guess.
- One Unity run per project copy at a time; give each subagent its own copy and port.
