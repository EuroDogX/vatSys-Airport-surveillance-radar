// Traffic.cs — the aircraft shown on the chart.
//
// The data comes straight from vatSys, so the picture matches the ASD:
//
//     RadarTrack.LatLong          current position
//     RadarTrack.Heading          track angle (true)
//     RadarTrack.GroundSpeed      knots
//     RadarTrack.CorrectedAltitude, VerticalSpeed, OnGround
//     RadarTrack.PositionHistory  the history trail (vatSys keeps the last ~10 points)
//     RadarTrack.CoupledFDR       the flight plan, for the callsign
//     RadarTrack.ActualAircraft   the network pilot, for the callsign and the transponder code
//
// vatSys calls IPlugin.OnRadarTrackUpdate for every track update, which can be on a background
// thread, so the store is locked and hands out immutable snapshots to the painting code.
//
// The prediction line is vatSys' own velocity vector: the ASD draws min(MMI.VelocityVectors, 5)
// one-minute segments of GroundSpeed/60 NM along RadarTrack.Heading (see ASDControlDX.PaintASDTrack).
// The default here is the single one-minute segment that was asked for.

using System;
using System.Collections.Generic;
using vatsys;

namespace Asr
{
    /// <summary>One point of the history trail.</summary>
    internal sealed class TrackPoint
    {
        public Coordinate Position;
        public DateTime TimestampUtc;
        public double HeadingDeg;
        public double GroundSpeedKt;
    }

    /// <summary>An immutable snapshot of one aircraft.</summary>
    internal sealed class TrafficTarget
    {
        public string Key = string.Empty;
        public string Callsign = string.Empty;
        public Coordinate Position;
        public double HeadingDeg;
        public double GroundSpeedKt;
        public double VerticalSpeedFpm;
        public int AltitudeFt;
        public bool OnGround;
        public bool Coasting;

        /// <summary>Per-aircraft unit override: true = feet, false = metres; null = the window setting.</summary>
        public bool? AltitudeFeetOverride;

        /// <summary>Per-aircraft unit override: true = knots, false = km/h; null = the window setting.</summary>
        public bool? SpeedKnotsOverride;

        /// <summary>vatSys-style label position: 16 steps of 22.5 degrees and 0-2 leader steps of 35 px.</summary>
        public int? LabelDirection;
        public int? LabelLeaderLength;

        public DateTime UpdatedUtc;
        public TrackPoint[] History = new TrackPoint[0];

        // The three extra label cells, all from the coupled flight plan.
        public string LandingRunway = string.Empty;

        /// <summary>The runway it is leaving from, for a label on a flight that just departed.</summary>
        public string DepartureRunway = string.Empty;

        /// <summary>The label's operator data ("remark"), as the ASD shows and edits it.</summary>
        public string Remark = string.Empty;

        /// <summary>Another controller is handing this flight to a sector I work: it flashes.</summary>
        public bool HandoffIn;

        /// <summary>
        /// I have handed this flight off and the receiving controller has not accepted it yet:
        /// its beam is marked transnotify, but it does not flash.
        /// </summary>
        public bool HandoffOut;

        /// <summary>
        /// I handed this flight off and the receiving controller has accepted it. It flashes for a
        /// thirteen seconds and stays slightly transparent until the controller acknowledges it.
        /// </summary>
        public bool HandoffAccepted;

        /// <summary>When the acceptance was seen: the flash is timed from here.</summary>
        public DateTime HandoffAcceptedUtc;

        /// <summary>True when the flight's controlling sector is one this controller works.</summary>
        public bool Controlled;

        /// <summary>
        /// True when a controller other than this one currently owns the flight: the REMARK cannot be
        /// edited from the chart (the label is still shown, just not editable).
        /// </summary>
        public bool ControlledByOther;

        // The live vatSys objects, kept so a click on the chart can act on the aircraft: the menu, the
        // selection and the remark editor are all vatSys' own. They are only ever touched on the UI
        // thread, from a mouse click.
        public NetworkPilot Pilot;
        public RDP.RadarTrack Radar;
        public FDP2.FDR Fdr;
        public string AircraftType = string.Empty;
        public string WakeCategory = string.Empty;

        /// <summary>Where this flight departed from, so the chart can tell "ours" from the rest.</summary>
        public string DepartureAirport = string.Empty;

        /// <summary>Where it is going: a flight that lands back where it started is drawn in green.</summary>
        public string ArrivalAirport = string.Empty;

        /// <summary>
        /// False when there is no flight plan coupled to the track, which the chart shows in orange.
        /// </summary>
        public bool HasFlightPlan;

        /// <summary>What to print next to the symbol: the callsign, or the transponder code.</summary>
        public string Label
        {
            get { return string.IsNullOrEmpty(Callsign) ? Key : Callsign; }
        }

        public string LevelText
        {
            get { return TrafficStore.LevelText(AltitudeFt, OnGround); }
        }

        public string SpeedText
        {
            get { return SpeedTextFor(false); }
        }

        /// <summary>Ground speed in the label's compact form: tens of knots (2 digits) or tens of km/h (3).</summary>
        public string SpeedTextFor(bool metric)
        {
            // vatSys can hand over a non-finite GroundSpeed: its CalculateGroundSpeed divides by the
            // time since the last history point, which is zero when two points share a timestamp.
            // Casting NaN/Infinity to int gives Int32.MinValue ("-2147483648"), so show vatSys' own
            // overflow marker instead and never let a bad double reach the formatter.
            double knots = GroundSpeedKt;
            if (double.IsNaN(knots) || double.IsInfinity(knots) || knots < 0.0) return "++";

            double value = metric ? knots * 1.852 : knots;
            double rounded = Math.Round(value / 10.0, MidpointRounding.AwayFromZero);
            if (rounded > (metric ? 999.0 : 99.0)) return "++";

            int tens = (int)rounded;
            return metric ? tens.ToString("000") : tens.ToString("00");
        }

        /// <summary>Distance flown in <paramref name="minutes"/> at the current ground speed.</summary>
        public double PredictionNm(double minutes)
        {
            return TrafficStore.PredictionNm(GroundSpeedKt, minutes);
        }

        public override string ToString()
        {
            return Label + " " + LevelText + " " + Math.Round(GroundSpeedKt) + "kt";
        }
    }

    internal static class TrafficStore
    {
        /// <summary>A track that has not been updated for this long is gone (coasted away or dropped).</summary>
        internal const int TimeoutSeconds = 30;

        /// <summary>Never keep more history than this, whatever vatSys hands over.</summary>
        internal const int MaxHistoryPoints = 20;

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, TrafficTarget> Targets =
            new Dictionary<string, TrafficTarget>(StringComparer.OrdinalIgnoreCase);

        internal static int Count
        {
            get
            {
                lock (Gate)
                {
                    return Targets.Count;
                }
            }
        }

        /// <summary>Maps one of vatSys' radar tracks and publishes it.</summary>
        internal static void Update(RDP.RadarTrack track)
        {
            if (track == null) return;

            try
            {
                var target = new TrafficTarget();

                target.Position = track.LatLong;
                if (target.Position == null) return;

                target.HeadingDeg = track.Heading;
                target.GroundSpeedKt = track.GroundSpeed;
                target.VerticalSpeedFpm = track.VerticalSpeed;
                target.AltitudeFt = track.CorrectedAltitude;
                target.OnGround = track.OnGround;
            target.Coasting = track.Coasting;
                target.UpdatedUtc = DateTime.UtcNow;

                string callsign = null;

                if (track.CoupledFDR != null) callsign = track.CoupledFDR.Callsign;
                if (string.IsNullOrEmpty(callsign) && track.ActualAircraft != null) callsign = track.ActualAircraft.Callsign;

                // The plan is looked up by callsign rather than taken from the track: a track is not
                // always coupled to its plan, and the chart has to know whether one exists at all.
                FlightPlanInfo plan = FlightPlanStore.Find(callsign);

                if (plan != null)
                {
                    target.HasFlightPlan = true;
                    target.Remark = plan.Remark;
                    if (target.Fdr == null) target.Fdr = plan.Fdr;
                    target.LandingRunway = plan.LandingRunway.Length > 0 ? plan.LandingRunway : plan.Runway;
                    target.DepartureRunway = plan.DepartureRunway;
                    target.AircraftType = plan.AircraftType;
                    target.WakeCategory = plan.WakeCategory;
                    target.DepartureAirport = plan.DepartureAirport;
                    target.ArrivalAirport = plan.ArrivalAirport;
                }

                // A coupled plan is the same one, but it may know more than the list did.
                if (track.CoupledFDR != null)
                {
                    target.HasFlightPlan = true;
                    target.LandingRunway = LandingRunwayOf(track.CoupledFDR);
                    target.DepartureRunway = DepartureRunwayOf(track.CoupledFDR);
                    target.AircraftType = track.CoupledFDR.AircraftType ?? target.AircraftType;
                    target.WakeCategory = track.CoupledFDR.AircraftWake ?? target.WakeCategory;
                    target.DepartureAirport = track.CoupledFDR.DepAirport ?? target.DepartureAirport;
                    target.ArrivalAirport = track.CoupledFDR.DesAirport ?? target.ArrivalAirport;
                    target.Remark = track.CoupledFDR.LabelOpData ?? target.Remark;
                    target.Fdr = track.CoupledFDR;
                }

                target.Pilot = track.ActualAircraft;
                target.Radar = track;

                target.Callsign = callsign ?? string.Empty;
                target.Key = Identify(track, callsign);

                ReadHandoff(target, target.Fdr);

                target.History = ReadHistory(track);

                Publish(target.Key, target);
            }
            catch (Exception ex)
            {
            }
        }

        /// <summary>
        /// The runway this flight is using: the landing runway when the flight plan has one (which is
        /// what an inbound aircraft shows), otherwise the departure runway so an outbound label is not
        /// blank. vatSys' own FDR.RunwayString picks between the two by ATD; this prefers the arrival
        /// runway outright, because that is the cell the label is specified with.
        /// </summary>
        internal static string RunwayOf(FDP2.FDR fdr)
        {
            string landing = LandingRunwayOf(fdr);
            return landing.Length > 0 ? landing : DepartureRunwayOf(fdr);
        }

        /// <summary>The runway the flight lands on, falling back to the one it leaves from.</summary>
        internal static string LandingRunwayOf(FDP2.FDR fdr)
        {
            return RunwayName(fdr, true);
        }

        /// <summary>The runway the flight leaves from, falling back to the one it lands on.</summary>
        internal static string DepartureRunwayOf(FDP2.FDR fdr)
        {
            return RunwayName(fdr, false);
        }

        private static string RunwayName(FDP2.FDR fdr, bool arrivalFirst)
        {
            if (fdr == null) return string.Empty;

            try
            {
                string arrival = fdr.ArrivalRunway == null ? string.Empty : fdr.ArrivalRunway.Name;
                string departure = fdr.DepartureRunway == null ? string.Empty : fdr.DepartureRunway.Name;

                if (arrivalFirst) return arrival.Length > 0 ? arrival : departure;
                return departure.Length > 0 ? departure : arrival;
            }
            catch
            {
            }

            return string.Empty;
        }

        /// <summary>The callsign, or the transponder code when the track has no flight plan.</summary>
        internal static string Identify(RDP.RadarTrack track, string callsign)
        {
            if (!string.IsNullOrEmpty(callsign)) return callsign.Trim();

            try
            {
                if (track.ActualAircraft != null && track.ActualAircraft.TransponderCode > 0)
                    return track.ActualAircraft.TransponderCode.ToString("0000");
            }
            catch
            {
            }

            return "????";
        }

        /// <summary>A copy of the track's history, oldest first.</summary>
        internal static TrackPoint[] ReadHistory(RDP.RadarTrack track)
        {
            var points = new List<TrackPoint>();

            try
            {
                foreach (RDP.RadarTrackHistory entry in track.PositionHistory)
                {
                    if (entry == null || entry.LatLong == null) continue;

                    var point = new TrackPoint();
                    point.Position = entry.LatLong;
                    point.TimestampUtc = entry.Timestamp;
                    point.HeadingDeg = entry.Heading;
                    point.GroundSpeedKt = entry.Groundspeed;
                    points.Add(point);
                }
            }
            catch (Exception ex)
            {
            }

            if (points.Count > MaxHistoryPoints) points.RemoveRange(0, points.Count - MaxHistoryPoints);
            return points.ToArray();
        }

        /// <summary>Stores a snapshot. Painting only ever reads what is published here.</summary>
        internal static void Publish(string key, TrafficTarget target)
        {
            if (string.IsNullOrEmpty(key) || target == null) return;

            lock (Gate)
            {
                TrafficTarget previous;
                if (Targets.TryGetValue(key, out previous) && previous != null)
                {
                    target.AltitudeFeetOverride = previous.AltitudeFeetOverride;
                    target.SpeedKnotsOverride = previous.SpeedKnotsOverride;
                    target.LabelDirection = previous.LabelDirection;
                    target.LabelLeaderLength = previous.LabelLeaderLength;
                }

                Targets[key] = target;
            }
        }

        /// <summary>
        /// Commits a vatSys-style label position to the live target. The object the drag started on can
        /// have been replaced by a radar update while the label was moving, so the store's current
        /// target is the one that must change.
        /// </summary>
        internal static void SetLabelPosition(string key, int direction, int length)
        {
            if (string.IsNullOrEmpty(key)) return;

            lock (Gate)
            {
                TrafficTarget target;
                if (!Targets.TryGetValue(key, out target) || target == null) return;

                target.LabelDirection = direction;
                target.LabelLeaderLength = length;
            }
        }

        /// <summary>
        /// Re-reads one flight's handoff state as soon as vatSys reports a plan change. Radar track
        /// updates are comparatively slow and a handoff can start and be accepted between two of them;
        /// the plan update is what lets the chart react at once. True when what the chart draws changed.
        /// </summary>
        internal static bool RefreshHandoff(FDP2.FDR fdr)
        {
            if (fdr == null) return false;

            string callsign = fdr.Callsign;
            if (string.IsNullOrEmpty(callsign)) return false;

            lock (Gate)
            {
                TrafficTarget target;
                if (!Targets.TryGetValue(callsign.Trim(), out target) || target == null)
                {
                    // The track may have been keyed by the transponder code before the plan was known.
                    foreach (KeyValuePair<string, TrafficTarget> entry in Targets)
                    {
                        TrafficTarget candidate = entry.Value;
                        if (candidate == null) continue;
                        if (!string.Equals(candidate.Callsign, callsign, StringComparison.OrdinalIgnoreCase)) continue;

                        target = candidate;
                        break;
                    }
                }

                if (target == null) return false;

                bool inBefore = target.HandoffIn;
                bool outBefore = target.HandoffOut;
                bool acceptedBefore = target.HandoffAccepted;
                bool controlledBefore = target.Controlled;

                target.Fdr = fdr;
                ReadHandoff(target, fdr);

                return inBefore != target.HandoffIn
                    || outBefore != target.HandoffOut
                    || acceptedBefore != target.HandoffAccepted
                    || controlledBefore != target.Controlled;
            }
        }

        /// <summary>
        /// Re-reads every flight's handoff state from the plan it was last seen with. Called by the
        /// window's fast timer as a safety net, so a missed plan callback cannot leave a stale state on
        /// the chart for longer than one tick.
        /// </summary>
        internal static bool RefreshHandoffs()
        {
            bool changed = false;
            IList<SectorsVolumes.Sector> mySectors = MySectors();

            lock (Gate)
            {
                foreach (TrafficTarget target in Targets.Values)
                {
                    if (target == null || target.Fdr == null) continue;

                    bool inBefore = target.HandoffIn;
                    bool outBefore = target.HandoffOut;
                    bool acceptedBefore = target.HandoffAccepted;
                    bool controlledBefore = target.Controlled;

                    ReadHandoff(target, target.Fdr, mySectors);

                    if (inBefore != target.HandoffIn
                        || outBefore != target.HandoffOut
                        || acceptedBefore != target.HandoffAccepted
                        || controlledBefore != target.Controlled)
                    {
                        changed = true;
                    }
                }
            }

            return changed;
        }

        /// <summary>How long a track that was handed off and accepted keeps flashing.</summary>
        internal const double HandoffFlashSeconds = 13.0;

        /// <summary>How long a track that was handed off and accepted stays dimmed before it looks normal again.</summary>
        internal const double HandoffDimSeconds = 60.0;

        /// <summary>The states a flight can be in with regard to this controller's jurisdiction.</summary>
        internal enum HandoffPhase
        {
            /// <summary>Nothing to do with this controller: neither ours nor in a handoff.</summary>
            Other,

            /// <summary>The controlling sector is one this controller works.</summary>
            Owned,

            /// <summary>Another controller is handing it to a sector this controller works.</summary>
            Incoming,

            /// <summary>Handed off by this controller, not accepted yet.</summary>
            Outgoing,

            /// <summary>Handed off by this controller and accepted by the receiving controller.</summary>
            Accepted
        }

        // Handoffs outlive one radar update: the target snapshots are rebuilt every time, so the
        // "was handed off" memory is kept here, keyed by callsign. Acknowledged flights stay in
        // acceptedAt so they are not announced again; they simply stop being drawn as transfers.
        private static readonly HashSet<string> outgoing =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> acceptedAt =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> acknowledged =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Works out what a flight is doing relative to this controller and remembers the transfer
        /// across radar updates. <paramref name="toMe"/> is true when the handoff sector is one this
        /// controller works; <paramref name="mine"/> is true when the controlling sector is.
        ///
        /// The transition that matters is outgoing -> accepted: the acceptance is only visible as the
        /// handoff disappearing while the flight is no longer ours, so it is the previous update that
        /// says a handoff was in progress.
        /// </summary>
        internal static HandoffPhase ObserveHandoff(string key, bool isHandoff, bool toMe, bool mine,
            DateTime nowUtc, out DateTime acceptedUtc)
        {
            acceptedUtc = DateTime.MinValue;
            if (string.IsNullOrEmpty(key)) return mine ? HandoffPhase.Owned : HandoffPhase.Other;

            lock (Gate)
            {
                if (isHandoff && toMe)
                {
                    // Coming to us: any earlier transfer of ours is over.
                    outgoing.Remove(key);
                    acceptedAt.Remove(key);
                    acknowledged.Remove(key);
                    return HandoffPhase.Incoming;
                }

                if (isHandoff && mine)
                {
                    if (outgoing.Add(key))
                    {
                        // A new transfer; a previous acceptance no longer applies.
                        acceptedAt.Remove(key);
                        acknowledged.Remove(key);
                    }

                    return HandoffPhase.Outgoing;
                }

                if (outgoing.Remove(key))
                {
                    if (!isHandoff)
                    {
                        if (!mine)
                        {
                            // The handoff is gone and the flight is no longer ours: it was accepted.
                            acceptedAt[key] = nowUtc;
                            acknowledged.Remove(key);
                            acceptedUtc = nowUtc;
                            return HandoffPhase.Accepted;
                        }

                        // Cancelled (or recalled): it is ours again.
                        return HandoffPhase.Owned;
                    }

                    // The handoff is still in progress, but this update cannot see our sector (a
                    // sector-list change, say). Keep waiting rather than call it accepted.
                    outgoing.Add(key);
                    return HandoffPhase.Outgoing;
                }

                DateTime at;
                if (acceptedAt.TryGetValue(key, out at))
                {
                    if (!mine)
                    {
                        acceptedUtc = at;
                        return acknowledged.Contains(key) ? HandoffPhase.Other : HandoffPhase.Accepted;
                    }

                    // It has become ours again: it is no longer a transfer.
                    acceptedAt.Remove(key);
                    acknowledged.Remove(key);
                    return HandoffPhase.Owned;
                }

                return mine ? HandoffPhase.Owned : HandoffPhase.Other;
            }
        }

        /// <summary>Observes a flight as of now; see <see cref="ObserveHandoff"/>.</summary>
        internal static HandoffPhase ObserveHandoff(string key, bool isHandoff, bool toMe, bool mine)
        {
            DateTime ignored;
            return ObserveHandoff(key, isHandoff, toMe, mine, DateTime.UtcNow, out ignored);
        }

        /// <summary>
        /// The controller has seen the transfer and put the flight back to normal: the flash stops and
        /// the beam and label are drawn at full strength again. Only a flight that was accepted can be
        /// acknowledged, so a middle click on anything else does nothing.
        /// </summary>
        internal static bool Acknowledge(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;

            lock (Gate)
            {
                TrafficTarget target;
                Targets.TryGetValue(key, out target);

                bool known = acceptedAt.ContainsKey(key) || (target != null && target.HandoffAccepted);
                if (!known) return false;

                acknowledged.Add(key);

                if (target != null)
                {
                    target.HandoffAccepted = false;
                    target.HandoffAcceptedUtc = DateTime.MinValue;
                }

                return true;
            }
        }

        /// <summary>Drops everything remembered about a flight that has left the store.</summary>
        private static void Forget(string key)
        {
            outgoing.Remove(key);
            acceptedAt.Remove(key);
            acknowledged.Remove(key);
        }

        /// <summary>
        /// True when another controller is handing this flight to a sector this one works, or when a
        /// flight handed off by this controller has just been accepted. That is when it flashes.
        /// </summary>
        private static void ReadHandoff(TrafficTarget target, FDP2.FDR fdr)
        {
            ReadHandoff(target, fdr, MySectors());
        }

        /// <summary>
        /// As above, with the list of sectors this controller works passed in: a batch refresh reads it
        /// once instead of once per aircraft.
        /// </summary>
        private static void ReadHandoff(TrafficTarget target, FDP2.FDR fdr,
            IList<SectorsVolumes.Sector> mySectors)
        {
            if (target == null) return;

            bool isHandoff = false;
            bool toMe = false;
            bool mine = false;
            bool controlledByOther = false;
            FDP2.FDR.FDRStates state = FDP2.FDR.FDRStates.STATE_NULL;

            try
            {
                if (fdr != null)
                {
                    state = fdr.State;
                    isHandoff = fdr.IsHandoff;
                    mine = IsMine(fdr.ControllingSector, mySectors);
                    controlledByOther = fdr.ControllingSector != null && !mine;
                    toMe = isHandoff && IsMine(fdr.HandoffSector, mySectors);
                }
            }
            catch
            {
            }

            DateTime accepted;
            HandoffPhase phase = ObserveHandoff(target.Key, isHandoff, toMe, mine, DateTime.UtcNow, out accepted);

            target.ControlledByOther = controlledByOther;
            target.Controlled = ActuallyControlled(mine, isHandoff, state);
            target.HandoffIn = phase == HandoffPhase.Incoming;
            target.HandoffOut = phase == HandoffPhase.Outgoing;
            target.HandoffAccepted = phase == HandoffPhase.Accepted;
            target.HandoffAcceptedUtc = accepted;
        }

        /// <summary>
        /// "Actually controlled by this seat": the sector is ours, no handoff is in progress, and vatSys
        /// says the flight is in the CONT state. A preactive/announced flight, or one being handed over,
        /// does not qualify even when the controlling sector still reads as ours.
        /// </summary>
        internal static bool ActuallyControlled(bool mine, bool isHandoff, FDP2.FDR.FDRStates state)
        {
            return mine && !isHandoff && state == FDP2.FDR.FDRStates.STATE_CONTROLLED;
        }

        /// <summary>The sectors this controller works, or null when vatSys cannot say.</summary>
        private static IList<SectorsVolumes.Sector> MySectors()
        {
            try
            {
                return MMI.SectorsControlled;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>True when the sector is one this controller works (vatSys compares callsigns too).</summary>
        private static bool IsMine(SectorsVolumes.Sector sector, IList<SectorsVolumes.Sector> mySectors)
        {
            if (sector == null || mySectors == null) return false;

            foreach (SectorsVolumes.Sector candidate in mySectors)
            {
                if (candidate == null || candidate.Callsign == null) continue;
                if (string.Equals(candidate.Callsign, sector.Callsign, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>True when at least one target is flashing, so the chart only repaints when it matters.</summary>
        internal static bool AnyHandoffFlashing()
        {
            DateTime now = DateTime.UtcNow;

            lock (Gate)
            {
                foreach (KeyValuePair<string, TrafficTarget> entry in Targets)
                {
                    TrafficTarget target = entry.Value;
                    if (target == null) continue;

                    if (target.HandoffIn) return true;

                    if (target.HandoffAccepted
                        && (now - target.HandoffAcceptedUtc).TotalSeconds < HandoffFlashSeconds)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Changes one target's remark, right after the user edited it.</summary>
        internal static void SetRemark(string key, string text)
        {
            if (string.IsNullOrEmpty(key)) return;

            lock (Gate)
            {
                TrafficTarget target;
                if (Targets.TryGetValue(key, out target) && target != null)
                {
                    target.Remark = text ?? string.Empty;
                    return;
                }

                // A label is keyed by the target itself, which normally is the store's key too; match
                // that as well, so a remark always lands on the aircraft it was typed for.
                foreach (KeyValuePair<string, TrafficTarget> entry in Targets)
                {
                    TrafficTarget value = entry.Value;
                    if (value == null) continue;
                    if (!string.Equals(value.Key, key, StringComparison.OrdinalIgnoreCase)) continue;

                    value.Remark = text ?? string.Empty;
                    return;
                }
            }
        }

        /// <summary>Every live target, oldest data pruned. Safe to call from the UI thread.</summary>
        internal static List<TrafficTarget> Snapshot()
        {
            var copy = new List<TrafficTarget>();
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-TimeoutSeconds);

            lock (Gate)
            {
                var dead = new List<string>();

                foreach (KeyValuePair<string, TrafficTarget> entry in Targets)
                {
                    if (entry.Value == null || entry.Value.UpdatedUtc < cutoff)
                    {
                        dead.Add(entry.Key);
                        continue;
                    }

                    copy.Add(entry.Value);
                }

                foreach (string key in dead)
                {
                    Targets.Remove(key);
                    Forget(key);
                }
            }

            return copy;
        }

        internal static void Clear()
        {
            lock (Gate)
            {
                Targets.Clear();
                outgoing.Clear();
                acceptedAt.Clear();
                acknowledged.Clear();
            }
        }

        /// <summary>Distance covered in <paramref name="minutes"/>: vatSys' velocity vector maths.</summary>
        internal static double PredictionNm(double groundSpeedKt, double minutes)
        {
            if (double.IsNaN(groundSpeedKt) || double.IsInfinity(groundSpeedKt)
                || groundSpeedKt <= 0 || minutes <= 0) return 0;
            return groundSpeedKt / 60.0 * minutes;
        }

        /// <summary>
        /// "GND", "FL350" or "5000" — the feet symbol is left off; the column is understood.
        ///
        /// Feet are read to the nearest ten (the ones digit carries into the tens); a flight level is
        /// already counted in hundreds, so it is written as it comes. In metric mode every altitude is
        /// metres, rounded to ten — including above 10 000 ft, where imperial mode uses a flight level.
        /// </summary>
        internal static string LevelText(int altitudeFt, bool onGround)
        {
            return LevelText(altitudeFt, onGround, false);
        }

        internal static string LevelText(int altitudeFt, bool onGround, bool metric)
        {
            if (onGround) return "GND";

            if (metric)
            {
                // Four digits: ten-thousands, thousands, hundreds, tens of metres (0642 = 6420 m).
                int tens = (int)Math.Round(altitudeFt * 0.3048 / 10.0, MidpointRounding.AwayFromZero);
                return tens.ToString("0000");
            }

            // Three digits: ten-thousands, thousands, hundreds of feet (353 = 35 300 ft).
            int hundreds = (int)Math.Round(altitudeFt / 100.0, MidpointRounding.AwayFromZero);
            return hundreds.ToString("000");
        }

        /// <summary>Feet rounded to the nearest ten: 5004 -> 5000, 5005 -> 5010.</summary>
        internal static int RoundToTen(double feet)
        {
            return (int)(Math.Round(feet / 10.0, MidpointRounding.AwayFromZero) * 10.0);
        }
    }
}

