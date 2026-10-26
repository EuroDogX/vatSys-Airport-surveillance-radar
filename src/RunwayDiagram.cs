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
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using vatsys;

namespace Asr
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

        /// <summary>Width of the runway line, in pixels. Thin, and the same at every zoom level.</summary>
        internal const float RunwayLinePixels = 1f;

        /// <summary>Kilometres in a nautical mile — the unit the menu asks in.</summary>
        internal const double KilometresPerNm = 1.852;

        /// <summary>
        /// The height of one label row as a fraction of the text height. Below one the three rows sit
        /// closer together than the font leading would put them, which is what keeps the label compact.
        /// </summary>
        internal const float LabelRowPitch = 0.78f;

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

        /// <summary>
        /// The four kinds of flight the label switches tell apart: one that left this airport, one
        /// inbound to it, one that is both, and one that is neither (which the chart cannot place here).
        /// </summary>
        [Flags]
        internal enum TrafficKind
        {
            None = 0,
            Departure = 1,
            Arrival = 2,
            Local = 4,
            Other = 8
        }

        private AirportInfo airport;
        private Coordinate centre;
        private double pixelsPerNm = 60;
        private double rangeNm = 5.0;
        private float panX;
        private float panY;
        private bool dragging;
        private Point lastMouse;
        private bool mouseDragEnabled;
        private bool middlePanning;
        private bool middleMoved;
        private Point middleStart;
        private double extensionKm = 10.0;
        private bool extensionMarksVisible = true;
        private bool extensionMarkLabels = true;

        /// <summary>Runway ends whose centreline extension is switched off. Empty means all on.</summary>
        private readonly HashSet<string> hiddenExtensionEnds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int markNumberEvery = 1;
        private double extensionMarkKm = 2.0;
        private bool reminderVisible = true;
        private double reminderKm = 4.0;
        private double reminderLengthPixels = 15.0;
        private Color extensionMark = SystemColors.GrayText;
        private Color reminderColour = Color.Cyan;

        /// <summary>How far out the reminder line is drawn by default, in kilometres.</summary>
        internal const double DefaultReminderKm = 4.0;

        /// <summary>How long the reminder line is across the extension, by default, in pixels.</summary>
        internal const double DefaultReminderLengthPixels = 14.0;

        /// <summary>Every colour on the chart: the profile's own, unless the user overrides it.</summary>
        private readonly ChartColours colours = new ChartColours();

        private Color background = SystemColors.Control;
        private Color runwayFill = Color.White;
        private Color extension = SystemColors.GrayText;
        private Color ring = SystemColors.GrayText;
        private Color ringLabel = SystemColors.GrayText;
        private Color compass = SystemColors.GrayText;
        private Color dim = SystemColors.GrayText;
        private Color label = SystemColors.ControlText;
        private Color marker = Color.Yellow;
        private Color traffic = Color.Yellow;

        /// <summary>
        /// The kinds of flight the chart tells apart by colour: inbound to this airport, one of our own
        /// departures, a flight that lands back where it took off, one with no flight plan, and one that
        /// neither leaves from nor goes to the airport on screen.
        /// </summary>
        private Color trafficArrival = Color.Cyan;
        private Color trafficLocal = Color.FromArgb(0, 0, 205);
        private Color trafficRoundTrip = Color.FromArgb(60, 220, 60);
        private Color trafficNoPlan = Color.FromArgb(255, 150, 40);
        private Color trafficUnrelated = DefaultUnrelated;
        private Color trafficTransNotify = DefaultTransNotify;

        /// <summary>The four kinds of flight a label can be configured for, in menu order.</summary>
        private const int KindCount = 4;

        private bool showTraffic = true;
        private bool compassVisible = true;
        private bool showGround = true;

        /// <summary>Aircraft above this many feet are not drawn; 0 means no such filter.</summary>
        private double hideAboveFt;

        /// <summary>Aircraft below this many feet are not drawn; 0 means no such filter.</summary>
        private double hideBelowFt;
        private double vectorMinutes = 1.0;
        private int historyDots = 5;
        private double leaderLength = 22.0;
        private double rotationDegrees;
        private bool distanceNm;
        private bool altitudeFeet;
        private bool speedKnots;

        private bool ringsVisible;
        private double ringIntervalKm = 10.0;
        private int radialCount;
        private int ringCount = 20;
        private int ringLabelCount;
        private int ringNumberEvery = 1;

        /// <summary>Where the first ring label spoke points; the rest follow it around the circle.</summary>
        private double ringLabelOffset = 135.0;

        // Which label cells each kind of flight shows. All on until the window applies its defaults.
        private readonly bool[][] kindFields = new bool[KindCount][];

        /// <summary>Labels placed during the current paint: hit testing, dragging and leader lines.</summary>
        private readonly List<LabelBox> labels = new List<LabelBox>();

        /// <summary>The ring labels drawn by the current paint, so overlaps can be avoided.</summary>
        private readonly List<RectangleF> ringLabels = new List<RectangleF>();

        /// <summary>The threshold designators drawn by the current paint, for the same reason.</summary>
        private readonly List<RectangleF> endLabels = new List<RectangleF>();

        /// <summary>The ring labels of the last paint pass (the self test reads these).</summary>
        internal List<RectangleF> LastRingLabels
        {
            get { return ringLabels; }
        }

        /// <summary>The threshold designator boxes of the last paint pass.</summary>
        internal List<RectangleF> LastEndLabels
        {
            get { return endLabels; }
        }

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

            /// <summary>The aircraft this label was drawn for, so a click can act on it.</summary>
            public TrafficTarget Target;

            /// <summary>The remark row at the foot of the label, when there is one.</summary>
            public RectangleF RemarkRow;

            /// <summary>True while a blinking label is in its hidden half: placed, but not drawn.</summary>
            public bool Hidden;

            /// <summary>The first row cells, which is where the label's own corners sit.</summary>
            public RectangleF CallsignCell;
            public RectangleF RunwayCell;

            /// <summary>The altitude and speed cells, the two a middle click switches units on.</summary>
            public RectangleF AltitudeCell;
            public RectangleF SpeedCell;

            /// <summary>
            /// The rectangles of the text actually drawn in the label. The leader line may cross the
            /// empty parts of the label, but it keeps a small margin around these glyphs.
            /// </summary>
            internal readonly List<RectangleF> TextCells = new List<RectangleF>();

            /// <summary>
            /// Where the second cell of the second row was drawn. The callsign row lines its fields up;
            /// every other row sits tight against its first cell, so this is normally left of the
            /// runway cell — which is what keeps the label narrow.
            /// </summary>
            public float SecondRowCellX = float.NaN;
        }

        /// <summary>What the chart says while no airport has been picked yet.</summary>
        internal const string NoAirportMessage = "AIRPORT NOT CHOSEN";

        /// <summary>Radius of the circle drawn around each aircraft, in pixels.</summary>
        internal const float SymbolRadius = 6f;

        /// <summary>How far outside that circle the selection ring sits.</summary>
        internal const float SelectionRingGap = 3f;

        /// <summary>How far outside the symbol a click still counts as being on that aircraft.</summary>
        internal const float SymbolClickSlack = 3f;

        /// <summary>
        /// How long a double click may keep the button down and still re-centre the view. Held any longer
        /// than this it is taken as a pan (or a look), and the view is left alone.
        /// </summary>
        internal const int DoubleClickHoldMs = 1000;

        // Clicks on the chart that vatSys itself has to act on: the callsign opens the aircraft menu, the
        // symbol selects the aircraft, the remark row opens the remark editor. The window subscribes and
        // makes the vatSys call; the chart only works out which aircraft was hit.
        internal event Action<TrafficTarget, Point> AircraftMenuRequested;
        internal event Action<TrafficTarget> TargetSelectRequested;
        internal event Action<TrafficTarget, Point> RemarkRequested;

        /// <summary>
        /// A middle click on the beam of a flight that was handed off and accepted: the window puts it
        /// back to normal (no more flash, no more transparency).
        /// </summary>
        internal event Action<TrafficTarget> HandoffAcknowledged;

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
                case LabelField.LandingRunway: return "Runway";
                case LabelField.Type: return "Aircraft type";
                case LabelField.Wake: return "Wake category";
                case LabelField.Altitude: return "Altitude";
                case LabelField.Speed: return "Speed";
                default: return "Distance";
            }
        }

        /// <summary>The index of a kind in the per-kind field table: DEP, ARR, LOCAL, OTHER.</summary>
        private static int KindIndex(TrafficKind kind)
        {
            switch (kind)
            {
                case TrafficKind.Departure: return 0;
                case TrafficKind.Arrival: return 1;
                case TrafficKind.Local: return 2;
                default: return 3;
            }
        }

        /// <summary>Whether this kind of flight shows one of the label cells.</summary>
        internal bool ShowLabelField(TrafficKind kind, LabelField field)
        {
            int kindIndex = KindIndex(kind);
            int index = (int)field;
            return index >= 0 && index < LabelFieldCount && kindFields[kindIndex][index];
        }

        internal void SetLabelField(TrafficKind kind, LabelField field, bool visible)
        {
            int kindIndex = KindIndex(kind);
            int index = (int)field;
            if (index < 0 || index >= LabelFieldCount) return;

            kindFields[kindIndex][index] = visible;
            Invalidate();
        }

        internal static LabelField[] AllLabelFields()
        {
            var fields = new LabelField[LabelFieldCount];
            for (int i = 0; i < fields.Length; i++) fields[i] = (LabelField)i;
            return fields;
        }

        /// <summary>A compact "1111111" of the fields one kind shows, for the settings file.</summary>
        internal string KindFieldMask(TrafficKind kind)
        {
            bool[] fields = kindFields[KindIndex(kind)];
            var text = new StringBuilder();
            for (int i = 0; i < fields.Length; i++) text.Append(fields[i] ? '1' : '0');
            return text.ToString();
        }

        internal void SetKindFieldMask(TrafficKind kind, string mask)
        {
            if (string.IsNullOrEmpty(mask)) return;

            bool[] fields = kindFields[KindIndex(kind)];
            for (int i = 0; i < fields.Length && i < mask.Length; i++)
                fields[i] = mask[i] != '0';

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

        /// <summary>How many rings to draw; 0 draws as many as fit in the window.</summary>
        internal int RingCount
        {
            get { return ringCount; }
            set
            {
                ringCount = value <= 0 ? 0 : Math.Min(MaximumRingCount, value);
                Invalidate();
            }
        }

        /// <summary>Hard ceiling on the rings drawn when the count is left on auto.</summary>
        /// <summary>
        /// How many bearing lines radiate from the runway middle, evenly spaced, 0 for none. They only make
        /// sense with the rings up: each line ends on the last ring and carries its bearing.
        /// </summary>
        internal int RadialCount
        {
            get { return radialCount; }
            set
            {
                radialCount = value <= 0 ? 0 : Math.Min(MaximumRadialCount, value);
                Invalidate();
            }
        }

        /// <summary>Hard ceiling on the radial lines, so the chart stays readable.</summary>
        internal const int MaximumRadialCount = 20;

        /// <summary>The true bearing of radial <paramref name="index"/>: the lines share 360 degrees.</summary>
        internal double RadialBearing(int index)
        {
            if (radialCount <= 0) return 0;

            return 360.0 * index / radialCount;
        }

        internal const int MaximumRingCount = 24;

        /// <summary>How many spokes carry ring labels at most.</summary>
        internal const int MaximumRingLabelCount = 8;

        /// <summary>
        /// How many of those spokes are used, 0 to <see cref="MaximumRingLabelCount"/>. Each one carries
        /// the distance of every ring along its own bearing.
        /// </summary>
        internal int RingLabelCount
        {
            get { return ringLabelCount; }
            set
            {
                ringLabelCount = value <= 0 ? 0 : Math.Min(MaximumRingLabelCount, value);
                Invalidate();
            }
        }

        /// <summary>
        /// How often a ring writes its distance: 1 puts a number on every ring, 2 on every second one,
        /// and so on. The rings themselves are always drawn.
        /// </summary>
        internal int RingNumberEvery
        {
            get { return ringNumberEvery; }
            set { ringNumberEvery = value <= 0 ? 1 : Math.Min(20, value); Invalidate(); }
        }

        /// <summary>Whether the ring at this 1-based position (counted from the centre) is numbered.</summary>
        internal bool RingShowsNumber(int ringIndex)
        {
            if (ringLabelCount <= 0) return false;
            if (ringNumberEvery <= 0) return false;

            return ringIndex % ringNumberEvery == 0;
        }

        /// <summary>
        /// Which kind of flight a track is: one that left here, one inbound, one that is both, or one that
        /// is neither and so cannot be placed on this chart at all.
        /// </summary>
        internal TrafficKind KindOf(TrafficTarget target)
        {
            if (target == null || airport == null) return TrafficKind.Other;

            string from = target.DepartureAirport ?? string.Empty;
            string to = target.ArrivalAirport ?? string.Empty;

            bool departs = from.Length > 0 && string.Equals(from, airport.Icao, StringComparison.OrdinalIgnoreCase);
            bool arrives = to.Length > 0 && string.Equals(to, airport.Icao, StringComparison.OrdinalIgnoreCase);

            if (departs && arrives) return TrafficKind.Local;
            if (departs) return TrafficKind.Departure;
            if (arrives) return TrafficKind.Arrival;

            return TrafficKind.Other;
        }

        /// <summary>The kinds of flight the label switches cover, in menu order.</summary>
        internal static TrafficKind[] AllTrafficKinds()
        {
            return new TrafficKind[]
            {
                TrafficKind.Departure, TrafficKind.Arrival, TrafficKind.Local, TrafficKind.Other
            };
        }

        /// <summary>What a kind is called in the menu.</summary>
        internal static string KindName(TrafficKind kind)
        {
            switch (kind)
            {
                case TrafficKind.Departure: return "Departures";
                case TrafficKind.Arrival: return "Arrivals";
                case TrafficKind.Local: return "Local";
                default: return "Other";
            }
        }

        /// <summary>The name the Label Fields submenus use: one capitalised word each.</summary>
        internal static string KindMenuName(TrafficKind kind)
        {
            switch (kind)
            {
                case TrafficKind.Departure: return "Departure";
                case TrafficKind.Arrival: return "Arrival";
                case TrafficKind.Local: return "Local";
                default: return "Other";
            }
        }

        /// <summary>
        /// Where the first of those spokes points. The spokes themselves are spread evenly around the
        /// circle — 360 degrees divided by how many there are — so this one number turns the whole set.
        /// </summary>
        internal double RingLabelOffset
        {
            get { return ringLabelOffset; }
            set
            {
                ringLabelOffset = NormaliseBearing(value);
                Invalidate();
            }
        }

        /// <summary>The screen bearing of ring label spoke <paramref name="index"/>: 0 is up.</summary>
        internal double RingLabelBearing(int index)
        {
            double step = 360.0 / Math.Max(1, ringLabelCount);
            return NormaliseBearing(ringLabelOffset + index * step);
        }

        private static double NormaliseBearing(double degrees)
        {
            double normalised = degrees % 360.0;
            if (normalised < 0) normalised += 360.0;
            return normalised;
        }

        /// <summary>
        /// How far out the rings reach, in kilometres: all the way to the farthest corner of the window,
        /// so they fill it instead of stopping at the shortest side.
        /// </summary>
        internal double RingLimitKm()
        {
            if (pixelsPerNm <= 0 || Width <= 0 || Height <= 0) return 0;

            PointF anchor = AirportCentrePixel();

            double farthest = 0;
            double[] xs = new double[] { 0, Width };
            double[] ys = new double[] { 0, Height };

            foreach (double x in xs)
            {
                foreach (double y in ys)
                {
                    double dx = x - anchor.X;
                    double dy = y - anchor.Y;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    if (distance > farthest) farthest = distance;
                }
            }

            return farthest / pixelsPerNm * KilometresPerNm;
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

            // The spacing follows the view, the reach follows the window: the rings keep the look they
            // had, but they no longer stop at the shorter side of it.
            double step = ringIntervalKm > 0 ? ringIntervalKm : NiceKilometres(rangeKm / 3.0);
            double limit = Math.Max(rangeKm, RingLimitKm());

            // With a count set in the menu every ring is produced, right up to the last one, even when the
            // window is zoomed in too far to show it: the ones off screen are simply clipped, and the radial
            // lines still reach the outermost ring. On auto the rings stop at the edge of the view.
            int wanted = ringCount > 0 ? ringCount : MaximumRingCount;

            for (double radius = step; radii.Count < wanted && radius > 0; radius += step)
            {
                if (ringCount <= 0 && radius > limit) break;

                radii.Add(radius);
            }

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

            for (int kind = 0; kind < kindFields.Length; kind++)
            {
                kindFields[kind] = new bool[LabelFieldCount];
                for (int field = 0; field < LabelFieldCount; field++) kindFields[kind][field] = true;
            }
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

        /// <summary>Whether the extension beyond this runway end is drawn. Off by default, i.e. all on.</summary>
        internal bool ExtensionVisible(string runwayEnd)
        {
            return string.IsNullOrEmpty(runwayEnd) || !hiddenExtensionEnds.Contains(runwayEnd);
        }

        internal void SetExtensionVisible(string runwayEnd, bool visible)
        {
            if (string.IsNullOrEmpty(runwayEnd)) return;

            bool changed = visible
                ? hiddenExtensionEnds.Remove(runwayEnd)
                : hiddenExtensionEnds.Add(runwayEnd);

            if (changed) Invalidate();
        }

        /// <summary>Every runway end at the current airport, in the order the data gives them.</summary>
        internal List<string> RunwayEndNames()
        {
            var names = new List<string>();
            if (airport == null) return names;

            foreach (PhysicalRunway runway in airport.Runways)
            {
                if (runway == null) continue;

                if (runway.First != null && !names.Contains(runway.First.Name))
                    names.Add(runway.First.Name);

                if (runway.Second != null && !names.Contains(runway.Second.Name))
                    names.Add(runway.Second.Name);
            }

            return names;
        }

        /// <summary>Whether the marks along the extensions are drawn.</summary>
        internal bool ExtensionMarksVisible
        {
            get { return extensionMarksVisible; }
            set { extensionMarksVisible = value; Invalidate(); }
        }

        /// <summary>How far apart those marks are, in kilometres.</summary>
        internal double ExtensionMarkKm
        {
            get { return extensionMarkKm; }
            set { extensionMarkKm = value <= 0 ? 0 : Math.Max(0.1, Math.Min(50, value)); Invalidate(); }
        }

        /// <summary>
        /// Whether the distance is written next to each mark, in kilometres with the unit left off. A
        /// label that would sit on one already placed is left out.
        /// </summary>
        internal bool ExtensionMarkLabels
        {
            get { return extensionMarkLabels; }
            set { extensionMarkLabels = value; Invalidate(); }
        }

        /// <summary>
        /// How often the distance is written: 1 puts a number on every mark, 2 on every second one, and
        /// so on. 0 turns the numbers off, the same as switching <see cref="ExtensionMarkLabels"/> off.
        /// The ticks themselves are always one per interval.
        /// </summary>
        internal int MarkNumberEvery
        {
            get { return markNumberEvery; }
            set { markNumberEvery = value <= 0 ? 0 : Math.Min(20, value); Invalidate(); }
        }

        /// <summary>Whether the mark at this 1-based position carries a number.</summary>
        internal bool MarkShowsNumber(int markIndex)
        {
            if (!extensionMarkLabels) return false;
            if (markNumberEvery <= 0) return false;

            return markIndex % markNumberEvery == 0;
        }

        /// <summary>The distance labels placed during the current paint, for the overlap check.</summary>
        private readonly List<RectangleF> markLabels = new List<RectangleF>();

        /// <summary>How many of those labels fitted without landing on one already placed.</summary>
        internal int MarkLabelCount
        {
            get { return markLabels.Count; }
        }

        /// <summary>
        /// The reminder line: one extra line drawn out along every extension, at
        /// <see cref="ReminderKm"/> from the threshold, on or off. It carries no distance of its own.
        /// </summary>
        internal bool ReminderLine
        {
            get { return reminderVisible; }
            set { reminderVisible = value; Invalidate(); }
        }

        /// <summary>How far out that line is drawn, in kilometres. The user sets this.</summary>
        internal double ReminderKm
        {
            get { return reminderKm; }
            set { reminderKm = Math.Max(0.1, Math.Min(50, value)); Invalidate(); }
        }

        /// <summary>
        /// How long the reminder line is, in pixels, measured right across the extension. The user sets
        /// this too; 4 to 60 pixels, so it can be a tick or a full bar.
        /// </summary>
        internal double ReminderLengthPixels
        {
            get { return reminderLengthPixels; }
            set { reminderLengthPixels = Math.Max(4, Math.Min(60, value)); Invalidate(); }
        }

        /// <summary>
        /// Whether the reminder line is actually on the chart. It is a mark on the extension, so it
        /// follows the same rules as the other marks: the extensions have to be drawn at all, the marks
        /// have to be switched on, and the line has to be inside the extension rather than beyond it.
        /// </summary>
        internal bool ReminderDrawn()
        {
            if (!reminderVisible) return false;
            if (!extensionMarksVisible) return false;
            if (extensionKm <= 0) return false;

            return reminderKm <= extensionKm + 1e-9;
        }

        /// <summary>Where the reminder line falls on one extension, in screen coordinates.</summary>
        internal PointF ReminderPoint(PhysicalRunway runway, bool fromFirstEnd)
        {
            return ExtensionMarkPoint(runway, fromFirstEnd, reminderKm);
        }

        /// <summary>
        /// The marks drawn along an extension: one every interval, whatever the reminder line is doing —
        /// the ladder of ticks is the same whether or not the reminder line is on, and its distance does
        /// not punch a hole in it. The number at the reminder line's own distance is still left out, so
        /// the two lines do not say the same thing twice.
        /// </summary>
        internal List<double> DrawnMarkDistancesKm()
        {
            return ExtensionMarkDistancesKm();
        }

        /// <summary>
        /// Where the marks on one extension fall, in kilometres from the threshold: one every
        /// <see cref="ExtensionMarkKm"/>, so how many there are follows from the interval and the length
        /// of the extension.
        /// </summary>
        internal List<double> ExtensionMarkDistancesKm()
        {
            var marks = new List<double>();
            if (!extensionMarksVisible || extensionMarkKm <= 0 || extensionKm <= 0) return marks;

            for (double at = extensionMarkKm; at <= extensionKm + 1e-9; at += extensionMarkKm)
            {
                marks.Add(at);

                // A pathological interval must not spin here.
                if (marks.Count > 200) break;
            }

            return marks;
        }

        /// <summary>Where one of those marks sits, in screen coordinates.</summary>
        internal PointF ExtensionMarkPoint(PhysicalRunway runway, bool fromFirstEnd, double kilometres)
        {
            if (runway == null) return PointF.Empty;

            PointF start = Project(fromFirstEnd ? runway.First.Position : runway.Second.Position);
            double bearing = fromFirstEnd ? runway.ReciprocalHeadingDeg : runway.TrueHeadingDeg;

            PointF offset = DiagramGeometry.ScreenOffset(bearing, KilometresToNm(kilometres), pixelsPerNm,
                rotationDegrees);

            return new PointF(start.X + offset.X, start.Y + offset.Y);
        }

        internal static double KilometresToNm(double kilometres)
        {
            return kilometres / 1.852;
        }

        /// <summary>
        /// Radius of the visible area in nautical miles. It is remembered rather than derived from the
        /// scale, so that the wheel and the Range menu always move by the amount they asked for — the
        /// fit margin would otherwise make the range read back slightly larger than it was set.
        /// </summary>
        internal double RangeNm
        {
            get { return rangeNm; }
        }

        /// <summary>Sets the scale for the remembered range; the range itself does not move.</summary>
        private void ApplyRangeToScale()
        {
            pixelsPerNm = DiagramGeometry.FitPixelsPerNm(rangeNm, Size, FitMarginPixels);
        }

        /// <summary>The colours the chart is drawn with: the profile's own, plus any user overrides.</summary>
        internal ChartColours Palette
        {
            get { return colours; }
        }

        /// <summary>Picks up every colour from the palette, so a change shows on the next paint.</summary>
        internal void UsePalette()
        {
            background = colours.Get(ChartColours.Background);
            runwayFill = colours.Get(ChartColours.Runway);
            extension = colours.Get(ChartColours.ExtensionLine);
            extensionMark = colours.Get(ChartColours.ExtensionMark);
            reminderColour = colours.Get(ChartColours.Threshold4Km);
            ring = colours.Get(ChartColours.DistanceRing);
            ringLabel = colours.Get(ChartColours.RingNumber);
            compass = colours.Get(ChartColours.Compass);
            marker = colours.Get(ChartColours.CentreMarker);
            label = colours.Get(ChartColours.RunwayNumber);
            traffic = colours.Get(ChartColours.Traffic);
            trafficArrival = colours.Get(ChartColours.TrafficArrival);
            trafficLocal = colours.Get(ChartColours.TrafficLocal);
            trafficRoundTrip = colours.Get(ChartColours.TrafficRoundTrip);
            trafficNoPlan = colours.Get(ChartColours.TrafficNoPlan);
            trafficUnrelated = colours.Get(ChartColours.TrafficUnrelated);
            trafficTransNotify = colours.Get(ChartColours.TrafficTransNotify);

            dim = compass;

            BackColor = background;
            ForeColor = label;
            Invalidate();
        }

        /// <summary>vatSys' window background for the chart, and the profile colours for the drawing.</summary>
        internal void ApplyTheme()
        {
            Color grey = ThemeColour(Colours.Identities.NonInteractiveText, SystemColors.GrayText);
            Color brightGrey = Brighten(grey, BrightnessBoost);
            Color warning = ThemeColour(Colours.Identities.WindowWarning, Color.Yellow);

            // The background goes towards black: the profile's window grey is far too close to the
            // brightened foreground colours, so the chart gets a dark canvas to draw on, as the ASD does.
            colours.SetThemed(ChartColours.Background,
                Darken(ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control), BackgroundDarkening));

            // The runways are always bright white: they are the one thing on the chart that must never be
            // mistaken for anything else.
            colours.SetThemed(ChartColours.Runway, Color.White);

            colours.SetThemed(ChartColours.ExtensionLine, brightGrey);
            colours.SetThemed(ChartColours.ExtensionMark, brightGrey);
            colours.SetThemed(ChartColours.Threshold4Km,
                Brighten(ThemeColour(Colours.Identities.HighlightedText, Color.Cyan), BrightnessBoost));
            colours.SetThemed(ChartColours.DistanceRing, Brighten(brightGrey, RingBrightnessBoost));
            colours.SetThemed(ChartColours.RingNumber, Brighten(brightGrey, RingBrightnessBoost));
            colours.SetThemed(ChartColours.Compass, brightGrey);
            colours.SetThemed(ChartColours.CentreMarker, Brighten(warning, BrightnessBoost));
            colours.SetThemed(ChartColours.RunwayNumber,
                Brighten(ThemeColour(Colours.Identities.InteractiveText, SystemColors.ControlText), BrightnessBoost));
            colours.SetThemed(ChartColours.Traffic, Brighten(warning, BrightnessBoost));
            colours.SetThemed(ChartColours.TrafficArrival,
                Brighten(ThemeColour(Colours.Identities.HighlightedText, Color.Cyan), BrightnessBoost));
            colours.SetThemed(ChartColours.TrafficLocal,
                Brighten(ThemeColour(Colours.Identities.Announced, Color.FromArgb(0, 0, 205)), BrightnessBoost));
            colours.SetThemed(ChartColours.TrafficRoundTrip, DefaultRoundTrip);
            colours.SetThemed(ChartColours.TrafficNoPlan, DefaultNoPlan);
            colours.SetThemed(ChartColours.TrafficUnrelated, DefaultUnrelated);
            colours.SetThemed(ChartColours.TrafficTransNotify, DefaultTransNotify);

            UsePalette();

            // vatSys' own display settings, so the chart starts out looking like the ASD.
            VectorMinutes = DefaultVectorMinutes();
            HistoryDots = DefaultHistoryDots();
        }

        /// <summary>
        /// The palette, in one place. Used by the self test, which feeds in the colours of the profile's
        /// Colours.xml so its preview looks like the real window (outside vatSys, Colours.GetColour has
        /// no profile and answers ControlDark for everything).
        ///
        /// The foreground colours are lifted towards white on the way in: the profile's own colours are
        /// tuned for the thin lines of the ASD, and on a filled runway chart they read too dark.
        /// </summary>
        internal void SetPalette(Color backgroundColour, Color runwayColour, Color accentColour,
            Color dimColour, Color labelColour, Color markerColour, Color trafficColour, Color localTrafficColour)
        {
            Color grey = Brighten(dimColour, BrightnessBoost);

            colours.SetThemed(ChartColours.Background, Darken(backgroundColour, BackgroundDarkening));
            colours.SetThemed(ChartColours.Runway, Color.White);
            colours.SetThemed(ChartColours.ExtensionLine, grey);
            colours.SetThemed(ChartColours.ExtensionMark, grey);
            colours.SetThemed(ChartColours.Threshold4Km, Color.Cyan);
            colours.SetThemed(ChartColours.DistanceRing, Brighten(grey, RingBrightnessBoost));
            colours.SetThemed(ChartColours.RingNumber, Brighten(grey, RingBrightnessBoost));
            colours.SetThemed(ChartColours.Compass, grey);
            colours.SetThemed(ChartColours.CentreMarker, Brighten(markerColour, BrightnessBoost));
            colours.SetThemed(ChartColours.RunwayNumber, Brighten(labelColour, BrightnessBoost));
            colours.SetThemed(ChartColours.Traffic, Brighten(trafficColour, BrightnessBoost));
            colours.SetThemed(ChartColours.TrafficArrival, Color.Cyan);
            colours.SetThemed(ChartColours.TrafficLocal, Brighten(localTrafficColour, BrightnessBoost));
            colours.SetThemed(ChartColours.TrafficRoundTrip, DefaultRoundTrip);
            colours.SetThemed(ChartColours.TrafficNoPlan, DefaultNoPlan);
            colours.SetThemed(ChartColours.TrafficUnrelated, DefaultUnrelated);
            colours.SetThemed(ChartColours.TrafficTransNotify, DefaultTransNotify);

            UsePalette();
        }

        /// <summary>Green for a flight that lands back where it took off, orange for one with no plan.</summary>
        internal static readonly Color DefaultRoundTrip = Color.FromArgb(60, 220, 60);
        internal static readonly Color DefaultNoPlan = Color.FromArgb(255, 150, 40);

        /// <summary>Grey for a flight that neither leaves from nor goes to the airport on screen.</summary>
        internal static readonly Color DefaultUnrelated = Color.FromArgb(150, 150, 150);

        /// <summary>
        /// The transfer colour: white, the same neutral the ASD uses for its post-jurisdiction flash.
        /// </summary>
        internal static readonly Color DefaultTransNotify = Color.FromArgb(255, 255, 255);

        /// <summary>How far the drawing colours are lifted towards white.</summary>
        internal const double BrightnessBoost = 0.35;

        /// <summary>The distance rings and their labels are lifted a little further than the rest.</summary>
        internal const double RingBrightnessBoost = 0.3;

        /// <summary>How far the chart background is pushed towards black.</summary>
        internal const double BackgroundDarkening = 0.62;

        /// <summary>
        /// Lifts a colour towards white by <paramref name="amount"/> (0 keeps it, 1 makes it white)
        /// without changing its hue.
        /// </summary>
        internal static Color Brighten(Color colour, double amount)
        {
            if (amount <= 0) return colour;
            if (amount > 1) amount = 1;

            return Color.FromArgb(
                colour.A,
                Shift(colour.R, amount, true),
                Shift(colour.G, amount, true),
                Shift(colour.B, amount, true));
        }

        /// <summary>Pushes a colour towards black by <paramref name="amount"/> (1 makes it black).</summary>
        internal static Color Darken(Color colour, double amount)
        {
            if (amount <= 0) return colour;
            if (amount > 1) amount = 1;

            return Color.FromArgb(
                colour.A,
                Shift(colour.R, amount, false),
                Shift(colour.G, amount, false),
                Shift(colour.B, amount, false));
        }

        private static int Shift(int channel, double amount, bool towardsWhite)
        {
            double shifted = towardsWhite
                ? channel + (255 - channel) * amount
                : channel * (1.0 - amount);

            if (shifted > 255) shifted = 255;
            if (shifted < 0) shifted = 0;
            return (int)Math.Round(shifted);
        }

        /// <summary>The colour aircraft are drawn in when they did not depart from this airport.</summary>
        internal Color TrafficColour
        {
            get { return traffic; }
        }

        /// <summary>The colour the runway lines are drawn in.</summary>
        internal Color RunwayColour
        {
            get { return runwayFill; }
        }

        /// <summary>The colour for the flights that departed from the airport on screen.</summary>
        internal Color LocalTrafficColour
        {
            get { return trafficLocal; }
        }

        /// <summary>The colour for the flights inbound to the airport on screen.</summary>
        internal Color ArrivalTrafficColour
        {
            get { return trafficArrival; }
        }

        /// <summary>The colour for a flight that lands back where it took off.</summary>
        internal Color RoundTripColour
        {
            get { return trafficRoundTrip; }
        }

        /// <summary>The colour for a track with no flight plan at all.</summary>
        internal Color NoPlanColour
        {
            get { return trafficNoPlan; }
        }

        /// <summary>The colour for a flight that neither leaves from nor goes to the airport on screen.</summary>
        internal Color UnrelatedTrafficColour
        {
            get { return trafficUnrelated; }
        }

        /// <summary>The colour that marks a transfer: an incoming handoff, or one waiting to be accepted.</summary>
        internal Color TransNotifyColour
        {
            get { return trafficTransNotify; }
        }

        /// <summary>
        /// Which half of the flash is showing. The window's flash timer turns it over; the self test sets
        /// it by hand so a render is reproducible.
        /// </summary>
        internal bool FlashPhase
        {
            get { return flashPhase; }
            set { if (flashPhase == value) return; flashPhase = value; Invalidate(); }
        }

        private bool flashPhase;

        /// <summary>
        /// The key of the aircraft vatSys has selected, as far as the chart is concerned. Its symbol is
        /// drawn filled in, the way the ASD shows a selected track.
        /// </summary>
        internal string SelectedKey
        {
            get { return selectedKey; }
            set { selectedKey = value; Invalidate(); }
        }

        private string selectedKey;

        /// <summary>
        /// The colour this aircraft is drawn in: transnotify while a transfer is showing (an incoming
        /// handoff, or one handed off and not accepted yet), otherwise its ordinary crew colour.
        /// </summary>
        internal Color DrawColour(TrafficTarget target)
        {
            if (target == null) return traffic;

            if (target.HandoffIn || target.HandoffOut) return trafficTransNotify;

            return BaseTrafficColour(target);
        }

        /// <summary>
        /// True when this aircraft blinks: an incoming handoff stays blinking until it is accepted, and
        /// a flight handed off by this controller blinks for 13 seconds after the receiver accepts it.
        /// </summary>
        internal static bool HandoffFlashActive(TrafficTarget target)
        {
            if (target == null) return false;

            if (target.HandoffIn) return true;
            if (!target.HandoffAccepted) return false;

            return (DateTime.UtcNow - target.HandoffAcceptedUtc).TotalSeconds < TrafficStore.HandoffFlashSeconds;
        }

        /// <summary>
        /// True while the label of a blinking aircraft is in its hidden half. Flashing is the label
        /// going away for half a second and coming back; the trail and the prediction line stay put.
        /// </summary>
        internal bool LabelHidden(TrafficTarget target)
        {
            return !flashPhase && HandoffFlashActive(target);
        }

        /// <summary>
        /// True while the dot in the middle of the beam is in its hidden half. An incoming handoff
        /// keeps its ring showing and only the middle blinks.
        /// </summary>
        internal bool BeaconCoreHidden(TrafficTarget target)
        {
            return !flashPhase && target != null && target.HandoffIn;
        }

        /// <summary>
        /// Alpha (0-255) for a flight accepted by the receiver: higher is more solid. 166 is 65 % opaque,
        /// so the flight reads as "no longer mine" without disappearing.
        /// </summary>
        internal const int HandoffDimAlpha = 166;

        /// <summary>
        /// True for a flight handed off by this controller and accepted by the receiver, while it is
        /// still inside its first minute: its beam, label and trail are drawn slightly transparent.
        /// After that it looks like any other flight again, whether or not it was acknowledged.
        /// </summary>
        internal static bool Dimmed(TrafficTarget target)
        {
            if (target == null || !target.HandoffAccepted) return false;

            return (DateTime.UtcNow - target.HandoffAcceptedUtc).TotalSeconds < TrafficStore.HandoffDimSeconds;
        }

        /// <summary>Applies the transfer transparency to a colour.</summary>
        internal static Color DimmedColour(Color colour)
        {
            return Color.FromArgb(HandoffDimAlpha, colour);
        }

        /// <summary>
        /// The colour of the history dots and the velocity vector. They never take the transfer colour:
        /// a handoff only recolours the dot in the middle of the beam (and the label). Once the aircraft
        /// is accepted they fade with its beam and label at once, but they never blink: the trail stays
        /// drawn through both halves of the flash.
        /// </summary>
        internal Color TrailColour(TrafficTarget target)
        {
            if (target == null) return traffic;

            Color colour = BaseTrafficColour(target);
            return Dimmed(target) ? DimmedColour(colour) : colour;
        }

        /// <summary>
        /// The colour of one aircraft.
        ///
        /// Orange when there is no flight plan at all; grey when the flight neither departs from nor
        /// arrives at the airport on screen; green when it lands back where it took off; blue when it
        /// departed from this airport; cyan when it is inbound to it.
        /// </summary>
        internal Color BaseTrafficColour(TrafficTarget target)
        {
            if (target == null) return traffic;

            if (!target.HasFlightPlan) return trafficNoPlan;

            string from = target.DepartureAirport ?? string.Empty;
            string to = target.ArrivalAirport ?? string.Empty;

            // Nothing to do with the airport on screen: ADEP and ADES both name somewhere else.
            if (airport != null && from.Length > 0 && to.Length > 0
                && !string.Equals(from, airport.Icao, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(to, airport.Icao, StringComparison.OrdinalIgnoreCase))
            {
                return trafficUnrelated;
            }

            // A flight that lands back where it took off is a local one, whether or not that is here.
            if (from.Length > 0 && string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                return trafficRoundTrip;

            if (airport == null) return traffic;

            if (from.Length > 0 && string.Equals(from, airport.Icao, StringComparison.OrdinalIgnoreCase))
                return trafficLocal;

            if (to.Length > 0 && string.Equals(to, airport.Icao, StringComparison.OrdinalIgnoreCase))
                return trafficArrival;

            return traffic;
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
        /// Turns the view so that the northward runway extension runs parallel to one of the screen's
        /// edges, pointing the way asked for: 0° is up, 90° right, 180° down, 270° left. The view
        /// therefore turns by the difference between that and the extension's measured bearing.
        /// </summary>
        internal bool AlignParallelToScreen(double screenBearingDeg)
        {
            double? bearing = NorthwardExtensionBearing();
            if (bearing == null) return false;

            RotationDegrees = screenBearingDeg - bearing.Value;
            return true;
        }

        /// <summary>The old single option: along the bottom, pointing right.</summary>
        internal bool AlignParallelToScreen()
        {
            return AlignParallelToScreen(90.0);
        }

        /// <summary>Where the northward extension points on screen, in screen bearings.</summary>
        internal double ParallelScreenBearing()
        {
            double? bearing = NorthwardExtensionBearing();
            if (bearing == null) return double.NaN;

            double value = (bearing.Value + rotationDegrees) % 360.0;
            return value < 0 ? value + 360.0 : value;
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
        /// True when the chart's own mouse zoom/drag is active. False leaves the mouse to the vatSys
        /// conventions (middle-button pan and the vatSys range/pan keys) and only keeps clicks.
        /// </summary>
        internal bool MouseDragEnabled
        {
            get { return mouseDragEnabled; }
            set
            {
                mouseDragEnabled = value;
                if (!value)
                {
                    dragging = false;
                    draggingLabelKey = null;
                    middlePanning = false;
                }
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        /// <summary>The four cardinal letters round the edge of the window, on or off.</summary>
        internal bool ShowCompass
        {
            get { return compassVisible; }
            set { compassVisible = value; Invalidate(); }
        }

        /// <summary>Aircraft above this level (feet) are hidden; 0 turns the filter off.</summary>
        internal double HideAboveFt
        {
            get { return hideAboveFt; }
            set { hideAboveFt = value <= 0 ? 0 : Math.Min(60000, value); Invalidate(); }
        }

        /// <summary>Aircraft below this level (feet) are hidden; 0 turns the filter off.</summary>
        internal double HideBelowFt
        {
            get { return hideBelowFt; }
            set { hideBelowFt = value <= 0 ? 0 : Math.Min(60000, value); Invalidate(); }
        }

        /// <summary>
        /// Whether an aircraft at this level is drawn at all. The two filters are separate, so both can
        /// be in force at once — "nothing above 30000 and nothing below 3000" leaves the band between.
        ///
        /// The level is taken to the nearest ten first, the way the label shows it, so what is read on
        /// the chart and what the filter does always agree.
        /// </summary>
        internal bool AltitudeVisible(double altitudeFt)
        {
            double feet = TrafficStore.RoundToTen(altitudeFt);

            if (hideAboveFt > 0 && feet > hideAboveFt) return false;
            if (hideBelowFt > 0 && feet < hideBelowFt) return false;

            return true;
        }

        /// <summary>
        /// Length of the prediction line in minutes. Whole minutes are drawn as one segment each, the
        /// way vatSys draws its velocity vector; the menu can ask for halves, which add a short segment.
        /// </summary>
        /// <summary>Distance unit: nautical miles (true) or kilometres (false).</summary>
        internal bool DistanceNm
        {
            get { return distanceNm; }
            set { distanceNm = value; Invalidate(); }
        }

        /// <summary>Altitude unit: feet (true, FL above 10 000 ft) or metres (false, every level).</summary>
        internal bool AltitudeFeet
        {
            get { return altitudeFeet; }
            set { altitudeFeet = value; Invalidate(); }
        }

        /// <summary>Speed unit: knots (true) or km/h (false).</summary>
        internal bool SpeedKnots
        {
            get { return speedKnots; }
            set { speedKnots = value; Invalidate(); }
        }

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

        /// <summary>
        /// Shows an airport, centred on the middle of its runway system. The range is left as it is: the
        /// view keeps the controller's zoom (the default range until they change it), so picking an airport
        /// no longer zooms in on the runway group by itself.
        /// </summary>
        internal void SetAirport(AirportInfo value)
        {
            airport = value;
            centre = value == null ? null : value.RunwayCentre();

            panX = 0;
            panY = 0;

            if (airport == null || centre == null) return;

            ApplyRangeToScale();
            OnViewChanged();
            Invalidate();
        }

        /// <summary>Scales so that <paramref name="nm"/> nautical miles from the centre are visible.</summary>
        internal void SetRange(double nm)
        {
            if (nm <= 0) return;

            panX = 0;
            panY = 0;

            rangeNm = ClampRange(nm);
            ApplyRangeToScale();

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

            // The scale is what the user picked; resizing shows more or less chart, it never zooms. The
            // range that the new size covers is read back off the scale, so culling and the menu stay
            // honest about what is on screen.
            rangeNm = VisibleRangeNm();
            Invalidate();
        }

        /// <summary>The range the current scale actually covers, taken to the nearer edge.</summary>
        private double VisibleRangeNm()
        {
            double half = Math.Min(Width, Height) / 2.0 - FitMarginPixels;
            if (half < 10) half = 10;

            return Math.Max(0.05, half / Math.Max(0.05, pixelsPerNm));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);

            if (!mouseDragEnabled) return;

            // Zooming about the middle of the window: the pan is left exactly as it is, so a view that
            // was panned somewhere zooms in on that same place instead of jumping back to the airport.
            ZoomAtCentre(NextZoom(rangeNm, e.Delta > 0));
        }

        /// <summary>
        /// Zooms to a range about the middle of the window: whatever chart point the centre of the screen
        /// is showing stays right there, and the view is never thrown back to the airport. Panning
        /// somewhere and zooming in therefore zooms in on that place.
        /// </summary>
        internal void ZoomAtCentre(double nm)
        {
            if (nm <= 0) return;

            ZoomAbout(nm, new Point(Width / 2, Height / 2));
        }

        /// <summary>
        /// Zooms to a range while keeping the chart point under <paramref name="anchor"/> where it is:
        /// the point under the mouse stays under the mouse instead of the view jumping back to the centre.
        /// </summary>
        internal void ZoomAbout(double nm, Point anchor)
        {
            if (nm <= 0) return;

            // Where the anchor sits on the chart right now, in nautical miles from the centre.
            PointF chart = ChartOffsetNm(anchor);

            rangeNm = ClampRange(nm);
            ApplyRangeToScale();

            // Put that same chart point back under the anchor at the new scale.
            PointF wanted = ProjectFromCentre(chart);

            panX = (float)(anchor.X - wanted.X);
            panY = (float)(anchor.Y - wanted.Y);

            OnViewChanged();
            Invalidate();
        }

        /// <summary>The chart offset, in nautical miles east/north, of a point on the screen.</summary>
        private PointF ChartOffsetNm(Point at)
        {
            // Screen offset from the middle, with the pan and the rotation taken back out.
            double screenX = at.X - Width / 2.0 - panX;
            double screenY = at.Y - Height / 2.0 - panY;

            PointF upright = DiagramGeometry.RotateScreen(
                new PointF((float)screenX, (float)screenY), -rotationDegrees);

            return new PointF(
                (float)(upright.X / Math.Max(0.05, pixelsPerNm)),
                (float)(-upright.Y / Math.Max(0.05, pixelsPerNm)));
        }

        /// <summary>Where a chart offset lands on screen with no pan applied.</summary>
        private PointF ProjectFromCentre(PointF offsetNm)
        {
            PointF screen = DiagramGeometry.RotateScreen(
                new PointF((float)(offsetNm.X * pixelsPerNm), (float)(-offsetNm.Y * pixelsPerNm)), rotationDegrees);

            return new PointF((float)(Width / 2.0) + screen.X, (float)(Height / 2.0) + screen.Y);
        }

        /// <summary>
        /// The ranges the wheel steps through. One notch is always one entry on this ladder, so the
        /// zoom is predictable instead of drifting with the current range.
        /// </summary>
        /// <summary>Closest the chart zooms in, in nautical miles from the centre.</summary>
        internal const double SmallestRangeNm = 0.25;

        /// <summary>Farthest the chart zooms out, in nautical miles from the centre.</summary>
        internal const double LargestRangeNm = 100.0;

        /// <summary>The range a zoom request actually lands on: never closer, never farther than the limits.</summary>
        internal static double ClampRange(double nm)
        {
            if (nm <= SmallestRangeNm) return SmallestRangeNm;
            if (nm >= LargestRangeNm) return LargestRangeNm;

            return nm;
        }

        internal static readonly double[] ZoomSteps = new double[]
        {
            0.25, 0.5, 0.75, 1, 1.5, 2, 3, 5, 7.5, 10, 15, 20, 30, 50, 75, 100
        };

        /// <summary>The next range up or down the ladder from <paramref name="rangeNm"/>.</summary>
        internal static double NextZoom(double rangeNm, bool closer)
        {
            if (closer)
            {
                for (int i = ZoomSteps.Length - 1; i >= 0; i--)
                {
                    if (ZoomSteps[i] < rangeNm - 1e-9) return ZoomSteps[i];
                }

                return ZoomSteps[0];
            }

            for (int i = 0; i < ZoomSteps.Length; i++)
            {
                if (ZoomSteps[i] > rangeNm + 1e-9) return ZoomSteps[i];
            }

            return ZoomSteps[ZoomSteps.Length - 1];
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            // A middle click on the beam acknowledges a transfer: the flight stops flashing and is drawn
            // at full strength again. On the altitude or speed cell it flips that one aircraft's unit
            // instead (altitude m/ft, speed km/h/kt), leaving the window setting alone.
            if (e.Button == MouseButtons.Middle)
            {
                if (!mouseDragEnabled)
                {
                    // vatSys convention: a middle drag pans; the click action waits for the button up.
                    middlePanning = true;
                    middleMoved = false;
                    middleStart = e.Location;
                    lastMouse = e.Location;
                    return;
                }

                HandleMiddleClick(e.Location);
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            // A press on a label drags that label; anywhere else pans the chart. A press that is let go
            // again without moving is a click, and clicks on the callsign, the symbol and the remark row
            // are handed to the window (see OnMouseUp).
            pressed = e.Location;
            pressedMoved = false;
            pressStartedUtc = DateTime.UtcNow;

            if (!mouseDragEnabled) return;

            string key;
            LabelBox box;
            if (HitTestLabel(e.Location, out key) && TryGetLabelBox(key, out box))
            {
                draggingLabelKey = key;
                draggingLabelGrab = new PointF(e.X - box.Box.X, e.Y - box.Box.Y);
                return;
            }

            dragging = true;
            lastMouse = e.Location;
        }

        /// <summary>The middle-click actions: unit switch on a label cell, handoff acknowledgement on the beam.</summary>
        private void HandleMiddleClick(Point at)
        {
            bool altitudeCell;
            TrafficTarget unitTarget = HitTestUnitCell(at, out altitudeCell);
            if (unitTarget != null)
            {
                if (altitudeCell) ToggleAltitudeUnit(unitTarget);
                else ToggleSpeedUnit(unitTarget);
                return;
            }

            TrafficTarget acknowledged = HitTestSymbol(at);
            if (acknowledged != null && HandoffAcknowledged != null) HandoffAcknowledged(acknowledged);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (pressed != Point.Empty && (Math.Abs(e.X - pressed.X) > 3 || Math.Abs(e.Y - pressed.Y) > 3))
                pressedMoved = true;

            if (middlePanning)
            {
                if (Math.Abs(e.X - middleStart.X) > 3 || Math.Abs(e.Y - middleStart.Y) > 3)
                    middleMoved = true;

                if (middleMoved)
                {
                    panX += e.X - lastMouse.X;
                    panY += e.Y - lastMouse.Y;
                    Invalidate();
                }

                lastMouse = e.Location;
                return;
            }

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

            // The pointer stays the ordinary one over a label: it can be dragged, but nothing about the
            // cursor should suggest a resize.
            Cursor = Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            if (e.Button == MouseButtons.Middle && middlePanning)
            {
                bool middleWasClick = !middleMoved;
                middlePanning = false;
                if (middleWasClick) HandleMiddleClick(e.Location);
                return;
            }

            bool wasClick = e.Button == MouseButtons.Left && !pressedMoved && pressed != Point.Empty;
            Point at = pressed;
            bool doubleClick = doubleClickPending;
            Point doubleClickAt = doubleClickPoint;

            dragging = false;
            draggingLabelKey = null;
            pressed = Point.Empty;
            Cursor = Cursors.Default;
            doubleClickPending = false;

            if (wasClick) HandleClick(at, e.Location);

            if (!doubleClick) return;

            // Centring waits for the button to come back up, and only a quick double click counts: holding
            // the button for longer than a second is a pan or a look, not a request to re-centre.
            if (pressedMoved) return;
            if ((DateTime.UtcNow - pressStartedUtc).TotalMilliseconds > DoubleClickHoldMs) return;

            string key;
            if (HitTestLabel(doubleClickAt, out key))
            {
                ClearLabelOffset(key);
                return;
            }

            // A double click on an aircraft's beacon is left alone: the view keeps whatever the controller
            // has set up, rather than jumping back to the centre of the airport.
            if (HitTestSymbol(doubleClickAt) != null) return;

            CentreView();
        }

        /// <summary>
        /// Works out what was clicked and tells the window about it: the callsign cell asks for the
        /// aircraft menu, the position symbol for selecting the aircraft, the remark row for its editor.
        /// </summary>
        private void HandleClick(Point at, Point released)
        {
            if (Math.Abs(released.X - at.X) > 3 || Math.Abs(released.Y - at.Y) > 3) return;

            foreach (LabelBox box in labels)
            {
                if (box == null || box.Target == null) continue;

                // The symbol first: it is small and may sit under its own label.
                float dx = at.X - box.Symbol.X;
                float dy = at.Y - box.Symbol.Y;
                if (dx * dx + dy * dy <= (SymbolRadius + SymbolClickSlack) * (SymbolRadius + SymbolClickSlack))
                {
                    if (TargetSelectRequested != null) TargetSelectRequested(box.Target);
                    return;
                }

                if (!box.RemarkRow.IsEmpty && box.RemarkRow.Contains(at))
                {
                    // The operator data belongs to the controller working the flight. When another
                    // controller owns it, the row is still shown but does nothing.
                    if (box.Target.ControlledByOther) return;

                    // The point handed over is the top left corner of the remark row: the popup lines up with
                    // the altitude row's left edge and sits just under it, wherever the click landed.
                    if (RemarkRequested != null)
                        RemarkRequested(box.Target,
                            new Point((int)box.RemarkRow.Left, (int)box.RemarkRow.Top));

                    return;
                }

                if (!box.CallsignCell.IsEmpty && box.CallsignCell.Contains(at))
                {
                    if (AircraftMenuRequested != null) AircraftMenuRequested(box.Target, released);
                    return;
                }
            }
        }

        /// <summary>Where the left button went down, and whether it moved since.</summary>
        private Point pressed = Point.Empty;
        private bool pressedMoved;
        private bool doubleClickPending;
        private Point doubleClickPoint;
        private DateTime pressStartedUtc = DateTime.MinValue;

        /// <summary>
        /// Double clicking a label puts it back where it was; anywhere else brings the centre point back
        /// to the middle of the window. The scale is not touched.
        /// </summary>
        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);

            // Nothing happens here: the click is remembered and acted on when the button comes back up, so
            // that holding it down for a while does not re-centre the view.
            doubleClickPending = true;
            doubleClickPoint = PointToClient(MousePosition);
        }

        /// <summary>The target whose symbol is under a point, if any.</summary>
        private TrafficTarget HitTestSymbol(Point at)
        {
            TrafficTarget best = null;
            float bestDistance = SymbolRadius + SymbolClickSlack;

            foreach (LabelBox box in labels)
            {
                if (box.Target == null) continue;

                float dx = at.X - box.Symbol.X;
                float dy = at.Y - box.Symbol.Y;
                float distance = (float)Math.Sqrt(dx * dx + dy * dy);
                if (distance > bestDistance) continue;

                best = box.Target;
                bestDistance = distance;
            }

            return best;
        }

        /// <summary>The target whose altitude or speed cell is under a point, if any.</summary>
        private TrafficTarget HitTestUnitCell(Point at, out bool altitudeCell)
        {
            altitudeCell = false;

            for (int i = labels.Count - 1; i >= 0; i--)
            {
                LabelBox box = labels[i];
                if (box.Target == null || box.Hidden) continue;

                if (box.AltitudeCell.Contains(at.X, at.Y))
                {
                    altitudeCell = true;
                    return box.Target;
                }

                if (box.SpeedCell.Contains(at.X, at.Y)) return box.Target;
            }

            return null;
        }

        /// <summary>Flips one aircraft between feet and metres, without touching the window setting.</summary>
        internal void ToggleAltitudeUnit(TrafficTarget target)
        {
            if (target == null) return;

            bool feet = target.AltitudeFeetOverride ?? altitudeFeet;
            target.AltitudeFeetOverride = !feet;
            Invalidate();
        }

        /// <summary>Flips one aircraft between knots and km/h, without touching the window setting.</summary>
        internal void ToggleSpeedUnit(TrafficTarget target)
        {
            if (target == null) return;

            bool knots = target.SpeedKnotsOverride ?? speedKnots;
            target.SpeedKnotsOverride = !knots;
            Invalidate();
        }

        /// <summary>
        /// Handles the vatSys radar keys while mouse drag is off: the profile's RangeInc/RanceDec zoom
        /// keys and the four Pan keys, read from vatSys' own key settings rather than copied bindings.
        /// </summary>
        internal bool HandleVatSysKey(Keys keyData)
        {
            if (keyData == Keys.None) return false;

            if (keyData == VatSysKey("RangeInc"))
            {
                ZoomAtCentre(rangeNm * 1.1);
                return true;
            }

            if (keyData == VatSysKey("RanceDec"))
            {
                ZoomAtCentre(rangeNm * 0.9);
                return true;
            }

            // vatSys "Display Default": put the airport back in the middle of the window.
            if (keyData == VatSysKey("DefaultASD"))
            {
                CentreView();
                return true;
            }

            float stepX = Math.Max(20f, Width * 0.1f);
            float stepY = Math.Max(20f, Height * 0.1f);

            if (keyData == VatSysKey("PanUp")) { panY += stepY; }
            else if (keyData == VatSysKey("PanDown")) { panY -= stepY; }
            else if (keyData == VatSysKey("PanLeft")) { panX += stepX; }
            else if (keyData == VatSysKey("PanRight")) { panX -= stepX; }
            else return false;

            Invalidate();
            return true;
        }

        /// <summary>One key from vatSys' internal Properties.Keys settings, or Keys.None.</summary>
        private static Keys VatSysKey(string name)
        {
            try
            {
                Type keys = typeof(MMI).Assembly.GetType("vatsys.Properties.Keys", false);
                if (keys == null) return Keys.None;

                PropertyInfo instanceProperty = keys.GetProperty("Default",
                    BindingFlags.Public | BindingFlags.Static);
                object instance = instanceProperty == null ? null : instanceProperty.GetValue(null, null);
                if (instance == null) return Keys.None;

                PropertyInfo key = keys.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return key == null ? Keys.None : (Keys)key.GetValue(instance, null);
            }
            catch
            {
                return Keys.None;
            }
        }

        /// <summary>Puts the centre point back in the middle of the window; the zoom is left alone.</summary>
        internal void CentreView()
        {
            panX = 0;
            panY = 0;

            OnViewChanged();
            Invalidate();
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
                if (compassVisible) DrawCompass(g, font);

                if (airport == null || centre == null)
                {
                    DrawCentred(g, font, NoAirportMessage, compass);
                    return;
                }

                markLabels.Clear();

                foreach (PhysicalRunway runway in airport.Runways) DrawRunway(g, runway, smallFont);
                DrawAllRunwayLabels(g, font);

                if (showTraffic) DrawTraffic(g, font, smallFont);

                // The centre cross belongs to the range rings; without them it would just be a stray
                // mark over the runways.
                if (ringsVisible) DrawCentreMarker(g);
            }
        }
        // ------------------------------------------------------------------ parts

        private void DrawRings(Graphics g, Font font)
        {
            ringLabels.Clear();

            List<double> radii = RingRadiiKm();
            if (radii.Count == 0) return;

            // The rings belong to the airport, not to the view: they stay on the runway middle when
            // the chart is panned.
            PointF anchor = AirportCentrePixel();

            // The rings are a shade brighter than the rest of the secondary furniture: they carry the
            // distances, so they have to be readable against the dark canvas. They are drawn opaque.
            using (var pen = new Pen(ring, 1f))
            {
                pen.DashStyle = DashStyle.Dash;

                foreach (double radiusKm in radii)
                {
                    float pixels = (float)(KilometresToNm(radiusKm) * pixelsPerNm);
                    if (pixels < 2f) continue;

                    // A ring that cannot reach the window is invisible anyway; drawing one whose
                    // radius runs into millions of pixels is what made panning slow at high zoom.
                    if (pixels > FarthestVisiblePixels(anchor)) continue;

                    g.DrawEllipse(pen, anchor.X - pixels, anchor.Y - pixels, pixels * 2, pixels * 2);
                }
            }

            // The radials: one line every 360/count degrees, from the runway middle out to the last ring,
            // with the bearing written at the far end. They belong to the rings, so they follow them.
            if (radialCount > 0 && radii.Count > 0)
            {
                double reachNm = KilometresToNm(radii[radii.Count - 1]);
                float length = (float)(reachNm * pixelsPerNm);
                float beyond = length + 10f;                       // the label sits just past the line

                using (var radialPen = new Pen(ring, 1f))
                using (var labelBrush = new SolidBrush(ringLabel))
                using (var format = new StringFormat())
                {
                    format.Alignment = StringAlignment.Center;
                    format.LineAlignment = StringAlignment.Center;

                    for (int radial = 0; radial < radialCount; radial++)
                    {
                        double bearing = RadialBearing(radial);
                        PointF offset = DiagramGeometry.ScreenOffset(bearing, reachNm, pixelsPerNm, rotationDegrees);
                        PointF end = new PointF(anchor.X + offset.X, anchor.Y + offset.Y);
                        g.DrawLine(radialPen, anchor, RadialPointAtEdge(anchor, end));

                        // The bearing is written on the last ring, nudged a little to the right of its own
                        // line so the number does not sit on it. When the ring runs past the window the number
                        // is pushed inwards along the line, so it stays readable at every zoom.
                        float alongX = end.X - anchor.X;
                        float alongY = end.Y - anchor.Y;
                        float span = (float)Math.Sqrt(alongX * alongX + alongY * alongY);
                        PointF label = new PointF(anchor.X, anchor.Y);

                        if (span > 0.5f)
                        {
                            float unitX = alongX / span;
                            float unitY = alongY / span;

                            // the ring itself when it is on screen, the point it leaves the window when not
                            PointF onRing = RadialPointInsideWindow(anchor, end);

                            label = RadialLabelPoint(new PointF(
                                onRing.X - unitY * RadialLabelOffset,
                                onRing.Y + unitX * RadialLabelOffset));
                        }

                        g.DrawString(bearing.ToString("000", CultureInfo.InvariantCulture), font, labelBrush,
                            label.X, label.Y, format);
                    }
                }
            }
            // The distance of each ring is written out along as many spokes as the menu asks for, each
            // The distance of each ring is written out along as many spokes as the menu asks for, each
            // spoke at its own bearing. With a small spacing the labels would print on top of each
            // other, so one that would land on a label already drawn is left out; the rings themselves
            // are always drawn.
            using (var brush = new SolidBrush(ringLabel))
            using (var format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;

                for (int spoke = 0; spoke < ringLabelCount && spoke < MaximumRingLabelCount; spoke++)
                {
                    double bearing = RingLabelBearing(spoke);

                    for (int ring = 0; ring < radii.Count; ring++)
                    {
                        // The distance is written on every n-th ring, counted from the centre outward.
                        if (!RingShowsNumber(ring + 1)) continue;

                        double radiusKm = radii[ring];
                        float pixels = (float)(KilometresToNm(radiusKm) * pixelsPerNm);
                        if (pixels < 2f) continue;

                        string text = FormatRingLabel(radiusKm);
                        SizeF size = g.MeasureString(text, font);

                        PointF offset = ScreenOffsetPixels(bearing, pixels + 3.0);
                        var middle = new PointF(anchor.X + offset.X, anchor.Y + offset.Y);
                        var at = new RectangleF(
                            middle.X - size.Width / 2f,
                            middle.Y - size.Height / 2f,
                            size.Width,
                            size.Height);

                        if (OverlapsAnyLabel(ringLabels, at)) continue;

                        // Nothing is gained by listing a label that is off the edge of the window.
                        if (at.Right < 0 || at.Bottom < 0 || at.Left > Width || at.Top > Height) continue;

                        ringLabels.Add(at);
                        g.DrawString(text, font, brush, middle.X, middle.Y, format);
                    }
                }
            }
        }

        /// <summary>
        /// Offset in pixels for a bearing measured on the screen: 0 is straight up and it grows
        /// clockwise, so 90 is to the right and 180 straight down.
        /// </summary>
        internal static PointF ScreenOffsetPixels(double screenBearing, double pixels)
        {
            return DiagramGeometry.ScreenOffset(screenBearing, pixels, 1.0, 0.0);
        }

        /// <summary>True when a rectangle would land on one of the rectangles already placed.</summary>
        internal static bool OverlapsAnyLabel(List<RectangleF> placed, RectangleF candidate)
        {
            if (placed == null) return false;

            foreach (RectangleF box in placed)
            {
                RectangleF hit = RectangleF.Intersect(box, candidate);
                if (hit.Width > 0 && hit.Height > 0) return true;
            }

            return false;
        }

        private void DrawRunway(Graphics g, PhysicalRunway runway, Font font)
        {
            PointF first = Project(runway.First.Position);
            PointF second = Project(runway.Second.Position);

            float dx = second.X - first.X;
            float dy = second.Y - first.Y;
            double lengthPixels = Math.Sqrt(dx * dx + dy * dy);

            // --- the runway itself: a thin bright white line, the same weight however far the chart is
            // zoomed in — the runway is a reference line here, not a plan view. When the strip is under a
            // pixel long it is not drawn, but its extensions and marks still are: at a wide range they are
            // all that is left of the airport, and dropping them made the chart look empty.
            if (lengthPixels >= 1.0)
            {
                float angle = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);

                GraphicsState state = g.Save();
                try
                {
                    g.TranslateTransform(first.X, first.Y);
                    g.RotateTransform(angle);

                    using (var line = new Pen(runwayFill, RunwayLinePixels))
                    {
                        line.StartCap = LineCap.Flat;
                        line.EndCap = LineCap.Flat;

                        g.DrawLine(line, 0f, 0f, (float)lengthPixels, 0f);
                    }
                }
                finally
                {
                    g.Restore(state);
                }
            }
            // --- extensions of the centreline past both thresholds: plain grey, solid, so they read as
            // a reference line rather than as part of the runway.
            using (var extensionPen = new Pen(extension, 1f))
            {
                if (ExtensionVisible(runway.First.Name))
                    DrawExtension(g, extensionPen, runway, true, lengthPixels, first, second, font);

                if (ExtensionVisible(runway.Second.Name))
                    DrawExtension(g, extensionPen, runway, false, lengthPixels, first, second, font);
            }
        }

        /// <summary>
        /// Draws the extended centreline beyond one threshold. The direction is the measured heading of
        /// that end — the reciprocal heading for the "First" end — so the line always continues the
        /// strip and never follows the painted number.
        /// </summary>
        private void DrawExtension(Graphics g, Pen pen, PhysicalRunway runway, bool fromFirstEnd,
            double lengthPixels, PointF first, PointF second, Font font)
        {
            if (extensionKm <= 0) return;

            PointF start = fromFirstEnd ? first : second;
            double bearing = fromFirstEnd ? runway.ReciprocalHeadingDeg : runway.TrueHeadingDeg;

            PointF end = ExtensionEnd(runway, fromFirstEnd);

            g.DrawLine(pen, start, end);

            // The direction across the extension, which is the way every mark on it runs.
            double perpendicular = Conversions.DegreesToRadians(bearing + rotationDegrees + 90.0);
            float ux = (float)Math.Sin(perpendicular);
            float uy = (float)(-Math.Cos(perpendicular));

            // A short tick where the extension leaves the threshold makes the direction obvious.
            float tick = (float)Math.Max(2.0, Math.Min(6.0, lengthPixels * 0.05));
            g.DrawLine(pen, start.X - ux * tick, start.Y - uy * tick, start.X + ux * tick, start.Y + uy * tick);

            // --- and the marks along it: one every interval, so how many there are follows from the
            // interval and how long the extension is. The one the reminder line stands on is left out.
            List<double> marks = DrawnMarkDistancesKm();
            float markHalf = Math.Max(2.5f, Math.Min(5.0f, tick));

            for (int i = 0; i < marks.Count; i++)
            {
                double kilometres = marks[i];
                PointF at = ExtensionMarkPoint(runway, fromFirstEnd, kilometres);

                g.DrawLine(pen, at.X - ux * markHalf, at.Y - uy * markHalf,
                    at.X + ux * markHalf, at.Y + uy * markHalf);

                // The tick is always there; the number only on every n-th mark.
                if (MarkShowsNumber(i + 1))
                    DrawMarkLabel(g, font, at, ux, uy, markHalf, kilometres, extensionMark);
            }

            // --- and, on its own, the reminder line, in its own colour and with no number of its own.
            if (!ReminderDrawn()) return;

            PointF reminderAt = ReminderPoint(runway, fromFirstEnd);
            float reminderHalf = (float)Math.Max(1.0, reminderLengthPixels / 2.0);

            using (var reminderPen = new Pen(reminderColour, 1.4f))
            {
                g.DrawLine(reminderPen, reminderAt.X - ux * reminderHalf, reminderAt.Y - uy * reminderHalf,
                    reminderAt.X + ux * reminderHalf, reminderAt.Y + uy * reminderHalf);
            }
        }

        /// <summary>
        /// The distance of one mark, written beside it in kilometres with the unit left off, in the
        /// colour of the mark itself. A label that would land on one already placed is left out, so a
        /// dense set of marks does not turn into a smear of numbers, and the four-kilometre line carries
        /// no number of its own — that one is already named by its own colour.
        /// </summary>
        private void DrawMarkLabel(Graphics g, Font font, PointF at, float ux, float uy, float half,
            double kilometres, Color colour)
        {
            if (font == null) return;
            if (!extensionMarkLabels) return;
            if (ReminderDrawn() && Math.Abs(kilometres - reminderKm) < 1e-9) return;

            string text = FormatMarkDistance(kilometres);
            SizeF size = g.MeasureString(text, font);

            // Sitting just clear of the tick, out to one side of the extension.
            float reach = (Math.Abs(ux) * size.Width + Math.Abs(uy) * size.Height) / 2f;
            float gap = half + reach + 2f;

            var box = new RectangleF(
                at.X + ux * gap - size.Width / 2f,
                at.Y + uy * gap - size.Height / 2f,
                size.Width,
                size.Height);

            // Off the chart, or on top of a label already placed: this one is not drawn.
            if (box.Right < 0 || box.Left > Width || box.Bottom < 0 || box.Top > Height) return;

            foreach (RectangleF placed in markLabels)
            {
                if (placed.IntersectsWith(box)) return;
            }

            markLabels.Add(box);

            using (var brush = new SolidBrush(colour))
            using (var format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;

                g.DrawString(text, font, brush, box.X + box.Width / 2f, box.Y + box.Height / 2f, format);
            }
        }

        /// <summary>
        /// All the threshold designators. They sit beside the runway end rather than beyond it, and one
        /// that cannot be placed without landing on another is left out: on four parallel runways only a
        /// few pixels apart, some of them simply do not fit.
        /// </summary>
        private void DrawAllRunwayLabels(Graphics g, Font font)
        {
            endLabels.Clear();

            foreach (PhysicalRunway runway in airport.Runways)
            {
                DrawEndLabel(g, font, runway, runway.First, runway.ReciprocalHeadingDeg);
                DrawEndLabel(g, font, runway, runway.Second, runway.TrueHeadingDeg);
            }
        }

        private void DrawEndLabel(Graphics g, Font font, PhysicalRunway runway, RunwayEnd end, double outwardBearing)
        {
            PointF threshold = Project(end.Position);
            if (threshold.IsEmpty) return;

            SizeF size = g.MeasureString(end.Name, font);
            PointF at = EndLabelPosition(threshold, RunwayWidthNm, outwardBearing, size, pixelsPerNm, rotationDegrees);

            var box = new RectangleF(at.X - size.Width / 2f, at.Y - size.Height / 2f, size.Width, size.Height);

            // Too dense to place: the designator is dropped rather than printed over its neighbour.
            if (OverlapsAnyLabel(endLabels, box)) return;

            // Nothing is gained by listing one that is off the edge of the window.
            if (box.Right < 0 || box.Bottom < 0 || box.Left > Width || box.Top > Height) return;

            endLabels.Add(box);

            // The designator is always written horizontally, parallel to the bottom of the screen.
            using (var brush = new SolidBrush(label))
            using (var format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                g.DrawString(end.Name, font, brush, at.X, at.Y, format);
            }
        }

        /// <summary>
        /// Where a threshold designator goes: centred on the runway's own line and just beyond the
        /// threshold, so it sits outside the runway end rather than beside it. The text itself is always
        /// written horizontally.
        /// </summary>
        internal static PointF EndLabelPosition(PointF threshold, double runwayWidthNm, double outwardBearing,
            SizeF labelSize, double pixelsPerNm, double rotationDegrees)
        {
            double scale = Math.Max(1.0, pixelsPerNm);
            double stripHalf = Math.Max(1.5, runwayWidthNm * pixelsPerNm / 2.0);

            // How far the middle of the label has to be for its near edge to clear the threshold: the box
            // is drawn flat, so its extent along the runway direction depends on the screen angle.
            double screen = Conversions.DegreesToRadians(outwardBearing + rotationDegrees);
            double reach = (Math.Abs(Math.Sin(screen)) * labelSize.Width
                + Math.Abs(Math.Cos(screen)) * labelSize.Height) / 2.0;

            double offsetPixels = stripHalf + reach + 3.0;
            PointF offset = DiagramGeometry.ScreenOffset(outwardBearing, offsetPixels / scale, scale, rotationDegrees);

            return new PointF(threshold.X + offset.X, threshold.Y + offset.Y);
        }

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
                        ? LevelTextWithTrend(target.AltitudeFt, target.OnGround, target.VerticalSpeedFpm, !altitudeInFeet)
                        : null,
                    ShowLabelField(kind, LabelField.Speed) ? target.SpeedTextFor(!speedInKnots) : null
                },
                new string[]
                {
                    // The operator data, at the foot of the label, the way the ASD puts it there. The row
                    // is always reserved — an empty one draws nothing — so it can be clicked to type the
                    // first remark.
                    target.Remark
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
                // type the first remark, and it has to sit inside the label box to be hit.
                if (!rowUsed && row != cells.Length - 1) continue;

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

            PointF offset;
            if (!TryGetLabelOffset(target.Key, out offset)) offset = ChooseLabelOffset(now, width, height);

            var box = new RectangleF(now.X + offset.X, now.Y + offset.Y, width, height);

            var placement = new LabelBox();
            placement.Key = target.Key;
            placement.Box = box;
            placement.Symbol = now;
            placement.Colour = colour;

            // The cells of the first row, so the leader line knows where to attach: the right hand
            // corner of the landing runway when the label sits left of the aircraft, the left hand
            // corner of the callsign when it sits right of it.
            float firstRowHeight = sizes[0][0].Height * LabelRowPitch;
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
                    if (used == 0 && row != cells.Length - 1) continue;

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
                    if (row == cells.Length - 1)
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
        internal const int TrendThresholdFpm = 100;

        /// <summary>The mark put right of the altitude: ∧ climbing, ∨ descending.</summary>
        internal const string ClimbMark = "\u2227";
        internal const string DescendMark = "\u2228";

        /// <summary>1 while climbing, -1 while descending, 0 when level or too shallow to tell.</summary>
        internal static int VerticalTrend(double verticalSpeedFpm)
        {
            if (verticalSpeedFpm >= TrendThresholdFpm) return 1;
            if (verticalSpeedFpm <= -TrendThresholdFpm) return -1;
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
            string level = TrafficStore.LevelText(altitudeFt, onGround, metric);
            if (onGround) return level;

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
        /// The leader line, from inside the label (clear of its text) to the edge of the aircraft circle.
        /// </summary>
        private void DrawLeader(Graphics g, LabelBox box)
        {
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
            if (vectorMinutes <= 0 || target.GroundSpeedKt <= 0) return;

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
        /// The four cardinal points, placed where they actually are in the current view — north at screen
        /// bearing 0 + rotation, east at 90 + rotation, and so on — and pushed out to the very edge of the
        /// window, so they mark the directions without taking up any of the chart. All four are drawn
        /// alike: north is not picked out.
        /// </summary>
        private void DrawCompass(Graphics g, Font font)
        {
            string[] letters = new string[] { "N", "E", "S", "W" };
            double[] bearings = new double[] { 0, 90, 180, 270 };

            using (var brush = new SolidBrush(compass))
            using (var format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;

                for (int i = 0; i < letters.Length; i++)
                {
                    SizeF size = g.MeasureString(letters[i], font);
                    PointF at = CompassLetterCentre(bearings[i], size);

                    // Just the letter. A two pixel dot used to be drawn on the same spot, and with thin
                    // glyphs it showed through and read as a stray dot beside the letters.
                    g.DrawString(letters[i], font, brush, at.X, at.Y, format);
                }
            }
        }

        /// <summary>
        /// Where one compass letter sits: out along its own direction from the middle of the window,
        /// stopping just inside the edge so the letter itself stays in view whatever the view is doing.
        /// </summary>
        /// <summary>
        /// How far the farthest corner of the window is from a point, in pixels. Anything whose radius is
        /// beyond that cannot touch the view, so it need not be drawn at all.
        /// </summary>
        internal float FarthestVisiblePixels(PointF from)
        {
            float dx = Math.Max(Math.Abs(from.X), Math.Abs(Width - from.X));
            float dy = Math.Max(Math.Abs(from.Y), Math.Abs(Height - from.Y));

            return (float)Math.Sqrt(dx * dx + dy * dy) + 4f;
        }

        /// <summary>
        /// Where a radial's bearing is written: the point asked for, pulled back inside the window by the
        /// label margin so it always shows, whatever the ring's reach.
        /// </summary>
        internal PointF RadialLabelPoint(PointF wanted)
        {
            float margin = RadialLabelMargin;
            float maxX = Math.Max(margin, Width - margin);
            float maxY = Math.Max(margin, Height - margin);

            return new PointF(
                Math.Min(Math.Max(wanted.X, margin), maxX),
                Math.Min(Math.Max(wanted.Y, margin), maxY));
        }

        /// <summary>
        /// The point of the segment from <paramref name="from"/> towards <paramref name="to"/> where it meets
        /// the window edge (inset by the label margin). A binary search, so the answer lands on the edge itself
        /// rather than a step away from it: the bearing numbers are written right there.
        /// </summary>
        internal PointF RadialPointInsideWindow(PointF from, PointF to)
        {
            return RadialPointInsideWindow(from, to, RadialLabelMargin);
        }

        /// <summary>The same, with a margin of your own: 0 puts the point on the very edge.</summary>
        internal PointF RadialPointInsideWindow(PointF from, PointF to, float margin)
        {
            float maxX = Math.Max(margin, Width - margin);
            float maxY = Math.Max(margin, Height - margin);
            bool inside = to.X >= margin && to.X <= maxX && to.Y >= margin && to.Y <= maxY;
            if (inside) return to;

            float low = 0f;
            float high = 1f;

            for (int step = 0; step < 24; step++)
            {
                float t = (low + high) * 0.5f;
                float x = from.X + (to.X - from.X) * t;
                float y = from.Y + (to.Y - from.Y) * t;

                bool fits = x >= margin && x <= maxX && y >= margin && y <= maxY;
                if (fits) low = t;
                else high = t;
            }

            return new PointF(from.X + (to.X - from.X) * low, from.Y + (to.Y - from.Y) * low);
        }
        /// <summary>How far inside the window edge the bearing labels are kept, in pixels.</summary>
        internal const float RadialLabelMargin = 16f;

        /// <summary>How far beside the line its bearing is written, in pixels.</summary>
        internal const float RadialLabelOffset = 9f;
        /// <summary>
        /// Where the segment from <paramref name="from"/> towards <paramref name="to"/> meets the very edge of
        /// the window. The radial lines use it: when the rings are not all on screen they run right out to the
        /// edge instead of stopping at the last ring that happens to fit.
        /// </summary>
        internal PointF RadialPointAtEdge(PointF from, PointF to)
        {
            return RadialPointInsideWindow(from, to, 0f);
        }

        internal PointF CompassLetterCentre(double bearing, SizeF textSize)
        {
            var middle = new PointF(Width / 2f, Height / 2f);
            double angle = Conversions.DegreesToRadians(bearing + rotationDegrees);
            double unitX = Math.Sin(angle);
            double unitY = -Math.Cos(angle);

            double reach = BorderDistance(new RectangleF(0, 0, Width, Height), middle, unitX, unitY);
            double inset = Math.Max(textSize.Width, textSize.Height) / 2.0 + 3.0;
            double distance = Math.Max(0.0, reach - inset);

            float x = (float)(middle.X + unitX * distance);
            float y = (float)(middle.Y + unitY * distance);

            // Never let a letter fall outside the control.
            float halfWidth = textSize.Width / 2f + 2f;
            float halfHeight = textSize.Height / 2f + 2f;

            return new PointF(
                Math.Min(Width - halfWidth, Math.Max(halfWidth, x)),
                Math.Min(Height - halfHeight, Math.Max(halfHeight, y)));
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

        /// <summary>
        /// The one font every piece of text uses. It is vatSys' small font, one step down from the size
        /// the chart used to be drawn at, and every piece of text is the same size.
        /// </summary>
        internal static Font UiFont()
        {
            if (bodyFont == null)
            {
                try
                {
                    bodyFont = MMI.eurofont_xsml ?? MMI.eurofont_sml ?? SystemFonts.DefaultFont;
                }
                catch
                {
                    bodyFont = SystemFonts.DefaultFont;
                }
            }

            return bodyFont;
        }

        private static Font BodyFont()
        {
            return UiFont();
        }

        private static Font SmallFont()
        {
            return UiFont();
        }
    }
}

