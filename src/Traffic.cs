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
        public DateTime UpdatedUtc;
        public TrackPoint[] History = new TrackPoint[0];

        // The three extra label cells, all from the coupled flight plan.
        public string LandingRunway = string.Empty;

        /// <summary>The runway it is leaving from, for a label on a flight that just departed.</summary>
        public string DepartureRunway = string.Empty;

        /// <summary>The label's operator data ("remark"), as the ASD shows and edits it.</summary>
        public string Remark = string.Empty;

        /// <summary>Another controller is handing this flight to a sector I work: flash it.</summary>
        public bool HandoffIn;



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
            get { return Math.Round(GroundSpeedKt).ToString("0"); }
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

                ReadHandoff(target, target.Fdr);

                target.Callsign = callsign ?? string.Empty;
                target.Key = Identify(track, callsign);
                target.History = ReadHistory(track);

                Publish(target.Key, target);
            }
            catch (Exception ex)
            {
                AsrPlugin.Log("could not read a radar track: " + AsrPlugin.Describe(ex));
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
                AsrPlugin.Log("could not read the track history: " + AsrPlugin.Describe(ex));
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
                ReadHandoff(target, target.Fdr);
                Targets[key] = target;
            }
        }

        /// <summary>
        /// True while another controller is handing this flight to a sector this one works. That is the one
        /// handoff state the chart flashes for.
        /// </summary>
        private static void ReadHandoff(TrafficTarget target, FDP2.FDR fdr)
        {
            if (target == null) return;

            target.HandoffIn = false;
            if (fdr == null) return;

            try
            {
                if (fdr.IsHandoff && HandedToMe(fdr)) target.HandoffIn = true;
            }
            catch
            {
            }
        }

        /// <summary>True when the flight is being handed to one of the sectors this controller works.</summary>
        private static bool HandedToMe(FDP2.FDR fdr)
        {
            object handoffSector = fdr.HandoffSector;
            if (handoffSector == null) return false;

            var mine = MMI.SectorsControlled as System.Collections.IList;
            if (mine == null) return false;

            foreach (object sector in mine)
            {
                if (ReferenceEquals(sector, handoffSector)) return true;
            }

            return false;
        }

        /// <summary>True when at least one target is flashing, so the chart only repaints when it matters.</summary>
        internal static bool AnyHandoffFlashing()
        {
            lock (Gate)
            {
                foreach (KeyValuePair<string, TrafficTarget> entry in Targets)
                {
                    TrafficTarget target = entry.Value;
                    if (target == null) continue;
                    if (target.HandoffIn) return true;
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

                foreach (string key in dead) Targets.Remove(key);
            }

            return copy;
        }

        internal static void Clear()
        {
            lock (Gate)
            {
                Targets.Clear();
            }
        }

        /// <summary>Distance covered in <paramref name="minutes"/>: vatSys' velocity vector maths.</summary>
        internal static double PredictionNm(double groundSpeedKt, double minutes)
        {
            if (groundSpeedKt <= 0 || minutes <= 0) return 0;
            return groundSpeedKt / 60.0 * minutes;
        }

        /// <summary>
        /// "GND", "FL350" or "5000" — the feet symbol is left off; the column is understood.
        ///
        /// Feet are read to the nearest ten (the ones digit carries into the tens); a flight level is
        /// already counted in hundreds, so it is written as it comes.
        /// </summary>
        internal static string LevelText(int altitudeFt, bool onGround)
        {
            if (onGround) return "GND";
            if (altitudeFt >= 10000) return "FL" + Math.Round(altitudeFt / 100.0).ToString("000");

            return RoundToTen(altitudeFt).ToString("0");
        }

        /// <summary>Feet rounded to the nearest ten: 5004 -> 5000, 5005 -> 5010.</summary>
        internal static int RoundToTen(double feet)
        {
            return (int)(Math.Round(feet / 10.0, MidpointRounding.AwayFromZero) * 10.0);
        }
    }
}
