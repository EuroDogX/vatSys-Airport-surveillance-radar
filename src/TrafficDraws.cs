// TrafficDraws.cs — radar targets, labels, velocity vectors and history trails.
//
// Split out of RunwayDiagram.cs: everything that draws one aircraft and its label lives here.
// RunwayDiagram is partial, so these methods still use its projection, colours and traffic state.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using vatsys;

namespace Asr
{
    internal sealed partial class RunwayDiagram
    {
        // ------------------------------------------------------------------ traffic

        /// <summary>How far outside the control an aircraft may still be and be worth drawing.</summary>
        internal const float OffscreenMargin = 60f;

        /// <summary>
        /// Every aircraft inside the view: its history trail, the one-minute prediction line (vatSys'
        /// velocity vector) and a circle on where it is now.
        ///
        /// What counts as "inside" is the window itself, not the circle that fits its shorter side: on a
        /// wide window an aircraft can be well outside that circle and still be plainly on screen, and
        /// culling it there made targets vanish as the chart was zoomed.
        /// </summary>
        private void DrawTraffic(Graphics g, Font font, Font smallFont)
        {
            if (centre == null) return;

            double range = RangeNm;
            if (range <= 0) return;

            labels.Clear();

            foreach (TrafficTarget target in TrafficStore.Snapshot())
            {
                if (target == null || target.Position == null) continue;
                if (!showGround && target.OnGround) continue;
                if (!AltitudeVisible(target.AltitudeFt)) continue;

                PointF at = Project(target.Position);
                if (at.IsEmpty) continue;
                if (!OnScreen(at)) continue;

                DrawTarget(g, font, smallFont, target, at, LabelHidden(target), BeaconCoreHidden(target));
            }

            // Leader lines last, so they run over the chart rather than under it.
            foreach (LabelBox box in labels)
            {
                if (box.Hidden) continue;

                DrawLeader(g, box);
            }

            DrawLabelPreview(g);
        }

        /// <summary>
        /// vatSys' move preview: the label stays put, while a line, the target rectangle and an X at
        /// the anchor show where the next right click would put it.
        /// </summary>
        private void DrawLabelPreview(Graphics g)
        {
            if (!movingLabel || movingLabelKey == null) return;

            LabelBox box;
            if (!TryGetLabelBox(movingLabelKey, out box)) return;

            PointF anchor = LabelAnchor(box.Symbol, previewDirection, previewLength);
            bool leftSide = previewDirection > 4 && previewDirection < 12;
            // Snap the preview rectangle to whole pixels so its 1 px border is crisp, as in vatSys.
            float left = (float)Math.Round(leftSide ? anchor.X - box.Box.Width : anchor.X);
            float top = (float)Math.Round(anchor.Y - box.FirstRowHeight);
            float boxWidth = (float)Math.Round(box.Box.Width);
            float boxHeight = (float)Math.Round(box.Box.Height);

            SmoothingMode smoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            using (var pen = new Pen(Color.FromArgb(235, Color.White), 1f))
            {
                // The preview leader starts on the beacon circle, exactly like a normal leader.
                g.DrawLine(pen, CircleEdge(box.Symbol, anchor, SymbolRadius), anchor);
                g.DrawRectangle(pen, left, top, boxWidth, boxHeight);
            }
            g.SmoothingMode = smoothing;
        }

        /// <summary>Where a line from a circle's centre towards a point leaves the circle.</summary>
        private static PointF CircleEdge(PointF centre, PointF toward, float radius)
        {
            double dx = toward.X - centre.X;
            double dy = toward.Y - centre.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length <= radius || length < 0.001) return centre;

            return new PointF(
                centre.X + (float)(dx / length * radius),
                centre.Y + (float)(dy / length * radius));
        }

        /// <summary>The X-shaped pointer vatSys uses while a label is being moved.</summary>
        private Cursor MoveCursor()
        {
            if (moveCursor != null) return moveCursor;

            // vatSys keeps its interactive X cursor as the embedded .cur resource
            // vatsys.Properties.Resources.interactive; use that exact cursor when it can be read.
            try
            {
                Type resources = typeof(MMI).Assembly.GetType("vatsys.Properties.Resources", false);
                PropertyInfo property = resources == null ? null : resources.GetProperty("interactive",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                byte[] data = property == null ? null : property.GetValue(null, null) as byte[];

                if (data != null && data.Length > 0)
                {
                    using (var stream = new MemoryStream(data))
                    {
                        moveCursor = new Cursor(stream);
                    }

                    if (moveCursor != null) return moveCursor;
                }
            }
            catch
            {
                // fall back to the drawn X below
            }

            using (var bitmap = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;

                    using (var outline = new Pen(Color.Black, 5f))
                    {
                        g.DrawLine(outline, 7, 7, 24, 24);
                        g.DrawLine(outline, 7, 24, 24, 7);
                    }

                    using (var pen = new Pen(Color.White, 3f))
                    {
                        g.DrawLine(pen, 7, 7, 24, 24);
                        g.DrawLine(pen, 7, 24, 24, 7);
                    }
                }

                moveCursor = new Cursor(bitmap.GetHicon());
            }

            return moveCursor;
        }

        /// <summary>True when a point is inside the control, or close enough to its edge to matter.</summary>
        internal bool OnScreen(PointF at)
        {
            return at.X >= -OffscreenMargin && at.X <= Width + OffscreenMargin
                && at.Y >= -OffscreenMargin && at.Y <= Height + OffscreenMargin;
        }

        private void DrawTarget(Graphics g, Font font, Font smallFont, TrafficTarget target, PointF now,
            bool hideLabel, bool hideCore)
        {
            if (now.IsEmpty) return;

            // One colour per aircraft, from its flight plan; vatSys' own data is taken as it comes. A
            // transfer - to us, or one of ours waiting to be accepted - wears the transnotify colour.
            Color colour = DrawColour(target);

            // A flight handed off by us that the receiver has accepted stays slightly transparent until
            // the controller acknowledges it with a middle click, so it reads as "no longer mine".
            Color labelColour = Dimmed(target) ? DimmedColour(colour) : colour;

            // The history dots and the velocity vector do not join the blink; they are left at full
            // strength while the aircraft flashes, and only fade once it settles into the dimmed state.
            Color trailColour = TrailColour(target);
            DrawHistory(g, target, trailColour, now);
            DrawPrediction(g, target, trailColour);

            // Only the label and the dot in the middle of the beam blink; the ring, the trail and the
            // velocity vector are always drawn.
            DrawBeacon(g, target, now, hideCore);

            // A handoff blinks the label: hidden for half a second, then back. A blinking label is laid
            // out as usual and simply not drawn, so it can still be grabbed and dragged while it is in
            // its hidden half.
            DrawLabel(g, font, smallFont, target, now, labelColour, !hideLabel);
        }

        /// <summary>How far the dot in the middle of the beam reaches from the centre, in pixels.</summary>
        internal const float BeaconCoreRadius = 4f;

        /// <summary>
        /// True when the beam has a filled dot in the middle: a flight that is this controller's, or one
        /// in a handoff. Everything else is left completely hollow.
        /// </summary>
        internal static bool BeaconHasCore(TrafficTarget target)
        {
            if (target == null) return false;

            return target.Controlled || target.HandoffIn || target.HandoffOut;
        }

        /// <summary>
        /// The colour of the beam's ring. It is always the crew colour: a handoff only recolours the dot
        /// in the middle (and the label). An accepted flight's ring is drawn transparent.
        /// </summary>
        internal Color BeaconRingColour(TrafficTarget target)
        {
            if (target == null) return traffic;

            Color colour = BaseTrafficColour(target);
            return Dimmed(target) ? DimmedColour(colour) : colour;
        }

        /// <summary>
        /// The colour of the dot in the middle of the beam: transnotify for a flight in a handoff, and the
        /// crew colour for one this controller is working.
        /// </summary>
        internal Color BeaconCoreColour(TrafficTarget target)
        {
            if (target == null) return traffic;

            if (target.HandoffIn || target.HandoffOut) return trafficTransNotify;

            return BaseTrafficColour(target);
        }

        /// <summary>
        /// Where the aircraft is now: a ring, plus a dot in the middle for a flight that is this
        /// controller's or in a handoff. The dot is inset from the ring, so the beam is never a solid
        /// disc, and a flight with neither relation is left completely hollow.
        ///
        /// A flight we are handing off shows the transfer colour in the dot. An incoming handoff wears it
        /// on both the ring and the dot, and only the dot blinks: the ring stays put.
        /// </summary>
        private void DrawBeacon(Graphics g, TrafficTarget target, PointF now, bool hideCore)
        {
            Color ringColour = BeaconRingColour(target);
            Color coreColour = BeaconCoreColour(target);

            using (var pen = new Pen(ringColour, 1.6f))
            {
                g.DrawEllipse(pen, now.X - SymbolRadius, now.Y - SymbolRadius,
                    SymbolRadius * 2, SymbolRadius * 2);

                if (BeaconHasCore(target) && !hideCore)
                {
                    using (var core = new SolidBrush(coreColour))
                    {
                        g.FillEllipse(core, now.X - BeaconCoreRadius, now.Y - BeaconCoreRadius,
                            BeaconCoreRadius * 2, BeaconCoreRadius * 2);
                    }
                }

                // A selected aircraft wears a second ring outside its symbol: the symbol itself is left as
                // it is, so the selection reads at a glance without hiding the aircraft.
                if (selectedKey != null && string.Equals(selectedKey, target.Key, StringComparison.OrdinalIgnoreCase))
                {
                    float ring = SymbolRadius + SelectionRingGap;
                    g.DrawEllipse(pen, now.X - ring, now.Y - ring, ring * 2, ring * 2);
                }
            }
        }

        /// <summary>
        /// The label: three rows, the second one carrying the distance after the wake category.
        ///
        ///     callsign        landing runway
        ///     aircraft type   wake category   distance
        ///     altitude        speed
        ///
        /// Which fields appear comes from the right-click menu. The callsign row lines its two fields up;
        /// every other row puts its fields one after another, so the label stays narrow. A label the user
        /// dragged keeps its offset; the rest are placed by trying the candidate offsets in turn and
        /// taking the first that does not sit on a label already placed, so traffic on final and on the
        /// ground does not print its labels on top of each other.
        /// </summary>
        /// <summary>
        /// The runway named in the label. A flight that left this airport is shown the runway it is
        /// leaving from (while it is still on the ground, or when it is not also inbound); a flight
        /// inbound here is shown the runway it will land on.
        /// </summary>
        internal string RunwayText(TrafficTarget target, TrafficKind kind)
        {
            if (target == null) return null;
            if (!ShowLabelField(kind, LabelField.LandingRunway)) return null;

            bool departsHere = kind == TrafficKind.Departure
                || (kind == TrafficKind.Local && Departs(target));
            bool arrivesHere = kind == TrafficKind.Arrival
                || (kind == TrafficKind.Local && Arrives(target));

            // A local flight still on the ground is taking off; once airborne it is inbound.
            if (departsHere && (!arrivesHere || target.OnGround))
                return FirstRunway(target.DepartureRunway, target.LandingRunway);

            return FirstRunway(target.LandingRunway, target.DepartureRunway);
        }

        private bool Departs(TrafficTarget target)
        {
            return airport != null && target.DepartureAirport != null
                && string.Equals(target.DepartureAirport, airport.Icao, StringComparison.OrdinalIgnoreCase);
        }

        private bool Arrives(TrafficTarget target)
        {
            return airport != null && target.ArrivalAirport != null
                && string.Equals(target.ArrivalAirport, airport.Icao, StringComparison.OrdinalIgnoreCase);
        }

        private static string FirstRunway(string first, string second)
        {
            if (!string.IsNullOrEmpty(first)) return first;
            return string.IsNullOrEmpty(second) ? null : second;
        }

        private void DrawLabel(Graphics g, Font font, Font smallFont, TrafficTarget target, PointF now,
            Color colour, bool draw)
        {
            TrafficKind kind = KindOf(target);
            bool showRemark = ShowLabelField(kind, LabelField.Remark);

            double? distanceKm = ShowLabelField(kind, LabelField.Distance)
                ? TargetDistanceKm(target)
                : null;

            bool altitudeInFeet = target.AltitudeFeetOverride ?? altitudeFeet;
            bool speedInKnots = target.SpeedKnotsOverride ?? speedKnots;

            string[][] cells = new string[][]
            {
                new string[]
                {
                    ShowLabelField(kind, LabelField.Callsign) ? target.Label : null,
                    RunwayText(target, kind)
                },
                new string[]
                {
                    ShowLabelField(kind, LabelField.Type) ? target.AircraftType : null,
                    ShowLabelField(kind, LabelField.Wake) ? target.WakeCategory : null,
                    distanceKm == null ? null : FormatLabelDistance(distanceKm.Value, !distanceNm)
                },
                new string[]
                {
                    // The climb / descent mark rides in the altitude cell, right after the level.
                    ShowLabelField(kind, LabelField.Altitude)
                        ? LevelTextWithTrend(target.AltitudeFt, target.OnGround, target.VerticalSpeedFpm,
                            !altitudeInFeet, target.Coasting)
                        : null,
                    ShowLabelField(kind, LabelField.Speed) ? target.SpeedTextFor(!speedInKnots) : null
                },
                new string[]
                {
                    // The operator data, at the foot of the label, the way the ASD puts it there. When
                    // Remark is switched on the row is always reserved — an empty one draws nothing —
                    // so it can be clicked to type the first remark; switched off, the row is gone.
                    showRemark ? target.Remark : null
                }
            };

            SizeF[][] sizes = new SizeF[cells.Length][];
            float callsignColumn = 0;
            float height = 0;

            // One space between two fields, and no frame around the label.
            float gap = SmallestGap(g, font, smallFont);

            // The callsign row lines its two fields up as a little table; every other row puts its
            // fields one after another, so the label stays narrow. The box is as wide as the widest row,
            // which is normally the callsign row.
            var rowWidth = new float[cells.Length];

            for (int row = 0; row < cells.Length; row++)
            {
                Font rowFont = row == 0 ? font : smallFont;
                sizes[row] = new SizeF[cells[row].Length];
                bool rowUsed = false;
                float used = 0;

                for (int column = 0; column < cells[row].Length; column++)
                {
                    sizes[row][column] = g.MeasureString(cells[row][column] ?? string.Empty, rowFont);
                    if (string.IsNullOrEmpty(cells[row][column])) continue;

                    rowUsed = true;
                    used += sizes[row][column].Width;
                }

                // The remark row keeps its height even when it is empty: that strip is what is clicked to
                // type the first remark, and it has to sit inside the label box to be hit — but only
                // while the Remark field itself is switched on.
                if (!rowUsed && (row != cells.Length - 1 || !showRemark)) continue;

                if (!rowUsed)
                {
                    // MeasureString("") has no height, so the row's own font says how tall the strip is.
                    height += RowFont(cells, row, font, smallFont).GetHeight(g) * LabelRowPitch;
                    rowWidth[row] = 1f;
                    continue;
                }

                if (row == 0 && sizes[0].Length > 0) callsignColumn = sizes[0][0].Width;

                height += sizes[row][0].Height * LabelRowPitch;
                rowWidth[row] = used + gap * (CountCells(cells[row]) - 1);
            }

            if (rowWidth.Length > 0 && !string.IsNullOrEmpty(cells[0][1]))
                rowWidth[0] = callsignColumn + gap + sizes[0][1].Width;

            float width = 0;
            for (int row = 0; row < rowWidth.Length; row++) width = Math.Max(width, rowWidth[row]);

            if (width <= 0 || height <= 0) return;

            float firstRowHeight = sizes[0][0].Height * LabelRowPitch;

            PointF offset;
            bool westSide = false;
            if (mouseDragEnabled)
            {
                // No automatic arrangement anywhere: a label that was not dragged sits at a fixed
                // leader length to the right of the aircraft.
                if (!TryGetLabelOffset(target.Key, out offset))
                {
                    offset = new PointF((float)leaderLength, -height / 2f);
                }
            }
            else
            {
                // vatSys mode: the label lives on the track's direction/leader length, never on an
                // automatic collision scan. Right-clicking the symbol is what moves it.
                offset = VatSysLabelOffset(target, now, width, height, firstRowHeight, out westSide);
            }

            var box = new RectangleF(now.X + offset.X, now.Y + offset.Y, width, height);

            var placement = new LabelBox();
            placement.Key = target.Key;
            placement.Box = box;
            placement.Symbol = now;
            placement.Colour = colour;
            placement.FirstRowHeight = firstRowHeight;

            if (!mouseDragEnabled)
            {
                // vatSys draws the leader to the anchor on the label's target-side edge, at a row
                // boundary (default: the bottom of the first row), never into the middle of the box.
                placement.LeaderAnchor = new PointF(
                    westSide ? box.Right : box.Left,
                    box.Top + firstRowHeight);
            }

            // The cells of the first row, so the leader line knows where to attach: the right hand
            // corner of the landing runway when the label sits left of the aircraft, the left hand
            // corner of the callsign when it sits right of it.
            placement.CallsignCell = new RectangleF(box.X, box.Y, Math.Max(1f, sizes[0][0].Width), firstRowHeight);
            placement.RunwayCell = string.IsNullOrEmpty(cells[0][1])
                ? RectangleF.Empty
                : new RectangleF(box.X + callsignColumn + gap, box.Y, sizes[0][1].Width, firstRowHeight);

            if (cells.Length > 1 && !string.IsNullOrEmpty(cells[1][1]))
                placement.SecondRowCellX = box.X + sizes[1][0].Width + gap;

            placement.Target = target;
            placement.Hidden = !draw;

            labels.Add(placement);

            if (!draw) return;                      // laid out and hittable, just not painted

            using (var brush = new SolidBrush(colour))
            {
                float y = box.Y;

                for (int row = 0; row < cells.Length; row++)
                {
                    int used = CountCells(cells[row]);

                    // The remark row stays even when it is empty: it is the strip that is clicked to add one.
                    if (used == 0 && (row != cells.Length - 1 || !showRemark)) continue;

                    if (used == 0)
                    {
                        Font emptyFont = RowFont(cells, row, font, smallFont);
                        float emptyRow = emptyFont.GetHeight(g) * LabelRowPitch;
                        // As wide as the label: that whole strip is the click target.
                        placement.RemarkRow = new RectangleF(box.X, y, Math.Max(1f, width), emptyRow);
                        y += emptyRow;
                        continue;
                    }

                    Font rowFont = row == 0 ? font : smallFont;
                    float rowHeight = sizes[row][0].Height * LabelRowPitch;
                    float x = box.X;

                    for (int column = 0; column < cells[row].Length; column++)
                    {
                        string text = cells[row][column];
                        if (string.IsNullOrEmpty(text)) continue;

                        // The callsign row keeps its two fields lined up; the rest sit side by side,
                        // each one right after the field before it.
                        if (column > 0)
                        {
                            x = row == 0
                                ? box.X + callsignColumn + gap
                                : x + gap;
                        }

                        var cellRect = new RectangleF(
                            x, y + (rowHeight - sizes[row][column].Height) / 2f,
                            sizes[row][column].Width, sizes[row][column].Height);
                        placement.TextCells.Add(cellRect);

                        if (row == 2 && column == 0) placement.AltitudeCell = cellRect;
                        if (row == 2 && column == 1) placement.SpeedCell = cellRect;

                        g.DrawString(text, rowFont, brush, x, y + (rowHeight - sizes[row][column].Height) / 2f);

                        if (row != 0) x += sizes[row][column].Width;
                    }

                    // The remark row is the one a click opens the editor from, so remember where it is.
                    if (row == cells.Length - 1 && showRemark)
                        placement.RemarkRow = new RectangleF(box.X, y, Math.Max(1f, rowWidth[row]), rowHeight);

                    y += rowHeight;
                }
            }
        }

        /// <summary>The font a row is drawn in: the big one for the callsign, the small one for the rest.</summary>
        private static Font RowFont(string[][] cells, int row, Font font, Font smallFont)
        {
            return row == 0 ? font : smallFont;
        }

        /// <summary>How many fields of a label row actually hold something.</summary>
        private static int CountCells(string[] row)
        {
            int used = 0;

            foreach (string text in row)
            {
                if (!string.IsNullOrEmpty(text)) used++;
            }

            return used;
        }

        /// <summary>The width of a single space in the label fonts — the gap between two fields.</summary>
        internal static float SmallestGap(Graphics g, Font font, Font smallFont)
        {
            float one = g.MeasureString(" ", smallFont).Width;
            float other = g.MeasureString(" ", font).Width;

            float gap = Math.Min(one, other);
            return gap < 2f ? 4f : gap;
        }

        /// <summary>Vertical speed, in feet per minute, before the climb or descent mark is shown.</summary>
        internal const int TrendThresholdFpm = 300;

        /// <summary>The mark put right of the altitude: ∧ climbing, ∨ descending.</summary>
        internal const string ClimbMark = "\u2227";
        internal const string DescendMark = "\u2228";

        /// <summary>
        /// 1 while climbing, -1 while descending, 0 when level. Same thresholds as vatSys' vertical
        /// indicator (above 300 fpm / below -300 fpm); -9999 is vatSys' "no vertical speed" sentinel.
        /// </summary>
        internal static int VerticalTrend(double verticalSpeedFpm)
        {
            if (double.IsNaN(verticalSpeedFpm) || double.IsInfinity(verticalSpeedFpm)
                || verticalSpeedFpm == -9999.0) return 0;

            if (verticalSpeedFpm > TrendThresholdFpm) return 1;
            if (verticalSpeedFpm < -TrendThresholdFpm) return -1;
            return 0;
        }

        /// <summary>
        /// The altitude cell: "FL350", "5000" or "GND", with ∧ or ∨ straight after it while the aircraft
        /// is climbing or descending.
        /// </summary>
        internal static string LevelTextWithTrend(int altitudeFt, bool onGround, double verticalSpeedFpm)
        {
            return LevelTextWithTrend(altitudeFt, onGround, verticalSpeedFpm, false);
        }

        internal static string LevelTextWithTrend(int altitudeFt, bool onGround, double verticalSpeedFpm, bool metric)
        {
            return LevelTextWithTrend(altitudeFt, onGround, verticalSpeedFpm, metric, false);
        }

        internal static string LevelTextWithTrend(int altitudeFt, bool onGround, double verticalSpeedFpm,
            bool metric, bool coasting)
        {
            string level = TrafficStore.LevelText(altitudeFt, onGround, metric);

            // Like vatSys' LABEL_ITEM_VERTICALINDICATOR: the mark depends only on VerticalSpeed and
            // Coasting, never on altitude or whether the target is on the ground.
            if (coasting) return level;

            int trend = VerticalTrend(verticalSpeedFpm);
            if (trend > 0) return level + ClimbMark;
            if (trend < 0) return level + DescendMark;

            return level;
        }

        /// <summary>
        /// The distance of one mark on an extension: a whole number of kilometres with no decimal point
        /// ("5", "10"). Only an interval that is not a whole number falls back to one decimal, so the
        /// label can never name a different place from the mark it sits on.
        /// </summary>
        internal static string FormatMarkDistance(double kilometres)
        {
            double whole = Math.Round(kilometres);
            if (Math.Abs(kilometres - whole) < 1e-9) return whole.ToString("0", CultureInfo.InvariantCulture);

            return kilometres.ToString("0.#", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// "7.4" or "12" — the distance to the runway or the airport, with the unit left off, the way the
        /// altitude is written without "ft".
        /// </summary>
        internal static string FormatKilometres(double kilometres)
        {
            if (kilometres < 10.0) return kilometres.ToString("0.0", CultureInfo.InvariantCulture);
            return kilometres.ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The label's distance cell: kilometres in metric mode, nautical miles otherwise. No unit is
        /// written, like the altitude column.
        /// </summary>
        internal static string FormatLabelDistance(double kilometres, bool metric)
        {
            if (metric) return FormatKilometres(kilometres);

            double nauticalMiles = kilometres / KilometresPerNm;
            if (nauticalMiles < 10.0) return nauticalMiles.ToString("0.0", CultureInfo.InvariantCulture);
            return nauticalMiles.ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The range ring label: the number of kilometres on its own. The rings are the only thing on the
        /// chart measured in kilometres, so repeating the unit at every ring just adds clutter.
        /// </summary>
        internal static string FormatRingLabel(double kilometres)
        {
            if (kilometres < 10.0) return kilometres.ToString("0.#", CultureInfo.InvariantCulture);
            return kilometres.ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// How far an aircraft is from the airport, in kilometres.
        ///
        /// When the flight plan names a landing runway, that is measured to the threshold of that runway
        /// — the point it will touch down on. When it does not, the distance is to the middle of the
        /// runway system, which is the point the whole chart is built around.
        /// </summary>
        internal double? TargetDistanceKm(TrafficTarget target)
        {
            if (target == null || target.Position == null || airport == null) return null;

            RunwayEnd threshold = null;

            if (!string.IsNullOrEmpty(target.LandingRunway))
            {
                foreach (RunwayEnd end in airport.Ends)
                {
                    if (end == null || end.Position == null) continue;
                    if (!string.Equals(end.Name, target.LandingRunway, StringComparison.OrdinalIgnoreCase)) continue;

                    threshold = end;
                    break;
                }
            }

            if (threshold != null)
                return Conversions.CalculateDistance(target.Position, threshold.Position) * KilometresPerNm;

            Coordinate middle = airport.RunwayCentre();
            if (middle == null) return null;

            return Conversions.CalculateDistance(target.Position, middle) * KilometresPerNm;
        }

        /// <summary>True when the distance shown is the one to a runway threshold, rather than the centre.</summary>
        internal bool HasLandingThreshold(TrafficTarget target)
        {
            if (target == null || airport == null || string.IsNullOrEmpty(target.LandingRunway)) return false;

            foreach (RunwayEnd end in airport.Ends)
            {
                if (end != null && end.Position != null
                    && string.Equals(end.Name, target.LandingRunway, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// vatSys' own label position: the track's ASDLabelDirection (16 steps of 22.5 degrees) and
        /// ASDLabelLeaderLength (0-2 steps of 35 px). The manual values on the target win; the box is
        /// pinned by its first line and flips to the left of the anchor on the western half.
        /// </summary>
        private PointF VatSysLabelOffset(TrafficTarget target, PointF symbol, float width, float height,
            float firstRowHeight, out bool westSide)
        {
            int direction;
            int length;

            if (target != null && target.LabelDirection.HasValue)
            {
                direction = target.LabelDirection.Value;
                length = target.LabelLeaderLength ?? 1;
            }
            else
            {
                Track track = null;
                try
                {
                    track = target != null && target.Fdr != null ? MMI.FindTrack(target.Fdr) : null;
                }
                catch
                {
                    track = null;
                }

                direction = track != null ? track.ASDLabelDirection : 1;
                length = track != null ? track.ASDLabelLeaderLength : 1;
            }

            PointF anchor = LabelAnchor(symbol, direction, length);
            anchor = new PointF((float)Math.Round(anchor.X), (float)Math.Round(anchor.Y));
            westSide = direction > 4 && direction < 12;
            float boxX = westSide ? anchor.X - width : anchor.X;
            float boxY = anchor.Y - firstRowHeight;

            return new PointF(boxX - symbol.X, boxY - symbol.Y);
        }

        /// <summary>
        /// The leader line, from inside the label (clear of its text) to the edge of the aircraft circle.
        /// </summary>
        private void DrawLeader(Graphics g, LabelBox box)
        {
            if (box.LeaderAnchor != PointF.Empty)
            {
                // vatSys mode: the line ends exactly on the anchor at the label's edge.
                using (var pen = new Pen(Color.FromArgb(Math.Min(190, (int)box.Colour.A), box.Colour), 1f))
                {
                    g.DrawLine(pen, CircleEdge(box.Symbol, box.LeaderAnchor, SymbolRadius), box.LeaderAnchor);
                }

                return;
            }

            PointF start;
            PointF end;
            if (!LeaderSegment(box, SymbolRadius, out start, out end)) return;

            // The leader keeps the label's own transparency, and is never brighter than a handoff
            // leader: a dimmed transfer must not grow a bright line.
            using (var pen = new Pen(Color.FromArgb(Math.Min(190, (int)box.Colour.A), box.Colour), 1f))
            {
                g.DrawLine(pen, start, end);
            }
        }

        /// <summary>Clear space kept around a piece of label text by the leader line, in pixels.</summary>
        internal const float LeaderTextGap = 3f;

        /// <summary>
        /// The leader line as two points: where it may start inside the label, and where it meets the
        /// circle around the aircraft.
        ///
        /// The line always aims at the middle of the label. The empty parts of the label are fair game;
        /// it only keeps a small gap around the text that is actually drawn, so it may run through an
        /// empty remark row (or the gaps between fields) without crossing the glyphs. False when there
        /// is no room for a line at all.
        /// </summary>
        internal static bool LeaderSegment(LabelBox box, float symbolRadius, out PointF start, out PointF end)
        {
            start = PointF.Empty;
            end = PointF.Empty;
            if (box == null) return false;

            var middle = new PointF(box.Box.Left + box.Box.Width / 2f, box.Box.Top + box.Box.Height / 2f);

            double dx = box.Symbol.X - middle.X;
            double dy = box.Symbol.Y - middle.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.001) return false;

            double unitX = dx / length;
            double unitY = dy / length;

            // Start at the middle of the label unless a piece of text is in the way: then start just
            // past the last glyph the ray would have crossed (plus the gap).
            double startDistance = 0.0;

            foreach (RectangleF cell in box.TextCells)
            {
                double exit = RayExitDistance(middle, unitX, unitY,
                    RectangleF.Inflate(cell, LeaderTextGap, LeaderTextGap));

                if (!double.IsNaN(exit) && exit > startDistance) startDistance = exit;
            }

            // Never start beyond the label's own border.
            double border = BorderDistance(box.Box, middle, unitX, unitY);
            if (border <= 0.0) return false;                 // the middle is not inside the label
            startDistance = Math.Min(startDistance, border);

            double stop = length - symbolRadius;
            if (startDistance >= stop) return false;         // no room left, or the text fills the way

            start = new PointF((float)(middle.X + unitX * startDistance),
                (float)(middle.Y + unitY * startDistance));
            end = new PointF((float)(middle.X + unitX * stop), (float)(middle.Y + unitY * stop));

            return true;
        }

        /// <summary>
        /// Distance along a ray at which it leaves a rectangle, or NaN when the ray misses it. A
        /// rectangle that lies behind the origin also misses.
        /// </summary>
        private static double RayExitDistance(PointF origin, double unitX, double unitY, RectangleF rect)
        {
            double enter = double.NegativeInfinity;
            double exit = double.PositiveInfinity;

            if (Math.Abs(unitX) < 1e-9)
            {
                if (origin.X < rect.Left || origin.X > rect.Right) return double.NaN;
            }
            else
            {
                double a = (rect.Left - origin.X) / unitX;
                double b = (rect.Right - origin.X) / unitX;
                enter = Math.Max(enter, Math.Min(a, b));
                exit = Math.Min(exit, Math.Max(a, b));
            }

            if (Math.Abs(unitY) < 1e-9)
            {
                if (origin.Y < rect.Top || origin.Y > rect.Bottom) return double.NaN;
            }
            else
            {
                double a = (rect.Top - origin.Y) / unitY;
                double b = (rect.Bottom - origin.Y) / unitY;
                enter = Math.Max(enter, Math.Min(a, b));
                exit = Math.Min(exit, Math.Max(a, b));
            }

            if (exit < enter || exit < 0) return double.NaN;
            return exit;
        }

        /// <summary>
        /// How far a ray from the middle of a rectangle travels before it crosses the border, in pixels.
        /// Zero when the point is not inside the rectangle.
        /// </summary>
        internal static double BorderDistance(RectangleF box, PointF middle, double unitX, double unitY)
        {
            if (!box.Contains(middle)) return 0.0;

            double best = double.MaxValue;

            if (unitX > 1e-9) best = Math.Min(best, (box.Right - middle.X) / unitX);
            if (unitX < -1e-9) best = Math.Min(best, (box.Left - middle.X) / unitX);
            if (unitY > 1e-9) best = Math.Min(best, (box.Bottom - middle.Y) / unitY);
            if (unitY < -1e-9) best = Math.Min(best, (box.Top - middle.Y) / unitY);

            return best == double.MaxValue ? 0.0 : best;
        }

        /// <summary>
        /// The history trail from RadarTrack.PositionHistory. All the dots are drawn in the aircraft's
        /// colour and at full strength: they are not faded with age. A dot that falls on the beacon is
        /// skipped, so the newest point does not sit on top of the symbol.
        /// </summary>
        private void DrawHistory(Graphics g, TrafficTarget target, Color colour, PointF symbol)
        {
            if (historyDots <= 0 || target.History == null || target.History.Length == 0) return;

            int count = Math.Min(historyDots, target.History.Length);
            int first = target.History.Length - count;

            using (var brush = new SolidBrush(colour))
            {
                for (int i = 0; i < count; i++)
                {
                    TrackPoint point = target.History[first + i];
                    if (point == null || point.Position == null) continue;

                    PointF at = Project(point.Position);
                    if (HistoryPointHidden(at, symbol)) continue;

                    float radius = i >= count - 2 ? 2.1f : 1.7f;       // the newest two a little larger

                    g.FillEllipse(brush, at.X - radius, at.Y - radius, radius * 2, radius * 2);
                }
            }
        }

        /// <summary>True when a history dot would land on the beacon and is therefore left out.</summary>
        internal static bool HistoryPointHidden(PointF at, PointF symbol)
        {
            float dx = at.X - symbol.X;
            float dy = at.Y - symbol.Y;
            return dx * dx + dy * dy <= SymbolRadius * SymbolRadius;
        }

        /// <summary>Where the velocity vector leaves the aircraft circle, or false when it never does.</summary>
        internal static bool PredictionStart(PointF centre, PointF tip, float symbolRadius, out PointF start)
        {
            start = centre;

            double dx = tip.X - centre.X;
            double dy = tip.Y - centre.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length <= symbolRadius) return false;

            start = new PointF((float)(centre.X + dx / length * symbolRadius),
                (float)(centre.Y + dy / length * symbolRadius));

            return true;
        }

        /// <summary>
        /// vatSys' velocity vector: one segment per minute, each GroundSpeed/60 NM long, along the
        /// track's heading — built on CalculateLLFromBearingRange, exactly as ASDControlDX.PaintASDTrack
        /// does it. It starts at the centre; for a flight this controller really works, the part inside
        /// the aircraft circle is clipped away so only the dot remains.
        /// </summary>
        private void DrawPrediction(Graphics g, TrafficTarget target, Color colour)
        {
            if (vectorMinutes <= 0 || !(target.GroundSpeedKt > 0)) return;

            double perMinute = TrafficStore.PredictionNm(target.GroundSpeedKt, 1.0);
            if (perMinute <= 0) return;

            PointF origin = Project(target.Position);
            Coordinate previous = target.Position;
            double remaining = vectorMinutes;
            bool started = false;

            using (var pen = new Pen(colour, 1.3f))
            {
                // A whole minute per segment, with a short final segment for a half-minute setting.
                while (remaining > 0.001)
                {
                    double minutes = Math.Min(1.0, remaining);

                    Coordinate next;
                    try
                    {
                        next = Conversions.CalculateLLFromBearingRange(previous, perMinute * minutes, target.HeadingDeg);
                    }
                    catch
                    {
                        return;
                    }

                    PointF to = Project(next);
                    PointF from;

                    if (started)
                    {
                        from = Project(previous);
                    }
                    else if (target.Controlled)
                    {
                        // A flight really under this controller's jurisdiction keeps only the dot
                        // inside the circle: the first bit of the vector is clipped away.
                        if (!PredictionStart(origin, to, SymbolRadius, out from))
                        {
                            previous = next;
                            remaining -= minutes;
                            continue;
                        }
                    }
                    else
                    {
                        // Everything else draws the vector from the centre, as vatSys does.
                        from = origin;
                    }

                    started = true;
                    g.DrawLine(pen, from, to);

                    previous = next;
                    remaining -= minutes;
                }
            }
        }
    }
}
