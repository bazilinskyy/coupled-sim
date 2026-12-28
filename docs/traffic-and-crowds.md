# Traffic and crowds on the city maps

On every city map (`map=...` or `location=lat,lon,...`), the simulator fills the streets with cars, vans, lorries,
buses, cyclists, race cyclists, pedestrians and animals. This page explains how many there are and how to change them.

## How busy a map is

Each density is a base figure for an average city by day. It is multiplied by the city's own factor and by the time of
day's:

| Who | Base (per km) | City factor | Where they go |
|---|---|---|---|
| Vehicles (cars, vans, lorries, buses) | 20 per km of route lane | cars a dashcam sees per minute in the city in [CROWD](https://github.com/crowd-dataset/crowd), against the world's average (0.5-2.5) | the route lanes, nearest the participants first |
| Cyclists | 8 per km of route | the country's cycling: the Netherlands 3, Denmark 2.4, Belgium 1.7, Germany 1.5, Japan 1.6, most others 0.5-1 | the cycle path beside the road where there is one, else near the kerb |
| Pedestrians | 24 per km of pavement | pedestrians a dashcam sees per minute in the city in CROWD, against the world's average (0.25-4) | the pavements, never the carriageway or cycle paths |

CROWD's figures come from the nearest city within 25 km that has at least 5 hours of footage. If there is none, the
country's are used, then the continent's, then the world's. With the base figures, the busiest cities get busier
streets:

| Map | Cars | Pedestrians | Cyclists | From |
|---|---|---|---|---|
| New York | 1.28 | 1.15 | 0.5 | locality New York (1466 h) |
| London | 0.74 | 2.05 | 0.7 | locality London (1179 h) |
| Barcelona | 0.75 | 1.55 | 0.6 | locality Barcelona (47 h) |
| Eindhoven | 0.83 | 0.87 | 3 | locality Eindhoven (171 h) |
| Delft | 0.59 | 0.47 | 3 | locality Delft (6 h) |
| Montreal | 1.03 | 0.55 | 0.6 | locality Montreal (203 h) |
| Sydney | 1.36 | 0.54 | 0.5 | locality Sydney (681 h) |

With `traffic=auto` (the default) and a time of day (`time=HH:MM`), the traffic follows a weekday hour by hour, eased
between the hours (`MapTraffic.HourlyFactors`), against the daytime average:

| Hour | 03 | 06 | 07 | 08 | 10 | 12 | 15 | 17 | 19 | 21 | 23 |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Vehicles | 0.1 | 0.75 | 1.45 | 1.6 | 1 | 1.05 | 1.2 | 1.6 | 0.95 | 0.6 | 0.35 |
| Cyclists | 0.02 | 0.35 | 1.8 | 2.5 | 0.9 | 1.1 | 1.4 | 2.3 | 0.8 | 0.45 | 0.15 |
| Pedestrians | 0.06 | 0.35 | 0.8 | 1.2 | 1.1 | 1.5 | 1.4 | 1.5 | 1.05 | 0.65 | 0.3 |
| Buses | 0 | 0.8 | 1.8 | 1.8 | 1 | 1 | 1.2 | 1.8 | 0.8 | 0.6 | 0.4 |

At night the pedestrians also follow the city's night share in CROWD. When the streets are busy (vehicles above 1.3x,
cyclists above 1.5x), more of them are placed: up to 1.2x the vehicles' cap and 1.5x the cyclists'. Without a time of day
the traffic is `normal`. A preset can be asked for instead (`traffic=`):

| Preset | Vehicles | Cyclists | Pedestrians | Buses |
|---|---|---|---|---|
| `rush` | 1.6x, and 1.2x the cap | 2.5x, and 1.5x the cap | 1.4x | 1.8x |
| `normal` | 1x | 1x | 1x | 1x |
| `night` | 0.4x | 0.3x | the city's night share in CROWD | 0.5x |
| `quiet` | 0.5x | 0.5x | 0.5x | 0.5x |

At most 150 vehicles, 100 cyclists and 100 pedestrians are placed, the nearest to the participants first, none in a
participant's way. With a participant on the autopilot (`-autopilot`, driving, riding or walking), "nearest" also counts
the way it will go in the next 1.2 km, each point as though it were 0.3 m further for every metre to go, so the traffic is
where the participant will be in the next minute, not only where it starts. The participant's car on the autopilot
goes on along another of the map's routes in the same lane before its own ends (`it goes on along` in the log), and stops
only at its `-destination` or where none of them goes on. A cyclist that has ridden more than 260 m away
from every participant is moved back along its own route to where it is 150-220 m from the nearest participant and riding
towards them, at a place with nothing within 12 m and nothing coming there in the next 5 s, so a busy street stays busy. In a city busier than the average one, the caps for vehicles and pedestrians grow with its factor, up
to 1.5 times (New York: 192 vehicles, 115 pedestrians). The log says
what a map got, for example:

```
MapTraffic: densities 25.6 cars, 4.0 cyclists and 27.6 pedestrians per km, 4 % buses, at most 192 vehicles,
100 cyclists, 115 pedestrians (normal; city factors: cars 1.28, pedestrians 1.15, cyclists 0.50, from locality New York)
```

## Changing them

Set any of these as trial parameters in the experiment (for example `map=Eindhoven;time=08:15;traffic=rush;cyclistsPerKm=40`)
or on the command line (for example `-traffic rush -busShare 0.1`):

| Parameter | Meaning | Default |
|---|---|---|
| `traffic` | `auto`, `normal`, `rush`, `night` or `quiet` (see above) | `auto` |
| `mapTraffic` | vehicles per km of lane, used as it is (no city or time factor) | 20 x factors |
| `cyclistsPerKm` | cyclists per km of route, used as it is | 8 x factors |
| `pedestriansPerKm` | pedestrians per km of pavement, used as it is | 24 x factors |
| `busShare` | share of the vehicles that are buses (0-0.5) | 0.04 x preset |
| `raceCyclistShare` | share of the cyclists that are race cyclists (0-1) | 0.1 |
| `maxCars`, `maxCyclists`, `maxPedestrians` | caps on how many are placed, the nearest to the participants (used as they are) | 150, 100, 100, grown in busy cities and at rush hour |
| `crowd` | `0` ignores CROWD: every city as an average one | `1` |
| `time` | `HH:MM`; also picks the `auto` preset | the experiment's |

The same fields are on the `MapTraffic` component (`Assets/Scripts/Traffic/MapTraffic.cs`) for scenes that place it
themselves.

## Who they are

- **Vehicles:** mostly cars, with vans, lorries, taxis, the odd ambulance or police car, and buses by `busShare`. Lorries
  and buses keep to routes whose bends and street widths they fit, with room to pass a car in the oncoming lane; on
  other routes a smaller vehicle takes their place.
- **Cyclists:** city cyclists on the cycle path or near the kerb at about 16 km/h. Race cyclists ride at about 32 km/h on
  the carriageway up to 50 km/h, and on the cycle path in the Netherlands, Belgium and Denmark, where it is compulsory.
  Every bicycle prefab with "Bicycle" in its name is used, so more rider variants can be added as prefabs.
- **Pedestrians:** 14 pedestrian avatars in everyday clothes: women, men, a girl and a boy. Each walks at their age group's speed (adults about
  1.34 m/s, children 1.2, older people 1.05), looks at traffic at crossings and glances at passing vehicles. One adult
  in six walks as an older person.
- **Animals:** by default 12 pigeons, 2 dogs, 2 cats and a fox within 60 m of the first participant (AnimalSpawner).
  `animals=2` doubles them, `animals=0` leaves them out, and `animalMix=Horse:1,Deer:2,Husky:1,Pigeon:8` picks the
  species and counts (Pigeon, Dog, Husky, Cat, Fox, Deer, Horse). They walk, run, eat and flee from vehicles, their
  animations matched to their pace and their feet on the ground; pigeons hop and fly.
  `animalRole=1` gathers them around that role's start (here the pedestrian's), in its sight, instead of the first role's,
  `animalRadius=25` within 25 m of it instead of 60, and `animalAhead=15` 15 m ahead of it, where a participant walking
  or riding off will be (the README's walking video in Boulder: `animalRole=1;animalRadius=30;animalAhead=12`).

## Keeping clear of each other

Every vehicle and rider checks its path before it moves and stops before touching anyone or anything. Drivers indicate
before turns at junctions and lane changes, take turns in streets too narrow for two, and back up out of deadlocks (also when one of the two stands by its rules for the other in its path, not only when both are held by their last check).
A car or van whose lane runs nearer to a post, a wall or a parked car than its own width needs moves over in its lane before it, up
to half a metre and not off the carriageway. In a bend it leaves room for its side, which comes inside its line there.
Pedestrians step round vehicles standing across their way. They wait for a crossing off the carriageway, and where
another carriageway or a turn lane runs beside the one they cross, without an island between, they cross both at once.
One held by something fixed in their way (a parked car behind a crossing) walks round it.
A rider that has stood 5 s for a vehicle that waits for it in turn rides round it, on the side with room (up to 2.2 m
across its path).
Streets, cycle paths and footways that run through a
building (OpenStreetMap's `tunnel=building_passage`, as De Zaale under the TU/e's Atlas) are open, lined with walls and a
ceiling. `-debugCollisions` logs every contact between moving agents, and with fixed objects, as `CollisionAudit:`
lines; a vehicle's box for fixed objects is pitched with it, so on a steep road the ground beside it does not count.
`-debugTraffic` says every second what the participant's car stands for, down the queue to its head
(`participant's queue` lines), and every 10 s which pedestrians stand in a carriageway.
An unattended drive (`SmokeTest.Run` with `-autopilot`) goes on by a tenth of a second of game time every frame, from its
first frame on, however fast the machine renders, so that a busy machine gives the same drive as an idle one
(`-realTime` leaves the step to the clock, to measure the frame rate). A video keeps its own step while it is made. A
session with a participant, or with several, runs in real time as ever.
`-debugRepeat` shows whether two runs of a drive are the same: every second of game time a `RepeatLog:` line with the
number of vehicles, riders, walkers, animals and signal heads and a checksum of their places (to a mm), speeds and
lights. The first line that differs says when the runs part, and which of these part first.
`-debugRepeat FILE` also writes every one of them to that file each frame.
`-debugLaneAt x,z` (or `x,y,z`, with the ground's height there on a hilly map) logs the lane points, the ground seen
and the surfaces under a line across there.

## Checking the traffic every night

`Tools/realism_check.py` runs the scenes of the README's clips (the table in [readme-videos.md](readme-videos.md), at
least 60 s each), and a minute's drive on each map without a clip, as smoke tests with `-debugTraffic` and reports, per scene: frames in which two vehicles overlap, vehicles that fell under their lane or were put over a step in
the road (places: `LaneSteps:` lines), vehicles driven through something fixed that held them (`freed from` lines) and sideways slides, how
long the participant stood (in all, and longest at a time), the widest signal controller (`SignalSpan:` lines), the
simulator's exceptions (not the editor's own), and the signals' greens, waits for green and main-road cycles
(`SignalTimes:` lines: medians, 90th percentiles, longest; a wait counts from the first vehicle or pedestrian waiting
for the green). The participant is the car or the two-wheeler on the autopilot; a pedestrian's standing is not judged. A scene fails with overlaps, a fallen vehicle, a stand of over 60 s at a time, a controller wider than 100 m or an
exception. `Tools/realism_nightly.sh` runs it on GitHub's master in a checkout of its own and keeps a report per night
(`~/realism/DATE/report.md`, with the change from the night before); on lin5080 cron runs it at 02:30. To measure
existing logs: `python3 Tools/realism_check.py report LOG...`.

## Comparing the picture with real footage

The nightly check counts what goes wrong; this benchmark measures how far the picture is from real streets. It
compares views from a camera at a dashcam's place on the participant's car with frames of real dashcam videos of the
same 20 cities, from CROWD. Three tools:

- `Tools/realism_reference.py` cuts the real frames, on a machine that holds CROWD's videos: 60 per map, at most 6 of a
  video, by day (or night, below), from cars only, without near-black or black-barred frames. They are other people's footage: they stay
  on the workstations and are never committed or uploaded.
- `Tools/realism_views.py render` drives each map on the autopilot (40 km/h, built-in traffic) from the map's own
  start and from a seeded point on a street 150-700 m from the map's centre (60 m or more inside the map's data, on
  streets a car can drive round on without leaving the data), the first drive at 11:00 under a clear
  sky and the second at 15:00 under cloud, and keeps a frame every 2.5 s (not one that shows what the frame before it
  showed, as at a red light). The camera is `rel:0,1.3,2.2,0,-10,70`: over the front of the car, so no bonnet, and
  tilted 10° up, as real dashcams are (the road begins about two thirds down their pictures). The starts and the
  frames are the same every run, so a change in the numbers is a change in the simulator.
  `selftest` checks the start points of every map without Unity.
- `Tools/realism_images.py --real DIR --sim DIR --out DIR [--previous report.json]` compares them (packages:
  `Tools/realism_images_requirements.txt`; a graphics card helps: 10 s per 100 frames, and each frame is computed
  once; `--selftest` checks the measures on made-up data). Of every frame only the upper-middle part counts (no bonnet, caption or logo of a real recording). Per map
  and for all maps:
  - **KID**: the distance between rendered and real frames as an image network (DINOv2) sees them; lower is better,
    and the floor is what two halves of the real videos of a city differ by.
  - **Place**: the share of rendered frames that look most like real frames of their own city, of the 20; the ceiling
    is the same for real frames of videos left out.
  - **P(real)** and the AUC of a classifier that tells rendered from real frames (0.5: it cannot).
  - **Mix**: the shares of road, pavement, buildings, street furniture, vegetation, sky, people and vehicles
    (SegFormer, Cityscapes), as a distance (0 the same, 1 nothing in common) and as the largest differences.
  - Brightness, contrast, colour and **detail** (edges), rendered over real: 1 is the same.
  - **Street life**, in a second table: persons, bicycles, motorcycles, cars, buses and trucks per frame as an object
    detector (RT-DETRv2, COCO) counts them, rendered and real; the share of frames with at least one of each (below the
    table and in `report.json`); how near they are, by the height of their boxes (under 8% of the compared picture far,
    8 to 20% middle, over 20% near); and one **distance** between the rendered and the real mean counts (Bray-Curtis: 0
    the same, 1 nothing in common). A rider counts as a person and the vehicle under them as a motorcycle or bicycle,
    and the detector misses more in a blurred or dim frame, which real ones more often are: read a small difference
    with care.
  - **How the vegetation looks**, in a third table: the brightness, saturation and hue of the pixels labelled as trees
    and shrubs, and as grass and bare earth, rendered and real, each frame counting once; for the trees also how much
    the three differ within a frame; and the share of frames in which vegetation fills more than 40% of the picture.
    It says whether a change in the scores after a change to the trees comes from the colour of the leaves or from how
    much of the view they take.

**By night** the same is done with `--time night` (real frames of videos CROWD marks as night) and `--light night`
(the same drives at 22:00, under a clear sky and in light rain in turn). A night street is dark, so a frame counts as
near-black under a mean luminance of 20 (day: 40) and a black bar only when it is all but 0: with day's limits 27% of
sampled night frames would be dropped, nearly all of them good ones, with night's 7%. Channels that draw a map and a
frame around the picture, or colour it teal and magenta, are skipped. CROWD has car footage by night for 14 of the 20
cities: none or next to none for Delft, Ghent, Luang Prabang, Stellenbosch, Boulder and Montevideo (Cusco's is one
video, so compare it with itself only). The set includes dusk and dawn, rain on the glass and glare, as the videos do.
`LIGHT=night bash Tools/realism_benchmark.sh` renders and compares by night; the real frames are in `real-night/`,
the reports in `OUT/night/DATE`, and day and night are never mixed in one report.

`Tools/realism_benchmark.sh` does a whole run on GitHub's master (render, compare on the machine with the real frames,
`OUT/DATE/report.md` with the changes since the report before). The first run of all 20 maps with this camera, 26
December 2026 (916 rendered and 1200 real frames):

| map | frames | KID | place (ceiling) | mix | largest differences (rendered - real, points) | detail |
|---|---|---|---|---|---|---|
| Eindhoven | 60 | 6791 | 0% (73%) | 0.136 | vehicles -6, road -5 | 0.80 |
| Cairo | 43 | 6582 | 0% (90%) | 0.175 | sky +14, vegetation -8 | 0.65 |
| Nairobi | 46 | 6540 | 2% (58%) | 0.144 | vegetation -10, sky +9 | 0.51 |
| HoChiMinhCity | 56 | 6161 | 0% (70%) | 0.388 | sky +36, vegetation -20 | 0.40 |
| Cusco | 39 | 6093 | 0% (88%) | 0.204 | building +16, vegetation -11 | 0.58 |
| SaoPaulo | 44 | 5945 | 0% (77%) | 0.241 | building +16, vegetation -15 | 0.79 |
| Montevideo | 43 | 5892 | 0% (65%) | 0.243 | building +19, vegetation -13 | 0.72 |
| Sydney | 33 | 5889 | 18% (57%) | 0.292 | building +22, vegetation -16 | 0.73 |
| Montreal | 40 | 5681 | 0% (68%) | 0.505 | building +48, sky -29 | 0.73 |
| Boulder | 34 | 5646 | 94% (70%) | 0.096 | sky -8, road +5 | 0.90 |
| Tokyo | 44 | 5607 | 32% (93%) | 0.300 | building +27, vegetation -16 | 0.43 |
| LuangPrabang | 47 | 5457 | 4% (50%) | 0.334 | sky +28, vegetation -27 | 0.30 |
| Stellenbosch | 43 | 5374 | 0% (72%) | 0.127 | building +10, sky -7 | 0.90 |
| Wellington | 42 | 5293 | 0% (48%) | 0.482 | building +43, sky -33 | 0.83 |
| London | 57 | 5282 | 5% (87%) | 0.491 | building +47, vegetation -24 | 0.77 |
| Delft | 50 | 5211 | 50% (57%) | 0.203 | building +18, sky -13 | 0.97 |
| NewYork | 50 | 5129 | 92% (75%) | 0.478 | building +43, sky -21 | 0.59 |
| Auckland | 38 | 4901 | 0% (40%) | 0.352 | building +33, sky -25 | 0.71 |
| Barcelona | 53 | 4588 | 42% (75%) | 0.121 | vehicles -8, road +5 | 0.71 |
| Ghent | 54 | 4124 | 17% (75%) | 0.311 | building +29, vegetation -13 | 0.60 |
| **all maps** | 916 | 3636 | 17% (69%) | 0.209 | building +19, vegetation -11 | 0.67 |

Rendered and real frames are told apart every time (AUC 1.000), and the right city is among the nearest three for 28%
of the rendered frames (real frames: 92%). Rendered frames are darker (brightness 0.72 of real), flatter (contrast
0.65) and smoother (detail 0.67), with twice the buildings in view (40% of the picture against 22%) and half the
vegetation (11% against 22%); road and sky are close to real (9% and 9%, 31% and 36%). In the street a detector counts
half the cars of real frames (2.5 a frame against 5.0), no motorcycles (real: 0.3, Ho Chi Minh City 3.4), and more
bicycles (0.9 against 0.1) and people (2.5 against 1.4). A reference set of a city is a
narrow sample where CROWD has few videos of it (Luang Prabang 3, Boulder 6, Ghent 8), so compare a map with itself
over time rather than with another map.

The camera's tilt matters to these numbers: a run on 25 December with the camera 2° down instead (road from 51% of the
picture's height, where real dashcams have it from 70%) showed 17 points too much road and 16 too little sky, which
was the camera and not the streets. Compare a run only with runs of the same camera.

## Data

CROWD: City Road Observations With Dashcams ([crowd-dataset/crowd](https://github.com/crowd-dataset/crowd)), CC BY 4.0.
Cite Alam, M. S., Bazilinska, O., & Bazilinskyy, P. (2026). A global dataset of continuous urban dashcam driving.
arXiv:2604.01044. The figures are in `Assets/StreamingAssets/Crowd/crowd_density.csv`, taken from coupled-carla's
`coupledcarla/data/crowd_pedestrians.json` (`tools/crowd_table.py`), CROWD version 14204a2d (2026-11-14).
