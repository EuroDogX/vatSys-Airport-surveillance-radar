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

    internal sealed partial class RunwayDiagram : Control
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
            Distance = 6,
            Remark = 7
        }

        private const int LabelFieldCount = 8;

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

        /// <summary>vatSys' label move: right-click the symbol, move, right-click again to commit.</summary>
        private bool movingLabel;
        private TrafficTarget movingLabelTarget;
        private string movingLabelKey;
        private ContextMenuStrip savedLabelMenu;
        private bool swallowContextMenu;
        private int previewDirection = 1;
        private int previewLength = 1;
        private Cursor moveCursor;

        /// <summary>One drawn label: which aircraft it belongs to, its box, and where the symbol is.</summary>
        internal sealed class LabelBox
        {
            public string Key;
            public RectangleF Box;
            public PointF Symbol;
            public Color Colour;
            public float FirstRowHeight;

            /// <summary>vatSys mode: the leader ends on the box edge at this anchor, not in the middle.</summary>
            public PointF LeaderAnchor;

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
                case LabelField.Distance: return "Distance";
                default: return "Remark";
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

        /// <summary>A compact "11111111" of the fields one kind shows, for the settings file.</summary>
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
                    if (movingLabel)
                    {
                        movingLabel = false;
                        movingLabelTarget = null;
                        movingLabelKey = null;
                        ContextMenuStrip = savedLabelMenu;
                        savedLabelMenu = null;
                    }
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

            // vatSys label move, only while the chart's own mouse drag is off: right-click the
            // aircraft symbol, move the pointer to choose direction/leader length, right-click again
            // to commit. Nothing is dragged and no context menu opens during the move.
            if (e.Button == MouseButtons.Right && !mouseDragEnabled)
            {
                if (movingLabel)
                {
                    EndLabelMove();
                    return;
                }

                TrafficTarget symbol = HitTestSymbol(e.Location);
                if (symbol != null)
                {
                    BeginLabelMove(symbol);
                    return;
                }
            }

            // A middle click while a vatSys label move is in progress cancels it: the preview
            // disappears and the label keeps its original position.
            if (e.Button == MouseButtons.Middle && movingLabel)
            {
                CancelLabelMove();
                return;
            }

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

        /// <summary>Starts vatSys' click-move-click label adjustment for one aircraft.</summary>
        private void BeginLabelMove(TrafficTarget target)
        {
            if (target == null) return;

            movingLabel = true;
            movingLabelTarget = target;
            movingLabelKey = target.Key;
            swallowContextMenu = true;
            ClearLabelOffset(target.Key);

            savedLabelMenu = ContextMenuStrip;
            ContextMenuStrip = null;

            Track track = target.Fdr != null ? MMI.FindTrack(target.Fdr) : null;
            if (target.LabelDirection.HasValue)
            {
                previewDirection = target.LabelDirection.Value;
                previewLength = target.LabelLeaderLength ?? 1;
            }
            else
            {
                previewDirection = track != null ? track.ASDLabelDirection : 1;
                previewLength = track != null ? track.ASDLabelLeaderLength : 1;
            }

            // vatSys shows the new position as a preview and uses its interactive X cursor; the label
            // itself stays where it is until the second right click.
            Cursor = MoveCursor();
            Cursor.Current = MoveCursor();

            LabelBox box;
            if (TryGetLabelBox(target.Key, out box))
            {
                PointF anchor = LabelAnchor(box.Symbol, previewDirection, previewLength);
                Cursor.Position = PointToScreen(new Point(
                    (int)Math.Round(anchor.X), (int)Math.Round(anchor.Y)));
            }

            Invalidate();
        }

        /// <summary>Commits the previewed direction and leader length, then leaves move mode.</summary>
        private void EndLabelMove()
        {
            if (movingLabelTarget != null)
            {
                movingLabelTarget.LabelDirection = previewDirection;
                movingLabelTarget.LabelLeaderLength = previewLength;
            }

            // A radar update may have replaced the target object while the label was moving; commit
            // to the key so the next paint sees the new position.
            TrafficStore.SetLabelPosition(movingLabelKey, previewDirection, previewLength);

            movingLabel = false;
            movingLabelTarget = null;
            movingLabelKey = null;
            swallowContextMenu = true;
            ContextMenuStrip = savedLabelMenu;
            savedLabelMenu = null;
            Cursor.Current = Cursors.Default;
            Cursor = Cursors.Default;
            Invalidate();
        }

        /// <summary>Cancels a label move without changing its saved direction or leader length.</summary>
        private void CancelLabelMove()
        {
            movingLabel = false;
            movingLabelTarget = null;
            movingLabelKey = null;
            ContextMenuStrip = savedLabelMenu;
            savedLabelMenu = null;
            Cursor.Current = Cursors.Default;
            Cursor = Cursors.Default;
            Invalidate();
        }

        /// <summary>The right click that starts or commits a label move must not open the chart menu.</summary>
        protected override void WndProc(ref Message m)
        {
            const int WM_CONTEXTMENU = 0x007B;

            if (m.Msg == WM_CONTEXTMENU && swallowContextMenu)
            {
                swallowContextMenu = false;
                return;
            }

            base.WndProc(ref m);
        }

        /// <summary>Turns the pointer position into vatSys' direction (0-15) and leader length (0-2).</summary>
        private void UpdateLabelMove(Point at)
        {
            if (movingLabelTarget == null || movingLabelKey == null) return;

            LabelBox box;
            if (!TryGetLabelBox(movingLabelKey, out box)) return;

            double dx = at.X - box.Symbol.X;
            double dy = at.Y - box.Symbol.Y;
            double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            if (angle < 0) angle += 360.0;

            int direction = (int)Math.Round(angle / 22.5) % 16;
            double distance = Math.Sqrt(dx * dx + dy * dy) - 5.0;
            int length = (int)Math.Round(distance / 35.0);
            if (length < 0) length = 0;
            if (length > 2) length = 2;

            previewDirection = direction;
            previewLength = length;
            Invalidate();
        }

        /// <summary>The vatSys label anchor: target plus (length * 35 + 5) px in the chosen direction.</summary>
        private static PointF LabelAnchor(PointF symbol, int direction, int length)
        {
            if (length < 0) length = 0;
            if (length > 2) length = 2;

            double distance = 5.0 + length * 35.0;
            double radians = (direction % 16) * 22.5 * Math.PI / 180.0;
            return new PointF(
                symbol.X + (float)(distance * Math.Cos(radians)),
                symbol.Y + (float)(distance * Math.Sin(radians)));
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

            if (movingLabel)
            {
                Cursor = MoveCursor();
                Cursor.Current = MoveCursor();
                UpdateLabelMove(e.Location);
                return;
            }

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

