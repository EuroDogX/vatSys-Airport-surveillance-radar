// RunwayDiagram.cs — draws the runway layout of one airport.
//
// The view is north-up and centred on the middle of the runway system (AirportInfo.RunwayCentre),
// which for the usual airport is exactly the middle of the runway. Each physical runway is drawn as
// a filled strip between its two thresholds — the thresholds come from Airspace.xml and the heading
// from the coordinates (see RunwayData.cs), so the picture cannot be rotated by a wrong designator.
// The centreline is extended beyond both thresholds like a real chart.
//
// All the geometry lives in DiagramGeometry, which takes no dependency on the control, so the self
// test can check the projection, the fit and the extension direction without a window.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using System.Windows.Forms;
using vatsys;

namespace AirportRunwaysPlugin
{
    /// <summary>Flat-earth projection and layout maths, kept away from the UI so it can be tested.</summary>
    internal static class DiagramGeometry
    {
        /// <summary>Offset of a point from the centre in nautical miles: x to the east, y to the north.</summary>
        internal static PointF OffsetNm(Coordinate centre, Coordinate point)
        {
            if (centre == null || point == null) return PointF.Empty;

            double track = Conversions.CalculateTrack(centre, point);
            double distance = Conversions.CalculateDistance(centre, point);
            double radians = Conversions.DegreesToRadians(track);

            return new PointF(
                (float)(distance * Math.Sin(radians)),
                (float)(distance * Math.Cos(radians)));
        }

        /// <summary>
        /// Screen offset of a bearing and distance from the centre: north is up, so y grows downwards.
        /// </summary>
        internal static PointF ScreenOffset(double bearingDeg, double distanceNm, double pixelsPerNm)
        {
            double radians = Conversions.DegreesToRadians(bearingDeg);
            return new PointF(
                (float)(distanceNm * Math.Sin(radians) * pixelsPerNm),
                (float)(-distanceNm * Math.Cos(radians) * pixelsPerNm));
        }

        /// <summary>As above, with the view rotated clockwise by <paramref name="rotationDegrees"/>.</summary>
        internal static PointF ScreenOffset(double bearingDeg, double distanceNm, double pixelsPerNm,
            double rotationDegrees)
        {
            return RotateScreen(ScreenOffset(bearingDeg, distanceNm, pixelsPerNm), rotationDegrees);
        }

        /// <summary>
        /// Rotates a screen offset (y downwards) clockwise. Because a bearing is measured clockwise
        /// from north, rotating the screen by R is the same as adding R to every bearing — which is
        /// what the compass letters and the runway extensions rely on.
        /// </summary>
        internal static PointF RotateScreen(PointF offset, double rotationDegrees)
        {
            if (rotationDegrees == 0) return offset;

            double radians = Conversions.DegreesToRadians(rotationDegrees);
            double cos = Math.Cos(radians);
            double sin = Math.Sin(radians);

            return new PointF(
                (float)(offset.X * cos - offset.Y * sin),
                (float)(offset.X * sin + offset.Y * cos));
        }

        /// <summary>Pixels per nautical mile so that <paramref name="radiusNm"/> fits the viewport.</summary>
        internal static double FitPixelsPerNm(double radiusNm, Size viewport, double marginPixels)
        {
            double half = Math.Min(viewport.Width, viewport.Height) / 2.0 - marginPixels;
            if (half < 10) half = 10;
            if (radiusNm < 0.05) radiusNm = 0.05;

            return half / radiusNm;
        }

        /// <summary>Centre of the viewport plus a nautical-mile offset, with the pan applied.</summary>
        internal static PointF Project(PointF offsetNm, double pixelsPerNm, Size viewport, float panX, float panY)
        {
            return new PointF(
                (float)(viewport.Width / 2.0 + offsetNm.X * pixelsPerNm + panX),
                (float)(viewport.Height / 2.0 - offsetNm.Y * pixelsPerNm + panY));
        }

        /// <summary>As above, with the view rotated clockwise by <paramref name="rotationDegrees"/>.</summary>
        internal static PointF Project(PointF offsetNm, double pixelsPerNm, Size viewport, float panX, float panY,
            double rotationDegrees)
        {
            if (rotationDegrees == 0) return Project(offsetNm, pixelsPerNm, viewport, panX, panY);

            // The offset arrives as east/north; turn it into a screen vector (y downwards) first.
            var screen = new PointF(
                (float)(offsetNm.X * pixelsPerNm),
                (float)(-offsetNm.Y * pixelsPerNm));

            PointF rotated = RotateScreen(screen, rotationDegrees);

            return new PointF(
                (float)(viewport.Width / 2.0) + rotated.X + panX,
                (float)(viewport.Height / 2.0) + rotated.Y + panY);
        }

        /// <summary>True when a point is inside the visible circle, with a margin of slack.</summary>
        internal static bool WithinRange(Coordinate centre, double rangeNm, Coordinate point, double margin)
        {
            if (centre == null || point == null) return false;
            return Conversions.CalculateDistance(centre, point) <= rangeNm * margin;
        }

        /// <summary>A round number of nautical miles near <paramref name="value"/>, for rings and bars.</summary>
        internal static double NiceDistance(double value)
        {
            if (value <= 0) return 1;

            double[] steps = new double[] { 0.1, 0.2, 0.25, 0.5, 1, 2, 2.5, 5, 10, 20, 25, 50, 100, 200 };
            for (int i = 0; i < steps.Length; i++)
            {
                if (value <= steps[i]) return steps[i];
            }

            return steps[steps.Length - 1];
        }

        /// <summary>Text angle that keeps a rotated label readable (never upside down).</summary>
        internal static float UprightAngle(double bearingDeg)
        {
            double screen = Conversions.DegreesToRadians(bearingDeg);
            float angle = (float)(Math.Atan2(-Math.Cos(screen), Math.Sin(screen)) * 180.0 / Math.PI);

            if (angle > 90f) angle -= 180f;
            if (angle < -90f) angle += 180f;
            return angle;
        }
    }

    internal sealed class RunwayDiagram : Control
    {
        private const double RunwayWidthNm = 45.0 / 1852.0;    // 45 m: Airspace.xml has no width
        private const double FitMarginPixels = 38.0;           // room for the threshold labels
        private const double MinimumRangeNm = 1.2;             // so the centreline extensions are visible

        /// <summary>Kilometres in a nautical mile — the unit the menu asks in.</summary>
        internal const double KilometresPerNm = 1.852;

        /// <summary>Which cells the labels show. The menu toggles these.</summary>
        internal enum LabelField
        {
            Callsign = 0,
            LandingRunway = 1,
            Type = 2,
            Wake = 3,
            Altitude = 4,
            Speed = 5,
            Distance = 6
        }

        private const int LabelFieldCount = 7;

        private AirportInfo airport;
        private Coordinate centre;
        private double pixelsPerNm = 60;
        private float panX;
        private float panY;
        private bool dragging;
        private Point lastMouse;
        private double extensionKm = 10.0;

        private Color background = SystemColors.Control;
        private Color runwayFill = SystemColors.ControlText;
        private Color accent = Color.Cyan;
        private Color dim = SystemColors.GrayText;
        private Color label = SystemColors.ControlText;
        private Color marker = Color.Yellow;
        private Color traffic = Color.Yellow;

        /// <summary>
        /// Traffic whose flight plan says it departed from the airport on screen — "one of ours".
        /// The profile's own blue (Identities.Announced) when it has one.
        /// </summary>
        private Color trafficLocal = Color.FromArgb(0, 0, 205);

        private bool showTraffic = true;
        private bool showGround = true;
        private double vectorMinutes = 1.0;
        private int historyDots = 5;
        private double leaderLength = 22.0;
        private double rotationDegrees;

        private bool ringsVisible = true;
        private double ringIntervalKm;

        private readonly bool[] labelFields = new bool[]
        {
            true, true, true, true, true, true, true
        };

        /// <summary>Labels placed during the current paint: hit testing, dragging and leader lines.</summary>
        private readonly List<LabelBox> labels = new List<LabelBox>();

        /// <summary>Where the user dragged a label to, in pixels from the aircraft symbol.</summary>
        private readonly Dictionary<string, PointF> labelOffsets =
            new Dictionary<string, PointF>(StringComparer.OrdinalIgnoreCase);

        private string draggingLabelKey;
        private PointF draggingLabelGrab;

        /// <summary>One drawn label: which aircraft it belongs to, its box, and where the symbol is.</summary>
        internal sealed class LabelBox
        {
            public string Key;
            public RectangleF Box;
            public PointF Symbol;
            public Color Colour;
        }

        /// <summary>The labels of the last paint pass (the self test reads these).</summary>
        internal List<LabelBox> LastLabels
        {
            get { return labels; }
        }

        /// <summary>Moves a label, in pixels from the aircraft symbol.</summary>
        internal void SetLabelOffset(string key, PointF offset)
        {
            if (string.IsNullOrEmpty(key)) return;

            labelOffsets[key] = offset;
            Invalidate();
        }

        internal bool TryGetLabelOffset(string key, out PointF offset)
        {
            offset = PointF.Empty;
            return !string.IsNullOrEmpty(key) && labelOffsets.TryGetValue(key, out offset);
        }

        internal void ClearLabelOffset(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!labelOffsets.Remove(key)) return;

            Invalidate();
        }

        /// <summary>True when a click at this point landed on a label (used by the drag logic).</summary>
        internal bool HitTestLabel(PointF point, out string key)
        {
            key = null;

            for (int i = labels.Count - 1; i >= 0; i--)
            {
                if (!labels[i].Box.Contains(point)) continue;

                key = labels[i].Key;
                return true;
            }

            return false;
        }

        /// <summary>Aircraft on the ground shown or hidden; they sit on the runways themselves.</summary>
        internal bool ShowGround
        {
            get { return showGround; }
            set { showGround = value; Invalidate(); }
        }

        /// <summary>
        /// How far a label sits from its aircraft by default, in pixels. This is the length of the
        /// leader line; a label the user dragged keeps its own offset instead.
        /// </summary>
        internal double LeaderLength
        {
            get { return leaderLength; }
            set
            {
                leaderLength = Math.Max(4.0, Math.Min(200.0, value));
                Invalidate();
            }
        }

        // ------------------------------------------------------------------ label fields

        /// <summary>The name shown in the menu for one label cell.</summary>
        internal static string FieldName(LabelField field)
        {
            switch (field)
            {
                case LabelField.Callsign: return "Callsign";
                case LabelField.LandingRunway: return "Landing runway";
                case LabelField.Type: return "Aircraft type";
                case LabelField.Wake: return "Wake category";
                case LabelField.Altitude: return "Altitude";
                case LabelField.Speed: return "Speed";
                default: return "Distance to threshold";
            }
        }

        internal bool ShowLabelField(LabelField field)
        {
            int index = (int)field;
            return index >= 0 && index < labelFields.Length && labelFields[index];
        }

        internal void SetLabelField(LabelField field, bool visible)
        {
            int index = (int)field;
            if (index < 0 || index >= labelFields.Length) return;

            labelFields[index] = visible;
            Invalidate();
        }

        internal static LabelField[] AllLabelFields()
        {
            var fields = new LabelField[LabelFieldCount];
            for (int i = 0; i < fields.Length; i++) fields[i] = (LabelField)i;
            return fields;
        }

        /// <summary>A compact "1111111" of the visible fields, for the settings file.</summary>
        internal string LabelFieldMask()
        {
            var text = new StringBuilder();
            for (int i = 0; i < labelFields.Length; i++) text.Append(labelFields[i] ? '1' : '0');
            return text.ToString();
        }

        internal void SetLabelFieldMask(string mask)
        {
            if (string.IsNullOrEmpty(mask)) return;

            for (int i = 0; i < labelFields.Length && i < mask.Length; i++)
                labelFields[i] = mask[i] != '0';

            Invalidate();
        }

        // ------------------------------------------------------------------ distance rings

        /// <summary>The range rings, on or off.</summary>
        internal bool RingsVisible
        {
            get { return ringsVisible; }
            set { ringsVisible = value; Invalidate(); }
        }

        /// <summary>Ring spacing in kilometres; 0 picks a round number for the current range.</summary>
        internal double RingIntervalKm
        {
            get { return ringIntervalKm; }
            set
            {
                ringIntervalKm = value <= 0 ? 0 : Math.Max(0.1, Math.Min(50, value));
                Invalidate();
            }
        }

        /// <summary>
        /// The radii of the rings in kilometres, innermost first. They are measured from the middle of
        /// the runway system, so panning the chart does not move them off the airport.
        /// </summary>
        internal List<double> RingRadiiKm()
        {
            var radii = new List<double>();
            if (!ringsVisible || airport == null) return radii;

            double rangeKm = RangeNm * KilometresPerNm;
            if (rangeKm <= 0.1) return radii;

            double step = ringIntervalKm > 0 ? ringIntervalKm : NiceKilometres(rangeKm / 3.0);
            for (double radius = step; radius <= rangeKm * 1.02; radius += step) radii.Add(radius);

            return radii;
        }

        /// <summary>A round number of kilometres near <paramref name="value"/>.</summary>
        internal static double NiceKilometres(double value)
        {
            if (value <= 0) return 1;

            double[] steps = new double[] { 0.1, 0.2, 0.25, 0.5, 1, 2, 2.5, 5, 10, 20, 25, 50, 100 };
            for (int i = 0; i < steps.Length; i++)
            {
                if (value <= steps[i]) return steps[i];
            }

            return steps[steps.Length - 1];
        }

        /// <summary>Where the rings and the centre crosshair are anchored: the runway middle.</summary>
        internal PointF AirportCentrePixel()
        {
            Coordinate middle = airport == null ? null : airport.RunwayCentre();
            if (middle == null) return new PointF(Width / 2f + panX, Height / 2f + panY);

            return Project(middle);
        }

        public RunwayDiagram()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = SystemColors.Control;
        }

        /// <summary>Raised when zoom or pan changed, so the window can update its captions.</summary>
        public event EventHandler ViewChanged;

        internal AirportInfo Airport
        {
            get { return airport; }
        }

        internal double PixelsPerNm
        {
            get { return pixelsPerNm; }
        }

        /// <summary>
        /// How far the runway centreline is extended past each threshold, in kilometres (the unit the
        /// right-click menu asks in). The drawing converts it to nautical miles.
        /// </summary>
        internal double ExtensionKm
        {
            get { return extensionKm; }
            set { extensionKm = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }

        internal static double KilometresToNm(double kilometres)
        {
            return kilometres / 1.852;
        }

        /// <summary>Radius of the visible area in nautical miles.</summary>
        internal double RangeNm
        {
            get
            {
                double half = Math.Min(Width, Height) / 2.0;
                return pixelsPerNm <= 0 ? 0 : half / pixelsPerNm;
            }
        }

        /// <summary>vatSys' window background for the chart, and the profile colours for the drawing.</summary>
        internal void ApplyTheme()
        {
            SetPalette(
                ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control),
                ThemeColour(Colours.Identities.InteractiveText, SystemColors.ControlText),
                ThemeColour(Colours.Identities.HighlightedText, Color.Cyan),
                ThemeColour(Colours.Identities.NonInteractiveText, SystemColors.GrayText),
                ThemeColour(Colours.Identities.InteractiveText, SystemColors.ControlText),
                ThemeColour(Colours.Identities.WindowWarning, Color.Yellow),
                ThemeColour(Colours.Identities.WindowWarning, Color.Yellow),
                ThemeColour(Colours.Identities.Announced, Color.FromArgb(0, 0, 205)));

            // vatSys' own display settings, so the chart starts out looking like the ASD.
            VectorMinutes = DefaultVectorMinutes();
            HistoryDots = DefaultHistoryDots();
        }

        /// <summary>
        /// The palette, in one place. Used by ApplyTheme and by the self test, which feeds in the
        /// colours of the profile's Colours.xml so its preview looks like the real window (outside
        /// vatSys, Colours.GetColour has no profile and answers ControlDark for everything).
        /// </summary>
        internal void SetPalette(Color backgroundColour, Color runwayColour, Color accentColour,
            Color dimColour, Color labelColour, Color markerColour, Color trafficColour, Color localTrafficColour)
        {
            background = backgroundColour;
            runwayFill = runwayColour;
            accent = accentColour;
            dim = dimColour;
            label = labelColour;
            marker = markerColour;
            traffic = trafficColour;
            trafficLocal = localTrafficColour;

            BackColor = background;
            ForeColor = label;
            Invalidate();
        }

        /// <summary>
        /// The colour of one aircraft: blue when its flight plan departed from the airport on screen,
        /// yellow otherwise. A coasting track is drawn dimmer, whichever colour it is.
        /// </summary>
        internal Color TargetColour(TrafficTarget target)
        {
            Color colour = traffic;

            if (target != null && airport != null
                && !string.IsNullOrEmpty(target.DepartureAirport)
                && string.Equals(target.DepartureAirport, airport.Icao, StringComparison.OrdinalIgnoreCase))
            {
                colour = trafficLocal;
            }

            return target != null && target.Coasting ? Color.FromArgb(150, colour) : colour;
        }

        /// <summary>MMI.VelocityVectors, clamped the way the ASD clamps it (1 to 5 minutes).</summary>
        internal static double DefaultVectorMinutes()
        {
            try
            {
                int minutes = MMI.VelocityVectors;
                if (minutes < 1) minutes = 1;
                if (minutes > 5) minutes = 5;
                return minutes;
            }
            catch
            {
                return 1;
            }
        }

        /// <summary>MMI.HistoryDots, i.e. how many history dots vatSys itself would draw.</summary>
        internal static int DefaultHistoryDots()
        {
            try
            {
                int dots = MMI.HistoryDots;
                if (dots < 0) dots = 0;
                if (dots > TrafficStore.MaxHistoryPoints) dots = TrafficStore.MaxHistoryPoints;
                return dots;
            }
            catch
            {
                return 5;
            }
        }

        /// <summary>
        /// How far the whole view is turned, in degrees clockwise. With 0 north is up; the compass
        /// letters and the runway directions follow it.
        /// </summary>
        internal double RotationDegrees
        {
            get { return rotationDegrees; }
            set
            {
                double normalised = value % 360.0;
                if (normalised < 0) normalised += 360.0;

                rotationDegrees = normalised;
                Invalidate();
            }
        }

        /// <summary>
        /// The outward bearing of the runway end whose extension points most nearly north — the
        /// "north side" runway extension.
        /// </summary>
        internal double? NorthwardExtensionBearing()
        {
            if (airport == null) return null;

            bool found = false;
            double best = 0;
            double bestError = double.MaxValue;

            foreach (PhysicalRunway runway in airport.Runways)
            {
                double[] outward = new double[] { runway.ReciprocalHeadingDeg, runway.TrueHeadingDeg };

                foreach (double bearing in outward)
                {
                    double error = AngularDistanceFromNorth(bearing);
                    if (error >= bestError) continue;

                    bestError = error;
                    best = bearing;
                    found = true;
                }
            }

            return found ? (double?)best : null;
        }

        /// <summary>
        /// Turns the view so that the northward runway extension runs along the bottom of the screen
        /// towards the right: that bearing has to end up at screen bearing 090, so the view turns by
        /// 90 - bearing.
        /// </summary>
        internal bool AlignParallelToScreen()
        {
            double? bearing = NorthwardExtensionBearing();
            if (bearing == null) return false;

            RotationDegrees = 90.0 - bearing.Value;
            return true;
        }

        /// <summary>How far a bearing is from due north, in degrees (0 to 180).</summary>
        internal static double AngularDistanceFromNorth(double bearingDeg)
        {
            double value = Math.Abs(bearingDeg % 360.0);
            if (value > 180.0) value = 360.0 - value;
            return Math.Min(value, 360.0 - value);
        }

        /// <summary>Aircraft on or off. vatSys keeps feeding the store either way.</summary>
        internal bool ShowTraffic
        {
            get { return showTraffic; }
            set { showTraffic = value; Invalidate(); }
        }

        /// <summary>
        /// Length of the prediction line in minutes. Whole minutes are drawn as one segment each, the
        /// way vatSys draws its velocity vector; the menu can ask for halves, which add a short segment.
        /// </summary>
        internal double VectorMinutes
        {
            get { return vectorMinutes; }
            set { vectorMinutes = Math.Max(0, Math.Min(5, value)); Invalidate(); }
        }

        /// <summary>How many history dots to draw per aircraft.</summary>
        internal int HistoryDots
        {
            get { return historyDots; }
            set { historyDots = Math.Max(0, Math.Min(TrafficStore.MaxHistoryPoints, value)); Invalidate(); }
        }

        private static Color ThemeColour(Colours.Identities identity, Color fallback)
        {
            try
            {
                return Colours.GetColour(identity);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>Shows an airport, centred on the middle of its runway system.</summary>
        internal void SetAirport(AirportInfo value)
        {
            airport = value;
            centre = value == null ? null : value.RunwayCentre();
            Fit();
        }

        /// <summary>
        /// Centres on the runway middle and scales so the whole runway group fits. A single short
        /// runway would fill the view on its own, so the range never goes below
        /// <see cref="MinimumRangeNm"/> — otherwise none of the centreline extension is visible.
        /// </summary>
        internal void Fit()
        {
            panX = 0;
            panY = 0;

            if (airport == null || centre == null) return;

            double radius = Math.Max(MinimumRangeNm, airport.RadiusToFurthestThresholdNm());
            pixelsPerNm = DiagramGeometry.FitPixelsPerNm(radius, Size, FitMarginPixels);

            OnViewChanged();
            Invalidate();
        }

        /// <summary>Scales so that <paramref name="nm"/> nautical miles from the centre are visible.</summary>
        internal void SetRange(double nm)
        {
            if (nm <= 0) return;

            panX = 0;
            panY = 0;
            pixelsPerNm = DiagramGeometry.FitPixelsPerNm(nm, Size, FitMarginPixels);

            OnViewChanged();
            Invalidate();
        }

        private void OnViewChanged()
        {
            EventHandler handler = ViewChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        /// <summary>Screen position of a coordinate in the current view.</summary>
        internal PointF Project(Coordinate point)
        {
            if (centre == null || point == null) return PointF.Empty;

            PointF offset = DiagramGeometry.OffsetNm(centre, point);
            return DiagramGeometry.Project(offset, pixelsPerNm, Size, panX, panY, rotationDegrees);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);

            double factor = e.Delta > 0 ? 1.2 : 1.0 / 1.2;
            double range = RangeNm / factor;                       // zoom in when the wheel goes up
            if (range < 0.2) range = 0.2;
            if (range > 100) range = 100;

            pixelsPerNm = DiagramGeometry.FitPixelsPerNm(range, Size, FitMarginPixels);
            OnViewChanged();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            // A press on a label drags that label; anywhere else pans the chart.
            string key;
            LabelBox box;
            if (HitTestLabel(e.Location, out key) && TryGetLabelBox(key, out box))
            {
                draggingLabelKey = key;
                draggingLabelGrab = new PointF(e.X - box.Box.X, e.Y - box.Box.Y);
                Cursor = Cursors.SizeAll;
                return;
            }

            dragging = true;
            lastMouse = e.Location;
            Cursor = Cursors.SizeAll;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (draggingLabelKey != null)
            {
                LabelBox box;
                if (TryGetLabelBox(draggingLabelKey, out box))
                {
                    // The offset is from the aircraft, so the label follows the aircraft if it moves.
                    labelOffsets[draggingLabelKey] = new PointF(
                        e.X - draggingLabelGrab.X - box.Symbol.X,
                        e.Y - draggingLabelGrab.Y - box.Symbol.Y);
                    Invalidate();
                }

                return;
            }

            if (dragging)
            {
                panX += e.X - lastMouse.X;
                panY += e.Y - lastMouse.Y;
                lastMouse = e.Location;
                Invalidate();
                return;
            }

            string key;
            Cursor = HitTestLabel(e.Location, out key) ? Cursors.SizeAll : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            dragging = false;
            draggingLabelKey = null;
            Cursor = Cursors.Default;
        }

        /// <summary>Double clicking a label puts it back where it was; anywhere else re-fits the chart.</summary>
        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);

            Point at = PointToClient(MousePosition);
            string key;

            if (HitTestLabel(at, out key))
            {
                ClearLabelOffset(key);
                return;
            }

            Fit();
        }

        private bool TryGetLabelBox(string key, out LabelBox box)
        {
            box = null;

            foreach (LabelBox candidate in labels)
            {
                if (!string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase)) continue;

                box = candidate;
                return true;
            }

            return false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(background);

            // These are shared instances (vatSys' own MMI.eurofont_*, or SystemFonts) and must never be
            // disposed: the first version disposed them via using, which broke every later paint.
            Font font = BodyFont();
            Font smallFont = SmallFont();

            {
                DrawRings(g, smallFont);
                DrawCompass(g, font);

                if (airport == null || centre == null)
                {
                    DrawCentred(g, font, "Select an airport", dim);
                    return;
                }

                foreach (PhysicalRunway runway in airport.Runways) DrawRunway(g, runway);
                foreach (PhysicalRunway runway in airport.Runways) DrawRunwayLabels(g, runway, font);

                if (showTraffic) DrawTraffic(g, font, smallFont);

                DrawCentreMarker(g);
                DrawCaption(g, font, smallFont);
                DrawScaleBar(g, smallFont);
            }
        }
        // ------------------------------------------------------------------ parts

        private void DrawRings(Graphics g, Font font)
        {
            List<double> radii = RingRadiiKm();
            if (radii.Count == 0) return;

            // The rings belong to the airport, not to the view: they stay on the runway middle when
            // the chart is panned.
            PointF anchor = AirportCentrePixel();

            using (var pen = new Pen(Color.FromArgb(90, dim)))
            using (var brush = new SolidBrush(dim))
            {
                pen.DashStyle = DashStyle.Dot;

                foreach (double radiusKm in radii)
                {
                    float pixels = (float)(KilometresToNm(radiusKm) * pixelsPerNm);
                    if (pixels < 2f) continue;

                    g.DrawEllipse(pen, anchor.X - pixels, anchor.Y - pixels, pixels * 2, pixels * 2);

                    // Labels sit on the 135 degree spoke: the caption is top left, the scale bar bottom
                    // left, so the bottom right stays free.
                    float diagonal = pixels * 0.70710678f;
                    g.DrawString(FormatKilometres(radiusKm), font, brush,
                        anchor.X + diagonal + 2, anchor.Y + diagonal - font.Height / 2f);
                }
            }
        }

        private void DrawRunway(Graphics g, PhysicalRunway runway)
        {
            PointF first = Project(runway.First.Position);
            PointF second = Project(runway.Second.Position);

            float dx = second.X - first.X;
            float dy = second.Y - first.Y;
            double lengthPixels = Math.Sqrt(dx * dx + dy * dy);
            if (lengthPixels < 1) return;

            double widthPixels = Math.Max(3.0, RunwayWidthNm * pixelsPerNm);
            float angle = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);

            // --- the runway itself: a filled strip, so it stands out from the chart
            GraphicsState state = g.Save();
            try
            {
                g.TranslateTransform(first.X, first.Y);
                g.RotateTransform(angle);

                using (var fill = new SolidBrush(runwayFill))
                using (var border = new Pen(ControlPaint.Dark(runwayFill, 0.35f)))
                using (var threshold = new Pen(background, 1f))
                {
                    var strip = new RectangleF(0, (float)(-widthPixels / 2.0), (float)lengthPixels, (float)widthPixels);
                    g.FillRectangle(fill, strip);
                    g.DrawRectangle(border, strip.X, strip.Y, strip.Width, strip.Height);

                    // threshold bars at both ends, like the markings on a real runway
                    if (widthPixels >= 4)
                    {
                        g.DrawLine(threshold, 1f, strip.Y + 1f, 1f, strip.Y + strip.Height - 1f);
                        g.DrawLine(threshold, strip.Right - 1f, strip.Y + 1f, strip.Right - 1f, strip.Y + strip.Height - 1f);
                    }
                }
            }
            finally
            {
                g.Restore(state);
            }

            // --- centrelines: through the runway and extended past both thresholds
            using (var centreline = new Pen(accent, 1f))
            {
                centreline.DashPattern = new float[] { 6f, 4f };
                DrawExtension(g, centreline, runway, true, lengthPixels, first, second, angle);
                DrawExtension(g, centreline, runway, false, lengthPixels, first, second, angle);
            }
        }

        /// <summary>
        /// Draws the extended centreline beyond one threshold. The direction is the measured heading of
        /// that end — the reciprocal heading for the "First" end — so the line always continues the
        /// strip and never follows the painted number.
        /// </summary>
        private void DrawExtension(Graphics g, Pen pen, PhysicalRunway runway, bool fromFirstEnd,
            double lengthPixels, PointF first, PointF second, float angle)
        {
            if (extensionKm <= 0) return;

            PointF start = fromFirstEnd ? first : second;
            double bearing = fromFirstEnd ? runway.ReciprocalHeadingDeg : runway.TrueHeadingDeg;

            PointF end = ExtensionEnd(runway, fromFirstEnd);

            g.DrawLine(pen, start, end);
            // A short tick where the extension leaves the threshold makes the direction obvious.
            double tick = Math.Max(2.0, Math.Min(6.0, lengthPixels * 0.05));
            double perpendicular = Conversions.DegreesToRadians(bearing + rotationDegrees + 90.0);
            float tx = (float)(Math.Sin(perpendicular) * tick);
            float ty = (float)(-Math.Cos(perpendicular) * tick);
            g.DrawLine(pen, start.X - tx, start.Y - ty, start.X + tx, start.Y + ty);
        }

        private void DrawRunwayLabels(Graphics g, PhysicalRunway runway, Font font)
        {
            DrawEndLabel(g, font, runway, runway.First, runway.ReciprocalHeadingDeg);
            DrawEndLabel(g, font, runway, runway.Second, runway.TrueHeadingDeg);
        }

        private void DrawEndLabel(Graphics g, Font font, PhysicalRunway runway, RunwayEnd end, double outwardBearing)
        {
            PointF threshold = Project(end.Position);
            if (threshold.IsEmpty) return;

            double stripHalf = Math.Max(1.5, RunwayWidthNm * pixelsPerNm / 2.0);
            double offsetNm = (stripHalf + font.Height * 0.7 + 2.0) / Math.Max(1.0, pixelsPerNm);
            PointF outward = DiagramGeometry.ScreenOffset(outwardBearing, offsetNm, pixelsPerNm, rotationDegrees);

            float x = threshold.X + outward.X;
            float y = threshold.Y + outward.Y;

            // The label reads along the runway as it appears on screen, so the view rotation counts.
            float angle = DiagramGeometry.UprightAngle(outwardBearing + rotationDegrees);

            GraphicsState state = g.Save();
            try
            {
                g.TranslateTransform(x, y);
                g.RotateTransform(angle);

                using (var brush = new SolidBrush(label))
                using (var format = new StringFormat())
                {
                    format.Alignment = StringAlignment.Center;
                    format.LineAlignment = StringAlignment.Center;
                    g.DrawString(end.Name, font, brush, 0, 0, format);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        // ------------------------------------------------------------------ traffic

        /// <summary>
        /// Every aircraft inside the view: its history trail, the one-minute prediction line (vatSys'
        /// velocity vector) and a circle on where it is now.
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
                if (!DiagramGeometry.WithinRange(centre, range, target.Position, 1.15)) continue;

                DrawTarget(g, font, smallFont, target);
            }

            // Leader lines last, so they run over the chart rather than under it.
            foreach (LabelBox box in labels) DrawLeader(g, box);
        }

        private void DrawTarget(Graphics g, Font font, Font smallFont, TrafficTarget target)
        {
            PointF now = Project(target.Position);
            if (now.IsEmpty) return;

            // Blue for the flights that departed from this airport, yellow for everything else;
            // coasting tracks are dimmed inside TargetColour.
            Color colour = TargetColour(target);

            DrawHistory(g, target, colour);
            DrawPrediction(g, target, colour);

            // Where the aircraft is now: an open circle with a dot in the middle.
            using (var pen = new Pen(colour, 1.6f))
            using (var brush = new SolidBrush(colour))
            {
                const float radius = 6f;
                g.DrawEllipse(pen, now.X - radius, now.Y - radius, radius * 2, radius * 2);
                g.FillEllipse(brush, now.X - 1.5f, now.Y - 1.5f, 3f, 3f);
            }

            DrawLabel(g, font, smallFont, target, now, colour);
        }

        /// <summary>
        /// The label: up to four rows of two cells.
        ///
        ///     callsign        landing runway
        ///     aircraft type   wake category
        ///     altitude        speed
        ///     distance to threshold
        ///
        /// Which fields appear, and the font size, come from the right-click menu. Cells are separated
        /// by a single space. A label the user dragged keeps its offset; the rest are placed by trying
        /// the candidate offsets in turn and taking the first that does not sit on a label already
        /// placed, so traffic on final and on the ground does not print its labels on top of each other.
        /// </summary>
        private void DrawLabel(Graphics g, Font font, Font smallFont, TrafficTarget target, PointF now, Color colour)
        {
            double? distanceKm = ShowLabelField(LabelField.Distance) ? ThresholdDistanceKm(target) : null;

            string[][] cells = new string[][]
            {
                new string[]
                {
                    ShowLabelField(LabelField.Callsign) ? target.Label : null,
                    ShowLabelField(LabelField.LandingRunway) ? target.LandingRunway : null
                },
                new string[]
                {
                    ShowLabelField(LabelField.Type) ? target.AircraftType : null,
                    ShowLabelField(LabelField.Wake) ? target.WakeCategory : null
                },
                new string[]
                {
                    ShowLabelField(LabelField.Altitude) ? target.LevelText : null,
                    ShowLabelField(LabelField.Speed) ? target.SpeedText : null
                },
                new string[]
                {
                    distanceKm == null ? null : FormatKilometres(distanceKm.Value),
                    null
                }
            };

            SizeF[][] sizes = new SizeF[cells.Length][];
            float columnOne = 0;
            float columnTwo = 0;
            float height = 0;

            for (int row = 0; row < cells.Length; row++)
            {
                Font rowFont = row == 0 ? font : smallFont;
                sizes[row] = new SizeF[cells[row].Length];
                bool rowUsed = false;

                for (int column = 0; column < cells[row].Length; column++)
                {
                    sizes[row][column] = g.MeasureString(cells[row][column] ?? string.Empty, rowFont);
                    if (string.IsNullOrEmpty(cells[row][column])) continue;

                    rowUsed = true;
                    if (column == 0) columnOne = Math.Max(columnOne, sizes[row][column].Width);
                    else columnTwo = Math.Max(columnTwo, sizes[row][column].Width);
                }

                if (rowUsed) height += sizes[row][0].Height;
            }

            // One space between the fields, and no frame around the label.
            float gap = SmallestGap(g, font, smallFont);
            float width = columnOne + (columnTwo > 0 ? gap + columnTwo : 0);

            if (width <= 0 || height <= 0) return;

            PointF offset;
            if (!TryGetLabelOffset(target.Key, out offset)) offset = ChooseLabelOffset(now, width, height);

            var box = new RectangleF(now.X + offset.X, now.Y + offset.Y, width, height);

            var placement = new LabelBox();
            placement.Key = target.Key;
            placement.Box = box;
            placement.Symbol = now;
            placement.Colour = colour;
            labels.Add(placement);

            using (var brush = new SolidBrush(colour))
            {
                float y = box.Y;

                for (int row = 0; row < cells.Length; row++)
                {
                    if (string.IsNullOrEmpty(cells[row][0]) && (cells[row].Length < 2 || string.IsNullOrEmpty(cells[row][1])))
                        continue;

                    Font rowFont = row == 0 ? font : smallFont;
                    float rowHeight = sizes[row][0].Height;

                    for (int column = 0; column < cells[row].Length; column++)
                    {
                        string text = cells[row][column];
                        if (string.IsNullOrEmpty(text)) continue;

                        float x = column == 0
                            ? box.X
                            : box.X + columnOne + gap;

                        g.DrawString(text, rowFont, brush, x, y + (rowHeight - sizes[row][column].Height) / 2f);
                    }

                    y += rowHeight;
                }
            }
        }

        /// <summary>The width of a single space in the label fonts — the gap between two fields.</summary>
        internal static float SmallestGap(Graphics g, Font font, Font smallFont)
        {
            float one = g.MeasureString(" ", smallFont).Width;
            float other = g.MeasureString(" ", font).Width;

            float gap = Math.Min(one, other);
            return gap < 2f ? 4f : gap;
        }

        /// <summary>"7.4 km" — the distance cell and the range rings both read in kilometres.</summary>
        internal static string FormatKilometres(double kilometres)
        {
            if (kilometres < 10.0) return kilometres.ToString("0.0", CultureInfo.InvariantCulture) + " km";
            return kilometres.ToString("0", CultureInfo.InvariantCulture) + " km";
        }

        /// <summary>
        /// How far an aircraft is from the threshold it is landing on, in kilometres. The landing
        /// runway comes from the flight plan; when there is none, the nearest threshold is used.
        /// </summary>
        internal double? ThresholdDistanceKm(TrafficTarget target)
        {
            if (target == null || target.Position == null || airport == null) return null;

            RunwayEnd chosen = null;

            if (!string.IsNullOrEmpty(target.LandingRunway))
            {
                foreach (RunwayEnd end in airport.Ends)
                {
                    if (end == null || end.Position == null) continue;
                    if (!string.Equals(end.Name, target.LandingRunway, StringComparison.OrdinalIgnoreCase)) continue;

                    chosen = end;
                    break;
                }
            }

            if (chosen == null)
            {
                double nearest = double.MaxValue;

                foreach (RunwayEnd end in airport.Ends)
                {
                    if (end == null || end.Position == null) continue;

                    double distance = Conversions.CalculateDistance(target.Position, end.Position);
                    if (distance >= nearest) continue;

                    nearest = distance;
                    chosen = end;
                }
            }

            if (chosen == null || chosen.Position == null) return null;

            return Conversions.CalculateDistance(target.Position, chosen.Position) * KilometresPerNm;
        }

        /// <summary>The first candidate offset that is free, or the first one when they are all taken.</summary>
        private PointF ChooseLabelOffset(PointF symbol, float width, float height)
        {
            // The first candidate puts the label exactly LeaderLength from the aircraft, which is the
            // length of the leader line that is then drawn to it.
            float gap = (float)leaderLength;
            float[][] candidates = new float[][]
            {
                new float[] { gap, -height / 2f },
                new float[] { gap, -height - 8f },
                new float[] { gap, 8f },
                new float[] { -width - gap, -height / 2f },
                new float[] { -width - gap, -height - 8f },
                new float[] { -width - gap, 8f }
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                var candidate = new RectangleF(symbol.X + candidates[i][0], symbol.Y + candidates[i][1], width, height);
                if (!OverlapsLabel(candidate)) return new PointF(candidates[i][0], candidates[i][1]);
            }

            return new PointF(candidates[0][0], candidates[0][1]);
        }

        private bool OverlapsLabel(RectangleF box)
        {
            foreach (LabelBox placed in labels)
            {
                if (RectangleF.Intersect(RectangleF.Inflate(placed.Box, 2f, 1f), box).Width > 0) return true;
            }

            return false;
        }

        /// <summary>
        /// The leader line: from the edge of the label to the middle of the aircraft circle, which is
        /// what the symbol is.
        /// </summary>
        private void DrawLeader(Graphics g, LabelBox box)
        {
            PointF start = new PointF(
                Math.Max(box.Box.Left, Math.Min(box.Symbol.X, box.Box.Right)),
                Math.Max(box.Box.Top, Math.Min(box.Symbol.Y, box.Box.Bottom)));

            if (Math.Abs(start.X - box.Symbol.X) < 1f && Math.Abs(start.Y - box.Symbol.Y) < 1f) return;

            using (var pen = new Pen(Color.FromArgb(190, box.Colour), 1f))
            {
                g.DrawLine(pen, start, box.Symbol);
            }
        }

        /// <summary>The history trail from RadarTrack.PositionHistory, newest brightest.</summary>
        private void DrawHistory(Graphics g, TrafficTarget target, Color colour)
        {
            if (historyDots <= 0 || target.History == null || target.History.Length == 0) return;

            int count = Math.Min(historyDots, target.History.Length);
            int first = target.History.Length - count;

            for (int i = 0; i < count; i++)
            {
                TrackPoint point = target.History[first + i];
                if (point == null || point.Position == null) continue;

                PointF at = Project(point.Position);
                int age = count - i;                                  // 1 = newest
                int alpha = Math.Max(70, 210 - age * 16);
                float radius = age <= 2 ? 2.1f : 1.7f;

                using (var brush = new SolidBrush(Color.FromArgb(alpha, colour)))
                {
                    g.FillEllipse(brush, at.X - radius, at.Y - radius, radius * 2, radius * 2);
                }
            }
        }

        /// <summary>
        /// vatSys' velocity vector: one segment per minute, each GroundSpeed/60 NM long, along the
        /// track's heading — built on CalculateLLFromBearingRange, exactly as ASDControlDX.PaintASDTrack
        /// does it.
        /// </summary>
        private void DrawPrediction(Graphics g, TrafficTarget target, Color colour)
        {
            if (vectorMinutes <= 0 || target.GroundSpeedKt <= 0) return;

            double perMinute = TrafficStore.PredictionNm(target.GroundSpeedKt, 1.0);
            if (perMinute <= 0) return;

            Coordinate previous = target.Position;
            double remaining = vectorMinutes;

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

                    g.DrawLine(pen, Project(previous), Project(next));

                    previous = next;
                    remaining -= minutes;
                }
            }
        }

        /// <summary>
        /// Where the extended centreline of one runway end finishes, in screen coordinates. The
        /// extension is configured in kilometres, so this is where that conversion happens.
        /// </summary>
        internal PointF ExtensionEnd(PhysicalRunway runway, bool fromFirstEnd)
        {
            if (runway == null) return PointF.Empty;

            PointF start = Project(fromFirstEnd ? runway.First.Position : runway.Second.Position);
            double bearing = fromFirstEnd ? runway.ReciprocalHeadingDeg : runway.TrueHeadingDeg;

            PointF offset = DiagramGeometry.ScreenOffset(bearing, KilometresToNm(extensionKm), pixelsPerNm,
                rotationDegrees);
            return new PointF(start.X + offset.X, start.Y + offset.Y);
        }

        /// <summary>The runway middle, which is what the view is centred on.</summary>
        private void DrawCentreMarker(Graphics g)
        {
            PointF at = AirportCentrePixel();
            float x = at.X;
            float y = at.Y;

            using (var pen = new Pen(marker, 1f))
            {
                g.DrawLine(pen, x - 5, y, x + 5, y);
                g.DrawLine(pen, x, y - 5, x, y + 5);
            }
        }

        /// <summary>
        /// The four cardinal points, placed where they actually are in the current view: north sits at
        /// screen bearing 0 + rotation, east at 90 + rotation, and so on. With the view unrotated that
        /// is the familiar N top / E right / S bottom / W left.
        /// </summary>
        private void DrawCompass(Graphics g, Font font)
        {
            float centreX = Width / 2f + panX;
            float centreY = Height / 2f + panY;
            float radius = Math.Max(24f, Math.Min(Width, Height) / 2f - 16f);

            string[] letters = new string[] { "N", "E", "S", "W" };
            double[] bearings = new double[] { 0, 90, 180, 270 };

            using (var brush = new SolidBrush(dim))
            using (var northBrush = new SolidBrush(label))
            using (var dot = new SolidBrush(dim))
            using (var format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;

                for (int i = 0; i < letters.Length; i++)
                {
                    PointF offset = DiagramGeometry.ScreenOffset(bearings[i], radius, 1.0, rotationDegrees);
                    var at = new PointF(centreX + offset.X, centreY + offset.Y);

                    SizeF size = g.MeasureString(letters[i], font);
                    var box = new RectangleF(
                        at.X - size.Width / 2f - 2f,
                        at.Y - size.Height / 2f - 1f,
                        size.Width + 4f,
                        size.Height + 2f);

                    // Keep the letters inside the control even when the view is panned.
                    if (box.Left < 0f) box.X = 0f;
                    if (box.Top < 0f) box.Y = 0f;
                    if (box.Right > Width) box.X = Width - box.Width;
                    if (box.Bottom > Height) box.Y = Height - box.Height;

                    g.DrawString(letters[i], font, i == 0 ? northBrush : brush,
                        box.X + box.Width / 2f, box.Y + box.Height / 2f, format);

                    g.FillEllipse(dot, at.X - 1f, at.Y - 1f, 2f, 2f);
                }
            }
        }

        private void DrawCaption(Graphics g, Font font, Font smallFont)
        {
            if (airport == null) return;

            using (var brush = new SolidBrush(label))
            using (var dimBrush = new SolidBrush(dim))
            {
                g.DrawString(airport.Icao + "  " + airport.Name, font, brush, 8, 6);
                g.DrawString(airport.Elevation + " ft   " + airport.Runways.Count
                    + (airport.Runways.Count == 1 ? " runway" : " runways"), smallFont, dimBrush, 8, 6 + font.Height + 1);

                // The runway list with the true heading measured from the threshold coordinates; this
                // used to be the read-out panel of the window.
                var runways = new StringBuilder();
                foreach (PhysicalRunway runway in airport.Runways)
                {
                    if (runways.Length > 0) runways.Append("   ");
                    runways.Append(runway.Label);
                    runways.Append(' ');
                    runways.Append(Math.Round(runway.TrueHeadingDeg).ToString("000", CultureInfo.InvariantCulture));
                }

                g.DrawString(runways.ToString() + "   (true headings from the coordinates)", smallFont, dimBrush, 8,
                    6 + (font.Height + 1) * 2);
            }
        }

        private void DrawScaleBar(Graphics g, Font font)
        {
            // Kilometres, like the rings and the distance cell of the labels.
            double target = RangeNm * KilometresPerNm / 4.0;
            double kilometres = NiceKilometres(target);
            float pixels = (float)(KilometresToNm(kilometres) * pixelsPerNm);
            if (pixels < 12 || pixels > Width * 0.6) return;

            float x = 10;
            float y = Height - 18f;

            using (var pen = new Pen(dim, 1.6f))
            using (var brush = new SolidBrush(dim))
            {
                g.DrawLine(pen, x, y, x + pixels, y);
                g.DrawLine(pen, x, y - 4, x, y + 4);
                g.DrawLine(pen, x + pixels, y - 4, x + pixels, y + 4);
                g.DrawString(FormatKilometres(kilometres), font, brush, x, y - 16);
            }
        }

        private void DrawCentred(Graphics g, Font font, string text, Color colour)
        {
            using (var brush = new SolidBrush(colour))
            using (var format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                g.DrawString(text, font, brush, new RectangleF(0, 0, Width, Height), format);
            }
        }

        internal static string FormatDistance(double nm)
        {
            if (nm < 0.1) return (nm * 1852.0).ToString("0") + " m";
            if (nm < 1) return nm.ToString("0.##") + " NM";
            if (nm < 10) return nm.ToString("0.#") + " NM";
            return nm.ToString("0") + " NM";
        }

        private static Font bodyFont;
        private static Font smallFont;

        /// <summary>
        /// vatSys' own font, one point smaller. The window has no control bar any more, so the chart
        /// carries all of the text and it has to stay out of the way of the runways.
        /// </summary>
        internal static Font Smaller(Font source, float amount)
        {
            if (source == null) return SystemFonts.DefaultFont;

            float size = source.Size - amount;
            if (size < 6f) size = 6f;

            try
            {
                return new Font(source.FontFamily, size, source.Style, source.Unit);
            }
            catch
            {
                return source;
            }
        }

        private static Font BodyFont()
        {
            if (bodyFont == null)
            {
                try
                {
                    bodyFont = Smaller(MMI.eurofont_sml, 1f);
                }
                catch
                {
                    bodyFont = SystemFonts.DefaultFont;
                }
            }

            return bodyFont;
        }

        private static Font SmallFont()
        {
            if (smallFont == null)
            {
                try
                {
                    smallFont = Smaller(MMI.eurofont_xsml, 1f);
                }
                catch
                {
                    smallFont = SystemFonts.DefaultFont;
                }
            }

            return smallFont;
        }
    }
}
