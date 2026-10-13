# Aerodrome Radar

A vatSys plug-in that draws one airport's runways as a radar-style chart: the runways, the centreline extensions with their marks and distances, a reminder line, range rings, compass letters, and the traffic around the field with three-line labels and history trails.

![Preview](selftest/preview/preview-readme.png)

*ZSPD, north up: extension marks every 2 km with their distances, the reminder line at 4 km. Each label is three rows — `callsign runway` / `type wake distance` / `altitude (+trend) speed` — behind a symbol with history dots and a one-minute velocity vector.*

---

## 1. Install

vatSys must be installed (looked up in `D:\Application\vatSys\bin` by default; override with `-VatSysBin`). No Visual Studio is needed: the build uses the C# 5 compiler that ships with the .NET Framework, and the sources stay C# 5 compatible.

```powershell
# 1) build into .\dist\
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2) install into a profile (defaults to 'ZSHA FIR Shanghai', else the first profile found)
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Profile 'ZSHA FIR Shanghai'
powershell -ExecutionPolicy Bypass -File .\install.ps1 -AllProfiles
powershell -ExecutionPolicy Bypass -File .\install.ps1 -ProfilePath 'C:\...\Profiles\ZSHA FIR Shanghai' -WhatIf
```

`Deploy.cmd` does build + install in one step.

The plug-in lands in `<profile>\Plugins\AerodromeRadar\`:

| File | What it is |
| --- | --- |
| `AerodromeRadar.dll` | the plug-in (x86, .NET Framework 4.0) |
| `settings.json` | saved settings and colours (written by `Save settings`) |
| `AerodromeRadar.log` | run log — look here first when something misbehaves |

> **Upgrading from the old name**: it used to install into `Plugins\AirportRunways\`. Just run `install.ps1`: it carries `settings.json`, `setting.json`, `AerodromeRadar.config` and `AirportRunways.config` over to the new folder and **removes the old one** (vatSys would otherwise load both copies of the plug-in).

Open it in vatSys with **Tools → Aerodrome Radar**.

---

## 2. The interface

The window *is* the chart, and everything is driven from its right-click menu:

```
Airport                    ▸   the airport list (the current one is ticked)
──────────────────────────────
Extension Line             ▸   Length (km) / Marks / Mark interval (km) / Mark distances /
                               Number every (marks) / ─── / Reminder line /
                               Reminder distance (km) / Reminder length (px)
Range Rings                ▸   Show / ─── / Count (0 = auto) / Spacing km (0 = auto) / ─── /
                               Label count (0 = off) / Number every (rings) /
                               Labels rotate (deg) / slider
Label Fields               ▸   Callsign / Runway / Type / Wake / Altitude / Speed / Distance
                               ───
                               Show distance ▸   Departures / Arrivals / Local / Other
                               Show runway   ▸   Departures / Arrivals / Local / Other
Colours                    ▸   16 colours, each with a #RRGGBB box (empty = the profile's colour)
──────────────────────────────
Leader line (min)       [ 1.0 ]
History trails          [ 5   ]
Rotate (deg)            [ 0.0 ]
Parallel to Screen         ▸   North Up / North Right / North Down / North Left
──────────────────────────────
Traffic / Ground / Compass / Altitude filter ▸ (Above ft / Below ft) / Always on top
──────────────────────────────
Save settings
```

Mouse and keyboard:

| Action | Effect |
| --- | --- |
| Wheel | zoom about the **centre of the screen** (0.25–100 NM); the view never jumps back to the field |
| Drag | pan; double-click empty space re-centres on the airport (double-clicking a label is for dragging it) |
| Drag a label | move one aircraft's three-row label, leader line included |
| Pick an airport | the view frames that airport's runway group |

The window itself opens at its **smallest size, 480×320**. It can be dragged larger, and its caption carries a minimise box and a close box but **no maximise** — to see more of the chart, zoom with the wheel rather than filling the screen. Resizing never changes the scale, only how much of the chart is visible.

---

## 3. What is drawn

- **Runways** come from `Airspace.xml`: both threshold coordinates, with the heading *computed from the coordinates* (never from the designator, which is only printed outside the threshold). The centre of a multi-runway airport is the length-weighted average of the runway midpoints — the airport's own position in that dataset sits on the primary runway and cannot be used.
- **Extensions**: along both centrelines, length in km, with a perpendicular mark every *n* km, optional distance numbers, and `Number every (marks)` to thin them out.
- **Reminder line**: a short bar at a set distance from the threshold (default 4 km), its length in pixels (default 15 px).
- **Range rings**: dashed circles about the airport centre; spacing and count are configurable, the distances are written along a few spokes (how many, how often, and at what angle are all settable).
- **Compass**: N / E / S / W at the edges of the window.
- **Traffic**: whatever `OnRadarTrackUpdate` hands over — position symbol, history dots (0–20, drawn at full strength, **never faded**), one-minute velocity vector, and a three-row label. There is **no coasting logic**: when vatSys stops updating a track, it simply is not on the chart any more.
- **Label rows**: `callsign` + `runway`; `type` + `wake` + `distance`; `altitude (+climb/descent arrow)` + `speed`. Altitude shows feet below 10 000 ft (rounded to the nearest 10 ft) and flight levels above; distance is whole kilometres.
- **The runway cell follows the kind of flight**: a departure shows the runway it is leaving from, an arrival the runway it will land on, a local flight the departure runway while it is on the ground and the landing runway once airborne, and anything unrelated the landing runway.

### Colours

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
- Old files are read once: `setting.json` (colours) and `AerodromeRadar.config` / `AirportRunways.config` (settings) from earlier builds.

### Defaults

| Setting | Default |
| --- | --- |
| Range | **20 km** |
| View | north up, no rotation |
| Extensions | 10 km; a mark every **2 km**; mark distances on, one number per mark |
| Reminder line | on, **4 km**, **15 px** |
| Range rings | **off**; spacing **10 km**, **20** of them, **no labels**, first spoke at 135° |
| Leader line / history | 1.0 min / **5** dots |
| Labels | all seven cells on; all four per-kind switches on |
| Traffic / ground / compass / always on top | on |
| Altitude filters | off (both boxes empty) |

Units: extensions, reminder line, mark interval and ring spacing in **kilometres**; leader line in **minutes**; rotation and spoke angles in **degrees**; altitude filters in **feet**; range in **nautical miles**.

---

## 5. Self test

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1          # test the current build
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild # rebuild first
```

**534 checks**: the coordinate/bearing/projection geometry and north-up screen mapping, runway centring, extensions and marks, the reminder line, rings and spokes, label layout and overlap, the per-kind distance/runway switches, traffic colouring, menu structure and tick states, `settings.json` round trips and the migration of the older files, plus a few pixel-level checks on real renders. Preview images are written to `selftest\preview\`.

## 6. Layout

```
src\                        the plug-in (C# 5, no third-party dependencies)
    AerodromeRadar.cs       entry point, window, right-click menu
    RunwayDiagram.cs        the chart control: geometry, painting, labels
    RunwayData.cs           reads Airspace.xml: airports, runways, coordinates
    Traffic.cs              RadarTrack -> the snapshot the chart draws
    FlightPlans.cs          flight plan lookup by callsign
    ChartColours.cs         the colour table and settings.json
    ValuePrompt.cs          number parsing and formatting for the menu boxes
selftest\                   the self test (its own exe; sees the plug-in's internals)
build.ps1                   compile into dist\
install.ps1                 install into a profile (and migrate the old folder)
Deploy.cmd / unblock.ps1    shortcuts: build + install / clear the download mark
preview.png                 the preview above, rendered by the self test
```

## 7. Known limits

- Airport data comes from the profile's `Airspace.xml`; an airport without runway coordinates cannot be drawn.
- Flight plans are looked up **by callsign** rather than taken from `RadarTrack.CoupledFDR`, so "no plan" means a genuine miss.
- The window's position and size are vatSys's business; the plug-in does not save them.
