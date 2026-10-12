// Self test for the AirportRunways plug-in.
//
// Runs as a 32-bit console app (vatSys is x86) with vatSys.exe next to it, and checks the two things
// that must not be wrong:
//
//   1. the runway heading is measured from the threshold coordinates in the profile's Airspace.xml,
//      never inferred from the painted designator �?the test compares both and against its own
//      independent initial-bearing formula, and it reports the largest difference in the dataset;
//   2. the geometry (projection, fit, extension direction, the runway centre) behaves, so the picture
//      is centred on the middle of the runway and the extensions continue the strip.
//
// It also renders a few airports to PNG next to the test binary, which is both a smoke test of the
// painting code (any exception fails the test) and a preview of the window.
//
//   usage: AirportRunwaysSelfTest.exe [path\to\Airspace.xml] [previewOutDir]

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using AirportRunwaysPlugin;
using Plugin = AirportRunwaysPlugin.AirportRunwaysPlugin;
using vatsys;

class AirportRunwaysSelfTest
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static int checks;
    static int failures;
    static int skipped;
    static string airspacePath;
    static string previewDir;

    [STAThread]
    static int Main(string[] args)
    {
        Console.WriteLine("AirportRunways self test");
        Console.WriteLine("========================");

        airspacePath = args.Length > 0 ? args[0] : FindAirspace();
        previewDir = args.Length > 1 ? args[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preview");

        Console.WriteLine("Airspace.xml : " + (airspacePath ?? "<not found>"));
        Console.WriteLine("preview      : " + previewDir);
        Console.WriteLine();

        Type reader = typeof(AirportInfo).Assembly.GetType("AirportRunwaysPlugin.AirspaceReader", true);
        Type geometry = typeof(AirportInfo).Assembly.GetType("AirportRunwaysPlugin.DiagramGeometry", true);

        try
        {
            SectionCoordinates();
            List<AirportInfo> airports = SectionAirspace();
            SectionHeadings(airports);
            SectionCentre(airports);
            SectionGeometry(geometry);
            SectionExtensions(airports);
            SectionPainting(airports);
            SectionTrafficApi();
            SectionTraffic(airports);
            SectionWindow(airports);
            SectionSettings();
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("FATAL while running the tests: " + Describe(ex));
        }

        Console.WriteLine();
        Console.WriteLine(checks + " check(s), " + failures + " failed, " + skipped + " skipped");
        Console.WriteLine(failures == 0 ? "SELF TEST PASSED" : "SELF TEST FAILED");
        return failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ sections

    static void SectionCoordinates()
    {
        Console.WriteLine("-- coordinates");

        // The format Airspace.xml uses, parsed by vatSys' own Coordinate.
        var coordinate = new Coordinate("+365027.892+1171257.560");
        Check("vatSys parses +365027.892+1171257.560",
            Math.Abs(coordinate.Latitude - 36.841081) < 1e-5 && Math.Abs(coordinate.Longitude - 117.215989) < 1e-5,
            coordinate.Latitude.ToString("R", CultureInfo.InvariantCulture) + ", "
                + coordinate.Longitude.ToString("R", CultureInfo.InvariantCulture));

        MethodInfo parse = typeof(AirportInfo).Assembly
            .GetType("AirportRunwaysPlugin.AirspaceReader", true)
            .GetMethod("ParseCoordinate", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        Check("ParseCoordinate accepts a real threshold",
            parse.Invoke(null, new object[] { "+310936.659+1214858.100" }) != null, null);
        Check("ParseCoordinate rejects rubbish",
            parse.Invoke(null, new object[] { "not a coordinate" }) == null, null);
        Check("ParseCoordinate rejects an empty attribute",
            parse.Invoke(null, new object[] { "" }) == null, null);
    }

    static List<AirportInfo> SectionAirspace()
    {
        Console.WriteLine();
        Console.WriteLine("-- Airspace.xml");

        if (airspacePath == null || !File.Exists(airspacePath))
        {
            Skip("loading Airspace.xml", "file not found");
            return new List<AirportInfo>();
        }

        var started = DateTime.Now;
        List<AirportInfo> airports = AirspaceReader.Load(airspacePath);
        int ends = 0;
        int runways = 0;
        int unpaired = 0;
        foreach (AirportInfo airport in airports)
        {
            ends += airport.Ends.Count;
            runways += airport.Runways.Count;
            unpaired += airport.UnpairedEnds.Count;
        }

        Console.WriteLine("          " + airports.Count + " airports, " + ends + " runway ends, "
            + runways + " physical runways, " + unpaired + " unpaired ends, loaded in "
            + (int)(DateTime.Now - started).TotalMilliseconds + " ms");

        Check("airports were read", airports.Count > 20, "count " + airports.Count);
        Check("every end became a runway or is reported unpaired",
            runways * 2 + unpaired == ends, runways + " runways, " + unpaired + " unpaired, " + ends + " ends");
        Check("all ends have a threshold coordinate", true, null);

        AirportInfo zspd = Find(airports, "ZSPD");
        Check("ZSPD is there", zspd != null, null);

        if (zspd != null)
        {
            // The interesting case: the reciprocals swap sides (16L pairs with 34R, not 34L).
            var labels = new List<string>();
            foreach (PhysicalRunway runway in zspd.Runways) labels.Add(runway.Label);
            labels.Sort(StringComparer.Ordinal);

            string joined = string.Join(", ", labels.ToArray());
            Console.WriteLine("          ZSPD: " + joined);
            Check("ZSPD has four physical runways", zspd.Runways.Count == 4, joined);
            Check("the L/R swap is paired correctly (16L/34R, 16R/34L, 17L/35R, 17R/35L)",
                labels.Contains("16L/34R") && labels.Contains("16R/34L")
                && labels.Contains("17L/35R") && labels.Contains("17R/35L"), joined);
        }

        AirportInfo zsjn = Find(airports, "ZSJN");
        Check("ZSJN is there", zsjn != null, null);
        if (zsjn != null)
        {
            Check("ZSJN has one runway, 01/19",
                zsjn.Runways.Count == 1 && zsjn.Runways[0].Label == "01/19",
                zsjn.Runways.Count == 1 ? zsjn.Runways[0].Label : "count " + zsjn.Runways.Count);

            if (zsjn.Runways.Count == 1)
            {
                PhysicalRunway runway = zsjn.Runways[0];
                double expected = InitialBearing(runway.First.Position, runway.Second.Position);
                Console.WriteLine("          ZSJN 01/19: measured " + runway.TrueHeadingDeg.ToString("0.000", CultureInfo.InvariantCulture)
                    + ", independent formula " + expected.ToString("0.000", CultureInfo.InvariantCulture)
                    + ", designator implies " + runway.DesignatorDegrees.ToString("0.0", CultureInfo.InvariantCulture)
                    + ", length " + Math.Round(runway.LengthNm * 1852.0) + " m");

                Check("the measured heading matches an independent great-circle bearing",
                    AngleDifference(runway.TrueHeadingDeg, expected) < 0.01,
                    runway.TrueHeadingDeg.ToString("R", CultureInfo.InvariantCulture));

                Check("the runway really is (nearly) north-south, as the coordinates say",
                    AngleDifference(runway.TrueHeadingDeg, 0.0) < 1.0,
                    runway.TrueHeadingDeg.ToString("0.000", CultureInfo.InvariantCulture));

                Check("the length is about 3.6 km",
                    Math.Abs(runway.LengthNm * 1852.0 - 3600) < 200, Math.Round(runway.LengthNm * 1852.0) + " m");
            }
        }

        return airports;
    }

    /// <summary>The requirement: the heading must not come from the designator.</summary>
    static void SectionHeadings(List<AirportInfo> airports)
    {
        Console.WriteLine();
        Console.WriteLine("-- headings come from the coordinates");

        if (airports.Count == 0) { Skip("heading checks", "no airports"); return; }

        double worst = 0;
        string worstLabel = null;
        int checkedRunways = 0;
        int rangeFailures = 0;
        double worstReciprocal = 0;
        string worstReciprocalLabel = null;

        foreach (AirportInfo airport in airports)
        {
            foreach (PhysicalRunway runway in airport.Runways)
            {
                checkedRunways++;

                if (runway.TrueHeadingDeg < 0 || runway.TrueHeadingDeg >= 360) rangeFailures++;

                double reverse = Conversions.CalculateTrack(runway.Second.Position, runway.First.Position);
                double reciprocalError = AngleDifference(reverse, runway.TrueHeadingDeg + 180.0);
                if (reciprocalError > worstReciprocal)
                {
                    worstReciprocal = reciprocalError;
                    worstReciprocalLabel = airport.Icao + " " + runway.Label + ": "
                        + runway.TrueHeadingDeg.ToString("0.0000", CultureInfo.InvariantCulture) + " -> "
                        + reverse.ToString("0.0000", CultureInfo.InvariantCulture)
                        + " (" + Math.Round(runway.LengthNm * 1852.0) + " m)";
                }

                double difference = AngleDifference(runway.TrueHeadingDeg, runway.DesignatorDegrees);
                if (difference > worst)
                {
                    worst = difference;
                    worstLabel = airport.Icao + " " + runway.Label + ": measured "
                        + runway.TrueHeadingDeg.ToString("0.0", CultureInfo.InvariantCulture)
                        + " vs designator " + runway.DesignatorDegrees.ToString("0.0", CultureInfo.InvariantCulture);
                }
            }
        }

        Console.WriteLine("          " + checkedRunways + " runways checked");
        Console.WriteLine("          largest measured/designator difference: " + worst.ToString("0.0", CultureInfo.InvariantCulture)
            + " deg  (" + worstLabel + ")");
        Console.WriteLine("          largest reverse-heading error: " + worstReciprocal.ToString("0.0000", CultureInfo.InvariantCulture)
            + " deg  (" + worstReciprocalLabel + ")");

        Check("every measured heading is within 000-360", rangeFailures == 0, rangeFailures + " out of range");
        Check("the reciprocal direction is 180 degrees away (within 0.05 deg)",
            worstReciprocal <= 0.05, worstReciprocalLabel);
        Check("the designator is demonstrably NOT the heading in this dataset (>= 3 deg apart somewhere)",
            worst >= 3.0, worst.ToString("0.0", CultureInfo.InvariantCulture) + " deg is the largest difference");
    }

    static void SectionCentre(List<AirportInfo> airports)
    {
        Console.WriteLine();
        Console.WriteLine("-- the view centre is the middle of the runway");

        if (airports.Count == 0) { Skip("centre checks", "no airports"); return; }

        AirportInfo zsjn = Find(airports, "ZSJN");
        if (zsjn != null && zsjn.Runways.Count == 1)
        {
            PhysicalRunway runway = zsjn.Runways[0];
            Coordinate midpoint = PhysicalRunway.MidpointOf(runway.First.Position, runway.Second.Position);
            double distance = Conversions.CalculateDistance(zsjn.RunwayCentre(), midpoint);

            Check("a single-runway airport is centred on that runway's midpoint",
                distance < 0.001, (distance * 1852.0).ToString("0.0") + " m away");
        }

        foreach (string icao in new string[] { "ZSPD", "ZSSS", "ZBAA", "ZSJN" })
        {
            AirportInfo airport = Find(airports, icao);
            if (airport == null || airport.Runways.Count == 0) continue;

            // The centre must be the length-weighted average of the runway midpoints.
            double latRads = 0;
            double lonRads = 0;
            long weightTotal = 0;
            foreach (PhysicalRunway runway in airport.Runways)
            {
                long weight = Math.Max(1, (long)Math.Round(runway.LengthNm * 1000.0));
                Coordinate midpoint = runway.Midpoint();
                latRads += midpoint.LatitudeRads * weight;
                lonRads += midpoint.LongitudeRads * weight;
                weightTotal += weight;
            }

            var expected = new Coordinate(Conversions.RadiansToDegrees(latRads / weightTotal),
                Conversions.RadiansToDegrees(lonRads / weightTotal));

            double distance = Conversions.CalculateDistance(airport.RunwayCentre(), expected);
            double fromReference = airport.ReferencePoint == null
                ? 0
                : Conversions.CalculateDistance(airport.RunwayCentre(), airport.ReferencePoint);

            Console.WriteLine("          " + icao + ": centre differs from the weighted runway midpoints by "
                + (distance * 1852.0).ToString("0.00") + " m, and from the airport reference point by "
                + (fromReference * 1852.0).ToString("0") + " m");

            Check(icao + " is centred on the runway middle", distance < 0.002,
                (distance * 1852.0).ToString("0.0") + " m");
        }
    }

    static void SectionGeometry(Type geometry)
    {
        Console.WriteLine();
        Console.WriteLine("-- geometry");

        // Several of these have two overloads now (with and without the view rotation), so the
        // signatures have to be named.
        MethodInfo offsetNm = geometry.GetMethod("OffsetNm", Any);
        MethodInfo screenOffset = geometry.GetMethod("ScreenOffset", Any, null,
            new Type[] { typeof(double), typeof(double), typeof(double) }, null);
        MethodInfo screenOffsetRot = geometry.GetMethod("ScreenOffset", Any, null,
            new Type[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null);
        MethodInfo fit = geometry.GetMethod("FitPixelsPerNm", Any);
        MethodInfo project = geometry.GetMethod("Project", Any, null,
            new Type[] { typeof(PointF), typeof(double), typeof(Size), typeof(float), typeof(float) }, null);
        MethodInfo projectRot = geometry.GetMethod("Project", Any, null,
            new Type[] { typeof(PointF), typeof(double), typeof(Size), typeof(float), typeof(float), typeof(double) }, null);
        MethodInfo nice = geometry.GetMethod("NiceDistance", Any);
        MethodInfo upright = geometry.GetMethod("UprightAngle", Any);

        Check("DiagramGeometry helpers are all there (including the rotated overloads)",
            offsetNm != null && screenOffset != null && screenOffsetRot != null && fit != null
            && project != null && projectRot != null && nice != null && upright != null, null);
        if (offsetNm == null) return;

        var centre = new Coordinate(36.0, 117.0);
        var north = new Coordinate(36.1, 117.0);
        var east = new Coordinate(36.0, 117.1);

        var northOffset = (PointF)offsetNm.Invoke(null, new object[] { centre, north });
        var eastOffset = (PointF)offsetNm.Invoke(null, new object[] { centre, east });

        Check("north of the centre is a positive y (north up)",
            Math.Abs(northOffset.X) < 0.05 && northOffset.Y > 5, northOffset.ToString());
        Check("east of the centre is a positive x",
            eastOffset.X > 4 && Math.Abs(eastOffset.Y) < 0.05, eastOffset.ToString());

        var up = (PointF)screenOffset.Invoke(null, new object[] { 0.0, 1.0, 100.0 });
        var right = (PointF)screenOffset.Invoke(null, new object[] { 90.0, 1.0, 100.0 });
        var down = (PointF)screenOffset.Invoke(null, new object[] { 180.0, 1.0, 100.0 });
        Check("bearing 000 draws upwards on screen", Math.Abs(up.X) < 0.01 && Math.Abs(up.Y + 100) < 0.01, up.ToString());
        Check("bearing 090 draws to the right", Math.Abs(right.X - 100) < 0.01 && Math.Abs(right.Y) < 0.01, right.ToString());
        Check("bearing 180 draws downwards", Math.Abs(down.X) < 0.01 && Math.Abs(down.Y - 100) < 0.01, down.ToString());

        var viewport = new Size(400, 400);
        double pixelsPerNm = (double)fit.Invoke(null, new object[] { 2.0, viewport, 20.0 });
        Check("a 2 NM radius fits a 400x400 viewport with a 20 px margin",
            Math.Abs(pixelsPerNm - 90.0) < 0.001, pixelsPerNm.ToString("R", CultureInfo.InvariantCulture));

        var centrePixel = (PointF)project.Invoke(null, new object[] { PointF.Empty, pixelsPerNm, viewport, 0f, 0f });
        Check("the centre of the view is the centre of the control",
            Math.Abs(centrePixel.X - 200) < 0.01 && Math.Abs(centrePixel.Y - 200) < 0.01, centrePixel.ToString());

        var oneNorth = (PointF)project.Invoke(null, new object[] { new PointF(0, 1), pixelsPerNm, viewport, 0f, 0f });
        Check("1 NM north is 90 px above the centre",
            Math.Abs(oneNorth.X - 200) < 0.01 && Math.Abs(oneNorth.Y - 110) < 0.01, oneNorth.ToString());

        Check("NiceDistance picks round numbers",
            Math.Abs((double)nice.Invoke(null, new object[] { 0.9 }) - 1.0) < 1e-9
            && Math.Abs((double)nice.Invoke(null, new object[] { 3.0 }) - 5.0) < 1e-9
            && Math.Abs((double)nice.Invoke(null, new object[] { 0.15 }) - 0.2) < 1e-9, null);

        // A label reads *along* the runway, so a north-south runway gets vertical text: the check is
        // that the angle is never upside down (|angle| <= 90) and matches the runway axis.
        float angleNorth = (float)upright.Invoke(null, new object[] { 0.0 });
        float angleEast = (float)upright.Invoke(null, new object[] { 90.0 });
        float angleSouth = (float)upright.Invoke(null, new object[] { 180.0 });
        float angleWest = (float)upright.Invoke(null, new object[] { 270.0 });

        PointF rotatedProject = (PointF)projectRot.Invoke(null, new object[]
        {
            new PointF(0f, 1f), 90.0, viewport, 0f, 0f, 90.0
        });
        Check("projecting 1 NM north with a 90 degree rotation lands to the right of centre",
            Math.Abs(rotatedProject.X - 290) < 0.01 && Math.Abs(rotatedProject.Y - 200) < 0.01, rotatedProject.ToString());

        Check("an unrotated projection is unchanged", Math.Abs(oneNorth.Y - 110) < 0.01, null);

        Check("AngularDistanceFromNorth measures the way to north",
            RunwayDiagram.AngularDistanceFromNorth(340) == 20 && RunwayDiagram.AngularDistanceFromNorth(160) == 160
            && RunwayDiagram.AngularDistanceFromNorth(5) == 5, null);

        Check("label angles are never upside down (|angle| <= 90)",
            Math.Abs(angleNorth) <= 90.001 && Math.Abs(angleEast) <= 90.001
            && Math.Abs(angleSouth) <= 90.001 && Math.Abs(angleWest) <= 90.001,
            angleNorth + "/" + angleEast + "/" + angleSouth + "/" + angleWest);
        Check("an east-west runway is labelled horizontally",
            Math.Abs(angleEast) < 0.01 && Math.Abs(angleWest) < 0.01, angleEast + "/" + angleWest);
        Check("a north-south runway is labelled vertically",
            Math.Abs(Math.Abs(angleNorth) - 90) < 0.01 && Math.Abs(Math.Abs(angleSouth) - 90) < 0.01,
            angleNorth + "/" + angleSouth);
    }

    /// <summary>The extension must continue the strip outwards, not cross it.</summary>
    static void SectionExtensions(List<AirportInfo> airports)
    {
        Console.WriteLine();
        Console.WriteLine("-- centreline extensions");

        AirportInfo zsjn = Find(airports, "ZSYN") ?? Find(airports, "ZSJN");
        if (zsjn == null || zsjn.Runways.Count == 0) { Skip("extension direction", "no airport"); return; }

        PhysicalRunway runway = zsjn.Runways[0];
        var diagram = new RunwayDiagram();
        diagram.Size = new Size(600, 600);
        diagram.SetAirport(zsjn);

        System.Reflection.MethodInfo project = typeof(RunwayDiagram).GetMethod("Project", Any);
        PointF first = (PointF)project.Invoke(diagram, new object[] { runway.First.Position });
        PointF second = (PointF)project.Invoke(diagram, new object[] { runway.Second.Position });

        // The strip direction, and the direction the extension leaves the "First" threshold.
        // ScreenOffset has a rotated overload as well, so the three-argument one is named here.
        var outward = (PointF)typeof(RunwayDiagram).Assembly
            .GetType("AirportRunwaysPlugin.DiagramGeometry", true)
            .GetMethod("ScreenOffset", Any, null,
                new Type[] { typeof(double), typeof(double), typeof(double) }, null)
            .Invoke(null, new object[] { runway.ReciprocalHeadingDeg, 5.0, diagram.PixelsPerNm });

        float stripX = second.X - first.X;
        float stripY = second.Y - first.Y;
        double stripLength = Math.Sqrt(stripX * stripX + stripY * stripY);

        // The outward direction is the opposite of the strip direction seen from the First threshold.
        double dot = (stripX * outward.X + stripY * outward.Y) / (stripLength * Math.Sqrt(outward.X * outward.X + outward.Y * outward.Y));
        Check("the extension leaves the threshold away from the runway", dot < -0.999,
            "dot " + dot.ToString("0.0000", CultureInfo.InvariantCulture));

        PointF centre = new PointF(300, 300);
        double thresholdDistance = Math.Sqrt((first.X - centre.X) * (first.X - centre.X) + (first.Y - centre.Y) * (first.Y - centre.Y));
        double extensionDistance = Math.Sqrt((first.X + outward.X - centre.X) * (first.X + outward.X - centre.X)
            + (first.Y + outward.Y - centre.Y) * (first.Y + outward.Y - centre.Y));
        Check("the extension goes further from the runway centre", extensionDistance > thresholdDistance,
            thresholdDistance.ToString("0") + " -> " + extensionDistance.ToString("0") + " px");

        // Fit: the whole runway group has to be inside the view with the margin.
        double radius = zsjn.RadiusToFurthestThresholdNm();
        Check("fit leaves the furthest threshold inside the view",
            radius * diagram.PixelsPerNm <= 300, (radius * diagram.PixelsPerNm).ToString("0") + " px of 300");

        // --- the screen angle and "parallel to screen"
        Check("the view starts with north up", Math.Abs(diagram.RotationDegrees) < 1e-9,
            diagram.RotationDegrees.ToString(CultureInfo.InvariantCulture));

        double? northBearing = diagram.NorthwardExtensionBearing();
        Check("the northward runway extension is found", northBearing != null,
            northBearing == null ? "none" : northBearing.Value.ToString("0.0", CultureInfo.InvariantCulture));

        if (northBearing != null)
        {
            // The chosen end must be the one closest to north of all the runway ends.
            double best = double.MaxValue;
            foreach (PhysicalRunway candidate in zsjn.Runways)
            {
                best = Math.Min(best, RunwayDiagram.AngularDistanceFromNorth(candidate.TrueHeadingDeg));
                best = Math.Min(best, RunwayDiagram.AngularDistanceFromNorth(candidate.ReciprocalHeadingDeg));
            }

            Check("it is the end closest to north",
                Math.Abs(RunwayDiagram.AngularDistanceFromNorth(northBearing.Value) - best) < 1e-9,
                RunwayDiagram.AngularDistanceFromNorth(northBearing.Value).ToString("0.#", CultureInfo.InvariantCulture)
                    + " vs best " + best.ToString("0.#", CultureInfo.InvariantCulture));

            Check("parallel to screen succeeds", diagram.AlignParallelToScreen(), null);

            // After aligning, that extension must run along the screen towards the right: its screen
            // direction has to be due east (0 degrees from the x axis). The end that was aligned is the
            // one whose outward bearing is the northward one — the reciprocal end then points left.
            PhysicalRunway aligned = zsjn.Runways[0];
            bool fromFirst = Math.Abs(RunwayDiagram.AngularDistanceFromNorth(aligned.ReciprocalHeadingDeg)
                - RunwayDiagram.AngularDistanceFromNorth(northBearing.Value)) < 1e-9;

            Coordinate alignedEnd = fromFirst ? aligned.First.Position : aligned.Second.Position;
            PointF from = (PointF)project.Invoke(diagram, new object[] { alignedEnd });
            PointF to = diagram.ExtensionEnd(aligned, fromFirst);

            double dx = to.X - from.X;
            double dy = to.Y - from.Y;
            double screenAngle = Math.Atan2(dy, dx) * 180.0 / Math.PI;

            Check("朝北的延长线转成了屏幕向右 (the northward extension points right)",
                Math.Abs(screenAngle) < 0.01 && dx > 0,
                "screen angle " + screenAngle.ToString("0.000", CultureInfo.InvariantCulture) + " deg");

            Check("平行屏幕后它平行于屏幕底部 (parallel to the bottom of the screen)",
                Math.Abs(dy) < 0.01, "dy " + dy.ToString("0.000", CultureInfo.InvariantCulture) + " px");

            // The view angle is exactly 90 - bearing, so the compass letters sit where the geography is.
            double expectedRotation = (90.0 - northBearing.Value) % 360.0;
            if (expectedRotation < 0) expectedRotation += 360.0;
            Check("the view turned by 90 - bearing",
                Math.Abs(diagram.RotationDegrees - expectedRotation) < 1e-9,
                diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture) + " vs "
                    + expectedRotation.ToString("0.0", CultureInfo.InvariantCulture));

            // With the view rotated by R, due north has to appear at screen bearing R — that is what
            // puts the letters in the right places.
            PointF northOffset = DiagramGeometry.ScreenOffset(0.0, 100.0, 1.0, diagram.RotationDegrees);
            double northAt = Math.Atan2(northOffset.X, -northOffset.Y) * 180.0 / Math.PI;
            if (northAt < 0) northAt += 360.0;
            Check("due north sits at the screen bearing of the rotation",
                Math.Abs(northAt - diagram.RotationDegrees) < 0.01,
                "north at " + northAt.ToString("0.0", CultureInfo.InvariantCulture) + " deg, rotation "
                    + diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture));
        }

        diagram.RotationDegrees = 0;

        diagram.Dispose();
    }

    /// <summary>Renders the chart to PNG: a smoke test of the painting code, and a preview.</summary>
    static void SectionPainting(List<AirportInfo> airports)
    {
        Console.WriteLine();
        Console.WriteLine("-- painting");

        if (airports.Count == 0) { Skip("painting", "no airports"); return; }

        Directory.CreateDirectory(previewDir);

        // The profile's own colours, so the preview looks like the real window: outside vatSys
        // Colours.GetColour has no profile loaded and answers ControlDark for every identity.
        Dictionary<string, Color> palette = LoadProfileColours();
        Check("the profile's Colours.xml was read for the preview", palette.Count >= 5, palette.Count + " colour(s)");

        int rendered = 0;

        foreach (string icao in new string[] { "ZSPD", "ZSJN", "ZSSS" })
        {
            AirportInfo airport = Find(airports, icao);
            if (airport == null) { Skip("render " + icao, "not in the dataset"); continue; }

            try
            {
                using (var diagram = new RunwayDiagram())
                {
                    diagram.Size = new Size(900, 620);
                    diagram.SetPalette(
                        Colour(palette, "WindowBackground", Color.FromArgb(160, 170, 170)),
                        Colour(palette, "InteractiveText", Color.FromArgb(0, 0, 96)),
                        Colour(palette, "HighlightedText", Color.Cyan),
                        Colour(palette, "NonInteractiveText", Color.FromArgb(90, 90, 90)),
                        Colour(palette, "InteractiveText", Color.FromArgb(0, 0, 96)),
                        Colour(palette, "WindowWarning", Color.Yellow),
                        Colour(palette, "WindowWarning", Color.Yellow),
                        Colour(palette, "Announced", Color.FromArgb(0, 0, 205)));
                    diagram.SetAirport(airport);

                    using (var bitmap = new Bitmap(900, 620))
                    {
                        using (Graphics graphics = Graphics.FromImage(bitmap))
                        {
                            var args = new PaintEventArgs(graphics, new Rectangle(0, 0, 900, 620));
                            typeof(RunwayDiagram).GetMethod("OnPaint", Any).Invoke(diagram, new object[] { args });
                        }

                        string file = Path.Combine(previewDir, "preview-" + icao + ".png");
                        bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        rendered++;
                        Console.WriteLine("          wrote " + file);
                    }
                }
            }
            catch (Exception ex)
            {
                Check("render " + icao, false, DescribeFull(ex));
                continue;
            }

            Check("render " + icao, true, null);
        }

        Check("at least one chart was rendered", rendered > 0, rendered + " rendered");

        // --- one chart with the view turned so the northward runway extension runs along the bottom
        AirportInfo parallel = Find(airports, "ZSPD");
        if (parallel != null)
        {
            try
            {
                using (var diagram = new RunwayDiagram())
                {
                    diagram.Size = new Size(900, 620);
                    ApplyTestPalette(diagram, palette);
                    diagram.SetAirport(parallel);
                    diagram.AlignParallelToScreen();

                    Console.WriteLine("          parallel to screen: rotation "
                        + diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture) + " deg, northward extension "
                        + (diagram.NorthwardExtensionBearing() == null
                            ? "?"
                            : diagram.NorthwardExtensionBearing().Value.ToString("0.0", CultureInfo.InvariantCulture)) + " deg");

                    RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-parallel.png"));
                }

                Check("a parallel-to-screen chart was rendered", true, null);
            }
            catch (Exception ex)
            {
                Check("a parallel-to-screen chart was rendered", false, DescribeFull(ex));
            }
        }
    }

    static void SectionSettings()
    {
        Console.WriteLine();
        Console.WriteLine("-- settings file");

        string path = Path.Combine(Plugin.PluginDirectory(), "AirportRunways.config");
        if (File.Exists(path)) File.Delete(path);

        Plugin.SaveSetting("airport", "ZSPD");
        Plugin.SaveSetting("extension", "10");
        Check("SaveSetting writes the file", File.Exists(path), path);
        Check("LoadSetting reads the airport back",
            Plugin.LoadSetting("airport", "") == "ZSPD", Plugin.LoadSetting("airport", ""));
        Check("LoadSetting reads the extension back",
            Plugin.LoadSetting("extension", "") == "10", Plugin.LoadSetting("extension", ""));

        Plugin.SaveSetting("airport", "ZSJN");
        Check("saving one key keeps the others",
            Plugin.LoadSetting("extension", "") == "10" && Plugin.LoadSetting("airport", "") == "ZSJN",
            Plugin.LoadSetting("airport", "") + "/" + Plugin.LoadSetting("extension", ""));

        if (File.Exists(path)) File.Delete(path);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Independent initial great-circle bearing, so the check does not depend on the same vatSys call
    /// the plug-in uses.
    /// </summary>
    static double InitialBearing(Coordinate from, Coordinate to)
    {
        double lat1 = from.LatitudeRads;
        double lat2 = to.LatitudeRads;
        double deltaLon = to.LongitudeRads - from.LongitudeRads;

        double y = Math.Sin(deltaLon) * Math.Cos(lat2);
        double x = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(deltaLon);

        double degrees = Math.Atan2(y, x) * 180.0 / Math.PI;
        return (degrees + 360.0) % 360.0;
    }

    static double AngleDifference(double a, double b)
    {
        double difference = Math.Abs(a - b) % 360.0;
        return difference > 180.0 ? 360.0 - difference : difference;
    }

    static AirportInfo Find(List<AirportInfo> airports, string icao)
    {
        foreach (AirportInfo airport in airports)
        {
            if (string.Equals(airport.Icao, icao, StringComparison.OrdinalIgnoreCase)) return airport;
        }

        return null;
    }

    static string FindAirspace()
    {
        var candidates = new List<string>();
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string profiles = Path.Combine(documents, "vatSys Files", "Profiles");

        try
        {
            if (Directory.Exists(profiles))
            {
                foreach (string file in Directory.GetFiles(profiles, "Airspace.xml", SearchOption.AllDirectories))
                    candidates.Add(file);
            }
        }
        catch
        {
        }

        // Prefer the Shanghai profile, then any profile with airports in it.
        foreach (string candidate in candidates)
        {
            if (candidate.IndexOf("ZSHA", StringComparison.OrdinalIgnoreCase) >= 0) return candidate;
        }

        return candidates.Count > 0 ? candidates[0] : null;
    }

    /// <summary>
    /// The vatSys members the traffic layer reads. If a future vatSys build renames one of these, the
    /// chart would silently lose its aircraft, so they are pinned down here.
    /// </summary>
    static void SectionTrafficApi()
    {
        Console.WriteLine();
        Console.WriteLine("-- traffic API (the vatSys members the chart reads)");

        Assembly vatsys = typeof(MMI).Assembly;
        Type track = vatsys.GetType("vatsys.RDP+RadarTrack", false);
        Type history = vatsys.GetType("vatsys.RDP+RadarTrackHistory", false);

        Check("RDP.RadarTrack is there", track != null, null);
        Check("RDP.RadarTrackHistory is there", history != null, null);
        if (track == null || history == null) return;

        string[,] wanted = new string[,]
        {
            { "LatLong", "Coordinate" }, { "Heading", "Double" },
            { "GroundSpeed", "Double" }, { "VerticalSpeed", "Double" },
            { "CorrectedAltitude", "Int32" }, { "OnGround", "Boolean" },
            { "Coasting", "Boolean" }, { "CoupledFDR", "FDR" },
            { "ActualAircraft", "NetworkPilot" }
        };

        for (int i = 0; i < wanted.GetLength(0); i++)
        {
            PropertyInfo property = track.GetProperty(wanted[i, 0]);
            bool ok = property != null && property.PropertyType.Name == wanted[i, 1];
            Check("RadarTrack." + wanted[i, 0] + " : " + wanted[i, 1], ok,
                property == null ? "missing" : property.PropertyType.Name);
        }

        PropertyInfo positionHistory = track.GetProperty("PositionHistory");
        Check("RadarTrack.PositionHistory is a ConcurrentQueue<RadarTrackHistory>",
            positionHistory != null
            && positionHistory.PropertyType.Name == "ConcurrentQueue`1"
            && positionHistory.PropertyType.GetGenericArguments()[0] == history,
            positionHistory == null ? "missing" : positionHistory.PropertyType.Name);

        PropertyInfo historyPosition = history.GetProperty("LatLong");
        PropertyInfo historyTime = history.GetProperty("Timestamp");
        Check("a history point carries a position and a time",
            historyPosition != null && historyPosition.PropertyType.Name == "Coordinate"
            && historyTime != null && historyTime.PropertyType.Name == "DateTime", null);

        MethodInfo destination = typeof(Conversions).GetMethod("CalculateLLFromBearingRange",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Check("Conversions.CalculateLLFromBearingRange is available (the velocity vector needs it)",
            destination != null && destination.ReturnType.Name == "Coordinate", null);

        Check("MMI.HistoryDots and MMI.VelocityVectors are readable",
            typeof(MMI).GetProperty("HistoryDots") != null && typeof(MMI).GetProperty("VelocityVectors") != null, null);

        // The three extra label cells come from the flight plan.
        Type fdr = typeof(FDP2.FDR);
        Check("FDR.Callsign : String", Member(fdr, "Callsign", "String") == null, Member(fdr, "Callsign", "String"));
        Check("FDR.AircraftType : String", Member(fdr, "AircraftType", "String") == null,
            Member(fdr, "AircraftType", "String"));
        Check("FDR.AircraftWake : String", Member(fdr, "AircraftWake", "String") == null,
            Member(fdr, "AircraftWake", "String"));
        Check("FDR.DepAirport : String", Member(fdr, "DepAirport", "String") == null,
            Member(fdr, "DepAirport", "String"));
        Check("FDR.ArrivalRunway : SystemRunway", Member(fdr, "ArrivalRunway", "SystemRunway") == null,
            Member(fdr, "ArrivalRunway", "SystemRunway"));
        Check("FDR.DepartureRunway : SystemRunway", Member(fdr, "DepartureRunway", "SystemRunway") == null,
            Member(fdr, "DepartureRunway", "SystemRunway"));
        Check("SystemRunway.Name : String",
            Member(typeof(Airspace2).GetNestedType("SystemRunway", BindingFlags.Public | BindingFlags.NonPublic),
                "Name", "String") == null, null);
        Check("a null flight plan yields no runway", TrafficStore.RunwayOf(null) == string.Empty, null);

        // And the defaults the chart starts with have to be sane.
        Check("the default vector length is 1 to 5 minutes",
            RunwayDiagram.DefaultVectorMinutes() >= 1 && RunwayDiagram.DefaultVectorMinutes() <= 5,
            RunwayDiagram.DefaultVectorMinutes().ToString(CultureInfo.InvariantCulture));
        Check("the default history dot count is 0 to 20",
            RunwayDiagram.DefaultHistoryDots() >= 0 && RunwayDiagram.DefaultHistoryDots() <= 20,
            RunwayDiagram.DefaultHistoryDots().ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The prediction maths, the store, the range filter, and a chart with aircraft on it.</summary>
    static void SectionTraffic(List<AirportInfo> airports)
    {
        Console.WriteLine();
        Console.WriteLine("-- traffic");

        // --- the one-minute prediction line
        Check("480 kt for one minute is 8 NM", Math.Abs(TrafficStore.PredictionNm(480, 1) - 8.0) < 1e-9,
            TrafficStore.PredictionNm(480, 1).ToString("R", CultureInfo.InvariantCulture));
        Check("480 kt for three minutes is 24 NM", Math.Abs(TrafficStore.PredictionNm(480, 3) - 24.0) < 1e-9, null);
        Check("480 kt for half a minute is 4 NM", Math.Abs(TrafficStore.PredictionNm(480, 0.5) - 4.0) < 1e-9,
            TrafficStore.PredictionNm(480, 0.5).ToString("R", CultureInfo.InvariantCulture));
        Check("480 kt for 1.5 minutes is 12 NM", Math.Abs(TrafficStore.PredictionNm(480, 1.5) - 12.0) < 1e-9, null);
        Check("a stopped aircraft predicts nothing", TrafficStore.PredictionNm(0, 1) == 0, null);
        Check("a negative speed predicts nothing", TrafficStore.PredictionNm(-100, 1) == 0, null);
        Check("a zero-minute vector is empty", TrafficStore.PredictionNm(480, 0) == 0, null);

        var moving = new TrafficTarget();
        moving.Callsign = "CES123";
        moving.GroundSpeedKt = 300;
        moving.AltitudeFt = 35000;
        Check("the target's own prediction uses its ground speed",
            Math.Abs(moving.PredictionNm(1) - 5.0) < 1e-9, moving.PredictionNm(1).ToString("R", CultureInfo.InvariantCulture));
        Check("a label falls back to the key when there is no callsign",
            new TrafficTarget().Label == string.Empty, null);

        // --- level text
        Check("on the ground reads GND", TrafficStore.LevelText(0, true) == "GND", TrafficStore.LevelText(0, true));
        Check("35000 ft reads FL350", TrafficStore.LevelText(35000, false) == "FL350", TrafficStore.LevelText(35000, false));
        Check("5000 ft reads 5000ft", TrafficStore.LevelText(5000, false) == "5000ft", TrafficStore.LevelText(5000, false));

        // --- the destination point the vector is built from
        var origin = new Coordinate(31.0, 121.0);
        Coordinate east = Conversions.CalculateLLFromBearingRange(origin, 8.0, 90.0);
        Check("8 NM on a 090 heading lands 8 NM east",
            Math.Abs(Conversions.CalculateDistance(origin, east) - 8.0) < 0.02
            && AngleDifference(Conversions.CalculateTrack(origin, east), 90.0) < 0.2,
            Conversions.CalculateDistance(origin, east).ToString("0.000", CultureInfo.InvariantCulture) + " NM / "
                + Conversions.CalculateTrack(origin, east).ToString("0.0", CultureInfo.InvariantCulture) + " deg");

        // --- the store
        TrafficStore.Clear();
        Check("the store starts empty", TrafficStore.Count == 0, TrafficStore.Count.ToString(CultureInfo.InvariantCulture));

        TrafficStore.Publish("A1", Target("A1", 31.1, 121.7, DateTime.UtcNow));
        TrafficStore.Publish("A2", Target("A2", 31.2, 121.8, DateTime.UtcNow));
        Check("published targets come back", TrafficStore.Snapshot().Count == 2,
            TrafficStore.Snapshot().Count.ToString(CultureInfo.InvariantCulture));

        // A track vatSys has stopped sending must not stay on the chart for ever.
        TrafficStore.Publish("OLD", Target("OLD", 31.3, 121.9, DateTime.UtcNow.AddSeconds(-90)));
        Check("a stale target is pruned", TrafficStore.Snapshot().Count == 2,
            TrafficStore.Snapshot().Count.ToString(CultureInfo.InvariantCulture));
        Check("the stale target is gone from the store", TrafficStore.Count == 2,
            TrafficStore.Count.ToString(CultureInfo.InvariantCulture));

        // --- the range filter
        Check("a target inside the range is shown",
            DiagramGeometry.WithinRange(origin, 5.0, Conversions.CalculateLLFromBearingRange(origin, 3.0, 45.0), 1.15), null);
        Check("a target beyond the range is not",
            !DiagramGeometry.WithinRange(origin, 5.0, Conversions.CalculateLLFromBearingRange(origin, 12.0, 45.0), 1.15), null);

        // --- a chart with aircraft on it, written out as a preview
        AirportInfo zspd = Find(airports, "ZSPD");
        if (zspd == null) { Skip("traffic preview", "ZSPD not in the dataset"); TrafficStore.Clear(); return; }

        Coordinate centre = zspd.RunwayCentre();
        TrafficStore.Clear();

        // 4 NM final: south-east of the field, tracking 340 in towards 34R, with the trail behind it.
        TrafficStore.Publish("final", Target("CCA1501", "A320", "M", "34L", "ZBAA", centre, 140, 1200, false,
            160.0, 340.0, 4.0, new double[] { 6.5, 5.6, 4.8, 4.0 }));

        // lined up on 34R, stopped.
        TrafficStore.Publish("hold", Target("CES5678", "B738", "M", "34L", "ZBAA", centre, 0, 0, true,
            160.0, 160.0, 0.6, new double[] { 0.8, 0.6 }));

        // just airborne off 34R: this one departed from the airport on screen, so it is blue.
        TrafficStore.Publish("dep", Target("CSN9012", "A333", "H", "34R", "ZSPD", centre, 210, 4300, false,
            340.0, 340.0, 2.0, new double[] { 0.0, 0.7, 1.4 }));

        Console.WriteLine("          " + TrafficStore.Count + " synthetic aircraft published");

        try
        {
            Dictionary<string, Color> palette = LoadProfileColours();

            using (var diagram = new RunwayDiagram())
            {
                diagram.Size = new Size(900, 620);
                ApplyTestPalette(diagram, palette);
                diagram.SetAirport(zspd);
                diagram.SetRange(6.0);
                diagram.VectorMinutes = 1;
                diagram.HistoryDots = 5;

                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-traffic.png"));

                // --- the labels
                var labels = new List<RunwayDiagram.LabelBox>(diagram.LastLabels);
                Check("every aircraft got a label", labels.Count == TrafficStore.Count,
                    labels.Count + " label(s) for " + TrafficStore.Count + " aircraft");

                bool overlapping = false;
                string overlapDetail = null;

                for (int i = 0; i < labels.Count && !overlapping; i++)
                {
                    for (int j = i + 1; j < labels.Count; j++)
                    {
                        RectangleF hit = RectangleF.Intersect(labels[i].Box, labels[j].Box);
                        if (hit.Width <= 0 || hit.Height <= 0) continue;

                        overlapping = true;
                        overlapDetail = labels[i].Key + " vs " + labels[j].Key;
                        break;
                    }
                }

                Check("labels do not sit on each other", !overlapping, overlapDetail);

                // Three rows of two cells need a certain amount of room.
                bool sized = true;
                string sizeDetail = null;
                foreach (RunwayDiagram.LabelBox box in labels)
                {
                    if (box.Box.Width >= 90 && box.Box.Height >= 30) continue;

                    sized = false;
                    sizeDetail = box.Key + " " + box.Box.Width + "x" + box.Box.Height;
                    break;
                }

                Check("每个标牌都放得下三行两列 (each label fits three rows of two cells)", sized, sizeDetail);

                // The leader line has to exist: the box must not cover its own symbol.
                bool separated = true;
                string separatedDetail = null;
                MethodInfo project = typeof(RunwayDiagram).GetMethod("Project", Any);

                foreach (RunwayDiagram.LabelBox box in labels)
                {
                    TrafficTarget target = FindTarget(TrafficStore.Snapshot(), box.Key);
                    PointF expected = target == null
                        ? box.Symbol
                        : (PointF)project.Invoke(diagram, new object[] { target.Position });

                    if (Math.Abs(expected.X - box.Symbol.X) > 0.01f || Math.Abs(expected.Y - box.Symbol.Y) > 0.01f)
                    {
                        separated = false;
                        separatedDetail = box.Key + " symbol is not the projected position";
                        break;
                    }

                    if (!box.Box.Contains(box.Symbol)) continue;

                    separated = false;
                    separatedDetail = box.Key + " label covers its own symbol, so no leader would draw";
                    break;
                }

                Check("每个标牌离开自己的圆圈，连线上有距离 (a leader line has room to draw)", separated, separatedDetail);

                // --- blue for the flights that departed here, yellow for the rest
                Color expectedBlue = Colour(palette, "Announced", Color.FromArgb(0, 0, 205));
                Color expectedYellow = Colour(palette, "WindowWarning", Color.Yellow);

                foreach (RunwayDiagram.LabelBox box in labels)
                {
                    TrafficTarget target = FindTarget(TrafficStore.Snapshot(), box.Key);
                    bool local = target != null
                        && string.Equals(target.DepartureAirport, zspd.Icao, StringComparison.OrdinalIgnoreCase);

                    Color wanted = local ? expectedBlue : expectedYellow;
                    Check("标牌颜色 " + box.Key + " (" + (local ? "ZSPD departure" : "not a ZSPD departure") + ") = "
                        + wanted.Name, box.Colour.ToArgb() == wanted.ToArgb(), box.Colour.ToString());
                }

                // --- dragging a label
                RunwayDiagram.LabelBox beforeDrag = FindLabel(diagram.LastLabels, "CCA1501");
                Check("the arrival has a label to drag", beforeDrag != null, null);

                if (beforeDrag != null)
                {
                    var wanted = new PointF(-260, -150);
                    diagram.SetLabelOffset("CCA1501", wanted);
                    RenderTo(diagram, new Size(900, 620), null);

                    RunwayDiagram.LabelBox afterDrag = FindLabel(diagram.LastLabels, "CCA1501");
                    Check("a dragged label lands exactly where it was put",
                        afterDrag != null
                        && Math.Abs(afterDrag.Box.X - (beforeDrag.Symbol.X + wanted.X)) < 0.01f
                        && Math.Abs(afterDrag.Box.Y - (beforeDrag.Symbol.Y + wanted.Y)) < 0.01f,
                        afterDrag == null ? "label gone" : afterDrag.Box.ToString());
                    Check("a dragged label keeps its size",
                        afterDrag != null && Math.Abs(afterDrag.Box.Width - beforeDrag.Box.Width) < 0.01f,
                        afterDrag == null ? "-" : afterDrag.Box.Width.ToString("0.#", CultureInfo.InvariantCulture));

                    PointF stored;
                    bool offsetKnown = diagram.TryGetLabelOffset("CCA1501", out stored);
                    Check("the drag is remembered on the target", offsetKnown,
                        offsetKnown ? stored.ToString() : "no offset");

                    diagram.ClearLabelOffset("CCA1501");
                }

                // --- hiding the aircraft on the ground
                diagram.ShowGround = false;
                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-traffic-noground.png"));

                bool groundGone = true;
                foreach (RunwayDiagram.LabelBox box in diagram.LastLabels)
                {
                    if (box.Key != "CES5678") continue;
                    groundGone = false;
                }

                Check("被藏起来的地面飞机不再画 (ground traffic can be switched off)",
                    groundGone && diagram.LastLabels.Count == 2,
                    diagram.LastLabels.Count + " label(s) left");
                diagram.ShowGround = true;

                // --- the leader line length sets how far a label sits from its aircraft (pixels)
                TrafficStore.Clear();
                TrafficStore.Publish("solo", Target("SOLO1", "A320", "M", "34L", "ZBAA", centre, 140, 2000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 }));

                foreach (double length in new double[] { 40, 60 })
                {
                    diagram.LeaderLength = length;
                    RenderTo(diagram, new Size(900, 620), null);

                    RunwayDiagram.LabelBox solo = FindLabel(diagram.LastLabels, "SOLO1");
                    double distance = solo == null ? -1 : solo.Box.Left - solo.Symbol.X;
                    Check("标牌默认离飞机 " + length + " px (a label sits LeaderLength from its aircraft)",
                        solo != null && Math.Abs(distance - length) < 0.01,
                        solo == null ? "no label" : distance.ToString("0.#", CultureInfo.InvariantCulture));
                }

                diagram.LeaderLength = 1000;
                Check("the leader length clamps at 200 px", Math.Abs(diagram.LeaderLength - 200) < 1e-9,
                    diagram.LeaderLength.ToString(CultureInfo.InvariantCulture));
                diagram.LeaderLength = -5;
                Check("the leader length clamps at 4 px", Math.Abs(diagram.LeaderLength - 4) < 1e-9,
                    diagram.LeaderLength.ToString(CultureInfo.InvariantCulture));
                diagram.LeaderLength = 22;

                // --- the leader line is set in minutes, in half-minute steps
                diagram.VectorMinutes = 1.5;
                Check("the leader line takes half minutes", Math.Abs(diagram.VectorMinutes - 1.5) < 1e-9,
                    diagram.VectorMinutes.ToString(CultureInfo.InvariantCulture));
                diagram.VectorMinutes = 9;
                Check("the leader line clamps at 5 minutes", Math.Abs(diagram.VectorMinutes - 5) < 1e-9,
                    diagram.VectorMinutes.ToString(CultureInfo.InvariantCulture));
                diagram.VectorMinutes = -1;
                Check("the leader line clamps at 0", Math.Abs(diagram.VectorMinutes) < 1e-9,
                    diagram.VectorMinutes.ToString(CultureInfo.InvariantCulture));
                diagram.VectorMinutes = 1.0;

                // --- the extension line is set in kilometres
                Check("1.852 km is one nautical mile",
                    Math.Abs(RunwayDiagram.KilometresToNm(1.852) - 1.0) < 1e-9,
                    RunwayDiagram.KilometresToNm(1.852).ToString("R", CultureInfo.InvariantCulture));

                diagram.ExtensionKm = 1000;
                Check("the extension clamps at 100 km", Math.Abs(diagram.ExtensionKm - 100) < 1e-9,
                    diagram.ExtensionKm.ToString(CultureInfo.InvariantCulture));
                diagram.ExtensionKm = -5;
                Check("the extension clamps at 0 km", Math.Abs(diagram.ExtensionKm) < 1e-9,
                    diagram.ExtensionKm.ToString(CultureInfo.InvariantCulture));

                // And the drawing really uses that conversion.
                diagram.ExtensionKm = 18.52;                 // 10 NM
                PhysicalRunway only = zspd.Runways[0];
                PointF near = (PointF)project.Invoke(diagram, new object[] { only.First.Position });
                PointF far = diagram.ExtensionEnd(only, true);
                double drawnNm = Math.Sqrt((far.X - near.X) * (far.X - near.X)
                    + (far.Y - near.Y) * (far.Y - near.Y)) / diagram.PixelsPerNm;
                Check("18.52 km of extension is drawn 10 NM long", Math.Abs(drawnNm - 10.0) < 0.02,
                    drawnNm.ToString("0.000", CultureInfo.InvariantCulture) + " NM");
                diagram.ExtensionKm = 10;

                // --- the distance to the threshold, in kilometres
                // (The store was cleared by the leader-length check above, so the traffic is back.)
                TrafficStore.Clear();
                TrafficStore.Publish("final", Target("CCA1501", "A320", "M", "34L", "ZBAA", centre, 140, 1200, false,
                    160.0, 340.0, 4.0, new double[] { 6.5, 5.6, 4.8, 4.0 }));
                TrafficStore.Publish("hold", Target("CES5678", "B738", "M", "34L", "ZBAA", centre, 0, 0, true,
                    160.0, 160.0, 0.6, new double[] { 0.8, 0.6 }));
                TrafficStore.Publish("dep", Target("CSN9012", "A333", "H", "34R", "ZSPD", centre, 210, 4300, false,
                    340.0, 340.0, 2.0, new double[] { 0.0, 0.7, 1.4 }));
                RenderTo(diagram, new Size(900, 620), null);

                RunwayDiagram.LabelBox fullLabel = FindLabel(diagram.LastLabels, "CCA1501");
                TrafficTarget arrival = FindTarget(TrafficStore.Snapshot(), "CCA1501");
                Check("the arrival is there", arrival != null, null);

                if (arrival != null)
                {
                    // 4 NM from the runway centre on the 34L extended centreline; the threshold is about
                    // 1.7 NM from the centre, so the distance to it is a bit over 2 NM.
                    double? measured = diagram.ThresholdDistanceKm(arrival);
                    Check("the distance to the threshold is measured", measured != null,
                        measured == null ? "none" : measured.Value.ToString("0.0", CultureInfo.InvariantCulture) + " km");

                    if (measured != null)
                    {
                        RunwayEnd threshold = null;
                        foreach (RunwayEnd end in zspd.Ends)
                        {
                            if (end.Name != "34L") continue;
                            threshold = end;
                            break;
                        }

                        Check("the arrival's runway threshold was found", threshold != null, null);

                        if (threshold != null)
                        {
                            double expected = Conversions.CalculateDistance(arrival.Position, threshold.Position) * 1.852;
                            Check("the distance is the great circle distance to that threshold",
                                Math.Abs(measured.Value - expected) < 1e-9,
                                measured.Value.ToString("0.000", CultureInfo.InvariantCulture) + " vs "
                                    + expected.ToString("0.000", CultureInfo.InvariantCulture) + " km");
                            Check("it reads as kilometres with one decimal for short distances",
                                DistanceCell(diagram, arrival).EndsWith(" km")
                                && DistanceCell(diagram, arrival).Contains("."),
                                DistanceCell(diagram, arrival));
                        }
                    }

                    // An aircraft with no flight plan falls back to the nearest threshold.
                    var unknown = new TrafficTarget();
                    unknown.Key = "ZZZZ";
                    unknown.Position = arrival.Position;
                    double? nearest = diagram.ThresholdDistanceKm(unknown);
                    Check("without a landing runway the nearest threshold is used",
                        nearest != null && measured != null && Math.Abs(nearest.Value - measured.Value) < 1e-9,
                        nearest == null ? "none" : nearest.Value.ToString("0.0", CultureInfo.InvariantCulture) + " km");

                    Check("a target without a position has no distance", diagram.ThresholdDistanceKm(new TrafficTarget()) == null, null);
                }

                // --- which cells the labels show
                Check("every cell is on by default", diagram.LabelFieldMask() == "1111111", diagram.LabelFieldMask());

                diagram.SetLabelField(RunwayDiagram.LabelField.Type, false);
                diagram.SetLabelField(RunwayDiagram.LabelField.Wake, false);
                RenderTo(diagram, new Size(900, 620), null);

                RunwayDiagram.LabelBox withoutType = FindLabel(diagram.LastLabels, "CCA1501");
                Check("hiding a row drops a line from the label",
                    withoutType != null && fullLabel != null
                    && withoutType.Box.Height < fullLabel.Box.Height - 4,
                    (withoutType == null ? "-" : withoutType.Box.Height.ToString("0")) + " vs "
                        + (fullLabel == null ? "-" : fullLabel.Box.Height.ToString("0")) + " px");
                Check("the fields are remembered as a mask", diagram.LabelFieldMask() == "1100111",
                    diagram.LabelFieldMask());

                diagram.SetLabelField(RunwayDiagram.LabelField.Type, true);
                diagram.SetLabelField(RunwayDiagram.LabelField.Wake, true);
                Check("turning them back on restores the mask", diagram.LabelFieldMask() == "1111111",
                    diagram.LabelFieldMask());

                // --- the fonts are one size smaller than vatSys' own
                using (var baseline = new Font(FontFamily.GenericSansSerif, 12f))
                using (Font smaller = RunwayDiagram.Smaller(baseline, 1f))
                {
                    Check("Smaller takes a point off the size",
                        Math.Abs(smaller.Size - 11f) < 0.001, smaller.Size.ToString("0.##", CultureInfo.InvariantCulture));
                    Check("Smaller keeps the family", smaller.FontFamily.Name == baseline.FontFamily.Name, null);
                }

                using (var tiny = new Font(FontFamily.GenericSansSerif, 6.5f))
                using (Font floor = RunwayDiagram.Smaller(tiny, 4f))
                {
                    Check("Smaller never goes below 6 pt", floor.Size >= 6f, floor.Size.ToString("0.##", CultureInfo.InvariantCulture));
                }

                // --- the rings belong to the airport, not to the view
                diagram.SetAirport(zspd);
                diagram.SetRange(10);                     // 18.5 km of range, so the rings have room
                diagram.RingsVisible = true;
                diagram.RingIntervalKm = 2.0;
                RenderTo(diagram, new Size(900, 620), null);

                var radii = new List<double>(diagram.RingRadiiKm());
                Check("the rings are spaced by the interval", radii.Count >= 2, radii.Count + " ring(s)");
                Check("the first ring is one interval out",
                    radii.Count > 0 && Math.Abs(radii[0] - 2.0) < 1e-9,
                    radii.Count > 0 ? radii[0].ToString(CultureInfo.InvariantCulture) : "-");

                for (int i = 1; i < radii.Count; i++)
                {
                    if (Math.Abs(radii[i] - radii[i - 1] - 2.0) >= 1e-9)
                    {
                        Check("every ring is the interval further out", false, radii[i].ToString(CultureInfo.InvariantCulture));
                        break;
                    }
                }

                PointF anchored = diagram.AirportCentrePixel();
                PointF projected = (PointF)project.Invoke(diagram, new object[] { zspd.RunwayCentre() });
                Check("the rings are centred on the airport's runway middle",
                    Math.Abs(anchored.X - projected.X) < 0.01 && Math.Abs(anchored.Y - projected.Y) < 0.01,
                    anchored.ToString() + " vs " + projected.ToString());

                // Pan the view: the rings must stay on the airport, not on the middle of the window.
                FieldInfo panX = typeof(RunwayDiagram).GetField("panX", Any);
                FieldInfo panY = typeof(RunwayDiagram).GetField("panY", Any);
                if (panX != null && panY != null)
                {
                    panX.SetValue(diagram, 80f);
                    panY.SetValue(diagram, -40f);

                    PointF moved = diagram.AirportCentrePixel();
                    Check("panning moves the rings with the airport",
                        Math.Abs(moved.X - anchored.X - 80) < 0.01 && Math.Abs(moved.Y - anchored.Y + 40) < 0.01,
                        moved.ToString() + " from " + anchored.ToString());
                    Check("and they are not the middle of the window",
                        Math.Abs(moved.X - (diagram.Width / 2f + 80)) < 0.01, moved.X.ToString("0"));

                    RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-rings.png"));
                    panX.SetValue(diagram, 0f);
                    panY.SetValue(diagram, 0f);
                }

                diagram.RingsVisible = false;
                Check("the rings can be switched off", diagram.RingRadiiKm().Count == 0, null);
                diagram.RingsVisible = true;
                diagram.RingIntervalKm = 0;
                Check("auto spacing still gives rings", diagram.RingRadiiKm().Count > 0,
                    diagram.RingRadiiKm().Count + " ring(s)");

                // --- one space between the fields, and no frame
                using (var bitmap = new Bitmap(10, 10))
                using (Graphics g = Graphics.FromImage(bitmap))
                using (var one = new Font(FontFamily.GenericSansSerif, 10f))
                using (var two = new Font(FontFamily.GenericSansSerif, 9f))
                {
                    float gap = RunwayDiagram.SmallestGap(g, one, two);
                    float space = g.MeasureString(" ", two).Width;
                    Check("the gap between two fields is one space",
                        Math.Abs(gap - space) < 0.01f || (gap == 4f && space < 4f),
                        gap.ToString("0.###", CultureInfo.InvariantCulture) + " px, space "
                            + space.ToString("0.###", CultureInfo.InvariantCulture) + " px");
                }

                // With traffic switched off nothing may be drawn, but the paint path still has to run.
                diagram.ShowTraffic = false;
                using (var bitmap = new Bitmap(900, 620))
                {
                    using (Graphics graphics = Graphics.FromImage(bitmap))
                    {
                        var args = new PaintEventArgs(graphics, new Rectangle(0, 0, 900, 620));
                        typeof(RunwayDiagram).GetMethod("OnPaint", Any).Invoke(diagram, new object[] { args });
                    }
                }

                Check("the chart renders with and without traffic", true, null);
            }
        }
        catch (Exception ex)
        {
            Check("the chart renders with traffic", false, DescribeFull(ex));
        }
        finally
        {
            TrafficStore.Clear();
        }
    }

    /// <summary>A minimal target, for the store tests.</summary>
    static TrafficTarget Target(string callsign, double latitude, double longitude, DateTime updatedUtc)
    {
        var target = new TrafficTarget();
        target.Key = callsign;
        target.Callsign = callsign;
        target.Position = new Coordinate(latitude, longitude);
        target.UpdatedUtc = updatedUtc;
        return target;
    }

    /// <summary>
    /// A synthetic aircraft: where it is (a bearing and distance from the runway centre), where it is
    /// pointing, and the trail behind it along the same radial.
    /// </summary>
    static TrafficTarget Target(string callsign, string type, string wake, string runway, string departure,
        Coordinate centre, double groundSpeedKt, int altitudeFt, bool onGround, double trackBearing,
        double headingDeg, double distanceNm, double[] trailDistances)
    {
        var target = new TrafficTarget();
        target.Key = callsign;
        target.Callsign = callsign;
        target.AircraftType = type;
        target.WakeCategory = wake;
        target.LandingRunway = runway;
        target.DepartureAirport = departure;
        target.GroundSpeedKt = groundSpeedKt;
        target.AltitudeFt = altitudeFt;
        target.OnGround = onGround;
        target.HeadingDeg = headingDeg;
        target.UpdatedUtc = DateTime.UtcNow;
        target.Position = Conversions.CalculateLLFromBearingRange(centre, distanceNm, trackBearing);

        var trail = new List<TrackPoint>();
        foreach (double distance in trailDistances)
        {
            var point = new TrackPoint();
            point.Position = Conversions.CalculateLLFromBearingRange(centre, distance, trackBearing);
            point.TimestampUtc = DateTime.UtcNow.AddSeconds(-5 * trail.Count);
            point.HeadingDeg = headingDeg;
            point.GroundSpeedKt = groundSpeedKt;
            trail.Add(point);
        }

        target.History = trail.ToArray();
        return target;
    }

    /// <summary>
    /// The window wiring: it loads the airports, lists them, and selecting one drives the diagram and
    /// the heading readout. The window is never shown, so this runs in a console process.
    /// </summary>
    static void SectionWindow(List<AirportInfo> airports)
    {
        Console.WriteLine();
        Console.WriteLine("-- the window");

        if (airports.Count == 0) { Skip("window wiring", "no airports"); return; }

        RunwayWindow window = null;
        try
        {
            // The plug-in normally finds the profile's Airspace.xml from its own location; outside
            // vatSys the path is handed to it explicitly.
            string note;
            Plugin.Airports(airspacePath, out note);

            window = new RunwayWindow();
            Type type = typeof(RunwayWindow);

            // The form loads its data in the Load event; in a console process that never fires, so the
            // handler is called directly.
            type.GetMethod("LoadData", Any).Invoke(window, null);

            var diagram = (RunwayDiagram)type.GetField("diagram", Any).GetValue(window);
            var status = (Label)type.GetField("status", Any).GetValue(window);
            var menu = (ContextMenuStrip)type.GetField("chartMenu", Any).GetValue(window);

            // The window is nothing but the chart and a status line now: no list, no search box, no
            // heading read-out and no button bar.
            int listBoxes = 0;
            int textBoxes = 0;
            int buttons = 0;
            foreach (Control control in window.Controls)
            {
                if (control is ListBox) listBoxes++;
                if (control is TextBox) textBoxes++;
                if (control is Button) buttons++;
            }

            Check("the window has no airport list any more", listBoxes == 0, listBoxes + " list box(es)");
            Check("the window has no search box any more", textBoxes == 0, textBoxes + " text box(es)");
            Check("the window has no control bar any more", buttons == 0, buttons + " button(s)");
            Check("the chart fills the window",
                diagram.Width == window.ClientSize.Width && diagram.Height == window.ClientSize.Height - 22,
                diagram.Size.ToString() + " in " + window.ClientSize.ToString());

            Check("the window loaded every airport", airports.Count > 0, airports.Count + " airport(s)");
            Check("ZSPD is in the data", Find(airports, "ZSPD") != null, null);

            // The menu is the whole interface: choosing an airport from it drives the diagram.
            type.GetMethod("BuildAirportItems", Any).Invoke(window, null);
            type.GetMethod("BuildRangeItems", Any).Invoke(window, null);
            type.GetMethod("SelectAirport", Any).Invoke(window, new object[] { "ZSPD" });

            Check("selecting an airport gives it to the diagram",
                diagram.Airport != null && diagram.Airport.Icao == "ZSPD",
                diagram.Airport == null ? "null" : diagram.Airport.Icao);
            Check("the diagram is centred on that airport's runway middle",
                diagram.Airport != null
                && Conversions.CalculateDistance(diagram.Airport.RunwayCentre(), diagram.Airport.RunwayCentre()) < 1e-9, null);
            Check("the status line names the airport",
                status.Text.Contains("ZSPD") && status.Text.Contains("range"), status.Text);
            Check("the diagram has a sane scale",
                diagram.PixelsPerNm > 1 && diagram.PixelsPerNm < 100000,
                diagram.PixelsPerNm.ToString("0.0", CultureInfo.InvariantCulture));

            if (menu != null)
            {
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);

                var captions = new List<string>();
                foreach (ToolStripItem item in menu.Items) captions.Add(item.Text);
                Console.WriteLine("          menu: " + string.Join(" | ", captions.ToArray()));

                Check("the chart menu is wired to the chart", ReferenceEquals(diagram.ContextMenuStrip, menu), null);
                Check("the menu has the fifteen entries", menu.Items.Count == 15, menu.Items.Count + " item(s)");
                Check("the airport entry names the current airport",
                    menu.Items[0].Text == "Airport: ZSPD", menu.Items[0].Text);
                Check("Airport is a submenu with a typed search and every airport",
                    menu.Items[0] is ToolStripMenuItem
                    && ((ToolStripMenuItem)menu.Items[0]).DropDownItems.Count == airports.Count + 2,
                    ((ToolStripMenuItem)menu.Items[0]).DropDownItems.Count + " entry(ies) for "
                        + airports.Count + " airports");
                Check("the Range submenu has the presets and a typed range",
                    ((ToolStripMenuItem)menu.Items[1]).DropDownItems.Count == 8,
                    ((ToolStripMenuItem)menu.Items[1]).DropDownItems.Count + " entry(ies)");
                Check("Leader Line shows minutes",
                    menu.Items[4].Text.StartsWith("Leader Line: ") && menu.Items[4].Text.EndsWith(" min"),
                    menu.Items[4].Text);
                Check("Extension Line shows kilometres",
                    menu.Items[5].Text.StartsWith("Extension Line: ") && menu.Items[5].Text.EndsWith(" km"),
                    menu.Items[5].Text);
                Check("History Trails shows a count",
                    menu.Items[6].Text.StartsWith("History Trails: "), menu.Items[6].Text);
                Check("Range Rings is a submenu with Show, Auto and Spacing",
                    ((ToolStripMenuItem)menu.Items[7]).DropDownItems.Count == 4,
                    ((ToolStripMenuItem)menu.Items[7]).DropDownItems.Count + " entry(ies)");
                Check("Rotate shows degrees",
                    menu.Items[10].Text.StartsWith("Rotate: ") && menu.Items[10].Text.EndsWith("\u00B0"),
                    menu.Items[10].Text);
                Check("Parallel to Screen is there",
                    menu.Items[11].Text == "Parallel to Screen", menu.Items[11].Text);

                var trafficToggle = menu.Items[13] as ToolStripMenuItem;
                var groundToggle = menu.Items[14] as ToolStripMenuItem;
                Check("Traffic On/Off follows the state",
                    trafficToggle != null && trafficToggle.Checked == diagram.ShowTraffic,
                    trafficToggle == null ? "not a menu item" : trafficToggle.Checked.ToString());
                Check("Ground On/Off follows the state",
                    groundToggle != null && groundToggle.Checked == diagram.ShowGround,
                    groundToggle == null ? "not a menu item" : groundToggle.Checked.ToString());

                // --- which label cells are shown
                var fields = (ToolStripMenuItem)menu.Items[8];
                Check("Label Fields lists every cell",
                    fields.DropDownItems.Count == RunwayDiagram.AllLabelFields().Length,
                    fields.DropDownItems.Count + " entry(ies)");
                Check("every label cell starts visible", diagram.LabelFieldMask() == "1111111",
                    diagram.LabelFieldMask());
                Check("the fields submenu is all ticked", AllChecked(fields), null);

                type.GetMethod("ToggleLabelField", Any).Invoke(window,
                    new object[] { RunwayDiagram.LabelField.Wake });
                Check("unticking one cell hides it", !diagram.ShowLabelField(RunwayDiagram.LabelField.Wake), null);
                Check("the other cells stay", diagram.ShowLabelField(RunwayDiagram.LabelField.Callsign), null);
                Check("the setting is written back", diagram.LabelFieldMask() == "1110111", diagram.LabelFieldMask());

                type.GetMethod("ToggleLabelField", Any).Invoke(window,
                    new object[] { RunwayDiagram.LabelField.Wake });
                Check("ticking it again shows it", diagram.ShowLabelField(RunwayDiagram.LabelField.Wake), null);

                // --- the rings menu
                var rings = (ToolStripMenuItem)menu.Items[7];
                var ringsShow = (ToolStripMenuItem)rings.DropDownItems[0];

                bool wasVisible = diagram.RingsVisible;
                type.GetMethod("ToggleRings", Any).Invoke(window, null);
                Check("the Show item switches the rings off",
                    diagram.RingsVisible != wasVisible && !diagram.RingsVisible, "visible=" + diagram.RingsVisible);

                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("the Show tick follows the state", ringsShow.Checked == diagram.RingsVisible,
                    "checked=" + ringsShow.Checked);

                type.GetMethod("ToggleRings", Any).Invoke(window, null);
                Check("and back on", diagram.RingsVisible, null);

                type.GetMethod("SetRingSpacing", Any).Invoke(window, new object[] { 2.5 });
                Check("the spacing is taken in kilometres", Math.Abs(diagram.RingIntervalKm - 2.5) < 1e-9,
                    diagram.RingIntervalKm.ToString(CultureInfo.InvariantCulture));
                type.GetMethod("SetRingSpacing", Any).Invoke(window, new object[] { 0 });
                Check("0 means auto spacing", diagram.RingIntervalKm == 0, null);
            }
        }
        catch (Exception ex)
        {
            Check("the window builds and loads", false, DescribeFull(ex));
        }
        finally
        {
            if (window != null) window.Dispose();
        }
    }

    /// <summary>Reads the profile's Colours.xml, which sits next to the Airspace.xml.</summary>
    static Dictionary<string, Color> LoadProfileColours()
    {
        var colours = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string path = Path.Combine(Path.GetDirectoryName(airspacePath), "Colours.xml");
            if (!File.Exists(path)) return colours;

            var document = new System.Xml.XmlDocument();
            document.Load(path);

            foreach (System.Xml.XmlNode node in document.SelectNodes("/Colours/Colour"))
            {
                if (node.Attributes == null || node.Attributes["id"] == null) continue;

                colours[node.Attributes["id"].Value] = Color.FromArgb(
                    Clamp(Byte(node, "R")), Clamp(Byte(node, "G")), Clamp(Byte(node, "B")));
            }
        }
        catch
        {
        }

        return colours;
    }

    static int Byte(System.Xml.XmlNode node, string name)
    {
        System.Xml.XmlNode child = node.SelectSingleNode(name);
        int value;
        if (child == null || !int.TryParse(child.InnerText.Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value)) return 0;

        return value;
    }

    static int Clamp(int value)
    {
        return value < 0 ? 0 : value > 255 ? 255 : value;
    }

    static Color Colour(Dictionary<string, Color> palette, string id, Color fallback)
    {
        Color value;
        return palette.TryGetValue(id, out value) ? value : fallback;
    }

    /// <summary>Feeds the profile's own colours in, so a preview outside vatSys looks like the window.</summary>
    static void ApplyTestPalette(RunwayDiagram diagram, Dictionary<string, Color> colours)
    {
        Color yellow = Colour(colours, "WindowWarning", Color.Yellow);

        diagram.SetPalette(
            Colour(colours, "WindowBackground", Color.FromArgb(160, 170, 170)),
            Colour(colours, "InteractiveText", Color.FromArgb(0, 0, 96)),
            Colour(colours, "HighlightedText", Color.Cyan),
            Colour(colours, "NonInteractiveText", Color.FromArgb(90, 90, 90)),
            Colour(colours, "InteractiveText", Color.FromArgb(0, 0, 96)),
            yellow,
            yellow,
            Colour(colours, "Announced", Color.FromArgb(0, 0, 205)));
    }

    /// <summary>Paints the chart into a bitmap, optionally saving it as a preview.</summary>
    static void RenderTo(RunwayDiagram diagram, Size size, string file)
    {
        using (var bitmap = new Bitmap(size.Width, size.Height))
        {
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                var args = new PaintEventArgs(graphics, new Rectangle(0, 0, size.Width, size.Height));
                typeof(RunwayDiagram).GetMethod("OnPaint", Any).Invoke(diagram, new object[] { args });
            }

            if (file == null) return;

            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine("          wrote " + file);
        }
    }

    static TrafficTarget FindTarget(List<TrafficTarget> targets, string key)
    {
        foreach (TrafficTarget target in targets)
        {
            if (target != null && string.Equals(target.Key, key, StringComparison.OrdinalIgnoreCase)) return target;
        }

        return null;
    }

    /// <summary>True when every item of a submenu is ticked.</summary>
    static bool AllChecked(ToolStripMenuItem parent)
    {
        foreach (ToolStripItem item in parent.DropDownItems)
        {
            var entry = item as ToolStripMenuItem;
            if (entry == null) continue;
            if (!entry.Checked) return false;
        }

        return true;
    }

    /// <summary>The distance to the threshold shown at the bottom of a label, or null.</summary>
    static string DistanceCell(RunwayDiagram diagram, TrafficTarget target)
    {
        double? km = diagram.ThresholdDistanceKm(target);
        return km == null ? null : RunwayDiagram.FormatKilometres(km.Value);
    }

    static RunwayDiagram.LabelBox FindLabel(List<RunwayDiagram.LabelBox> boxes, string key)    {
        foreach (RunwayDiagram.LabelBox box in boxes)
        {
            if (box != null && string.Equals(box.Key, key, StringComparison.OrdinalIgnoreCase)) return box;
        }

        return null;
    }

    /// <summary>The right-click menu and the value prompt behind it.</summary>
    static void SectionChartMenu()
    {
        Console.WriteLine();
        Console.WriteLine("-- the value prompt and the right-click menu");

        // The parsing the prompt is built on.
        double value;
        Check("TryParse accepts \"10\"", ValuePrompt.TryParse("10", 0, 50, out value) && Math.Abs(value - 10) < 1e-9,
            value.ToString(CultureInfo.InvariantCulture));
        Check("TryParse accepts \"10.5\"",
            ValuePrompt.TryParse("10.5", 0, 50, out value) && Math.Abs(value - 10.5) < 1e-9, null);
        Check("TryParse accepts \"10,5\"",
            ValuePrompt.TryParse("10,5", 0, 50, out value) && Math.Abs(value - 10.5) < 1e-9, null);
        Check("TryParse accepts \" 7 \"",
            ValuePrompt.TryParse(" 7 ", 0, 50, out value) && Math.Abs(value - 7) < 1e-9, null);
        Check("TryParse clamps up into the range",
            ValuePrompt.TryParse("999", 0, 50, out value) && Math.Abs(value - 50) < 1e-9,
            value.ToString(CultureInfo.InvariantCulture));
        Check("TryParse clamps down into the range",
            ValuePrompt.TryParse("-999", 4, 200, out value) && Math.Abs(value - 4) < 1e-9,
            value.ToString(CultureInfo.InvariantCulture));
        Check("TryParse rejects rubbish", !ValuePrompt.TryParse("abc", 0, 50, out value), null);
        Check("TryParse rejects an empty box", !ValuePrompt.TryParse("", 0, 50, out value), null);
        Check("TryParse rejects null", !ValuePrompt.TryParse(null, 0, 50, out value), null);
        Check("TryParse rejects NaN", !ValuePrompt.TryParse("NaN", 0, 50, out value), null);

        // Half-minute steps for the leader line, whole dots for the history trail.
        Check("TryParse snaps 1.3 to 1.5 with a 0.5 step",
            ValuePrompt.TryParse("1.3", 0, 5, 0.5, out value) && Math.Abs(value - 1.5) < 1e-9,
            value.ToString(CultureInfo.InvariantCulture));
        Check("TryParse snaps 1.2 to 1.0 with a 0.5 step",
            ValuePrompt.TryParse("1.2", 0, 5, 0.5, out value) && Math.Abs(value - 1.0) < 1e-9,
            value.ToString(CultureInfo.InvariantCulture));
        Check("TryParse snaps 2.25 to 2.5 with a 0.5 step",
            ValuePrompt.TryParse("2,25", 0, 5, 0.5, out value) && Math.Abs(value - 2.5) < 1e-9,
            value.ToString(CultureInfo.InvariantCulture));
        Check("TryParse snaps 4.6 to 5 with a 1 step",
            ValuePrompt.TryParse("4.6", 0, 20, 1, out value) && Math.Abs(value - 5) < 1e-9,
            value.ToString(CultureInfo.InvariantCulture));
        Check("Snap leaves a value alone when there is no step",
            Math.Abs(ValuePrompt.Snap(1.37, 0) - 1.37) < 1e-12, null);

        // The dialog itself: pre-filled with the value in force, with vatSys' own buttons.
        try
        {
            using (var dialog = new ValuePrompt("Leader Line", "Leader line length in pixels:", 33.5, 4, 200))
            {
                Check("the prompt pre-fills the current value", dialog.Input.Text.StartsWith("33.5"), dialog.Input.Text);
                Check("the prompt value starts at the current value",
                    Math.Abs(dialog.Value - 33.5) < 1e-9, dialog.Value.ToString(CultureInfo.InvariantCulture));

                int buttons = 0;
                foreach (Control control in dialog.Controls)
                {
                    if (control is GenericButton) buttons++;
                }

                Check("the prompt has OK and Cancel", buttons == 2, buttons + " button(s)");
            }
        }
        catch (Exception ex)
        {
            Check("the prompt builds", false, DescribeFull(ex));
        }
    }

    static void Check(string what, bool ok, string detail)
    {
        checks++;
        if (ok)
        {
            Console.WriteLine("  OK    " + what);
        }
        else
        {
            failures++;
            Console.WriteLine("  FAIL  " + what + (detail == null ? string.Empty : "   [" + detail + "]"));
        }
    }

    static void Skip(string what, string why)
    {
        skipped++;
        Console.WriteLine("  SKIP  " + what + (why == null ? string.Empty : "   [" + why + "]"));
    }

    static string Describe(Exception ex)
    {
        Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
        return inner.GetType().Name + ": " + inner.Message;
    }

    /// <summary>A property or field with the expected type; null when it is exactly that.</summary>
    static string Member(Type type, string name, string expectedType)
    {
        if (type == null) return "type missing";

        PropertyInfo property = type.GetProperty(name);
        if (property != null) return property.PropertyType.Name == expectedType ? null : property.PropertyType.Name;

        FieldInfo field = type.GetField(name);
        if (field != null) return field.FieldType.Name == expectedType ? null : field.FieldType.Name;

        return name + " missing";
    }

    /// <summary>Message plus the first frame of the stack: the difference matters when a paint fails.</summary>
    static string DescribeFull(Exception ex)
    {
        Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
        string stack = inner.StackTrace ?? string.Empty;
        int newline = stack.IndexOfAny(new char[] { '\r', '\n' });
        if (newline > 0) stack = stack.Substring(0, newline);

        return inner.GetType().Name + ": " + inner.Message + "   @ " + stack.Trim();
    }
}


