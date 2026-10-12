# AirportRunways — a runway layout window

**摘要**：选一个机场，窗口就以**跑道正中间**为中心，按正北朝上画出所有跑道（实心色块特别标注）、
跑道头的**跑道编号**、以及两端**延长出去的跑道中线**。跑道航向是**用两端跑道头坐标算出来的真方位**
（`vatsys.Conversions.CalculateTrack`），**绝不按编号推断** —— 编号是磁方位且经过四舍五入，在你这套数据里
最大能差 13°。窗口左侧还有一栏读数，把"实测真方位"和"编号暗示的方位"并排列出来，一眼就能看出区别。

A window that shows an airport's runway layout: it lists the airports of the **profile's
`Airspace.xml`**, and draws the selected one centred on the **middle of its runway system**, north up,
with every runway as a filled strip, its **designator at each threshold**, and the **centreline
extended** past both ends.

```
Main window -> Tools -> Airport Runways
ASD window  -> Tools -> Airport Runways
```

| Left panel | Right panel |
| --- | --- |
| search box (ICAO or name) | the chart |
| airport list | range buttons: `Fit`, `0.5`, `1`, `2`, `5`, `10`, `20 NM`, `Extension 5/10/20 NM` |
| heading readout per runway | mouse wheel zooms, drag pans, double click re-fits |

The status line carries the summary: ICAO, name, range, longest runway, and the note that the
headings are measured from the coordinates. The last airport and extension length are remembered in
`AirportRunways.config` next to the DLL.

## Where the data comes from

`Profile\Airspace.xml`, section `<Airports>` — the only place that has threshold coordinates:

```xml
<Airport ICAO="ZSJN" FullName="YAOQIANG" Position="+365125.999+1171258.000" Elevation="75">
  <Runway Name="01" Position="+365027.892+1171257.560" />
  <Runway Name="19" Position="+365224.679+1171257.560" />
</Airport>
```

* the position strings are parsed by vatSys' own `vatsys.Coordinate`, which is what its XML
  serializer uses (`Coordinate.ParseIsoString`) — no home-made DMS parsing;
* the profile folder is found from the plug-in's own location (`<profile>\Plugins\AirportRunways\`,
  so two levels up), with vatSys' `Settings.DatasetPath` as the fallback.

## Why the heading is measured, never read from the name

A designator is the **magnetic** heading rounded to ten degrees ("01" = 010), so it is a label, not a
direction. Each physical runway is the pair of ends that form it, and its heading is the true track
between the two thresholds:

```
runway.TrueHeadingDeg = Conversions.CalculateTrack(firstThreshold, secondThreshold)
```

Numbers from the Shanghai profile, printed by the self test:

| runway | measured (true) | designator implies | difference |
| --- | --- | --- | --- |
| ZSJN 01/19 | 000.0 | 010 | 10.0 |
| ZSFZ 04/22 | 026.9 | 040 | **13.1** (the largest in this dataset) |

Pairing the two ends is the *only* thing the designator is trusted for, and even that is just a
label lookup: `16L` pairs with the reciprocal `34R` (number +18, side swapped), which is what the
data does at ZSPD — `16L/34R`, `16R/34L`, `17L/35R`, `17R/35L`. Ends with no reciprocal end in the
file (three of them in this profile) are listed as such instead of being invented, and the log names
them.

## The centre and the drawing

* **Centre**: the length-weighted average of the runway midpoints. For a single runway that is exactly
  its midpoint; for parallel runways it is the middle between them. It is *not* the airport reference
  point from the file — at ZSPD those differ by 1.26 km.
* **Runways**: filled strips in the profile's `InteractiveText` colour, with a darker border and
  threshold bars at both ends. `Airspace.xml` has no width, so a nominal 45 m is used, with a minimum
  of 3 px so it stays visible when zoomed out.
* **Extensions**: the centreline is dashed (`HighlightedText`) and continues past each threshold
  along that end's **measured** heading, 5/10/20 NM (the `Extension` button cycles them), clipped by
  the window.
* **Labels**: the designator is drawn at each threshold, rotated to read along the runway and never
  upside down. The rotated-text check is in the self test.
* **Furniture**: range rings with labels on the 135° spoke, a north arrow, a scale bar, a caption,
  and a yellow crosshair on the runway middle the view is centred on.
* All colours come from the profile (`WindowBackground`, `InteractiveText`, `HighlightedText`,
  `NonInteractiveText`, `WindowWarning`), so the chart follows `Colours.xml`.

Mouse: wheel zooms (0.2–100 NM), left-drag pans, double-click re-fits. `Fit` re-centres and just fits
the runway group, but never closer than 1.2 NM, so some of the extension is always visible.

## Traffic

Aircraft inside the view are drawn with their **position circle**, their **history trail**, the
**one-minute prediction line**, and a **label**:

```
callsign        landing runway
aircraft type   wake category
altitude        speed
```

| Cell | Source |
| --- | --- |
| callsign | `FDR.Callsign`, else `NetworkPilot.Callsign`, else the transponder code |
| landing runway | `FDR.ArrivalRunway.Name` (the departure runway when the flight plan has no arrival runway) |
| aircraft type | `FDR.AircraftType` |
| wake category | `FDR.AircraftWake` |
| altitude | `RadarTrack.CorrectedAltitude` — `FL350`, `5000ft` or `GND` |
| speed | `RadarTrack.GroundSpeed`, knots |

**Colours**: an aircraft whose `FDR.DepAirport` is the airport on screen — one of *your* departures —
is drawn **blue**, everything else **yellow**. Blue comes from the profile's `Colours.Identities.Announced`,
yellow from `WindowWarning`, so both follow `Colours.xml`.

**Dragging**: hold the left button on a label and it follows the mouse; the offset is kept per callsign
for the session and is measured from the aircraft, so the label stays with it as it moves. Double
click a label to put it back, or double click empty chart to re-fit. A **leader line** runs from the
label to the middle of the aircraft circle, and the label sits on a translucent plate so it stays
readable over runways and centrelines.

The rest comes from vatSys, so the picture matches the ASD:

| What | vatSys |
| --- | --- |
| position | `RadarTrack.LatLong` |
| heading / speed / level | `RadarTrack.Heading`, `.GroundSpeed`, `.CorrectedAltitude`, `.VerticalSpeed` |
| on the ground / coasting | `RadarTrack.OnGround`, `.Coasting` (a coasting track is drawn dimmer) |
| **history trail** | `RadarTrack.PositionHistory` — the same queue the ASD draws its dots from |
| **prediction line** | `GroundSpeed / 60` NM per minute along `Heading`, built with `Conversions.CalculateLLFromBearingRange` |

The prediction is vatSys' own velocity vector: `ASDControlDX.PaintASDTrack` draws
`min(MMI.VelocityVectors, 5)` one-minute segments of exactly that length, so the line here is the same
line — one minute by default.

`OnRadarTrackUpdate` can be called from a background thread, so the plug-in keeps a locked store of
immutable snapshots and the painting code only reads copies. Tracks that stop updating are dropped
after 30 s. Only aircraft inside the view (1.15 × the range) are drawn, and a label is moved to the
nearest free slot if another label is already there.

The buttons under the chart control it:

| Button | Cycles | Default |
| --- | --- | --- |
| `Traffic on/off` | — | on |
| `Ground on/off` | — | on (aircraft on the ground can be hidden) |
| `Vector N min` | 1 → 2 → 3 → 5 | `MMI.VelocityVectors` (vatSys' own setting, 1–5) |
| `Dots N` | 0 → 3 → 5 → 10 | `MMI.HistoryDots` (vatSys' own setting, 0–20) |

The chart repaints twice a second while traffic is on and the window is visible. All of it is
persisted in `AirportRunways.config`.

## Install

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1              # ZSHA FIR Shanghai by default
powershell -ExecutionPolicy Bypass -File .\install.ps1 -AllProfiles
```

`Deploy.cmd` does the same by double-click. Then restart vatSys. If you copy the folder by hand, run
`Unblock.cmd` once (vatSys.exe.config does not enable `<loadFromRemoteSources>`, so a DLL carrying
the "downloaded from another computer" mark fails with `HRESULT 0x80131515`).

## Self test

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild
```

93 checks, all passing. It runs outside vatSys (32-bit, vatSys' own DLLs next to it) and covers:

1. the coordinate format (`+365027.892+1171257.560` → 36.841081/117.215989) and that rubbish is
   rejected;
2. reading the real profile's `Airspace.xml`: 55 airports, 131 runway ends, 64 physical runways,
   3 unpaired ends, ~20 ms;
3. the pairing, including the L/R swap at ZSPD;
4. **headings**: every one is inside 000–360, the reciprocal direction is 180° away (the worst case in
   the dataset is 0.02°, which is meridian convergence on a 3.4 km runway), ZSJN 01/19 measures 000.0°
   against `vatsys.Conversions.CalculateTrack` **and** against the test's own independent
   great-circle bearing formula, the length comes out at 3605 m, and the largest measured/designator
   difference in the dataset is reported;
5. the centre: a single-runway airport is centred on that runway's midpoint, and ZSPD/ZSSS/ZSJN match
   the weighted runway midpoints to within 0.01 m;
6. the geometry: north is up, bearings 000/090/180 map to up/right/down, 2 NM fits a 400×400 viewport
   at 90 px/NM, `NiceDistance` picks round numbers, label angles are never upside down;
7. the extensions leave the threshold *away* from the strip and go further from the centre;
8. **the window wiring**: the list is filled from the data, selecting ZSPD drives the diagram, the
   readout shows the measured headings, the search box filters, and the status line is honest;
9. **traffic**: every `RadarTrack`/`RadarTrackHistory` member the chart reads is pinned by name and
   type, `GS/60 × minutes` is checked (480 kt → 8 NM a minute), `CalculateLLFromBearingRange` lands
   8 NM east on a 090 heading, the store publishes/prunes/clears, the range filter keeps a target at
   3 NM and drops one at 12 NM, and an aircraft's label never overlaps another's;
10. a render smoke test that writes `selftest\preview\preview-<ICAO>.png` for ZSPD, ZSJN and ZSSS
    plus `preview-ZSPD-traffic.png` with three synthetic aircraft (one on final with a trail, one
    lined up, one climbing out) — the previews below are produced by it. This is what caught the
    paint code disposing vatSys' shared `MMI.eurofont_*` fonts (the first chart drew, every later one
    threw).

## Files

| File | Purpose |
| --- | --- |
| `RunwayData.cs` | reads `Airspace.xml`, pairs the runway ends, measures the headings |
| `RunwayDiagram.cs` | the chart: projection, fit, strips, extensions, labels, furniture, traffic |
| `Traffic.cs` | the aircraft store fed by `OnRadarTrackUpdate`, and the prediction maths |
| `AirportRunways.cs` | the plug-in: menu entries, window, settings, log |
| `build.ps1`, `install.ps1`, `Deploy.cmd`, `unblock.ps1`, `Unblock.cmd` | build and deploy |
| `selftest\` | the self test and the preview PNGs |
| `AirportRunways.config` / `.log` | created at runtime next to the DLL |
