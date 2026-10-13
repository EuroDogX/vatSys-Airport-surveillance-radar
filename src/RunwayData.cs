// RunwayData.cs — reads the profile's Airspace.xml and turns it into physical runways.
//
// WHY THE HEADING IS MEASURED AND NOT READ FROM THE NAME
// -----------------------------------------------------
// A runway designator is the *magnetic* heading rounded to the nearest ten degrees ("01" = 010
// magnetic), and in some datasets it is simply wrong or stale. The true direction of the strip is in
// the data: Airspace.xml lists every runway end with its threshold coordinate, e.g.
//
//     <Airport ICAO="ZSJN" FullName="YAOQIANG" Position="+365125.999+1171258.000" Elevation="75">
//       <Runway Name="01" Position="+365027.892+1171257.560" />
//       <Runway Name="19" Position="+365224.679+1171257.560" />
//     </Airport>
//
// so a physical runway is the pair of ends, and its heading is the true track from one threshold to
// the other — vatsys.Conversions.CalculateTrack(first, second) — never the number in the name. The
// designator is still used for two things it is good for: pairing the two ends of one strip (the
// reciprocal designator, "16L" pairs with "34R") and labelling the threshold.
//
// vatsys.Coordinate parses the "+DDMMSS.sss+DDDMMSS.sss" form itself (Coordinate.ParseIsoString is
// what its XmlSerializer uses), so the positions are read with vatSys' own code.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using vatsys;

namespace AerodromeRadarPlugin
{
    /// <summary>One runway end (a threshold) as listed in Airspace.xml.</summary>
    internal sealed class RunwayEnd
    {
        public string Name;             // "01", "16L", ...
        public Coordinate Position;     // the threshold
        public AirportInfo Airport;

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>
    /// One physical runway: the two thresholds that belong to the same strip. The heading is measured
    /// from the coordinates; <see cref="DesignatorDegrees"/> is kept only so the log and the self test
    /// can show how far the painted number is from the real direction.
    /// </summary>
    internal sealed class PhysicalRunway
    {
        public RunwayEnd First;         // the end with the lower designator, e.g. 01 or 16L
        public RunwayEnd Second;

        public double TrueHeadingDeg;   // measured: track from First to Second
        public double LengthNm;

        /// <summary>Heading of the reciprocal end.</summary>
        public double ReciprocalHeadingDeg
        {
            get { return Normalise(TrueHeadingDeg + 180.0); }
        }

        /// <summary>What the painted number suggests (diagnostics only — never used for drawing).</summary>
        public double DesignatorDegrees
        {
            get { return AirspaceReader.DesignatorDegrees(First.Name); }
        }

        public string Label
        {
            get { return First.Name + "/" + Second.Name; }
        }

        public Coordinate Midpoint()
        {
            double track = Conversions.DegreesToRadians(TrueHeadingDeg);
            double half = LengthNm / 2.0;
            return MidpointOf(First.Position, Second.Position);
        }

        internal static Coordinate MidpointOf(Coordinate a, Coordinate b)
        {
            // Good enough at runway scale: average the radians (the two ends are < 5 km apart).
            double latRads = (a.LatitudeRads + b.LatitudeRads) / 2.0;
            double lonRads = (a.LongitudeRads + b.LongitudeRads) / 2.0;
            return new Coordinate(Conversions.RadiansToDegrees(latRads), Conversions.RadiansToDegrees(lonRads));
        }

        private static double Normalise(double degrees)
        {
            double value = degrees % 360.0;
            if (value < 0) value += 360.0;
            return value;
        }
    }

    /// <summary>An airport with its runway ends and the physical runways they form.</summary>
    internal sealed class AirportInfo
    {
        public string Icao = string.Empty;
        public string Name = string.Empty;
        public int Elevation;
        public Coordinate ReferencePoint;

        public readonly List<RunwayEnd> Ends = new List<RunwayEnd>();
        public readonly List<PhysicalRunway> Runways = new List<PhysicalRunway>();
        public readonly List<RunwayEnd> UnpairedEnds = new List<RunwayEnd>();

        /// <summary>
        /// The point the chart is centred on: the middle of the runway system, worked out as the length
        /// weighted average of the physical runways' midpoints.
        ///
        /// The airport's own Position from Airspace.xml is deliberately *not* used while there are
        /// runways to average: in this dataset that point is the reference point of the primary runway,
        /// i.e. it sits in the middle of one strip — 0.65 to 0.97 NM from the nearest threshold at every
        /// multi-runway airport here — so a four-runway airport would be centred on one of its four
        /// runways instead of between them. Position is only the fallback for an airport whose runway
        /// ends do not pair up into a single strip.
        /// </summary>
        public Coordinate RunwayCentre()
        {
            if (Runways.Count == 0) return ReferencePoint;

            double latRads = 0;
            double lonRads = 0;
            int count = 0;
            long totalWeight = 0;

            // Weight by length so a short crosswind runway does not drag the centre off the main strip.
            foreach (PhysicalRunway runway in Runways) totalWeight += Math.Max(1, (long)Math.Round(runway.LengthNm * 1000.0));

            foreach (PhysicalRunway runway in Runways)
            {
                Coordinate midpoint = runway.Midpoint();
                if (midpoint == null) continue;

                long weight = Math.Max(1, (long)Math.Round(runway.LengthNm * 1000.0));
                latRads += midpoint.LatitudeRads * weight;
                lonRads += midpoint.LongitudeRads * weight;
                count += (int)weight;
            }

            if (count == 0 || totalWeight == 0) return ReferencePoint;

            return new Coordinate(Conversions.RadiansToDegrees(latRads / count),
                Conversions.RadiansToDegrees(lonRads / count));
        }

        public double LongestRunwayNm()
        {
            double longest = 0;
            foreach (PhysicalRunway runway in Runways) longest = Math.Max(longest, runway.LengthNm);
            return longest;
        }

        /// <summary>Distance from the runway centre to the furthest threshold (the fit radius).</summary>
        public double RadiusToFurthestThresholdNm()
        {
            Coordinate centre = RunwayCentre();
            if (centre == null) return 1.0;

            double furthest = 0;
            foreach (RunwayEnd end in Ends)
            {
                if (end.Position == null) continue;
                furthest = Math.Max(furthest, Conversions.CalculateDistance(centre, end.Position));
            }

            return furthest;
        }

        public override string ToString()
        {
            string runways = Runways.Count == 1 ? "1 runway" : Runways.Count + " runways";
            return Icao + "   " + Name + "  (" + runways + ")";
        }
    }

    internal static class AirspaceReader
    {
        internal const string FileName = "Airspace.xml";

        /// <summary>
        /// The profile's Airspace.xml. The plug-in is deployed as
        /// &lt;profile&gt;\Plugins\AerodromeRadar\, so the profile folder is two levels up; the active
        /// dataset path from vatSys' settings is the fallback.
        /// </summary>
        internal static string FindAirspaceFile(string pluginDirectory, out string note)
        {
            note = null;

            try
            {
                if (!string.IsNullOrEmpty(pluginDirectory))
                {
                    DirectoryInfo plugins = Directory.GetParent(pluginDirectory);
                    DirectoryInfo profile = plugins == null ? null : plugins.Parent;

                    if (profile != null)
                    {
                        string candidate = Path.Combine(profile.FullName, FileName);
                        if (File.Exists(candidate))
                        {
                            note = "profile folder " + profile.FullName;
                            return candidate;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                note = "could not look next to the plug-in (" + ex.GetType().Name + ")";
            }

            string dataset = DatasetPath();
            if (!string.IsNullOrEmpty(dataset))
            {
                string candidate = Path.Combine(dataset, FileName);
                if (File.Exists(candidate))
                {
                    note = "vatSys dataset path " + dataset;
                    return candidate;
                }
            }

            note = "no " + FileName + " found next to the plug-in, nor in vatSys' dataset path";
            return null;
        }

        /// <summary>vatSys' active profile folder (vatsys.Properties.Settings is internal, hence reflection).</summary>
        internal static string DatasetPath()
        {
            try
            {
                Type settings = typeof(MMI).Assembly.GetType("vatsys.Properties.Settings", false);
                if (settings == null) return null;

                object current = settings.GetProperty("Default",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) == null
                    ? null
                    : settings.GetProperty("Default",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).GetValue(null, null);

                if (current == null) return null;

                var path = current.GetType().GetProperty("DatasetPath");
                if (path == null) return null;

                return path.GetValue(current, null) as string;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Reads every airport in the &lt;Airports&gt; section and pairs its runway ends.</summary>
        internal static List<AirportInfo> Load(string path)
        {
            var airports = new List<AirportInfo>();

            var document = new XmlDocument();
            document.Load(path);

            XmlNodeList nodes = document.SelectNodes("/Airspace/Airports/Airport");
            if (nodes == null) return airports;

            foreach (XmlNode node in nodes)
            {
                var airport = new AirportInfo();
                airport.Icao = Attribute(node, "ICAO");
                airport.Name = Attribute(node, "FullName");
                airport.ReferencePoint = ParseCoordinate(Attribute(node, "Position"));

                int elevation;
                if (int.TryParse(Attribute(node, "Elevation"), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out elevation))
                {
                    airport.Elevation = elevation;
                }

                foreach (XmlNode runwayNode in node.SelectNodes("Runway"))
                {
                    var end = new RunwayEnd();
                    end.Name = Attribute(runwayNode, "Name");
                    end.Position = ParseCoordinate(Attribute(runwayNode, "Position"));
                    end.Airport = airport;

                    // An end without a usable threshold would silently draw at (0,0), so it is dropped.
                    if (string.IsNullOrEmpty(end.Name) || end.Position == null) continue;
                    airport.Ends.Add(end);
                }

                PairRunways(airport);

                if (airport.Ends.Count > 0) airports.Add(airport);
            }

            airports.Sort(delegate(AirportInfo a, AirportInfo b)
            {
                return string.CompareOrdinal(a.Icao, b.Icao);
            });

            return airports;
        }

        /// <summary>vatSys' own parser for "+DDMMSS.sss+DDDMMSS.sss" (it never throws).</summary>
        internal static Coordinate ParseCoordinate(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            try
            {
                return new Coordinate(text.Trim());
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Pairs each runway end with its reciprocal ("01" with "19", "16L" with "34R"). The pairing
        /// is the only thing the designator is trusted for; the resulting heading is measured.
        /// </summary>
        internal static void PairRunways(AirportInfo airport)
        {
            var used = new bool[airport.Ends.Count];

            for (int i = 0; i < airport.Ends.Count; i++)
            {
                if (used[i]) continue;

                RunwayEnd end = airport.Ends[i];
                int partner = FindPartner(airport.Ends, used, ReciprocalDesignator(end.Name), i);

                if (partner < 0)
                {
                    // No reciprocal end: keep it as a single-ended strip rather than inventing one.
                    used[i] = true;
                    airport.UnpairedEnds.Add(end);
                    continue;
                }

                used[i] = true;
                used[partner] = true;

                RunwayEnd other = airport.Ends[partner];
                var runway = new PhysicalRunway();

                // The lower designator is "the" runway (01/19 -> 01), so the heading is the one a
                // pilot would use for the primary direction.
                if (DesignatorNumber(other.Name) < DesignatorNumber(end.Name))
                {
                    runway.First = other;
                    runway.Second = end;
                }
                else
                {
                    runway.First = end;
                    runway.Second = other;
                }

                runway.TrueHeadingDeg = Conversions.CalculateTrack(runway.First.Position, runway.Second.Position);
                runway.LengthNm = Conversions.CalculateDistance(runway.First.Position, runway.Second.Position);
                airport.Runways.Add(runway);
            }
        }

        private static int FindPartner(List<RunwayEnd> ends, bool[] used, string wanted, int skip)
        {
            if (string.IsNullOrEmpty(wanted)) return -1;

            // Exact name first (handles the L/R swap), then the same number with any suffix.
            for (int i = 0; i < ends.Count; i++)
            {
                if (used[i] || i == skip) continue;
                if (string.Equals(ends[i].Name, wanted, StringComparison.OrdinalIgnoreCase)) return i;
            }

            int wantedNumber = DesignatorNumber(wanted);
            for (int i = 0; i < ends.Count; i++)
            {
                if (used[i] || i == skip) continue;
                if (DesignatorNumber(ends[i].Name) == wantedNumber) return i;
            }

            return -1;
        }

        /// <summary>"01" -> "19", "16L" -> "34R", "36" -> "18", "07" -> "25".</summary>
        internal static string ReciprocalDesignator(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            int number;
            string suffix;
            SplitDesignator(name, out number, out suffix);
            if (number <= 0) return null;

            int reciprocal = ((number - 1 + 18) % 36) + 1;
            return reciprocal.ToString("00", CultureInfo.InvariantCulture) + SwapSide(suffix);
        }

        private static string SwapSide(string suffix)
        {
            if (string.IsNullOrEmpty(suffix)) return string.Empty;

            string upper = suffix.ToUpperInvariant();
            if (upper == "L") return "R";
            if (upper == "R") return "L";
            return suffix;
        }

        /// <summary>The number in a designator: "16L" -> 16, "01" -> 1, "36" -> 36.</summary>
        internal static int DesignatorNumber(string name)
        {
            int number;
            string suffix;
            SplitDesignator(name, out number, out suffix);
            return number;
        }

        /// <summary>
        /// What the painted number implies in degrees ("01" -> 10, "16L" -> 160). Diagnostics only:
        /// the designator is magnetic and rounded, so it is expected to differ from the true heading.
        /// </summary>
        internal static double DesignatorDegrees(string name)
        {
            int number = DesignatorNumber(name);
            if (number <= 0) return 0;

            double degrees = number == 36 ? 360.0 : number * 10.0;
            return degrees >= 360.0 ? 0.0 : degrees;
        }

        private static void SplitDesignator(string name, out int number, out string suffix)
        {
            number = 0;
            suffix = string.Empty;
            if (string.IsNullOrEmpty(name)) return;

            string trimmed = name.Trim();
            int digits = 0;
            while (digits < trimmed.Length && char.IsDigit(trimmed[digits])) digits++;

            if (digits == 0) return;

            int parsed;
            if (!int.TryParse(trimmed.Substring(0, digits), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out parsed))
            {
                number = 0;
                return;
            }

            number = parsed;
            if (digits < trimmed.Length) suffix = trimmed.Substring(digits);
        }

        private static string Attribute(XmlNode node, string name)
        {
            if (node == null || node.Attributes == null) return string.Empty;

            XmlAttribute attribute = node.Attributes[name];
            return attribute == null ? string.Empty : attribute.Value;
        }
    }
}
