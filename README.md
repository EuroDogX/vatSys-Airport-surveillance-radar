# Airport Surveillance Radar (ASR)

A lightweight vatSys plug-in for tower controllers. It serves a purpose similar to the APP Window in
EuroScope's Ground Radar Plugin, with more features.

English | [中文](README_ZH.md)

![license](https://img.shields.io/badge/license-GPL--3.0-blue)
![platform](https://img.shields.io/badge/platform-vatSys-informational)
![.NET](https://img.shields.io/badge/.NET_Framework-4.7.2-informational)

Airport Surveillance Radar (ASR) is a lightweight vatSys plug-in for tower controllers, comparable to the
APP Window in EuroScope's Ground Radar Plugin. It reads the runway thresholds from the profile's
`Airspace.xml`, centres the view on the runway system, and draws the runways, the centreline extensions with
their marks and distances, a reminder line, range rings, radial bearing lines, compass letters, and the
traffic around the field with three-row labels,
history dots and a velocity vector. It draws only what vatSys hands it: there is no coasting extrapolation,
no simulation and no second source of airport data. This is v1.8.3.

## Features

- Runways, threshold designators and both centreline extensions from `Airspace.xml`; the heading is measured
  from the threshold coordinates, never taken from the painted number.
- Metric extension marks with optional distances, a reminder line, range rings, distance spokes and up to 20
  radial bearing lines.
- Three-row traffic labels with selectable fields, history dots and a velocity vector, plus distance and
  runway switches for each kind of flight.
- Handoff and jurisdiction drawing: solid centre dot, `transnotify` dot, 65 % opacity, a 13-second flash and
  the 1-minute auto-restore.
- Seventeen chart colours, each overridable from the right-click menu and saved with the settings in
  `settings.json`.
- Optional follow of Radar Switcher's SMR airport and rotation.
- A self test with 668 checks, including pixel-level checks on real renders.

## Requirements

- **vatSys.** The build compiles against the `vatSys.exe` of an installed copy. It looks in
  `D:\Application\vatSys\bin` by default; `-VatSysBin` points it at another installation.
- **Windows and the .NET Framework.** The plug-in is an x86 .NET Framework 4.0 library. The build uses the
  C# 5 compiler shipped with the .NET Framework; Visual Studio is not needed, and the sources stay C# 5
  compatible.
- **A profile with runway data.** Airports come from the profile's `Airspace.xml`, and an airport needs a
  threshold coordinate for each runway end before it can be drawn.
- **PowerShell** for `build.ps1` and the self test.
- **Optional: Radar Switcher 1.6.7+** for `Airport follow RS SMR` and `Rotate follow RS SMR`. Without it
  both entries are greyed out and unticked.

## Installation

Build the plug-in with one command:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Copy `dist\AirportSurveillanceRadar.dll` (and its `.pdb`) into
`<profile>\Plugins\AirportSurveillanceRadar\`, then restart vatSys. Create the folder if it is not there.

| File | What it is |
| --- | --- |
| `AirportSurveillanceRadar.dll` | the plug-in (x86, .NET Framework 4.0) |

The profile lives in `%LOCALAPPDATA%\Sawbe.com\AirportSurvilianceRadarProfile\settings.json` (settings and
colours); the folder is created automatically. The old `settings.json` next to the DLL is copied there once
on the first start after the change.

> **Note** — the folder name has to be `AirportSurveillanceRadar`.

The author keeps a local-only `install.ps1` (it finds the profile, clears the download mark and migrates
from the old `Plugins\AirportRunways`). It is **not** part of this repository.

Open the window in vatSys with **Windows → Airport Surveillance Radar**.

> **Upgrading from the old name** — the plug-in used to install into `Plugins\AirportRunways\`. Run
> `install.ps1`: it carries `settings.json`, `setting.json`, `AirportSurveillanceRadar.config`,
> `AerodromeRadar.config` and `AirportRunways.config` over to the new folder and **removes the old one**
> (vatSys would otherwise load both copies of the plug-in).

## Usage

### The interface

The window *is* the chart, and everything is driven from its right-click menu:

```text
Airport                    ▸   the airport list (ICAO codes, the current one is ticked)
Airport follow RS SMR          the chart follows the airport of Radar Switcher's SMR window
──────────────────────────────
Extension Line             ▸   Length (km) / Marks / Mark interval (km) / Mark distances /
                               Number every (marks) / ─── / Reminder line /
                               Reminder distance (km) / Reminder length (px) / ─── /
                               Runways ▸ 16L / 34R / … (all on; session only)
Range Rings                ▸   Show / ─── / Count (0 = auto) / Spacing km (0 = auto) / ─── /
                               Label count (0 = off, max 8) / Number every (rings) /
                               Labels rotate (deg) / Radial lines (0 = off, max 20)
Label Fields               ▸   Departure / Arrival / Local / Other
                               (each: Callsign / Runway / Aircraft type / Wake category /
                                Altitude / Speed / Distance)
Units                      ▸   Distance ▸ nm / km
                               Altitude ▸ ft / m
                               Speed    ▸ kt / km/h
Colours                    ▸   17 colours, each with its own #RRGGBB box
                               (empty = the built-in colour)
──────────────────────────────
Leader line (min)       [ 1.0 ]
History trails          [ 5   ]
Rotate (deg)            [ 0 ]    -20 turns the chart left by 20° and is shown as 340
Rotate follow RS SMR           the rotation follows Radar Switcher (ticked when the API is there)
Parallel to Screen         ▸   North Up / North Left / North Right
──────────────────────────────
Air / Ground / Compass
Altitude filter            ▸   Above ft (blank = off) / Below ft (blank = off)
──────────────────────────────
Always on top / Start with vatSys / Enable mouse drag
──────────────────────────────
Save settings
Reset to profile                colours and settings are re-read from settings.json (nothing written)
```

The menu opens anywhere in the window, not only over the chart. Its background is the profile's
`Window Backgrounds` colour (the highlighted entry uses `Window Button Depressed`), and every item —
captions, arrows, check marks and the input boxes — uses the profile's `Interactive Text` colour, so it
matches vatSys' own menus. `Parallel to Screen` has three presets —
North Up, North Left and North Right; there is no North Down, because the runway pointing down the screen is
the same picture read from the other end.

**Enable mouse drag** is off by default. With it off the mouse follows vatSys: the middle button pans, and
the vatSys range/pan keys zoom and move the chart; vatSys' **Display Default** key puts the airport back in
the centre (the bindings are read from vatSys, not copied). A **right click on an aircraft symbol** starts
vatSys' label move: the label stays where it is, while a preview line, rectangle and an X at the anchor show
the new position (the rectangle is snapped to whole pixels). Moving chooses one of 16 directions and one of
three leader lengths; a second right click commits, a middle click cancels and leaves the label where it was.
With mouse drag on, the chart's own wheel zoom and left-button pan/label drag are active instead.

### Mouse and keyboard

| Action | Effect |
| --- | --- |
| Wheel | zoom about the **centre of the screen** (0.25–100 NM); the view never jumps back to the field |
| Drag | pan; double-click empty space re-centres on the airport (double-clicking a label is for dragging it) |
| Drag a label | move one aircraft's three-row label, leader line included |
| Pick an airport | the view frames that airport's runway group |
| Click a callsign | opens vatSys' own aircraft menu |
| Click the symbol | selects the aircraft in vatSys |
| Select an aircraft, press **F6** | opens vatSys' own **Contact Me** menu for it, exactly as the radar/ASD does |

vatSys' **Windows** menu lists the window as **`ARPT SURV Radar`**; the window's own title bar stays
**`ASR`**, with the ICAO appended once an airport is chosen, as in **`ASR:ZSPD`**.

The window opens at its **saved position and size**; a first start uses **360×220**, with a **200×80** minimum
(anything smaller would be just the title bar). The position and size are written to `settings.json` when the
user closes vatSys and applied the next time the window opens; everything else is governed by `Save settings`.
Resizing never changes the scale, only how much of the chart is visible — zoom with the wheel to see more.

### What is drawn

<img src="selftest/preview/preview-readme.png" alt="Preview">

*ZSSS, north up: extension marks every 2 km with their distances, the reminder line at 4 km. Each label is
three rows — `callsign runway` / `type wake distance` / `altitude (+trend) speed` — behind a symbol with
history dots and a one-minute velocity vector.*

- **Wide ranges** (50–100 NM): the runway itself can be under a pixel and is then left out, but the
  **extensions, marks, numbers and the reminder line are still drawn** — the chart never goes blank.
- **Runways** come from `Airspace.xml`: both threshold coordinates, with the heading *computed from the
  coordinates* (never from the designator, which is only printed outside the threshold). The two ends are
  paired by reciprocal designator (`16L` with `34R`); an end without a usable threshold is dropped, and an
  airport whose ends do not pair falls back to its own position. The centre of a multi-runway airport is the
  length-weighted average of the runway midpoints — the airport's own position in that dataset sits on the
  primary runway and cannot be used.
- **Extensions**: along both centrelines, length in km, with a perpendicular mark every *n* km, optional
  distance numbers, and `Number every (marks)` to thin them out. `Extension Line ▸ Runways` has one
  switch per runway end; all are on at start, and the choice is **not written to settings.json** (it
  resets with the session).
- **Reminder line**: a short bar at a set distance from the threshold (default 4 km), its length in pixels
  (default 15 px).
- **Range rings**: dashed circles about the airport centre; spacing and count are configurable, the distances
  are written along a few spokes (how many, how often, and at what angle are all settable). The rings and the
  radials are drawn **opaque**. The **centre cross is drawn only while the rings are on**; turn the rings off
  and it disappears with them.
- **Compass**: N / E / S / W at the edges of the window.
- **Traffic**: whatever `OnRadarTrackUpdate` hands over — position symbol, history dots (0–20, drawn at full
  strength, **never faded**), velocity vector (from the centre; for a flight under this controller's
  jurisdiction the part inside the circle is clipped, so only the dot shows), and a three-row label. There is **no coasting logic**: a
  target is drawn at the last position vatSys reported, and a track that has not been updated for **30
  seconds** is dropped from the chart. **When vatSys loses the network the chart is emptied at once**,
  so no stale aircraft waits out that timeout. A track that really is this controller's is drawn with a **solid dot**
  in the middle; see "Handoffs and jurisdiction" below.
- **Units**: distance, altitude and speed each have their own switch — **nm / km**, **ft / m** and
  **kt / km/h**. Defaults: km, m, km/h. Altitude is three digits in hundreds of feet (**353** = 35 300 ft)
  or four digits in tens of metres (**0642** = 6420 m); speed is two digits in tens of knots (**26** = 260 kt)
  or three digits in tens of km/h (**088** = 880 km/h). A middle click on one aircraft's altitude cell flips
  just that aircraft between feet and metres; a middle click on its speed cell flips it between knots and km/h.
  The window setting is left alone.
- **Label rows**: `callsign` + `runway`; `type` + `wake` + `distance`; `altitude (+climb/descent arrow)` +
  `speed`, plus a REMARK row at the foot. The REMARK row can be switched off with the other label fields; while
  on it is always reserved (even when empty) for the editor click. Distance is in kilometres, with one decimal below
  10 km and whole kilometres above. When the flight plan names a landing runway, the distance is measured to its
  threshold; otherwise it is measured to the runway centre.
- **Climb/descent arrow**: follows vatSys' vertical indicator — above 300 fpm shows ∧, below -300 fpm shows ∨,
  with no altitude or on-ground test; vatSys' -9999 sentinel and coasting targets show no arrow.
- **The runway cell follows the kind of flight**: a departure shows the runway it is leaving from, an arrival
  the runway it will land on, a local flight the departure runway while it is still on the ground before
  take-off and the landing runway once it has been airborne (including after landing), and anything unrelated
  the landing runway.
- **Leader line**: runs from the middle of the label to the aircraft. It only keeps clear of **actual text**
  (a 3 px margin around the glyphs); an empty remark row, the gaps between fields and any other blank part of
  the label may be crossed.
- **REMARK is only editable inside this controller's jurisdiction**: while the flight is this controller's
  (including an outgoing handoff not yet accepted) and the Remark field is on, clicking the bottom remark row
  opens the editor; once another controller has taken it over, the row is still shown but does nothing.

### Handoffs and jurisdiction

The symbol is a ring with a dot in the middle; the dot is smaller than the ring (4 px against 6 px), so a
little gap is left between them. The transfer states are drawn like this:

| State | Beam | Label | Flashes |
| --- | --- | --- | --- |
| **Really this controller's, in CONT** (`FDR.ControllingSector` is one of this controller's sectors **and** `FDR.State` is `STATE_CONTROLLED`) | ring plus a **solid dot in the middle**, both in the crew colour (arrival / departure / local / no plan…) | crew colour | no |
| **Another controller handing it to this controller**, not accepted yet | crew-coloured ring, with a `transnotify` dot in the middle | `transnotify` | the ring stays put and **only the dot blinks**; the label blinks too |
| **Handed off by this controller**, not accepted yet | crew-coloured ring, **solid `transnotify` dot in the middle** | `transnotify` | no |
| **Handed off by this controller and accepted by the receiver** | crew colour, slightly transparent, **no dot** | crew colour, slightly transparent | for the first **13 s only the label blinks** (ring, trail and vector stay put); **middle-clicking the beam** restores full opacity and stops the flash at once; after **1 minute** it returns to normal by itself |
| Anything else (not ours, no handoff) | open ring, **completely hollow** | crew colour | no |

The self test covers each of these states; with `-Previews` it can also render them into
`selftest\generated\`.

- The test matches vatSys: `FDR.HandoffSector`'s callsign being in `MMI.SectorsControlled` means it is being
  handed to this controller; `FDR.ControllingSector` being in there means it is this controller's.
- **Speed**: the state is recomputed the moment vatSys reports a plan change in `OnFDRUpdate`, and the chart is
  repainted at once, so it does not wait for the next radar sweep. The window's 250 ms timer also re-reads
  every track as a safety net, so starting or accepting a handoff shows up essentially immediately.
- "Accepted" is inferred from a state change: the previous update still showed an outgoing handoff, and this
  one has the handoff gone while the controlling sector is no longer ours. The 13-second flash runs from that
  moment.
- **Only the label and the centre dot blink**: the dot blinks while a handoff is coming in, and after the
  receiver accepts only the label blinks; the ring, the history dots and the velocity vector never blink.
- **The ring always stays in the crew colour**: a handoff only recolours the dot in the middle and the label,
  and only the dot blinks.
- The history dots and the velocity vector **never take the transfer colour and never blink**: they stay in
  the crew colour, fade **together with the beam and label the moment the receiver accepts** (they are dim
  during the flash too), and stay drawn through both halves of it. A history dot that overlaps the beacon
  (falls inside the ring) is hidden. A middle click only acknowledges a flight that was accepted (without
  it, the flight returns to normal after 1 minute anyway) — on anything else it does nothing.

### Colours

The built-in palette is fixed and independent of the profile: background `#141414`, runway `#FFFFFF`,
extension line `#808080`, marks `#333434`, reminder `#AE0404`, range rings `#545556`, ring numbers `#333434`,
compass `#FFFFFF`, centre `#FFFFFF`, runway numbers `#A3A2A2`, other `#969696`, departures `#00B4FF`,
arrivals `#FAEF3B`, round trips `#22B14C`, no plan `#FF9C37`, unrelated `#969696`, transfer notification
`#FFFFFF`. Only a colour changed in the menu overrides it; the box takes `#RRGGBB`, `RRGGBB` or `R,G,B`, and
an empty box clears the override. `Reset to profile` re-reads both sections of `settings.json` (nothing is
written).

| Colour | Meaning |
| --- | --- |
| `Traffic (departing here)` | ADEP is this airport |
| `Traffic (arriving here)` | ADES is this airport |
| `Traffic (local, back here)` | ADEP and ADES are both this airport |
| `Traffic (not this airport)` | neither is — drawn **grey** |
| `Traffic (no flight plan)` | no plan found — orange |
| `Traffic (other)` | anything else |
| `Traffic (transnotify)` | the transfer colour: handed to this controller, or handed off by it (default `#FFFFFF`) |

The rest cover the background, runway, extension line, extension marks, reminder line, range rings, ring
numbers, compass, centre marker and runway numbers.

### Radar Switcher integration

With [Radar Switcher](https://github.com/) 1.6.7+ installed (it is optional: without it both switches are
**greyed out and unticked**):

| Menu item | Where | What it does | Default |
| --- | --- | --- | --- |
| `Airport follow RS SMR` | top level, under `Airport` | while an SMR window is showing, the chart switches to its airport (the window name is the ICAO, e.g. `SMR ZSSS`) | on |
| `Rotate follow RS SMR` | top level, under `Rotate (deg)` | the chart rotation follows Radar Switcher's | ticked when the API is there |

- Read by reflection from `RadarSwitcher.RadarSwitcherApi`: `IsSurface` / `ActiveWindowName` /
  `ActiveRotationDegrees`, plus the `Changed` event (fires on both a window switch and a rotation), with a
  **200 ms** poll as a backstop;
- a radar picture never changes the airport; the rotation is only followed while the picture is SMR, so
  leaving it for a radar picture **keeps the angle the chart had** instead of snapping back to north up;
- both switches live in `settings.json` as `followsmr` / `followrs`.

## Configuration

### Settings and saving

- Every change — colours included — lasts for the session only; nothing is written while you work.
- **`Save settings`** at the bottom of the menu writes `settings.json` in one go, into two sections:
  `settings` (every menu setting except the airport) and `colours` (the colours that were overridden). The
  file is in `%LOCALAPPDATA%\Sawbe.com\AirportSurvilianceRadarProfile\`.
- On the next start the built-in defaults are applied first, then whatever `settings.json` holds. Without a
  `Save settings`, the defaults are always what you get.
- **The airport is never saved** — you pick one each time.
- Old files are read once: `setting.json` (colours) and `AirportSurveillanceRadar.config` /
  `AerodromeRadar.config` / `AirportRunways.config` (settings) from earlier builds. A `settings.json` still
  next to the DLL is migrated to the profile folder.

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
| Labels | per kind (Departure / Arrival / Local / Other), eight cells each, **all on by default** |
| Units | **km / m / km/h** by default; distance, altitude and speed switch independently |
| Air / ground / compass | air **on**, ground **off**, compass **off** |
| Always on top / Start with vatSys | **off** / **off** |
| Airport / Rotate follow RS SMR | **on** / **on** when the API is there |
| Altitude filters | off (both boxes empty) |

Units: extensions, reminder line, mark interval and ring spacing in **kilometres**; leader line in
**minutes**; rotation and spoke angles in **degrees**; altitude filters in **feet**; range in **nautical
miles**.

### Radial lines

`Range Rings ▸ → Radial lines (0 = off, max 20)`

Bearing lines radiate from the middle of the runway system; they need the range rings to be on.

- **0–20** lines (0 turns them off), one every **360 ÷ count** degrees (eight lines: 0°, 45°, 90° …);
- **length = the reach of the rings**: they run out to the **outermost** ring even when the view is zoomed in
  too far to show it (the excess is clipped by the window), and when the ring itself is off screen they run
  right out to the **window edge**;
- each line carries its **bearing** (`000/045/090` …) at the far end: on the ring when it is on screen, pushed
  inwards along the line when it is not, and nudged 9 px to the right of the line so the numbers never pile
  up in a corner;
- like the rings, every ring up to the last one is produced when a count is set (auto stops at the edge of the
  view), and rings entirely outside the window are not drawn at all (so panning stays smooth at high zoom);
- the count is saved in `settings.json` as `radials` by `Save settings`.

## Known limitations

- Airport data comes from the profile's `Airspace.xml`; an airport without runway coordinates cannot be
  drawn.
- Flight plans are looked up **by callsign** from a store fed by `OnFDRUpdate`, with
  `RadarTrack.CoupledFDR` filling in when the track is coupled; a lookup miss also sweeps `FDP2.FDRs` at most
  once every 5 seconds. "No plan" therefore means neither source had the flight.
- The window remembers its position and size across vatSys restarts (`windowx` / `windowy` / `windoww` /
  `windowh` in `settings.json`); the normal bounds are saved when vatSys itself closes.

## Repository layout

```text
src\                          the plug-in sources (C# 5, .NET Framework 4.0 / x86)
    AirportSurveillanceRadar.cs   entry point, window, right-click menu, settings
    RunwayDiagram.cs              the chart control: geometry, chart drawing, input
    TrafficDraws.cs               targets, labels, velocity vectors, history trails
    RunwayData.cs                 Airspace.xml and runway data
    Traffic.cs                    targets, tracks and the plan snapshot
    FlightPlans.cs                flight plan lookup by callsign
    Color.cs                      the colour table and settings.json
    ValuePrompt.cs                number parsing and formatting for the menu boxes
    Properties\AssemblyInfo.cs    version and InternalsVisibleTo
selftest\                     the self test (668 checks, no running vatSys)
    AirportSurveillanceRadarSelfTest.cs
    run-selftest.ps1              builds and runs it; writes no images unless -Previews
    preview\preview-readme.png    the picture above, a real window screenshot
build.ps1                     one command, output in dist\
sample-settings.json          what the settings file looks like (reference only, never read)
dist\                         build output (AirportSurveillanceRadar.dll / .pdb)
selftest\generated\           pictures, written only with -Previews (not committed)
```

`dist\`, `selftest\bin\` and `selftest\run\` are produced by the scripts; `selftest\generated\` appears only
when `-Previews` is used. None of them is a source file.

## Building

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

| Switch | Effect |
| --- | --- |
| `-VatSysBin` | where `vatSys.exe` lives; overrides the default `D:\Application\vatSys\bin` |
| `-CscPath` | use a specific `csc.exe` |
| `-OutDir` | output folder, `dist\` by default |
| `-DebugBuild` | full debug build (`/debug:full`, `/optimize-`, `DEBUG;TRACE`) |

The build prefers a Roslyn `csc.exe` under `.build\`, then one from Visual Studio, then the .NET Framework
C# 5 compiler. It compiles with `/langversion:5 /platform:x86` against the framework assemblies and the
installed `vatSys.exe`, and writes `AirportSurveillanceRadar.dll` and its `.pdb`. It produces or copies no
image; stale README copies and any image in `dist\` are removed, and the Internet zone mark (MOTW) is cleared
from everything it writes.

The assembly version is `1.8.3.0` (`src/Properties/AssemblyInfo.cs`); v1.8.3 is dated 2026-12-22.

### Self test

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1          # test the current build
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild # rebuild first
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Previews # also write the PNGs
```

**668 checks**: the coordinate/bearing/projection geometry and north-up screen mapping, runway centring,
extensions and marks, the reminder line, rings and spokes, label layout, the per-kind
label fields (Departure / Arrival / Local / Other, all cells on by default), the three independent unit
switches (nm/km, ft/m, kt/km/h), the per-runway extension switches, the chart cleared on a vatSys disconnect, traffic colouring, the four
handoff/jurisdiction states (solid dot, transnotify,
flashing, 65 % opacity, the 1-minute auto-restore and the middle-click restore), the CONT-state requirement for "actually controlled", the plan-update refresh that
makes a handoff show immediately, the ring keeping its crew colour, only the label and centre dot blinking,
the trail and velocity vector keeping their colour, never blinking and fading the moment the aircraft is
accepted, the velocity vector clipped inside the circle for this controller's flights, overlap of a history dot with the beacon, the centre
cross following the rings, opaque rings and radials, the leader line clearing only actual text, the REMARK
being read-only on another controller's flight, **F6** forwarding to vatSys' Contact Me, menu structure and
tick states, the vatSys **Windows** menu caption, the menu using the profile's Window Backgrounds and
Interactive Text throughout, its input boxes with a 1-pixel single border,
`settings.json` round trips and the migration of the older files,
plus a few pixel-level checks on real renders. The README picture is `selftest\preview\preview-readme.png`
(a real window screenshot); `-Previews` writes the test's own renders to `selftest\generated\`, and a normal
run writes no images at all.

The script compiles the test against `dist\AirportSurveillanceRadar.dll` and the installed `vatSys.exe`, then
runs it in a scratch folder whose vatSys files are hard links to the installation (nothing is copied into
`selftest\bin`); it does not start vatSys. `-Rebuild` runs `build.ps1` first, `-SkipRun` builds only,
`-RunDir` puts the scratch folder elsewhere, `-KeepRunDir` keeps it, and `-Previews` writes the PNGs.

## Troubleshooting

- **`vatSys\bin not found`** — pass `-VatSysBin 'D:\Application\vatSys\bin'`, or the real installation path.
- **`No csc.exe found`** — pass a compiler with `-CscPath`.
- **The plug-in is not in the Windows menu** — check that the DLL is in
  `<profile>\Plugins\AirportSurveillanceRadar\`, then restart vatSys. If vatSys refuses to load it with
  `0x80131515`, the file still carries the Internet zone mark; clear it with `Unblock-File`.
- **Both the old and the new plug-in load** — remove `Plugins\AirportRunways\`; vatSys would load both copies
  of the plug-in otherwise.
- **The airport list is empty, or the chart says `AIRPORT NOT CHOSEN`** — no `Airspace.xml` was found next to
  the profile or in vatSys' dataset path. The file is read on the first window.
- **Settings are not restored** — only `Save settings` writes menu settings, and the closing of vatSys writes
  the window bounds; the airport is never saved.
- **The Radar Switcher entries are greyed out** — Radar Switcher is not installed, or it reports no active
  window name.
- **The self test tests an old build** — run it with `-Rebuild`.

## Licence

This project is licensed under the **GNU General Public License v3.0**. See [LICENSE](LICENSE) for the full text.

Copyright (C) 2026 FXSY-0002
