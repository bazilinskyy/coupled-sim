#!/bin/bash
# Renders the scenes of the README's pictures (ReadmeFiles/*.jpg) with the smoke test in batch mode; then
# Tools/readme_pictures.py puts them together into the pictures.
#
# Usage: Tools/readme_pictures.sh [-p PROJECT] [-o OUTDIR] [NAME ...]
#   PROJECT  the Unity project (default: the folder above this script). It must not be open in an editor.
#   OUTDIR   where the renders go (default: PROJECT/ReadmeRenders, not to be committed): OUTDIR/r-RUN/ holds
#            view0.png, view1.png, ... (the -smokeShot cameras, in order) and camera*_Camera.png (the
#            participants' own cameras); OUTDIR/r-RUN.log is Unity's log of that run.
#   NAME     pictures whose runs to render (world or world.jpg); none: all of them.
# Then:  python3 Tools/readme_pictures.py OUTDIR [ReadmeFiles] [NAME ...]
#
# Unity: $UNITY, or the Unity Hub's install of the version in ProjectSettings/ProjectVersion.txt.
# NET_PORT=7781 (optional): another UDP port, to run a second copy at the same time in another clone.
#
# Slow: every run starts Unity and loads the town or a city map before its pictures are taken: 1-3 minutes for
# the town, 3-10 minutes for a city map (more the first time a map is built). All 84 runs take about 6-8 hours;
# name the pictures you need. Renders differ a little from run to run (traffic, pedestrians, animals, timing):
# look at every picture before committing it, and render again or adjust the shot when something is in the way.
# Pictures without a recipe here (made by hand): shared_car.jpg (a host and a client in one car),
# dashboard.jpg (experimenter dashboard screenshot), thumbnail_demo_video.jpg, the top row of
# detailed_vehicles.jpg (kept from the committed picture); editor screenshots: Tools/readme_screenshots.sh.

PROJECT=$(cd "$(dirname "$0")/.." && pwd) || exit 1
OUT=
while getopts "p:o:h" o; do
  case $o in
    p) PROJECT=$(cd "$OPTARG" && pwd) || exit 1 ;;
    o) OUT=$OPTARG ;;
    *) sed -n '2,13p' "$0" | sed 's/^# \{0,1\}//'; exit 2 ;;
  esac
done
shift $((OPTIND - 1))
OUT=${OUT:-$PROJECT/ReadmeRenders}
mkdir -p "$OUT" && OUT=$(cd "$OUT" && pwd) || exit 1

if [ -z "$UNITY" ]; then
  V=$(sed -n 's/^m_EditorVersion: *//p' "$PROJECT/ProjectSettings/ProjectVersion.txt" | tr -d '\r')
  for U in "/Applications/Unity/Hub/Editor/$V/Unity.app/Contents/MacOS/Unity" \
           "$HOME/Unity/Hub/Editor/$V/Editor/Unity" \
           "/c/Program Files/Unity/Hub/Editor/$V/Editor/Unity.exe" \
           "C:/Program Files/Unity/Hub/Editor/$V/Editor/Unity.exe"; do
    [ -x "$U" ] && UNITY=$U && break
  done
fi
[ -x "$UNITY" ] || { echo "Unity ${V:-$UNITY} not found: set UNITY=/path/to/Unity" >&2; exit 1; }
if command -v pgrep >/dev/null && pgrep -f "projectPath $PROJECT( |$)" >/dev/null; then
  echo "$PROJECT is open in Unity: close it first" >&2; exit 1
fi

PICTURES=" agents aerial_photos animals building_walls city_maps city_maps_3dbag city_night citygml_newyork_montreal
 cyclist detailed_vehicles drones ehmi_designs facade_styles graphics_overview highway_a270 highway_hudson_us36
 incar_displays instrument_cluster live_reflections night_view night_windows opendrive_gridtown openscenario_video
 overview pedestrian_group pedestrians real_world_data replay response_panel right_hand_drive road_details
 road_surfaces snow_wind take_over_request tokyo_plateau traffic_lights_map traffic_signs traffic_turn_arrows
 vehicle_range weather windshield_ehmi world "
PICTURES=$(echo $PICTURES); PICTURES=" $PICTURES "
WANT=" "
for a in "$@"; do
  a=${a%.jpg}; a=${a##*/}
  [[ "$PICTURES" == *" $a "* ]] || { echo "no recipe for $a; pictures:$PICTURES" >&2; exit 2; }
  WANT="$WANT$a "
done
DONE=" "

# unity RUN ARGS...: one batch-mode run; its pictures in OUT/r-RUN, its log in OUT/r-RUN.log
unity() {
  local name=$1 t0=$SECONDS; shift
  rm -rf "$OUT/r-$name"; rm -f "$PROJECT/Library/EditorInstance.json"   # left behind by a crashed run
  "$UNITY" -batchmode -projectPath "$PROJECT" ${NET_PORT:+-netPort "$NET_PORT"} "$@" -logFile "$OUT/r-$name.log" < /dev/null > /dev/null
  echo "== $name: $(ls "$OUT/r-$name" 2>/dev/null | grep -c png) png, $(grep -c Exception "$OUT/r-$name.log" 2>/dev/null) exceptions, $((SECONDS - t0)) s"
}

# smoke RUN EXP MAP TIME WEATHER ROLE SECONDS SHOTS [more arguments]: a SmokeTest.Run (Assets/Editor/SmokeTest.cs)
#   EXP the experiment (0 the town, 4 the city maps); MAP a city map, or - for the experiment's own scene;
#   WEATHER the weather, then more ;key=value parameters; ROLE the participant's role; SECONDS how long it runs
#   (gN: N seconds of game time, -smokeGameSeconds, so a slow PC shows the same moment; real time is capped at 8N + 60 s);
#   SHOTS -smokeShot (chase, front, rel:x,y,z,yaw,pitch[,fov] from the participant, at:x,y,z,yaw,pitch[,fov],
#   near:Name[,dist], lineup, cluster, ...). With a duplicated argument the first one counts.
smoke() {
  local name=$1 exp=$2 map=$3 time=$4 weather=$5 role=$6 secs=$7 shots=$8; shift 8
  local params="time=$time;weather=$weather"; [ "$map" != - ] && params="map=$map;$params"
  local limit=(-smokeSeconds "$secs")
  [ "${secs#g}" != "$secs" ] && limit=(-smokeGameSeconds "${secs#g}" -smokeSeconds $(( ${secs#g} * 8 + 60 )))
  unity "$name" -executeMethod SmokeTest.Run -smokeStartTimeout 900 "${limit[@]}" -smokeExperiment "$exp" \
    -smokeRole "$role" -smokeParams "$params" -smokeShot "$shots" -smokeOut "$OUT/r-$name" "$@"
}

# replay RUN EXP MAP ...: drives as smoke RUN-src does, then replays that drive's log (ReplayTest.Run): RUN/replay0..2.png
replay() {
  local name=$1; shift
  touch "$OUT/.start-$name"
  smoke "$name-src" "$@"
  local log=$(find "$PROJECT/ExperimentLogs" -maxdepth 1 -name 'HostLog-*.binLog' -newer "$OUT/.start-$name" 2>/dev/null | sort | tail -1)
  rm -f "$OUT/.start-$name"
  [ -n "$log" ] || { echo "== $name: $name-src wrote no drive log"; return; }
  unity "$name" -executeMethod ReplayTest.Run -replay "$log" -replayShots "$OUT/r-$name"
}

# video RUN ARGS...: unity RUN ARGS, then the frames the video export kept (ExperimentLogs/Videos/*) into OUT/r-RUN
video() {
  local name=$1; shift
  touch "$OUT/.start-$name"
  unity "$name" "$@"
  find "$PROJECT/ExperimentLogs/Videos" -mindepth 1 -maxdepth 1 -type d -newer "$OUT/.start-$name" 2>/dev/null |
    while read -r d; do mkdir -p "$OUT/r-$name" && cp -R "$d" "$OUT/r-$name/"; done
  rm -f "$OUT/.start-$name"
}

# R PICTURES HOW RUN ...: render RUN (once) when one of PICTURES (comma-separated) is wanted
R() {
  local pics=$1 p; shift
  if [ "$WANT" != " " ]; then
    for p in ${pics//,/ }; do [[ "$WANT" == *" $p "* ]] && break; p=; done
    [ -n "$p" ] || return 0
  fi
  [[ "$DONE" == *" $2 "* ]] && return 0
  DONE="$DONE$2 "
  "$@"
}

CAR="-driverCar ToyotaCorolla"
AV="automation=TrafficModel;avSpeed=30;animals=0"
EH="at:-84,1.6,61.3,265,3;at:-80,1.6,61.3,266,2;at:-86,1.6,60.8,262,4,50"
XOSC="$PROJECT/Assets/StreamingAssets/Scenarios/CrossingPedestrian.xosc"

# picture(s)                                  how    run              EXP MAP        TIME  WEATHER                      ROLE SEC SHOTS [more]
# agents.jpg: people and riders, animals, lined up on Delft's Markt
R agents                                      smoke  lu-agents        4 Delft     11:00 Clear 0 6 "lineup" -smokeLineup ped:Male_Child_01,ped:Female_Adult_01,ped:Male_Adult_05,ped:Business_Male_01,Bicycle,RaceBicycle,EScooter,Moped -smokeLineupAngle 60 -smokeLineupAt 2,34,50 -smokeShotSize 3200x1800
R agents                                      smoke  lu-animals       4 Delft     15:30 Clear 0 6 "lineup" -smokeLineup animal:Pigeon,animal:Cat,animal:Dog,animal:Husky,animal:Fox,animal:Deer,animal:Horse -smokeLineupAngle 60 -smokeLineupAt 2,34,50 -smokeShotSize 3200x1800
# aerial_photos.jpg: Delft without and with the aerial photo, Barcelona from above and at eye level
R aerial_photos                               smoke  aer-delft-off    4 Delft     11:00 Clear 0 5 "rel:0,60,-60,0,40" $CAR -noAerial
R aerial_photos                               smoke  aer-delft        4 Delft     11:00 Clear 0 5 "rel:0,60,-60,0,40" $CAR
R aerial_photos                               smoke  aer-bcn          4 Barcelona 11:00 Clear 0 5 "rel:0,120,-160,0,35,60;rel:0,1.7,0,30,-3,70" $CAR
# animals.jpg: dog, cat and fox in Ghent
R animals                                     smoke  animals-ghent    4 Ghent     11:00 "Clear;animals=4;animalMix=Dog:1" 1 10 "animal:Dog"
R animals                                     smoke  animals-ghent2   4 Ghent     11:00 "Clear;animals=8;animalMix=Dog:1,Cat:1,Fox:1" 1 12 "animal:Cat;animal:Fox;animal:Dog"
# building_walls.jpg (with facade_styles.jpg, real_world_data.jpg): London and Delft walls
R building_walls,facade_styles                smoke  facade-london    4 London    11:00 Clear 0 5 "rel:0,1.7,0,25,-12,60;rel:4,1.7,6,90,-10,65;rel:0,1.7,-2,30,-10,60;rel:-2,1.7,8,-40,-10,60;rel:1,1.7,12,20,-8,60" -driverCar ToyotaCorolla
R building_walls,real_world_data              smoke  rwd-groundfloor  4 Delft     11:00 Clear 0 5 "rel:-2,1.7,-6,25,-3,60" $CAR
# city_maps.jpg: Eindhoven, Tokyo, New York, Sydney from above
R city_maps                                   smoke  cm-Eindhoven     4 Eindhoven 11:00 Clear 0 5 "rel:0,95,-150,0,30"
R city_maps                                   smoke  cm-Tokyo         4 Tokyo     11:00 Clear 0 5 "rel:0,70,-150,0,22;rel:0,160,-220,0,32;rel:0,200,-150,0,45"
R city_maps                                   smoke  cm-NewYork       4 NewYork   11:00 Clear 0 5 "rel:30,95,-150,0,35;rel:0,230,-260,0,40;rel:0,300,-200,0,50"
R city_maps                                   smoke  cm-Sydney        4 Sydney    11:00 Clear 0 5 "rel:0,95,-150,0,30"
# city_maps_3dbag.jpg: Delft from above and a street; bicycle racks and a street in Eindhoven
R city_maps_3dbag                             smoke  bag-delft        4 Delft     11:00 Clear 0 5 "rel:0,70,-90,0,35;rel:-3,1.7,5,140,8" $CAR
R city_maps_3dbag                             smoke  shelter-delft    4 Delft     11:00 Clear 1 6 "near:Bus shelters,8;near:Bus shelters,12"
R city_maps_3dbag                             smoke  bag-ein-stop     4 Eindhoven 11:00 Clear 1 6 "near:Bus shelters,10;near:Bicycle racks,8;near:Bicycle racks,5"
# city_night.jpg: New York and Sydney at night
R city_night                                  smoke  night-ny         4 NewYork   22:30 Clear 1 6 "front;rel:0,1.7,0,0,2;chase"
R city_night                                  smoke  night-sydney     4 Sydney    22:00 Clear 0 6 "chase;front" $CAR
# citygml_newyork_montreal.jpg
R citygml_newyork_montreal                    smoke  citygml-ny       4 NewYork   11:00 Clear 0 6 "chase;rel:0,25,-40,0,20;rel:0,1.7,0,0,10,70;rel:0,60,-90,0,30" $CAR
R citygml_newyork_montreal                    smoke  citygml-mtl      4 Montreal  11:00 Clear 0 6 "chase;rel:0,25,-40,0,20" $CAR
# cyclist.jpg (with overview.jpg): riding in Ghent
R cyclist,overview                            smoke  bike-ghent       4 Ghent     11:00 Clear 2 g8 "chase;front;rel:0,1.6,-4,0,8;rel:-1.5,1.7,6,160,6" -smokeRide 0.6,0
# detailed_vehicles.jpg (bottom row; the top row is kept from the committed picture): Corolla and DAF driver views, the bus from above
R detailed_vehicles                           smoke  drv-corolla      4 Eindhoven 11:00 Clear 0 6 "chase" $CAR -smokeDrive 4
R detailed_vehicles                           smoke  drv-daf          4 Eindhoven 11:00 Clear 0 6 "chase" -driverCar DafXF95 -smokeDrive 4
R detailed_vehicles                           smoke  bus-top          4 Eindhoven 11:00 Clear 0 9 "rel:-6,24,-2,0,75,60" -driverCar ArticulatedBus -smokeDrive 4 -smokeSteer -0.8
# drones.jpg: the swarm, the delivery drone and a swarm drone over Delft
R drones                                      smoke  drone1           4 Delft     10:30 "Clear;droneSwarm=10" 6 14 "aidrone:Swarm;aidrone:Delivery;aidrone:Patrol;aidrone:3;rel:0,2,-6,0,5,75" -smokeFly 0.25,0.06,0.55,0 -droneView chase
R drones                                      smoke  drone2           4 Delft     10:30 "Clear;droneSwarm=10" 6 150 "aidrone:Delivery;aidrone:Swarm;aidrone:Swarm:1" -smokeShotSize 1920x1080
# ehmi_designs.jpg: four eHMI designs on the automated car, seen from the kerb (the town)
R ehmi_designs                                smoke  eh3-hood         0 -         11:00 "Clear;$AV;ehmiDesign=LightBarCyan@Hood" 1 8 "$EH" -ehmiState WALK
R ehmi_designs                                smoke  eh3-top          0 -         11:00 "Clear;$AV;ehmiDesign=TextWalk@Top" 1 8 "$EH" -ehmiState WALK
R ehmi_designs                                smoke  eh3-bumper       0 -         11:00 "Clear;$AV;ehmiDesign=DirectionalChevrons@Bumper" 1 8 "$EH" -ehmiState WALK
R ehmi_designs                                smoke  eh3-road         0 -         11:00 "Clear;$AV;ehmiDesign=RoadProjection@Road" 1 8 "$EH" -ehmiState WALK
# facade_styles.jpg (with facade-london above): Delft façades
R facade_styles                               smoke  facade-delft     4 Delft     11:00 Clear 0 5 "rel:4,1.6,3,-75,-4,55;rel:-6,1.7,-4,30,0;rel:0,1.7,4,70,-8,60" -driverCar ToyotaCorolla
# graphics_overview.jpg (with real_world_data.jpg): Barcelona and Delft from above, Ghent, Eindhoven at night
R graphics_overview,real_world_data           smoke  gfx-aer-bcn      4 Barcelona 11:00 Clear 0 5 "rel:0,120,-160,30,35,60;rel:0,1.7,0,30,-3,70"
R graphics_overview                           smoke  gfx-aer-delft    4 Delft     11:00 Clear 0 5 "rel:0,60,-60,0,40"
R graphics_overview                           smoke  gfx-ghent        4 Ghent     11:00 Clear 0 6 "rel:-1.5,1.2,-5,0,15;rel:0,1.7,0,-35,-5,70;rel:1.5,1.3,-5.5,-8,14" $CAR
R graphics_overview                           smoke  gfx-ein-night    4 Eindhoven 23:00 Clear 0 7 "chase;front" $CAR -smokeDrive 4
# highway_a270.jpg: the A270 near Eindhoven on autopilot
R highway_a270                                smoke  hw-a270          4 Eindhoven 10:30 "PartlyCloudy;start=51.4603,5.5592,71;destination=51.4741,5.6235" 0 g70 "chase;rel:-4,1.0,-1,-25,0;rel:0,120,-160,0,35;front;rel:-3,1.8,6,155,4;rel:4,1.5,-6,20,3" $CAR -autopilot -smokeUntilKmh 90
# highway_hudson_us36.jpg: the Hudson Parkway (New York) and US-36 (Boulder) on autopilot
R highway_hudson_us36                         smoke  hw-hudson        4 NewYork   11:00 "Clear;start=40.770077,-73.994505,27;destination=40.811126,-73.966834" 0 g70 "chase;front" $CAR -autopilot -smokeUntilKmh 70
R highway_hudson_us36                         smoke  hw-us36          4 Boulder   10:30 "Clear;start=39.980965,-105.222687,118;destination=39.962811,-105.178607" 0 g70 "chase" $CAR -autopilot -smokeUntilKmh 90
# incar_displays.jpg (with take_over_request.jpg): HUD and centre screen in the automated car, and a take-over request (the town)
R incar_displays                              smoke  disp-b           0 -         11:00 "Clear;animals=0;automation=TrafficModel;avSpeed=30" 1 10 "chase" -hud HudSpeed -centreScreen CentreScreen
R incar_displays,take_over_request            smoke  tor-b            0 -         11:00 "Clear;animals=0;automation=TrafficModel;avSpeed=30;takeOverAt=10" 1 12 "chase" -hud HudSpeed -centreScreen CentreScreen
# instrument_cluster.jpg: the Corolla's live cluster close up and the driver's view, in Eindhoven
R instrument_cluster                          smoke  cluster2         4 Eindhoven 11:00 Clear 0 6.3 "cluster;cluster:0.45,0.3" $CAR -inCarMessages Example -hud HudSpeed -smokeDrive 9
# live_reflections.jpg: Delft at night in light rain without and with live reflections
R live_reflections                            smoke  refl-off         4 Delft     23:00 LightRain 0 7 "chase;rel:0.5,1.9,-6.5,0,6" $CAR -liveReflections 0
R live_reflections                            smoke  refl-on          4 Delft     23:00 LightRain 0 7 "chase;rel:0.5,1.9,-6.5,0,6" $CAR
# night_view.jpg: the town at night
R night_view                                  smoke  town-night       0 -         22:30 Clear 0 6 "front;chase;rel:-4,1.7,-6,30,2,60;rel:4,1.7,4,-140,3,60;rel:0,1.7,10,180,2,60;rel:-6,1.7,2,-60,2,60"
# night_windows.jpg: Delft at night
R night_windows                               smoke  nightwin-delft   4 Delft     23:30 Clear 0 6 "chase;rel:0,60,-60,0,40" $CAR
# opendrive_gridtown.jpg: GridTown from above and closer
R opendrive_gridtown                          smoke  grid1            4 GridTown.net.xml.gz 11:00 Clear 0 6 "rel:0,70,-110,0,30;rel:0,40,-60,0,25;chase"
# openscenario_video.jpg: four frames of the CrossingPedestrian scenario's video (the town)
R openscenario_video                          video  xosc -executeMethod SmokeTest.Run -smokeSeconds 19 -smokeExperiment 0 -smokeRole 0 -smokeParams animals=0 -openscenario "$XOSC" -videoCams "g=-26.3,1.7,16.8,-140,3,45" -videoSeconds 16 -videoStart 0.5 -videoFps 5 -videoKeepFrames -videoSize 960x540 -videoAudio 0 -smokeOut "$OUT/r-xosc"
# overview.jpg (with bike-ghent above; rain-london also in snow_wind.jpg)
R overview                                    smoke  ov-ein           4 Eindhoven 11:00 Clear 0 g8 "chase;rel:-3,1.6,5,150,4" $CAR -smokeDrive 4
R overview                                    smoke  ov-tokyo         4 Tokyo     10:00 "Clear;start=35.65930,139.70060,330" 0 g7 "chase;rel:0,12,-25,0,20;rel:-3,1.6,5,150,4" $CAR -smokeDrive 3
R overview,snow_wind                          smoke  rain-london      4 London    15:00 HeavyRain 0 g6 "chase;front" $CAR
R overview                                    smoke  night-bcn        4 Barcelona 22:00 Clear 0 g6 "chase;front;rel:-3,1.7,4,150,5" $CAR
R overview                                    smoke  ov-bus           4 Eindhoven 11:00 Clear 0 g9 "chase;rel:0,14,-20,0,25" -driverCar ArticulatedBus -smokeDrive 4
# pedestrian_group.jpg: a participant with three companions in Delft
R pedestrian_group                            smoke  pedgroup         4 Delft     11:00 Clear 1 11 "rel:0.6,2.0,-5.5,-30,10;rel:3,1.7,4,-140,5;rel:-2,2.0,-6,25,8;rel:2,2.2,-7,-15,10" -companions "follow:-1.2,0;cross:1.4,0.4,3;hesitate:1.6,0,2"
# pedestrians.jpg: the fourteen pedestrians lined up on Delft's Markt
R pedestrians                                 smoke  peds             4 Delft     11:00 Clear 0 6 "lineup;lineupside" -smokeLineup ped:Female_Child_01,ped:Male_Child_01,ped:Female_Adult_01,ped:Female_Adult_04,ped:Female_Adult_08,ped:Female_Adult_12,ped:Claudia,ped:Male_Adult_02,ped:Male_Adult_05,ped:Male_Adult_09,ped:Male_Adult_14,ped:Business_Male_01,ped:Eric,ped:BlueSuit -smokeLineupAngle 75 -smokeLineupAt 2,34,50 -smokeShotSize 3200x1800
# real_world_data.jpg (with traffic_signs.jpg; and gfx-aer-bcn, rwd-groundfloor above)
R real_world_data,traffic_signs               smoke  rwd-signs2       4 Eindhoven 11:00 Clear 1 5 "sign:SpeedLimit:1;sign:SpeedLimit:2;sign:SpeedLimit:3;sign:CyclePath:1;sign:CyclePath:2;sign:NoEntry:1;sign:NoEntry:2"
R real_world_data                             smoke  rwd-ein-top      4 Eindhoven 11:00 Clear 0 5 "rel:0,90,-110,0,40"
R real_world_data                             smoke  rwd-wellington   4 Wellington 11:00 Clear 0 5 "rel:-40,120,-250,0,20,60"
R real_world_data                             smoke  rwd-delft-night  4 Delft     23:00 Clear 0 6 "rel:-2,1.7,-6,25,-3,60" $CAR
# replay.jpg: a 60 s drive in Delft on autopilot, replayed: from behind and the driver's view
R replay                                      replay replay           4 Delft     11:00 Clear 0 g60 "chase" $CAR -autopilot 40
# response_panel.jpg: the response button and slider in Montreal
R response_panel                              smoke  response-montreal 4 Montreal 11:00 Clear 0 6 "chase" $CAR -response button,slider
# right_hand_drive.jpg: London, outside and the driver's view
R right_hand_drive                            smoke  rhd-london       4 London    11:00 Clear 0 6 "chase;rel:2.5,1.5,-2.5,-150,5" $CAR
# road_details.jpg: a London street dry, wet cobbles in Ghent in rain, Ghent at night
R road_details                                smoke  rdp-dry          4 London    14:00 "Clear;animals=0" 1 5 "at:-39.13,1.4,-103.67,196.9,15.6;at:-38.2,1.6,-100.6,196.9,12"
R road_details                                smoke  rd-rain-Ghent    4 Ghent     14:00 "LightRain;animals=0" 1 6 "near:Puddles,3;near:Puddles,5;near:Manhole covers,4"
R road_details                                smoke  rd-night-Ghent   4 Ghent     22:00 "Clear;animals=0" 0 7 "front;chase" $CAR -smokeDrive 4
# road_surfaces.jpg: Delft and Ghent streets
R road_surfaces                               smoke  surf-delft       4 Delft     11:00 Clear 0 5 "rel:0,1.6,-6,0,15;rel:0,1.8,-9,0,10" $CAR
R road_surfaces                               smoke  surf-ghent       4 Ghent     11:00 Clear 0 5 "rel:0,1.6,-6,0,15;rel:1.5,1.4,-3,10,25;rel:0,1.8,-9,0,10;rel:2.5,1.2,3,-30,35;rel:0,1.4,6,0,30" $CAR
# snow_wind.jpg (with rain-london above): snow in Delft and London
R snow_wind                                   smoke  snow-delft       4 Delft     13:00 HeavySnow 0 7 "chase" $CAR
R snow_wind                                   smoke  snow-london      4 London    13:00 HeavySnow 0 7 "chase;rel:0,30,-20,0,45;front;rel:-3,1.7,5,150,5" $CAR
# take_over_request.jpg: tor-b, under incar_displays.jpg
# tokyo_plateau.jpg: Tokyo's PLATEAU buildings
R tokyo_plateau                               smoke  tokyo-plateau    4 Tokyo     10:00 "Clear;start=35.65930,139.70060,330" 0 6 "rel:0,40,-60,0,25;chase;rel:0,80,-120,0,30;rel:0,1.7,0,0,8,70" $CAR
# traffic_lights_map.jpg: traffic lights in Eindhoven, Barcelona and London
R traffic_lights_map                          smoke  sig-ein          4 Eindhoven 11:00 Clear 0 7 "signal:1;signaltop:1;signal:3;signal:4;signaltop:3;arrow:0;arrow:1;signal:0" $CAR
R traffic_lights_map                          smoke  sig-bcn          4 Barcelona 11:00 Clear 0 7 "signal:1;signal:5" $CAR
R traffic_lights_map                          smoke  sig-lon          4 London    11:00 Clear 0 7 "signal:2;signal:5" $CAR
# traffic_signs.jpg: rwd-signs2, under real_world_data.jpg
# traffic_turn_arrows.jpg: arrow lenses close up, and from above
R traffic_turn_arrows                         smoke  sig-arrow        4 Eindhoven 11:00 Clear 0 7 "arrow:0;signaltop:4" $CAR -smokeShotSize 3200x1800
# vehicle_range.jpg: the cars and the trucks and buses parked at an angle on Delft's Markt
R vehicle_range                               smoke  vr-cars1         4 Delft     15:30 Clear 0 6 "lineup" -smokeLineup SmartCommon,HatchbackCommon,ToyotaCorolla,LandRoverDefender,KenneySedan,KenneySedanSports -smokeLineupAngle 65 -smokeLineupAt -8.9,25.6,50 -smokeShotSize 3200x1800
R vehicle_range                               smoke  vr-cars2         4 Delft     15:30 Clear 0 6 "lineup" -smokeLineup KenneyHatchbackSports,KenneySuv,KenneySuvLuxury,KenneyTaxi,KenneyPolice -smokeLineupAngle 65 -smokeLineupAt -8.9,25.6,50 -smokeShotSize 3200x1800
R vehicle_range                               smoke  vr-trucks1       4 Delft     15:30 Clear 0 6 "lineup" -smokeLineup KenneyVan,KenneyAmbulance,KenneyDelivery,KenneyDeliveryFlat,KenneyTruck,KenneyTruckFlat -smokeLineupAngle 60 -smokeLineupAt -8.9,25.6,50 -smokeShotSize 3200x1800
R vehicle_range                               smoke  vr-trucks2       4 Delft     15:30 Clear 0 6 "lineup" -smokeLineup KenneyGarbageTruck,KenneyFireTruck,BoxTruck,DafXF95,ArticulatedBus -smokeLineupAngle 60 -smokeLineupAt -8.9,25.6,50 -smokeShotSize 3200x1800
# weather.jpg: Delft in five weathers
R weather                                     smoke  wx-Clear         4 Delft     13:00 Clear 0 6 "chase" $CAR
R weather                                     smoke  wx-Overcast      4 Delft     13:00 Overcast 0 6 "chase" $CAR
R weather                                     smoke  wx-HeavyRain     4 Delft     13:00 HeavyRain 0 6 "chase" $CAR
R weather                                     smoke  wx-Fog           4 Delft     13:00 Fog 0 6 "chase" $CAR
R weather                                     smoke  wx-Night         4 Delft     23:00 Clear 0 6 "chase" $CAR
# windshield_ehmi.jpg: an eHMI on the windscreen, from the driver's seat (the town)
R windshield_ehmi                             smoke  ws5              0 -         11:00 "Clear;ehmiDesign=TextWalk@Windshield" 1 g4 "rel:-0.33,1.3,-0.4,0,6,62;rel:-0.33,1.35,-0.35,0,8,60;rel:-0.3,1.28,-0.45,0,5,66;rel:-0.33,1.4,-0.3,0,10,58" -ehmiState WALK -smokeShotSize 2936x1362
# world.jpg: the town from above
R world                                       smoke  world2           0 -         11:00 Clear 0 6 "rel:0,90,-120,0,35;rel:40,60,40,200,40"

echo "renders in $OUT; next: python3 Tools/readme_pictures.py \"$OUT\""
