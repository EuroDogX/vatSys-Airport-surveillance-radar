# Airport Surveillance Radar (ASR)

A vatSys plug-in that draws one airport's runways as a radar-style chart: the runways, the centreline extensions with their marks and distances, a reminder line, range rings, compass letters, and the traffic around the field with three-line labels and history trails.

![Preview](selftest/preview/preview-readme.png)

*ZSPD, north up: extension marks every 2 km with their distances, the reminder line at 4 km. Each label is three rows — `callsign runway` / `type wake distance` / `altitude (+trend) speed` — behind a symbol with history dots and a one-minute velocity vector.*

---

## 1. Install

vatSys must be installed (looked up in `D:\Application\vatSys\bin` by default; override with `-VatSysBin`). No Visual Studio is needed: the build uses the C# 5 compiler that ships with the .NET Framework, and the sources stay C# 5 compatible.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Then copy `dist\AirportSurveillanceRadar.dll` (and its `.pdb`) into `<profile>\Plugins\AirportSurveillanceRadar\` and restart vatSys. Create the folder if it is not there; the name has to be `AirportSurveillanceRadar`.

> The author keeps a local-only `install.ps1` (finds the profile, clears the download mark, migrates from the old `Plugins\AirportRunways`). It is **not** part of this repository.

The plug-in lands in `<profile>\Plugins\AirportSurveillanceRadar\`:

| File | What it is |
| --- | --- |
| `AirportSurveillanceRadar.dll` | the plug-in (x86, .NET Framework 4.0) |
| `settings.json` | saved settings and colours (written by `Save settings`) |

### Repository layout

```
src\       the plug-in sources (C# 5, .NET Framework 4.0 / x86)
  AirportSurveillanceRadar.cs   plug-in entry point, window, context menu, settings
  RunwayDiagram.cs              the chart control: geometry, drawing, labels, input
  RunwayData.cs                 Airspace.xml and runway data
  Traffic.cs / FlightPlans.cs   targets, tracks, flight plans
  ChartColours.cs / ValuePrompt.cs  colours and the in-place input box
  Properties\AssemblyInfo.cs    version and InternalsVisibleTo
selftest\  the self test (575 checks, no vatSys needed)
  run-selftest.ps1              builds and runs it, renders land in selftest\generated\
  preview\preview-readme.png    the picture above, a real window screenshot
build.ps1  one command, output in dist\
sample-settings.json  what the settings file looks like (reference only, never read)
dist\      build output (AirportSurveillanceRadar.dll / .pdb)
```

Window: opens at **360×220**, minimum **200×80**; the **window size is not saved**, so every start is 360×220 — everything else is written to `settings.json` by `Save settings`.
> **Upgrading from the old name**: it used to install into `Plugins\AirportRunways\`. Just run `install.ps1`: it carries `settings.json`, `setting.json`, `AirportSurveillanceRadar.config`, `AerodromeRadar.config` and `AirportRunways.config` over to the new folder and **removes the old one** (vatSys would otherwise load both copies of the plug-in).

Open it in vatSys with **Windows → Airport Surveillance Radar**.

---

## 2. The interface

The window *is* the chart, and everything is driven from its right-click menu:

```
Airport                    ▸   the airport list (the current one is ticked)
Airport follow RS SMR          the chart follows the airport of Radar Switcher's SMR window
──────────────────────────────
Extension Line             ▸   Length (km) / Marks / Mark interval (km) / Mark distances /
                               Number every (marks) / ─── / Reminder line /
                               Reminder distance (km) / Reminder length (px)
Range Rings                ▸   Show / ─── / Count (0 = auto) / Spacing km (0 = auto) / ─── /
Label count (0 = off, max 8) / Number every (rings) /
                               Labels rotate (deg) / Radial lines (0 = off, max 12)
Label Fields               ▸   Callsign / Runway / Type / Wake / Altitude / Speed / Distance
                               ───
                               Show distance ▸   Departures / Arrivals / Local / Other
                               Show runway   ▸   Departures / Arrivals / Local / Other
Colours                    ▸   16 colours, each with its own #RRGGBB box (empty = the profile colour)
──────────────────────────────
Leader line (min)       [ 1.0 ]
History trails          [ 5   ]
Rotate (deg)            [ 0 ]    -20 turns the chart left by 20° and is shown as 340
Rotate follow RS SMR           the rotation follows Radar Switcher (ticked when the API is there)
Parallel to Screen         ▸   North Up / North Right / North Down / North Left
──────────────────────────────
Traffic / Ground / Compass / Altitude filter ▸ (Above ft / Below ft) / Always on top
──────────────────────────────
Save settings
Reset to profile                colours and settings are re-read from settings.json (nothing written)
```

Mouse and keyboard:

| Action | Effect |
| --- | --- |
| Wheel | zoom about the **centre of the screen** (0.25–100 NM); the view never jumps back to the field |
| Drag | pan; double-click empty space re-centres on the airport (double-clicking a label is for dragging it) |
| Drag a label | move one aircraft's three-row label, leader line included |
| Pick an airport | the view frames that airport's runway group |

The window opens at **360×220** with a **200×80** minimum (anything smaller would be just the title bar) and can be dragged as large as you like. The **window size is not a setting and is never saved**: every start begins at 360×220, and a size you drag out lasts for the session only — everything else is still governed by `Save settings`. Resizing never changes the scale, only how much of the chart is visible — zoom with the wheel to see more.

---

## 3. What is drawn

- **Wide ranges** (50–100 NM): the strip itself can be under a pixel and is then left out, but the **extensions, marks, numbers and the reminder line are still drawn** — the chart never goes blank.
- **Runways** come from `Airspace.xml`: both threshold coordinates, with the heading *computed from the coordinates* (never from the designator, which is only printed outside the threshold). The centre of a multi-runway airport is the length-weighted average of the runway midpoints — the airport's own position in that dataset sits on the primary runway and cannot be used.
- **Extensions**: along both centrelines, length in km, with a perpendicular mark every *n* km, optional distance numbers, and `Number every (marks)` to thin them out.
- **Reminder line**: a short bar at a set distance from the threshold (default 4 km), its length in pixels (default 15 px).
- **Range rings**: dashed circles about the airport centre; spacing and count are configurable, the distances are written along a few spokes (how many, how often, and at what angle are all settable).
- **Compass**: N / E / S / W at the edges of the window.
- **Traffic**: whatever `OnRadarTrackUpdate` hands over — position symbol, history dots (0–20, drawn at full strength, **never faded**), one-minute velocity vector, and a three-row label. There is **no coasting logic**: when vatSys stops updating a track, it simply is not on the chart any more.
- **Label rows**: `callsign` + `runway`; `type` + `wake` + `distance`; `altitude (+climb/descent arrow)` + `speed`. Altitude shows feet below 10 000 ft (rounded to the nearest 10 ft) and flight levels above; distance is whole kilometres.
- **The runway cell follows the kind of flight**: a departure shows the runway it is leaving from, an arrival the runway it will land on, a local flight the departure runway while it is on the ground and the landing runway once airborne, and anything unrelated the landing runway.

### Colours

The built-in palette is fixed and independent of the profile: background `#141414`, runway `#FFFFFF`, extension line `#808080`, marks `#333434`, reminder `#AE0404`, range rings `#545556`, ring numbers `#333434`, compass `#FFFFFF`, centre `#FFFFFF`, runway numbers `#A3A2A2`, other `#969696`, arrivals `#FAEF3B`, locals `#00B4FF`, round trips `#22B14C`, no plan `#FF9C37`, unrelated `#969696`. Only a colour changed in the menu overrides it; `Reset to profile` clears those overrides and comes back to this palette.



| Colour | Meaning |
| --- | --- |
| `Traffic (departing here)` | ADEP is this airport |
| `Traffic (arriving here)` | ADES is this airport |
| `Traffic (local, back here)` | ADEP and ADES are both this airport |
| `Traffic (not this airport)` | neither is — drawn **grey** |
| `Traffic (no flight plan)` | no plan found — orange |
| `Traffic (other)` | anything else |

The rest cover the background, runway, extension line, extension marks, reminder line, range rings, ring numbers, compass, centre marker and runway numbers.

---

## 4. Settings

- Every change — colours included — lasts for the session only; nothing is written while you work.
- **`Save settings`** at the bottom of the menu writes `settings.json` in one go, into two sections: `settings` (every menu setting except the airport) and `colours` (the colours that were overridden).
- On the next start the built-in defaults are applied first, then whatever `settings.json` holds. Without a `Save settings`, the defaults are always what you get.
- **The airport is never saved** — you pick one each time.
- Old files are read once: `setting.json` (colours) and `AirportSurveillanceRadar.config` / `AerodromeRadar.config` / `AirportRunways.config` (settings) from earlier builds.

### Defaults

| Setting | Default |
| --- | --- |
| Range | **15 km** (zoom range 0.25–100 NM) |
| View | north up, no rotation (negative entries wrap: -20 → 340) |
| Extensions | **50 km**; a mark every **2 km**; mark distances on, one number per mark |
| Reminder line | on, **4 km**, **15 px** |
| Range rings | **off**; spacing **10 km**, **20** of them, **1 spoke**, first spoke at 135° |
| Radial lines | **off** (0) |
| Leader line / history | 1.0 min / **5** dots |
| Labels | all seven cells on; distance only for **arrivals / locals**, runway designators for **departures / arrivals / locals** |
| Traffic / ground / compass | traffic **on**, ground **off**, compass **off** |
| Always on top / Start with vatSys | **off** / **on** |
| Airport / Rotate follow RS SMR | **on** / **on** when the API is there |
| Altitude filters | off (both boxes empty) |

Units: extensions, reminder line, mark interval and ring spacing in **kilometres**; leader line in **minutes**; rotation and spoke angles in **degrees**; altitude filters in **feet**; range in **nautical miles**.

---

### Radial lines

`Range Rings ▸ → Radial lines (0 = off, max 12)`

Bearing lines radiate from the middle of the runway system; they need the range rings to be on.

- **0–12** lines (0 turns them off), one every **360 ÷ count** degrees (eight lines: 0°, 45°, 90° …);
- **length = the reach of the rings**: they run out to the **outermost** ring even when the view is zoomed in too far to show it (the excess is clipped by the window), and when the ring itself is off screen they run right out to the **window edge**;
- each line carries its **bearing** (`000/045/090` …) at the far end: on the ring when it is on screen, pushed inwards along the line when it is not, and nudged 9 px to the right of the line so the numbers never pile up in a corner;
- like the rings, every ring up to the last one is produced when a count is set (auto stops at the edge of the view), and rings entirely outside the window are not drawn at all (so panning stays smooth at high zoom);
- the count is saved in `settings.json` as `radials` by `Save settings`.
## 5. Radar Switcher integration

With [Radar Switcher](https://github.com/) 1.6.7+ installed (it is optional: without it both switches are **greyed out and unticked**):

| Menu item | Where | What it does | Default |
| --- | --- | --- | --- |
| `Airport follow RS SMR` | top level, under `Airport` | while an SMR window is showing, the chart switches to its airport (the window name is the ICAO, e.g. `SMR ZSPD`) | on |
| `Rotate follow RS SMR` | top level, under `Rotate (deg)` | the chart rotation follows Radar Switcher's | ticked when the API is there |

- Read by reflection from `RadarSwitcher.RadarSwitcherApi`: `IsSurface` / `ActiveWindowName` / `ActiveRotationDegrees`, plus the `Changed` event (fires on both a window switch and a rotation), with a **200 ms** poll as a backstop;
- a radar picture never changes the airport; the rotation is only followed while the picture is SMR, so leaving it for a radar picture **keeps the angle the chart had** instead of snapping back to north up;
- both switches live in `settings.json` as `followsmr` / `followrs`.
## 6. Self test

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1          # test the current build
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild # rebuild first
```

**588 checks**: the coordinate/bearing/projection geometry and north-up screen mapping, runway centring, extensions and marks, the reminder line, rings and spokes, label layout and overlap, the per-kind distance/runway switches, traffic colouring, menu structure and tick states, `settings.json` round trips and the migration of the older files, plus a few pixel-level checks on real renders. The README picture is `selftest\preview\preview-readme.png` (a real window screenshot); the pictures the self test renders go to `selftest\generated\`.

## 7. Layout

```
src\                        the plug-in (C# 5, no third-party dependencies)
    AirportSurveillanceRadar.csentry point, window, right-click menu
    RunwayDiagram.cs        the chart control: geometry, painting, labels
    RunwayData.cs           reads Airspace.xml: airports, runways, coordinates
    Traffic.cs              RadarTrack -> the snapshot the chart draws
    FlightPlans.cs          flight plan lookup by callsign
    ChartColours.cs         the colour table and settings.json
    ValuePrompt.cs          number parsing and formatting for the menu boxes
selftest\                   the self test (its own exe; sees the plug-in's internals)
build.ps1                   compile into dist\
unblock.ps1 / Unblock.cmd   clear the download mark (MOTW) on a plug-in folder
preview\preview-readme.png   the picture above: a real window screenshot
generated\                   pictures rendered by the self test (not committed)
```

## 8. Known limits

- Airport data comes from the profile's `Airspace.xml`; an airport without runway coordinates cannot be drawn.
- Flight plans are looked up **by callsign** rather than taken from `RadarTrack.CoupledFDR`, so "no plan" means a genuine miss.
- The window's position and size are vatSys's business; the plug-in does not save them.













