// FlightPlans.cs — the flight plans vatSys holds, looked up by callsign.
//
// A radar track is not always coupled to its plan, so "does this aircraft have a flight plan?" cannot be
// answered from RadarTrack.CoupledFDR alone. vatSys hands a plug-in every plan through OnFDRUpdate, and
// FDP2.FDRs holds the whole list, so this keeps a small thread-safe copy of what the chart needs and
// answers lookups by callsign.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using vatsys;

namespace Asr
{
    /// <summary>What the chart needs to know about one flight plan.</summary>
    internal sealed class FlightPlanInfo
    {
        internal string Callsign = string.Empty;
        internal string DepartureAirport = string.Empty;
        internal string ArrivalAirport = string.Empty;
        internal string AircraftType = string.Empty;
        internal string WakeCategory = string.Empty;
        internal string Runway = string.Empty;

        /// <summary>The runway the flight is leaving from, when the plan names one.</summary>
        internal string DepartureRunway = string.Empty;

        /// <summary>The runway the flight is landing on, when the plan names one.</summary>
        internal string LandingRunway = string.Empty;

        /// <summary>The label operator data, i.e. the "remark" the ASD shows at the foot of the label.</summary>
        internal string Remark = string.Empty;

        /// <summary>The plan itself, so a click on the chart can act on it.</summary>
        internal FDP2.FDR Fdr;
    }

    internal static class FlightPlanStore
    {
        private static readonly object Gate = new object();

        private static readonly Dictionary<string, FlightPlanInfo> Plans =
            new Dictionary<string, FlightPlanInfo>(StringComparer.OrdinalIgnoreCase);

        private static DateTime lastSweepUtc = DateTime.MinValue;

        /// <summary>How often a lookup that misses may rebuild the whole list from vatSys.</summary>
        private const double SweepSeconds = 5.0;

        internal static int Count
        {
            get { lock (Gate) return Plans.Count; }
        }

        /// <summary>Records one plan; vatSys calls this from OnFDRUpdate whenever a plan changes.</summary>
        internal static void Update(FDP2.FDR fdr)
        {
            if (fdr == null) return;

            var info = new FlightPlanInfo();
            info.Callsign = fdr.Callsign ?? string.Empty;
            info.DepartureAirport = fdr.DepAirport ?? string.Empty;
            info.ArrivalAirport = fdr.DesAirport ?? string.Empty;
            info.AircraftType = fdr.AircraftType ?? string.Empty;
            info.WakeCategory = fdr.AircraftWake ?? string.Empty;
            info.Runway = TrafficStore.RunwayOf(fdr);
            info.DepartureRunway = TrafficStore.DepartureRunwayOf(fdr);
            info.LandingRunway = TrafficStore.LandingRunwayOf(fdr);
            info.Remark = fdr.LabelOpData ?? string.Empty;
            info.Fdr = fdr;

            Update(info);
        }

        /// <summary>Records one plan record; the self test uses this directly.</summary>
        internal static void Update(FlightPlanInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.Callsign)) return;

            lock (Gate) Plans[info.Callsign] = info;
        }

        /// <summary>The plan for a callsign, or null when vatSys has none.</summary>
        internal static FlightPlanInfo Find(string callsign)
        {
            if (string.IsNullOrEmpty(callsign)) return null;

            lock (Gate)
            {
                FlightPlanInfo found;
                if (Plans.TryGetValue(callsign, out found)) return found;
            }

            // Not seen yet: the plan may have been filed before the plug-in was loaded, so look through
            // vatSys' own list — but not on every single call.
            Sweep(callsign);

            lock (Gate)
            {
                FlightPlanInfo found;
                return Plans.TryGetValue(callsign, out found) ? found : null;
            }
        }

        /// <summary>
        /// vatSys' own list of plans. The property is there but its getter is not public, so it is read
        /// through reflection; outside vatSys it answers null, which the sweep simply treats as "nothing
        /// to add".
        /// </summary>
        private static IEnumerable AllPlans()
        {
            if (!lookedForList)
            {
                lookedForList = true;

                try
                {
                    fdrList = typeof(FDP2).GetProperty("FDRs",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                }
                catch
                {
                    fdrList = null;
                }
            }

            if (fdrList == null) return null;

            try
            {
                return fdrList.GetValue(null, null) as IEnumerable;
            }
            catch
            {
                return null;
            }
        }

        private static PropertyInfo fdrList;
        private static bool lookedForList;

        /// <summary>Rebuilds the whole list from vatSys, at most once every few seconds.</summary>
        internal static void Sweep(string wanted)
        {
            lock (Gate)
            {
                if ((DateTime.UtcNow - lastSweepUtc).TotalSeconds < SweepSeconds) return;
                lastSweepUtc = DateTime.UtcNow;
            }

            try
            {
                IEnumerable plans = AllPlans();
                if (plans == null) return;

                foreach (object entry in plans)
                {
                    var fdr = entry as FDP2.FDR;
                    if (fdr == null) continue;

                    Update(fdr);

                    // Looking for one in particular: stop as soon as it turns up.
                    if (!string.IsNullOrEmpty(wanted)
                        && string.Equals(fdr.Callsign, wanted, StringComparison.OrdinalIgnoreCase)) return;
                }
            }
            catch (Exception ex)
            {
                AsrPlugin.Log("could not read the flight plan list: "
                    + AsrPlugin.Describe(ex));
            }
        }

        internal static void Clear()
        {
            lock (Gate)
            {
                Plans.Clear();
                lastSweepUtc = DateTime.MinValue;
            }
        }
    }
}
