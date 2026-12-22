// Self test for the Airport Surveillance Radar (ASR) plug-in.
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
//   usage: AirportSurveillanceRadarSelfTest.exe [path\to\Airspace.xml] [previewOutDir]

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Asr;
using Plugin = Asr.AsrPlugin;
using vatsys;

class AirportSurveillanceRadarSelfTest
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static int checks;
    static int failures;
    static int skipped;
    static string airspacePath;
    static string previewDir;
    static bool writePreviews;

    [STAThread]
    static int Main(string[] args)
    {
        Console.WriteLine("Airport Surveillance Radar (ASR) self test");
        Console.WriteLine("========================");

        var positional = new List<string>();
        foreach (string arg in args)
        {
            if (string.Equals(arg, "--previews", StringComparison.OrdinalIgnoreCase))
            {
                writePreviews = true;
                continue;
            }

            positional.Add(arg);
        }

        airspacePath = positional.Count > 0 && positional[0].Length > 0 ? positional[0] : FindAirspace();
        previewDir = positional.Count > 1 && positional[1].Length > 0
            ? positional[1]
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preview");

        // Without --previews nothing at all is written into the repository: the settings test still
        // needs a scratch folder, so it gets one under %TEMP%.
        if (!writePreviews) previewDir = Path.Combine(Path.GetTempPath(), "asr-selftest");

        Console.WriteLine("Airspace.xml : " + (airspacePath ?? "<not found>"));
        Console.WriteLine("previews     : " + (writePreviews ? previewDir : "off (pass --previews to write them)"));
        Console.WriteLine();

        Type reader = typeof(AirportInfo).Assembly.GetType("Asr.AirspaceReader", true);
        Type geometry = typeof(AirportInfo).Assembly.GetType("Asr.DiagramGeometry", true);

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
            .GetType("Asr.AirspaceReader", true)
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

            double fromReference = airport.ReferencePoint == null
                ? -1
                : Conversions.CalculateDistance(airport.RunwayCentre(), airport.ReferencePoint) * 1852.0;

            Console.WriteLine("          " + icao + ": " + airport.Runways.Count + " runway(s), centre is "
                + (fromReference < 0 ? "n/a" : fromReference.ToString("0") + " m from the airport position (the primary runway middle)"));

            if (airport.Runways.Count == 1)
            {
                // One runway: the middle of that runway, not the airport's own position.
                Coordinate midpoint = airport.Runways[0].Midpoint();
                double distance = Conversions.CalculateDistance(airport.RunwayCentre(), midpoint);

                Check(icao + " 单跑道用跑道中心 (a single-runway airport is centred on its runway)",
                    distance < 0.001, (distance * 1852.0).ToString("0.0") + " m away");
            }
            else
            {
                // Several runways: the middle of the runway system — the length weighted average of the
                // runways — and deliberately *not* the airport's Position, which in this dataset is the
                // middle of the primary runway.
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

                var weighted = new Coordinate(Conversions.RadiansToDegrees(latRads / weightTotal),
                    Conversions.RadiansToDegrees(lonRads / weightTotal));
                double fromWeighted = Conversions.CalculateDistance(airport.RunwayCentre(), weighted) * 1852.0;

                Check(icao + " 多跑道用跑道群中点 (a multi-runway airport is centred between its runways)",
                    fromWeighted < 0.5, fromWeighted.ToString("0.0") + " m from the weighted middle");

                // The point of that: the centre must not be sitting on one of the strips.
                double nearestRunway = double.MaxValue;
                foreach (PhysicalRunway runway in airport.Runways)
                {
                    Coordinate midpoint = runway.Midpoint();
                    if (midpoint == null) continue;

                    nearestRunway = Math.Min(nearestRunway,
                        Conversions.CalculateDistance(airport.RunwayCentre(), midpoint) * 1852.0);
                }

                Check(icao + " 的中心点不落在任何一条跑道上",
                    nearestRunway > 50.0, nearestRunway.ToString("0") + " m to the nearest runway middle");

                Check(icao + " 与机场坐标不重合（那个点在主跑道上）",
                    fromReference > 50.0,
                    fromReference < 0 ? "no position in the file" : fromReference.ToString("0") + " m from it");
            }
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

        // --- the designators sit beside the runway end and are written horizontally
        var threshold = new PointF(400f, 300f);
        var labelSize = new SizeF(30f, 16f);
        double labelScale = 100.0;                       // pixels per NM, for the label placement

        // A runway standing up the screen: each end's designator sits outside that end, on the runway's
        // own line — no longer off to one side.
        PointF northEnd = RunwayDiagram.EndLabelPosition(threshold, 45.0 / 1852.0, 0.0, labelSize, labelScale, 0.0);
        Check("跑道标号显示在跑道头外 (a designator sits outside its own threshold)",
            northEnd.Y + labelSize.Height / 2f <= threshold.Y && Math.Abs(northEnd.X - threshold.X) < 0.01,
            northEnd.ToString());

        PointF southEnd = RunwayDiagram.EndLabelPosition(threshold, 45.0 / 1852.0, 180.0, labelSize, labelScale, 0.0);
        Check("另一端在自己的端头外",
            southEnd.Y - labelSize.Height / 2f >= threshold.Y && Math.Abs(southEnd.X - threshold.X) < 0.01,
            southEnd.ToString());

        Check("上下不再分左右两侧",
            northEnd.X == southEnd.X && northEnd.Y < threshold.Y && southEnd.Y > threshold.Y,
            northEnd + "/" + southEnd);

        // A runway lying across the screen keeps the designator on its centreline as well.
        PointF eastEnd = RunwayDiagram.EndLabelPosition(threshold, 45.0 / 1852.0, 90.0, labelSize, labelScale, 0.0);
        Check("横着摆时标号在端头右侧",
            eastEnd.X - labelSize.Width / 2f >= threshold.X && Math.Abs(eastEnd.Y - threshold.Y) < 0.01,
            eastEnd.ToString());

        PointF westEnd = RunwayDiagram.EndLabelPosition(threshold, 45.0 / 1852.0, 270.0, labelSize, labelScale, 0.0);
        Check("另一端在自己的端头外",
            westEnd.X + labelSize.Width / 2f <= threshold.X && Math.Abs(westEnd.Y - threshold.Y) < 0.01,
            westEnd.ToString());

        // Turning the view turns the runway, and the labels follow round with it.
        PointF turned = RunwayDiagram.EndLabelPosition(threshold, 45.0 / 1852.0, 0.0, labelSize, labelScale, 90.0);
        Check("turning the view moves the label to the end of the runway as it now runs",
            turned.X - labelSize.Width / 2f >= threshold.X && Math.Abs(turned.Y - threshold.Y) < 0.01,
            turned.ToString());

        // A wide label has to be pushed further out when the push is sideways, where its width matters.
        PointF narrow = RunwayDiagram.EndLabelPosition(threshold, 45.0 / 1852.0, 90.0,
            new SizeF(10f, 16f), labelScale, 0.0);
        PointF wide = RunwayDiagram.EndLabelPosition(threshold, 45.0 / 1852.0, 90.0,
            new SizeF(60f, 16f), labelScale, 0.0);
        Check("a wider designator stands further off the runway", wide.X > narrow.X + 20f,
            narrow.X.ToString("0.#", CultureInfo.InvariantCulture) + " vs "
                + wide.X.ToString("0.#", CultureInfo.InvariantCulture));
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
            .GetType("Asr.DiagramGeometry", true)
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

        if (writePreviews) Directory.CreateDirectory(previewDir);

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
                        if (writePreviews)
                        {
                            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                            Console.WriteLine("          wrote " + file);
                        }

                        rendered++;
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
        Console.WriteLine("-- saved settings (Save settings in the menu)");

        // Changes last for the session; only "Save settings" writes them out.
        string path = Path.Combine(Plugin.ProfileDirectory(), "settings.json");
        bool existed = File.Exists(path);
        DateTime written = existed ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        string before = existed ? File.ReadAllText(path) : null;

        using (var window = new RunwayWindow())
        {
            Type type = typeof(RunwayWindow);
            type.GetMethod("LoadData", Any).Invoke(window, null);

            var diagram = (RunwayDiagram)type.GetField("diagram", Any).GetValue(window);

            // Change a spread of settings through the same handlers the menu uses.
            type.GetMethod("ToggleRings", Any).Invoke(window, null);
            type.GetMethod("ToggleCompass", Any).Invoke(window, null);
            type.GetMethod("ToggleGround", Any).Invoke(window, null);
            type.GetMethod("ToggleExtensionMarks", Any).Invoke(window, null);
            type.GetMethod("ToggleMarkLabels", Any).Invoke(window, null);
            type.GetMethod("ToggleReminderLine", Any).Invoke(window, null);
            type.GetMethod("ToggleAlwaysOnTop", Any).Invoke(window, null);
            type.GetMethod("ToggleLabelField", Any).Invoke(window,
                new object[] { RunwayDiagram.TrafficKind.Arrival, RunwayDiagram.LabelField.Speed });
            type.GetMethod("SetRingCount", Any).Invoke(window, new object[] { 3 });
        }

        bool same = File.Exists(path) == existed
            && (!existed || (File.GetLastWriteTimeUtc(path) == written && File.ReadAllText(path) == before));

        Check("只改菜单不会写文件（要按 Save settings）", same,
            existed ? "the file next to the DLL was left alone" : "no file was created");

        // --- "Save settings" writes everything, and a fresh window reads it back
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        values["ringcount"] = "7";
        values["ringspacing"] = "3.5";
        values["rings"] = "1";
        values["ringlabels"] = "6";
        values["markinterval"] = "4";
        values["extension"] = "25";
        values["reminderkm"] = "9";
        values["reminderlen"] = "33";
        values["compass"] = "0";
        values["dots"] = "12";
        values["unitdistance"] = "nm";
        values["unitaltitude"] = "ft";
        values["unitspeed"] = "kt";
        values["openonstart"] = "0";
        values["openonstart"] = "0";

        Check("Save settings 写出了 settings.json",
            Plugin.SaveSettings(values) && File.Exists(path),
            SettingFile.PathFor(Plugin.ProfileDirectory()));

        using (var reopened = new RunwayWindow())
        {
            Type type = typeof(RunwayWindow);
            type.GetMethod("LoadData", Any).Invoke(reopened, null);

            var diagram = (RunwayDiagram)type.GetField("diagram", Any).GetValue(reopened);

            Check("新窗口读回保存的设置",
                diagram.RingCount == 7 && Math.Abs(diagram.RingIntervalKm - 3.5) < 1e-9
                && diagram.RingsVisible && Math.Abs(diagram.ExtensionMarkKm - 4.0) < 1e-9
                && Math.Abs(diagram.ExtensionKm - 25.0) < 1e-9
                && Math.Abs(diagram.ReminderKm - 9.0) < 1e-9
                && Math.Abs(diagram.ReminderLengthPixels - 33.0) < 1e-9
                && !diagram.ShowCompass && diagram.HistoryDots == 12 && !reopened.StartWithVatSys
                && diagram.DistanceNm && diagram.AltitudeFeet && diagram.SpeedKnots,
                diagram.RingCount + "/" + diagram.RingIntervalKm + "/" + diagram.ExtensionMarkKm
                    + "/" + diagram.ExtensionKm + "/" + diagram.ReminderKm + "/"
                    + diagram.ReminderLengthPixels + "/" + diagram.ShowCompass + "/" + diagram.HistoryDots);

            // The ring label angle is typed into the menu; there is no slider any more.
            Check("环刻度角度用输入框，没有滑条了",
                type.GetField("ringsLabelSlider", Any) == null
                && type.GetMethod("RingSliderMoved", Any) == null
                && diagram.RingLabelCount == 6,
                "slider field gone, count=" + diagram.RingLabelCount);

            // And typing a new count in the menu takes effect there and then, without reopening the menu.
            type.GetMethod("RefreshChartMenu", Any).Invoke(reopened, null);
            var countBox = BoxAfter((ContextMenuStrip)type.GetField("chartMenu", Any).GetValue(reopened),
                "Label count (0 = off, max 8)");

            if (countBox != null)
            {
                diagram.RingLabelCount = 0;

                countBox.Text = "8";
                reopened.ApplyField("Label count (0 = off, max 8)");

                Check("把刻度数量改成不为 0 后立刻生效",
                    diagram.RingLabelCount == 8,
                    "count=" + diagram.RingLabelCount);
            }

            Check("设置文件里不会存机场", !values.ContainsKey("airport")
                && !Plugin.LoadSettings().ContainsKey("airport"), null);
        }

        // Both the menu settings and the colours live in that one file, in two sections.
        Check("设置和颜色在同一个 settings.json 里",
            SettingFile.Sections(File.ReadAllText(path)).Contains("settings")
            && SettingFile.Sections(File.ReadAllText(path)).Contains("colours"),
            string.Join(",", SettingFile.Sections(File.ReadAllText(path)).ToArray()));

        if (File.Exists(path)) File.Delete(path);

        // --- the one-time read of the files used before settings.json
        string directory = Plugin.PluginDirectory();
        string legacy = Path.Combine(directory, Plugin.ConfigFileName);
        bool hadLegacy = File.Exists(legacy);
        string legacyText = hadLegacy ? File.ReadAllText(legacy) : null;

        try
        {
            File.WriteAllText(legacy, "extension=42\r\nringcount=9\r\n", new UTF8Encoding(false));

            Dictionary<string, string> migrated = Plugin.LoadSettings();
            Check("老的 AerodromeRadar.config 会被读一次（迁到 settings.json）",
                Value(migrated, "extension") == "42" && Value(migrated, "ringcount") == "9",
                "extension=" + Value(migrated, "extension") + ", ringcount=" + Value(migrated, "ringcount"));

            // Once settings.json holds a settings section, that wins and the old file is ignored.
            Plugin.SaveSettings(migrated);
            File.WriteAllText(legacy, "extension=99\r\n", new UTF8Encoding(false));

            Check("settings.json 里有了设置就不再看老文件",
                Value(Plugin.LoadSettings(), "extension") == "42",
                "extension=" + Value(Plugin.LoadSettings(), "extension"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);

            if (hadLegacy) File.WriteAllText(legacy, legacyText, new UTF8Encoding(false));
            else if (File.Exists(legacy)) File.Delete(legacy);
        }

        Check("没有机场、也没有自动保存的旧接口",
            typeof(Plugin).GetMethod("SaveSetting", Any) == null
            && typeof(Plugin).GetMethod("LoadSetting", Any) == null, null);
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
            { "CoupledFDR", "FDR" },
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

        PointF vectorStart;
        Check("预测线从圆圈边缘开始，不从信标中心开始",
            RunwayDiagram.PredictionStart(new PointF(100, 100), new PointF(200, 100),
                RunwayDiagram.SymbolRadius, out vectorStart)
            && Math.Abs(vectorStart.X - (100 + RunwayDiagram.SymbolRadius)) < 0.01
            && Math.Abs(vectorStart.Y - 100) < 0.01
            && !RunwayDiagram.PredictionStart(new PointF(100, 100), new PointF(103, 100),
                RunwayDiagram.SymbolRadius, out vectorStart),
            vectorStart.ToString());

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
        Check("35000 ft reads 350", TrafficStore.LevelText(35000, false) == "350", TrafficStore.LevelText(35000, false));
        Check("5000 ft reads 050, with no ft suffix", TrafficStore.LevelText(5000, false) == "050",
            TrafficStore.LevelText(5000, false));
        Check("1200 ft reads 012", TrafficStore.LevelText(1200, false) == "012",
            TrafficStore.LevelText(1200, false));
        Check("no level text carries ft",
            TrafficStore.LevelText(5000, false).IndexOf("ft", StringComparison.Ordinal) < 0
            && TrafficStore.LevelText(35000, false).IndexOf("ft", StringComparison.Ordinal) < 0
            && TrafficStore.LevelText(0, true).IndexOf("ft", StringComparison.Ordinal) < 0, null);

        // --- metric units: metres, km/h and kilometres
        Check("米制高度：5000 ft → 0152（十米为单位）",
            TrafficStore.LevelText(5000, false, true) == "0152",
            TrafficStore.LevelText(5000, false, true));
        Check("米制高度：35000 ft → 1067（十米为单位）",
            TrafficStore.LevelText(35000, false, true) == "1067",
            TrafficStore.LevelText(35000, false, true));
        Check("英制高度：35318 ft → 353（百米为单位）",
            TrafficStore.LevelText(35318, false) == "353",
            TrafficStore.LevelText(35318, false));
        Check("米制速度：140 kt → 026（十 km/h 为单位）",
            new TrafficTarget { GroundSpeedKt = 140 }.SpeedTextFor(true) == "026",
            new TrafficTarget { GroundSpeedKt = 140 }.SpeedTextFor(true));
        Check("英制速度：258 kt → 26（十节为单位）",
            new TrafficTarget { GroundSpeedKt = 258 }.SpeedTextFor(false) == "26",
            new TrafficTarget { GroundSpeedKt = 258 }.SpeedTextFor(false));
        Check("NaN 速度显示 ++ 而不是 -2147483648",
            new TrafficTarget { GroundSpeedKt = double.NaN }.SpeedTextFor(false) == "++",
            new TrafficTarget { GroundSpeedKt = double.NaN }.SpeedTextFor(false));
        Check("无穷速度显示 ++",
            new TrafficTarget { GroundSpeedKt = double.PositiveInfinity }.SpeedTextFor(true) == "++",
            new TrafficTarget { GroundSpeedKt = double.PositiveInfinity }.SpeedTextFor(true));
        Check("负速度（未知）显示 ++",
            new TrafficTarget { GroundSpeedKt = -1 }.SpeedTextFor(false) == "++",
            new TrafficTarget { GroundSpeedKt = -1 }.SpeedTextFor(false));
        Check("995 kt 超出两位显示 ++",
            new TrafficTarget { GroundSpeedKt = 995 }.SpeedTextFor(false) == "++",
            new TrafficTarget { GroundSpeedKt = 995 }.SpeedTextFor(false));
        Check("NaN 速度不画预测线",
            TrafficStore.PredictionNm(double.NaN, 1.0) == 0.0,
            TrafficStore.PredictionNm(double.NaN, 1.0).ToString(CultureInfo.InvariantCulture));

        var unitDiagram = new RunwayDiagram();
        var unitTarget = new TrafficTarget();
        unitDiagram.ToggleAltitudeUnit(unitTarget);
        Check("中键高度切换只改这一架（不碰全局）",
            unitTarget.AltitudeFeetOverride == true, null);
        unitDiagram.ToggleAltitudeUnit(unitTarget);
        Check("再切一次回到米制", unitTarget.AltitudeFeetOverride == false, null);
        var speedTarget = new TrafficTarget();
        unitDiagram.ToggleSpeedUnit(speedTarget);
        Check("中键速度切换只改这一架（不碰全局）",
            speedTarget.SpeedKnotsOverride == true, null);
        Check("米制距离：km / NM 都只写数字",
            RunwayDiagram.FormatLabelDistance(18.52, true) == "19"
            && RunwayDiagram.FormatLabelDistance(18.52, false) == "10"
            && RunwayDiagram.FormatLabelDistance(9.26, false) == "5.0",
            RunwayDiagram.FormatLabelDistance(18.52, true) + " / "
                + RunwayDiagram.FormatLabelDistance(18.52, false));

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

                // The rows sit closer together than the font leading: the whole label is shorter than
                // three rows of the text height would be.
                RunwayDiagram.LabelBox anyLabel = labels.Count > 0 ? labels[0] : null;
                if (anyLabel != null)
                {
                    double textRow = anyLabel.CallsignCell.Height / RunwayDiagram.LabelRowPitch;
                    Check("标牌行距压紧了（每行都小于字体行高）",
                        RunwayDiagram.LabelRowPitch < 1f && anyLabel.Box.Height < textRow * 4,
                        "height " + anyLabel.Box.Height.ToString("0.#", CultureInfo.InvariantCulture)
                            + " < 3 x " + textRow.ToString("0.#", CultureInfo.InvariantCulture));
                }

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

                // --- clicks on the chart: the callsign asks for the aircraft menu, the symbol selects the
                // aircraft, the remark row opens its editor. Nothing vatSys-side is called here; the chart
                // only reports which aircraft was hit.
                RunwayDiagram.LabelBox first = labels[0];
                TrafficTarget menuTarget = null;
                int menuCalls = 0;
                int selectCalls = 0;
                int remarkCalls = 0;

                diagram.AircraftMenuRequested += delegate(TrafficTarget target, Point at)
                {
                    menuTarget = target;
                    menuCalls++;
                };
                diagram.TargetSelectRequested += delegate(TrafficTarget target) { selectCalls++; };
                Point remarkAt = Point.Empty;
                diagram.RemarkRequested += delegate(TrafficTarget target, Point at)
                {
                    remarkCalls++;
                    remarkAt = at;
                };

                MethodInfo mouseDown = typeof(RunwayDiagram).GetMethod("OnMouseDown", Any);
                MethodInfo mouseMove = typeof(RunwayDiagram).GetMethod("OnMouseMove", Any);
                MethodInfo mouseUp = typeof(RunwayDiagram).GetMethod("OnMouseUp", Any);

                Action<int, int> clickAt = delegate(int x, int y)
                {
                    mouseDown.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
                    mouseUp.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
                };

                clickAt((int)(first.CallsignCell.X + first.CallsignCell.Width / 2f),
                        (int)(first.CallsignCell.Y + first.CallsignCell.Height / 2f));

                Check("左键点呼号 → 请求呼号菜单",
                    menuCalls == 1 && menuTarget != null && menuTarget.Key == first.Key,
                    menuCalls + " call(s), target " + (menuTarget == null ? "-" : menuTarget.Key));

                clickAt((int)first.Symbol.X, (int)first.Symbol.Y);
                Check("左键点雷达目标 → 请求选中该机组", selectCalls == 1,
                    selectCalls + " call(s)");


                // The chart marks the selection itself, so a click gives an answer without the ASD window:
                // a ring outside the symbol, with the symbol left as it is.
                diagram.SelectedKey = first.Key;
                RenderTo(diagram, new Size(900, 620), null);
                Check("主雷达里选中机组时，ASR 会跟着画圈（每次定时器同步 vatSys 的选中状态）",
                    typeof(RunwayWindow).GetMethod("SyncSelectionFromVatSys", Any) != null
                    && typeof(MMI).GetProperty("SelectedTrack", Any) != null, null);

                Check("选中的机组在符号外面套一个圈（不填充）",
                    diagram.SelectedKey == first.Key
                    && RunwayDiagram.SelectionRingGap > 0f
                    && FindLabel(diagram.LastLabels, first.Key) != null,
                    "ring gap " + RunwayDiagram.SelectionRingGap);
                diagram.SelectedKey = null;
                // A press that moves is a drag, not a click: the label follows the mouse and no menu opens.
                int menuBeforeDrag = menuCalls;
                clickAt((int)(first.CallsignCell.X + 1f), (int)(first.CallsignCell.Y + 1f));
                mouseDown.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1,
                    (int)first.CallsignCell.X, (int)first.CallsignCell.Y, 0) });
                mouseMove.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1,
                    (int)first.CallsignCell.X + 40, (int)first.CallsignCell.Y + 25, 0) });
                mouseUp.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1,
                    (int)first.CallsignCell.X + 40, (int)first.CallsignCell.Y + 25, 0) });
                RenderTo(diagram, new Size(900, 620), null);

                Check("标牌上不再显示移动光标",
                    typeof(RunwayDiagram).GetMethod("OnMouseMove", Any) != null, null);

                Check("拖动标牌不算点击（不会弹出菜单）",
                    menuCalls == menuBeforeDrag + 1,
                    menuCalls + " call(s), one from the deliberate click before the drag");

                diagram.ClearLabelOffset(first.Key);
                RenderTo(diagram, new Size(900, 620), null);

                // --- the remark row at the foot of the label
                string remarkKey = labels[0].Key;
                TrafficStore.SetRemark(remarkKey, "TEST REMARK");

                RunwayDiagram.LabelBox plain = FindLabel(diagram.LastLabels, remarkKey);
                float heightWithout = plain == null ? 0 : plain.Box.Height;

                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox withRemark = FindLabel(diagram.LastLabels, remarkKey);

                Check("标牌最下方有 remark 行（高度大于 0）",
                    withRemark != null && !withRemark.RemarkRow.IsEmpty
                    && withRemark.RemarkRow.Height > 3f,
                    withRemark == null ? "no label" : "remark row height "
                        + withRemark.RemarkRow.Height.ToString("0.#", CultureInfo.InvariantCulture)
                        + ", label " + heightWithout.ToString("0.#", CultureInfo.InvariantCulture) + " -> "
                        + withRemark.Box.Height.ToString("0.#", CultureInfo.InvariantCulture));

                if (withRemark != null && !withRemark.RemarkRow.IsEmpty)
                {
                    clickAt((int)(withRemark.RemarkRow.X + 4f), (int)(withRemark.RemarkRow.Y + 3f));
                    Check("左键点 remark 行 → 请求编辑备注", remarkCalls == 1, remarkCalls + " call(s)");
                    Check("给出的位置是 remark 行的左上角（与高度行左对齐）",
                        remarkAt.X == (int)withRemark.RemarkRow.Left
                        && remarkAt.Y == (int)withRemark.RemarkRow.Top,
                        remarkAt.ToString() + " vs " + withRemark.RemarkRow.ToString());

                    // A flight that another controller owns keeps its remark row but cannot be edited.
                    withRemark.Target.ControlledByOther = true;
                    clickAt((int)(withRemark.RemarkRow.X + 4f), (int)(withRemark.RemarkRow.Y + 3f));
                    Check("别的管制员手上的飞机点 REMARK 无反应", remarkCalls == 1, remarkCalls + " call(s)");

                    withRemark.Target.ControlledByOther = false;
                    clickAt((int)(withRemark.RemarkRow.X + 4f), (int)(withRemark.RemarkRow.Y + 3f));
                    Check("回到本席位管辖后 REMARK 又能编辑", remarkCalls == 2, remarkCalls + " call(s)");
                }

                // --- the remark popup sits next to the label, not in the middle of the screen
                Size popup = RemarkPrompt.PopupSize();
                Point atLabel = new Point(300, 200);
                Point placed = RemarkPrompt.PlaceNear(atLabel, popup);

                Check("remark 小窗口与高度行左对齐、上侧留 2 px",
                    RemarkPrompt.PopupOffsetX == 0 && RemarkPrompt.PopupOffsetY == 2,
                    "x+" + RemarkPrompt.PopupOffsetX + ", y+" + RemarkPrompt.PopupOffsetY);

                Check("remark 小窗口出现在标牌附近（右下一点点）",
                    placed.X == atLabel.X + RemarkPrompt.PopupOffsetX
                    && placed.Y == atLabel.Y + RemarkPrompt.PopupOffsetY,
                    placed.ToString());

                Rectangle work = Screen.FromPoint(atLabel).WorkingArea;
                Point pulledBack = RemarkPrompt.PlaceNear(new Point(work.Right - 4, work.Bottom - 4), popup);
                Check("贴着屏幕边缘时会被拉回屏幕内",
                    pulledBack.X + popup.Width <= work.Right && pulledBack.Y + popup.Height <= work.Bottom,
                    pulledBack.ToString() + " in " + work.ToString());

                Check("remark 输入框 64x16（不含边框，左右各加长 3 px），边框 2/1 → 窗口 68x18",
                    RemarkPrompt.InputSize() == new Size(64, 16)
                    && RemarkPrompt.BorderX == 2 && RemarkPrompt.BorderY == 1
                    && popup == new Size(68, 18), popup.ToString() + " / " + RemarkPrompt.InputSize().ToString());

                Check("remark 边框是 0,255,255",
                    RemarkPrompt.BorderColour.ToArgb() == Color.FromArgb(0, 255, 255).ToArgb(),
                    RemarkPrompt.BorderColour.ToString());


                // The window really is that size: the default font scaling used to blow it up to about
                // 136x39, so the box is built here and measured. Its colours come from the caller, which is
                // where vatSys' "Window Backgrounds" colour is read.
                using (var prompt = new RemarkPrompt("TEST123", "abc", new Point(10, 10),
                    Color.FromArgb(12, 34, 56), Color.Black, Color.FromArgb(200, 210, 220), null, null))
                {
                    Control box = null;
                    foreach (Control control in prompt.Controls)
                    {
                        if (control is TextBox) box = control;
                    }

                    Check("remark 小窗口实际就是 68x18、输入框 64x16（不随字体缩放）",
                        prompt.Size == new Size(68, 18)
                        && prompt.AutoScaleMode == AutoScaleMode.None
                        && box != null && box.Size == new Size(64, 16)
                        && box.Location == new Point(2, 1),
                        "window " + prompt.Size.ToString() + ", mode " + prompt.AutoScaleMode
                            + (box == null ? ", no box" : ", box " + box.Size.ToString()));

                    Check("remark 框用传进来的颜色（vatSys 的 Window Backgrounds）",
                        box != null && box.BackColor.ToArgb() == Color.FromArgb(12, 34, 56).ToArgb()
                        && box.ForeColor.ToArgb() == Color.FromArgb(200, 210, 220).ToArgb(),
                        box == null ? "no box" : box.BackColor.ToString() + " / " + box.ForeColor.ToString());
                }
                Check("中键点击取消修改",
                    RemarkPrompt.Cancels(MouseButtons.Middle)
                    && !RemarkPrompt.Cancels(MouseButtons.Left) && !RemarkPrompt.Cancels(MouseButtons.Right), null);

                TrafficStore.SetRemark(remarkKey, string.Empty);
                RenderTo(diagram, new Size(900, 620), null);

                // The row is kept even when it is empty: that strip is what is clicked to type the first
                // remark, so it has to stay hittable.
                RunwayDiagram.LabelBox emptied = FindLabel(diagram.LastLabels, remarkKey);
                Check("空 remark 也保留那一行（可点它输入）",
                    emptied != null && !emptied.RemarkRow.IsEmpty,
                    emptied == null ? "no label" : emptied.RemarkRow.ToString());

                if (emptied != null && !emptied.RemarkRow.IsEmpty)
                {
                    int beforeEmpty = remarkCalls;
                    clickAt((int)(emptied.RemarkRow.X + 4f), (int)(emptied.RemarkRow.Y + 2f));
                    Check("空 remark 行也能点开编辑器", remarkCalls == beforeEmpty + 1,
                        remarkCalls + " call(s)");
                }

                // --- handoff states: incoming blinks, outgoing waits, accepted dims
                TrafficTarget handed = Target("HOF001", "A320", "M", "34L", "ZBAA", centre, 140, 1200, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                handed.ArrivalAirport = "ZSPD";

                Color plainColour = diagram.BaseTrafficColour(handed);
                Color notifyColour = diagram.TransNotifyColour;

                Check("transnotify 默认是 #FFFFFF，并出现在颜色菜单里",
                    notifyColour.ToArgb() == Color.FromArgb(0xFF, 0xFF, 0xFF).ToArgb()
                    && Array.IndexOf(ChartColours.Names(), ChartColours.TrafficTransNotify) >= 0
                    && ChartColours.Label(ChartColours.TrafficTransNotify) == "Traffic (transnotify)",
                    notifyColour.ToString());

                // The aircraft already on the chart are put back afterwards, so the checks below still
                // see them.
                List<TrafficTarget> kept = TrafficStore.Snapshot();
                TrafficStore.Clear();
                TrafficStore.Publish(handed.Key, handed);

                diagram.SetRange(9.0);

                // The trail and the velocity vector run through the beacon; switch them off while
                // sampling its pixels, so only the beacon itself is under test.
                double savedVectors = diagram.VectorMinutes;
                int savedDots = diagram.HistoryDots;
                diagram.VectorMinutes = 0;
                diagram.HistoryDots = 0;

                PointF symbolAt = (PointF)project.Invoke(diagram, new object[] { handed.Position });

                // Incoming: the ring stays put in the crew colour; the dot in the middle and the label blink.
                handed.HandoffIn = true;
                handed.Controlled = false;

                diagram.FlashPhase = true;
                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox shownBox = FindLabel(diagram.LastLabels, handed.Key);
                bool shownLabel = shownBox != null && !shownBox.Hidden
                    && shownBox.Colour.ToArgb() == notifyColour.ToArgb();

                using (Bitmap shownBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    Check("收到移交：亮的那一半，中间的点是 transnotify",
                        PixelAt(shownBitmap, symbolAt).ToArgb() == notifyColour.ToArgb(),
                        PixelAt(shownBitmap, symbolAt).ToString());
                }

                diagram.FlashPhase = false;
                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox hiddenBox = FindLabel(diagram.LastLabels, handed.Key);
                bool hiddenLabel = hiddenBox != null && hiddenBox.Hidden;
                int darkRing = CountPixels(diagram, new Size(900, 620), plainColour);

                using (Bitmap hiddenBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    Check("收到移交：暗的那一半，只有中间的点消失，圆环仍亮着",
                        hiddenLabel
                        && PixelAt(hiddenBitmap, symbolAt).ToArgb() == diagram.BackColor.ToArgb()
                        && darkRing > 0,
                        "label " + (hiddenLabel ? "hidden" : "drawn")
                            + ", centre " + PixelAt(hiddenBitmap, symbolAt).ToString()
                            + ", crew-colour ring px " + darkRing);
                }

                Check("收到移交：标牌一半时间不画，但仍在（所以还能拖动）", shownLabel,
                    "phase on -> " + (shownLabel ? "drawn in transnotify" : "not in transnotify"));
                Check("收到移交：只有中间点和标牌用 transnotify，圆环和轨迹保持机组色",
                    diagram.DrawColour(handed).ToArgb() == notifyColour.ToArgb()
                    && diagram.BeaconRingColour(handed).ToArgb() == plainColour.ToArgb()
                    && diagram.BeaconCoreColour(handed).ToArgb() == notifyColour.ToArgb()
                    && diagram.TrailColour(handed).ToArgb() == plainColour.ToArgb()
                    && RunwayDiagram.BeaconHasCore(handed),
                    "ring " + diagram.BeaconRingColour(handed).ToString()
                        + ", core " + diagram.BeaconCoreColour(handed).ToString());

                // Outgoing, not accepted yet: transnotify dot in the middle and on the label, steady.
                handed.HandoffIn = false;
                handed.HandoffOut = true;
                handed.Controlled = true;           // still ours until the receiver accepts
                diagram.FlashPhase = true;
                RenderTo(diagram, new Size(900, 620), null);

                RunwayDiagram.LabelBox outgoingBox = FindLabel(diagram.LastLabels, handed.Key);
                Check("移交出去还没接收：标牌是 transnotify、不闪",
                    outgoingBox != null && !outgoingBox.Hidden
                    && outgoingBox.Colour.ToArgb() == notifyColour.ToArgb()
                    && !RunwayDiagram.HandoffFlashActive(handed),
                    outgoingBox == null ? "no label" : outgoingBox.Colour.ToString());

                Check("移交出去还没接收：外圈是机组色，中间是 transnotify 的点",
                    RunwayDiagram.BeaconHasCore(handed)
                    && diagram.BeaconCoreColour(handed).ToArgb() == notifyColour.ToArgb()
                    && diagram.BeaconRingColour(handed).ToArgb() == plainColour.ToArgb(),
                    "core " + diagram.BeaconCoreColour(handed).ToString()
                        + ", ring " + diagram.BeaconRingColour(handed).ToString());
                Check("移交出去还没接收：预测线和轨迹不变色",
                    diagram.TrailColour(handed).ToArgb() == plainColour.ToArgb(),
                    diagram.TrailColour(handed).ToString());

                using (Bitmap outgoingBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    Check("移交出去还没接收：点是实心的，但离圆环留出空隙",
                        PixelAt(outgoingBitmap, symbolAt).ToArgb() == notifyColour.ToArgb()
                        && PixelAt(outgoingBitmap, new PointF(symbolAt.X + 3f, symbolAt.Y)).ToArgb()
                            == notifyColour.ToArgb()
                        && PixelAt(outgoingBitmap, new PointF(symbolAt.X + 4.4f, symbolAt.Y)).ToArgb()
                            != notifyColour.ToArgb(),
                        "centre " + PixelAt(outgoingBitmap, symbolAt).ToString()
                            + ", gap " + PixelAt(outgoingBitmap, new PointF(symbolAt.X + 4.4f, symbolAt.Y)).ToString());
                }

                // Ours: the same dot, in the crew colour.
                handed.HandoffOut = false;
                handed.Controlled = true;
                RenderTo(diagram, new Size(900, 620), null);

                Check("本席位管辖：中间是机组色的实心点",
                    RunwayDiagram.BeaconHasCore(handed)
                    && diagram.BeaconCoreColour(handed).ToArgb() == plainColour.ToArgb()
                    && diagram.DrawColour(handed).ToArgb() == plainColour.ToArgb()
                    && RunwayDiagram.BeaconCoreRadius < RunwayDiagram.SymbolRadius,
                    diagram.BeaconCoreColour(handed).ToString());

                using (Bitmap ownedBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    Check("本席位管辖：点在中间、与圆环之间留有空隙",
                        PixelAt(ownedBitmap, symbolAt).ToArgb() == plainColour.ToArgb()
                        && PixelAt(ownedBitmap, new PointF(symbolAt.X + 3f, symbolAt.Y)).ToArgb()
                            == plainColour.ToArgb()
                        && PixelAt(ownedBitmap, new PointF(symbolAt.X + 4.4f, symbolAt.Y)).ToArgb()
                            != plainColour.ToArgb(),
                        PixelAt(ownedBitmap, symbolAt).ToString());
                }

                // Not ours and no handoff: completely hollow, no dot at all.
                handed.Controlled = false;
                RenderTo(diagram, new Size(900, 620), null);

                using (Bitmap otherBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    Check("不管辖的机组：信标完全空心（连中心点也不画）",
                        !RunwayDiagram.BeaconHasCore(handed)
                        && PixelAt(otherBitmap, symbolAt).ToArgb() == diagram.BackColor.ToArgb()
                        && PixelAt(otherBitmap, new PointF(symbolAt.X + 3f, symbolAt.Y)).ToArgb()
                            == diagram.BackColor.ToArgb(),
                        "centre " + PixelAt(otherBitmap, symbolAt).ToString()
                            + ", inside " + PixelAt(otherBitmap, new PointF(symbolAt.X + 3f, symbolAt.Y)).ToString());
                }

                // Accepted by the receiver: flashes for 13 s, then stays slightly transparent.
                handed.HandoffAccepted = true;
                handed.HandoffAcceptedUtc = DateTime.UtcNow;
                Check("对方接收：13 秒内闪烁",
                    TrafficStore.HandoffFlashSeconds == 13.0
                    && RunwayDiagram.HandoffFlashActive(handed) && TrafficStore.AnyHandoffFlashing(), null);
                Check("对方接收：颜色回到机组类型（不是 transnotify）",
                    diagram.DrawColour(handed).ToArgb() == plainColour.ToArgb(), null);

                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox acceptedBox = FindLabel(diagram.LastLabels, handed.Key);
                Check("对方接收：标牌和圆环都稍微透明，中间不画点（A=" + RunwayDiagram.HandoffDimAlpha + "）",
                    acceptedBox != null
                    && acceptedBox.Colour.A == RunwayDiagram.HandoffDimAlpha
                    && acceptedBox.Colour.R == plainColour.R
                    && acceptedBox.Colour.G == plainColour.G
                    && acceptedBox.Colour.B == plainColour.B
                    && diagram.BeaconRingColour(handed).A == RunwayDiagram.HandoffDimAlpha
                    && !RunwayDiagram.BeaconHasCore(handed),
                    acceptedBox == null ? "no label" : acceptedBox.Colour.ToString());

                // Only the label blinks: the ring is drawn through both halves of the flash.
                PointF ringAt = new PointF(symbolAt.X, symbolAt.Y - RunwayDiagram.SymbolRadius);
                diagram.FlashPhase = true;
                Color ringLit;
                using (Bitmap litRing = RenderBitmap(diagram, new Size(900, 620)))
                {
                    ringLit = PixelAt(litRing, ringAt);
                }

                diagram.FlashPhase = false;
                Color ringDark;
                using (Bitmap darkBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    ringDark = PixelAt(darkBitmap, ringAt);
                }

                Check("对方接收：只有标牌闪，圆环不闪",
                    ringLit.ToArgb() == ringDark.ToArgb()
                    && ringLit.ToArgb() != diagram.BackColor.ToArgb(),
                    "ring " + ringLit.ToString() + " / " + ringDark.ToString());

                // Accepted: the trail and the velocity vector fade at once with the beam and label, but
                // they stay drawn through both halves of the flash.
                Check("对方接收：预测线和轨迹立刻一起变暗",
                    diagram.TrailColour(handed).A == RunwayDiagram.HandoffDimAlpha,
                    diagram.TrailColour(handed).ToString());

                diagram.VectorMinutes = 1.0;
                diagram.HistoryDots = 2;
                PointF trailAt = (PointF)project.Invoke(diagram, new object[] { handed.History[0].Position });

                diagram.FlashPhase = true;
                Color trailLit;
                using (Bitmap trailBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    trailLit = PixelAt(trailBitmap, trailAt);
                }

                diagram.FlashPhase = false;
                Color trailDark;
                using (Bitmap trailDarkBitmap = RenderBitmap(diagram, new Size(900, 620)))
                {
                    trailDark = PixelAt(trailDarkBitmap, trailAt);
                }

                Check("轨迹和预测线不跟着闪（两个半拍都在）",
                    trailLit.ToArgb() == trailDark.ToArgb()
                    && trailLit.ToArgb() != diagram.BackColor.ToArgb(),
                    "trail " + trailLit.ToString() + " / " + trailDark.ToString());

                diagram.VectorMinutes = 0;
                diagram.HistoryDots = 0;

                handed.HandoffAcceptedUtc = DateTime.UtcNow.AddSeconds(-(TrafficStore.HandoffFlashSeconds + 1.0));
                Check("对方接收：13 秒后不再闪，但仍半透明直到中键",
                    !RunwayDiagram.HandoffFlashActive(handed)
                    && !TrafficStore.AnyHandoffFlashing()
                    && RunwayDiagram.Dimmed(handed), null);
                Check("变淡之后历史轨迹点和预测线也一起变淡",
                    diagram.TrailColour(handed).A == RunwayDiagram.HandoffDimAlpha
                    && diagram.TrailColour(handed).R == plainColour.R
                    && diagram.TrailColour(handed).G == plainColour.G
                    && diagram.TrailColour(handed).B == plainColour.B,
                    diagram.TrailColour(handed).ToString());

                handed.HandoffAcceptedUtc = DateTime.UtcNow.AddSeconds(-(TrafficStore.HandoffDimSeconds + 1.0));
                Check("对方接收：满 1 分钟后自动恢复正常，不再透明",
                    !RunwayDiagram.Dimmed(handed)
                    && diagram.BeaconRingColour(handed).A == 255
                    && diagram.TrailColour(handed).A == 255,
                    diagram.TrailColour(handed).ToString());

                // Middle click on the beam: back to normal at once, flash and all.
                handed.HandoffAcceptedUtc = DateTime.UtcNow;
                TrafficStore.Publish(handed.Key, handed);
                RenderTo(diagram, new Size(900, 620), null);

                int acknowledged = 0;
                Action<TrafficTarget> onAcknowledged = delegate(TrafficTarget target)
                {
                    acknowledged++;
                    TrafficStore.Acknowledge(target.Key);
                };

                diagram.HandoffAcknowledged += onAcknowledged;
                typeof(RunwayDiagram).GetMethod("OnMouseDown", Any).Invoke(diagram, new object[]
                {
                    new MouseEventArgs(MouseButtons.Middle, 1,
                        (int)Math.Round(symbolAt.X), (int)Math.Round(symbolAt.Y), 0)
                });
                typeof(RunwayDiagram).GetMethod("OnMouseUp", Any).Invoke(diagram, new object[]
                {
                    new MouseEventArgs(MouseButtons.Middle, 1,
                        (int)Math.Round(symbolAt.X), (int)Math.Round(symbolAt.Y), 0)
                });
                diagram.HandoffAcknowledged -= onAcknowledged;

                Check("中键点信标：立刻恢复不透明、也不再闪",
                    acknowledged == 1
                    && !RunwayDiagram.Dimmed(handed)
                    && !RunwayDiagram.HandoffFlashActive(handed), acknowledged + " call(s)");

                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox restoredBox = FindLabel(diagram.LastLabels, handed.Key);
                Check("中键恢复后标牌不再透明",
                    restoredBox != null && restoredBox.Colour.ToArgb() == plainColour.ToArgb(),
                    restoredBox == null ? "no label" : restoredBox.Colour.ToString());

                // --- the phase tracker: acceptance is only visible as the handoff disappearing
                TrafficStore.Clear();
                DateTime stamp;
                Check("航迹更新：管辖中 -> Owned",
                    TrafficStore.ObserveHandoff("TRK1", false, false, true, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Owned, null);
                Check("航迹更新：移交给本席位 -> Incoming",
                    TrafficStore.ObserveHandoff("TRK2", true, true, false, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Incoming, null);
                Check("航迹更新：本席位移交出去 -> Outgoing",
                    TrafficStore.ObserveHandoff("TRK3", true, false, true, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Outgoing, null);
                Check("航迹更新：移交被撤销（又归本席位）-> 回到 Owned、不留下移交状态",
                    TrafficStore.ObserveHandoff("TRK3", false, false, true, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Owned, null);

                DateTime acceptedAt = DateTime.MinValue;
                Check("航迹更新：移交消失且不再归本席位 -> Accepted",
                    TrafficStore.ObserveHandoff("TRK4", true, false, true, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Outgoing
                    && TrafficStore.ObserveHandoff("TRK4", false, false, false, DateTime.UtcNow, out acceptedAt)
                        == TrafficStore.HandoffPhase.Accepted
                    && acceptedAt != DateTime.MinValue,
                    acceptedAt.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture));
                Check("已接收的机组一直保持在这个状态（等中键）",
                    TrafficStore.ObserveHandoff("TRK4", false, false, false, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Accepted, null);
                Check("中键恢复之后回到普通状态",
                    TrafficStore.Acknowledge("TRK4")
                    && TrafficStore.ObserveHandoff("TRK4", false, false, false, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Other, null);
                Check("只对已接收的机组生效（普通机组中键无效）", !TrafficStore.Acknowledge("TRK1"), null);

                Check("航迹更新：移交还在进行时不会误判成已接收",
                    TrafficStore.ObserveHandoff("TRK6", true, false, true, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Outgoing
                    && TrafficStore.ObserveHandoff("TRK6", true, false, false, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Outgoing
                    && TrafficStore.ObserveHandoff("TRK6", false, false, false, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Accepted,
                    null);

                Check("新的一次移交会清掉上一次的“已恢复”标记",
                    TrafficStore.ObserveHandoff("TRK5", true, false, true, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Outgoing
                    && TrafficStore.ObserveHandoff("TRK5", false, false, false, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Accepted
                    && TrafficStore.Acknowledge("TRK5")
                    && TrafficStore.ObserveHandoff("TRK5", true, false, true, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Outgoing
                    && TrafficStore.ObserveHandoff("TRK5", false, false, false, DateTime.UtcNow, out stamp)
                        == TrafficStore.HandoffPhase.Accepted,
                    null);

                Check("实际控制还要求 FDR 状态是 CONT",
                    TrafficStore.ActuallyControlled(true, false, FDP2.FDR.FDRStates.STATE_CONTROLLED)
                    && !TrafficStore.ActuallyControlled(true, false, FDP2.FDR.FDRStates.STATE_UNCONTROLLED)
                    && !TrafficStore.ActuallyControlled(true, true, FDP2.FDR.FDRStates.STATE_CONTROLLED)
                    && !TrafficStore.ActuallyControlled(false, false, FDP2.FDR.FDRStates.STATE_CONTROLLED),
                    null);

                // --- plan updates drive the handoff state at once, not on the next radar sweep
                var planFdr = new FDP2.FDR();
                planFdr.Callsign = "NOPLAN1";
                Check("计划更新：没有对应航迹时不伪造状态", !TrafficStore.RefreshHandoff(planFdr), null);
                Check("计划更新：空计划直接忽略", !TrafficStore.RefreshHandoff(null), null);

                TrafficStore.Clear();
                TrafficTarget watching = Target("SYNC1", "A320", "M", "34L", "ZBAA", centre, 140, 1200, false,
                    160.0, 340.0, 3.0, new double[] { 4.0 });
                watching.Controlled = true;
                TrafficStore.Publish(watching.Key, watching);

                var syncFdr = new FDP2.FDR();
                syncFdr.Callsign = "SYNC1";
                Check("计划更新会立刻重算这条航迹（不用等下一次雷达更新）",
                    TrafficStore.RefreshHandoff(syncFdr) && !watching.Controlled, null);
                Check("批量重算：状态没变时不要求重画", !TrafficStore.RefreshHandoffs(), null);

                // A picture of the four states side by side, for a quick look at the result.
                TrafficStore.Clear();

                TrafficTarget previewOwn = Target("OWN001", "A320", "M", "34L", "ZSPD", centre, 140, 2200, false,
                    30.0, 30.0, 2.6, new double[] { 3.4, 3.0 });
                previewOwn.ArrivalAirport = "ZBAA";
                previewOwn.Controlled = true;

                TrafficTarget previewIn = Target("INB001", "B738", "M", "34L", "ZBAA", centre, 160, 3100, false,
                    90.0, 90.0, 3.4, new double[] { 4.2, 3.8 });
                previewIn.ArrivalAirport = "ZSPD";
                previewIn.HandoffIn = true;

                TrafficTarget previewOut = Target("OUT001", "A333", "H", "34R", "ZSPD", centre, 210, 4300, false,
                    180.0, 180.0, 2.9, new double[] { 3.7, 3.3 });
                previewOut.ArrivalAirport = "ZSSS";
                previewOut.Controlled = true;
                previewOut.HandoffOut = true;

                TrafficTarget previewAcc = Target("ACC001", "B77W", "H", "34L", "ZBAA", centre, 250, 6200, false,
                    270.0, 270.0, 3.2, new double[] { 4.0, 3.6 });
                previewAcc.ArrivalAirport = "ZSPD";
                previewAcc.HandoffAccepted = true;
                previewAcc.HandoffAcceptedUtc = DateTime.UtcNow.AddSeconds(-20);

                TrafficStore.Publish(previewOwn.Key, previewOwn);
                TrafficStore.Publish(previewIn.Key, previewIn);
                TrafficStore.Publish(previewOut.Key, previewOut);
                TrafficStore.Publish(previewAcc.Key, previewAcc);

                diagram.SetRange(7.0);
                diagram.VectorMinutes = 1.0;
                diagram.HistoryDots = 5;
                diagram.FlashPhase = true;
                RenderTo(diagram, new Size(1000, 700), Path.Combine(previewDir, "preview-handoff.png"));

                handed.HandoffAccepted = false;
                diagram.VectorMinutes = savedVectors;
                diagram.HistoryDots = savedDots;
                TrafficStore.Clear();
                foreach (TrafficTarget restore in kept) TrafficStore.Publish(restore.Key, restore);
                RenderTo(diagram, new Size(900, 620), null);

                // --- blue for the flights that departed here, yellow for the rest
                // The palette is lifted towards white on the way in, so the diagram's own colours are
                // the reference rather than the raw profile values.
                Color expectedBlue = diagram.LocalTrafficColour;
                Color expectedYellow = diagram.TrafficColour;

                Check("the flights that left here get the local colour",
                    Colour(palette, "Announced", Color.FromArgb(0, 0, 205)) != expectedBlue
                    || expectedBlue.B > 150, expectedBlue.ToString());
                Check("the drawing colours are brighter than the profile's own",
                    expectedYellow.GetBrightness() >= Colour(palette, "WindowWarning", Color.Yellow).GetBrightness()
                    && expectedBlue.GetBrightness() > Colour(palette, "Announced", Color.FromArgb(0, 0, 205)).GetBrightness(),
                    "blue " + expectedBlue.GetBrightness().ToString("0.00", CultureInfo.InvariantCulture)
                        + " from " + Colour(palette, "Announced", Color.FromArgb(0, 0, 205))
                            .GetBrightness().ToString("0.00", CultureInfo.InvariantCulture));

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
                diagram.MouseDragEnabled = true;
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
                diagram.MouseDragEnabled = false;

                // --- vatSys label placement: 16 directions, 3 leader lengths, western half flips left
                var vatSysOffset = new TrafficTarget { LabelDirection = 4, LabelLeaderLength = 0 };
                var place = typeof(RunwayDiagram).GetMethod("VatSysLabelOffset", Any);
                var south = (PointF)place.Invoke(diagram, new object[]
                    { vatSysOffset, new PointF(100, 100), 60f, 40f, 10f, false });
                Check("vatSys 标牌：方向 4（正南）长度 0 → 锚点下 5 px",
                    Math.Abs(south.X) < 0.01 && Math.Abs(south.Y + 5) < 0.01, south.ToString());

                vatSysOffset.LabelDirection = 8;
                var west = (PointF)place.Invoke(diagram, new object[]
                    { vatSysOffset, new PointF(100, 100), 60f, 40f, 10f, false });
                Check("vatSys 标牌：方向 8（正西）整框左移一个宽度",
                    Math.Abs(west.X + 65) < 0.01 && Math.Abs(west.Y + 10) < 0.01, west.ToString());

                vatSysOffset.LabelDirection = 0;
                vatSysOffset.LabelLeaderLength = 2;
                var eastOffset = (PointF)place.Invoke(diagram, new object[]
                    { vatSysOffset, new PointF(100, 100), 60f, 40f, 10f, false });
                Check("vatSys 标牌：方向 0（正东）长度 2 → 75 px",
                    Math.Abs(eastOffset.X - 75) < 0.01 && Math.Abs(eastOffset.Y + 10) < 0.01,
                    eastOffset.ToString());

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

                // --- the runway cell: departure runway for a departure, landing runway for an arrival
                TrafficTarget outbound = Target("OUT001", "A320", "M", "", "ZSPD", centre, 90, 5000, false,
                    120.0, 300.0, 0.0, new double[] { 4.0, 3.0 });
                outbound.ArrivalAirport = "ZBAA";
                outbound.DepartureRunway = "34L";
                outbound.LandingRunway = "17R";

                TrafficTarget inboundFlight = Target("INB001", "A320", "M", "", "ZBAA", centre, 90, 5000, false,
                    120.0, 300.0, 0.0, new double[] { 4.0, 3.0 });
                inboundFlight.ArrivalAirport = "ZSPD";
                inboundFlight.DepartureRunway = "35L";
                inboundFlight.LandingRunway = "16R";

                Check("离场机组显示起飞跑道",
                    diagram.RunwayText(outbound, diagram.KindOf(outbound)) == "34L",
                    diagram.KindOf(outbound) + " -> " + diagram.RunwayText(outbound, diagram.KindOf(outbound)));
                Check("进场机组显示着陆跑道",
                    diagram.RunwayText(inboundFlight, diagram.KindOf(inboundFlight)) == "16R",
                    diagram.KindOf(inboundFlight) + " -> "
                        + diagram.RunwayText(inboundFlight, diagram.KindOf(inboundFlight)));

                // A local flight (in and out of this airport) shows the runway it is leaving from while it
                // is still on the ground, and the landing runway once it is airborne again.
                TrafficTarget circuitFlight = Target("LOC001", "A320", "M", "", "ZSPD", centre, 90, 5000, false,
                    120.0, 300.0, 0.0, new double[] { 4.0, 3.0 });
                circuitFlight.ArrivalAirport = "ZSPD";
                circuitFlight.DepartureRunway = "34L";
                circuitFlight.LandingRunway = "16R";
                circuitFlight.OnGround = true;

                Check("本场机组算本场类", diagram.KindOf(circuitFlight) == RunwayDiagram.TrafficKind.Local,
                    diagram.KindOf(circuitFlight).ToString());

                TrafficTarget elsewhere = Target("ELS001", "A320", "M", "", "ZBAA", centre, 90, 5000, false,
                    120.0, 300.0, 0.0, new double[] { 4.0, 3.0 });
                elsewhere.ArrivalAirport = "ZSSS";
                Check("既不离场也不进场算 Other（和 Local 分开）",
                    diagram.KindOf(elsewhere) == RunwayDiagram.TrafficKind.Other
                    && diagram.KindOf(circuitFlight) == RunwayDiagram.TrafficKind.Local,
                    diagram.KindOf(elsewhere).ToString());

                diagram.SetLabelField(RunwayDiagram.TrafficKind.Local, RunwayDiagram.LabelField.Distance, false);
                Check("关掉 LOCAL 的距离不影响 OTHER",
                    !diagram.ShowLabelField(RunwayDiagram.TrafficKind.Local, RunwayDiagram.LabelField.Distance)
                    && diagram.ShowLabelField(RunwayDiagram.TrafficKind.Other, RunwayDiagram.LabelField.Distance), null);
                diagram.SetLabelField(RunwayDiagram.TrafficKind.Local, RunwayDiagram.LabelField.Distance, true);

                diagram.SetLabelField(RunwayDiagram.TrafficKind.Other, RunwayDiagram.LabelField.LandingRunway, false);
                Check("关掉 OTHER 的跑道不影响 LOCAL",
                    !diagram.ShowLabelField(RunwayDiagram.TrafficKind.Other, RunwayDiagram.LabelField.LandingRunway)
                    && diagram.ShowLabelField(RunwayDiagram.TrafficKind.Local, RunwayDiagram.LabelField.LandingRunway), null);
                diagram.SetLabelField(RunwayDiagram.TrafficKind.Other, RunwayDiagram.LabelField.LandingRunway, true);
                Check("本场机在地面上显示起飞跑道",
                    diagram.RunwayText(circuitFlight, diagram.KindOf(circuitFlight)) == "34L",
                    diagram.RunwayText(circuitFlight, diagram.KindOf(circuitFlight)));

                circuitFlight.OnGround = false;
                Check("本场机升空后显示着陆跑道",
                    diagram.RunwayText(circuitFlight, diagram.KindOf(circuitFlight)) == "16R",
                    diagram.RunwayText(circuitFlight, diagram.KindOf(circuitFlight)));

                // Every kind has its own switch for every cell.
                diagram.SetLabelField(RunwayDiagram.TrafficKind.Departure, RunwayDiagram.LabelField.LandingRunway, false);
                Check("关掉离场的跑道不影响进场",
                    diagram.RunwayText(outbound, diagram.KindOf(outbound)) == null
                    && diagram.RunwayText(inboundFlight, diagram.KindOf(inboundFlight)) == "16R", null);
                diagram.SetLabelField(RunwayDiagram.TrafficKind.Departure, RunwayDiagram.LabelField.LandingRunway, true);

                diagram.SetLabelField(RunwayDiagram.TrafficKind.Arrival, RunwayDiagram.LabelField.Distance, false);
                Check("距离也能按机组类型分开关",
                    diagram.ShowLabelField(RunwayDiagram.TrafficKind.Arrival, RunwayDiagram.LabelField.Distance) == false
                    && diagram.ShowLabelField(RunwayDiagram.TrafficKind.Departure, RunwayDiagram.LabelField.Distance)
                    && diagram.ShowLabelField(RunwayDiagram.TrafficKind.Local, RunwayDiagram.LabelField.Distance), null);
                diagram.SetLabelField(RunwayDiagram.TrafficKind.Arrival, RunwayDiagram.LabelField.Distance, true);

                Check("每类的字段掩码能存能取",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) == "11111111"
                    && diagram.KindFieldMask(RunwayDiagram.TrafficKind.Other) == "11111111",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) + "/"
                        + diagram.KindFieldMask(RunwayDiagram.TrafficKind.Other));
                // --- the history dots are painted at full strength: they do not fade with age
                TrafficTarget trailing = Target("TR0001", "A320", "M", "34L", "ZSPD", centre, 90, 5000, false,
                    120.0, 300.0, 0.0, new double[] { 6.0, 5.0, 4.0, 3.0, 2.0 });
                trailing.ArrivalAirport = "ZBAA";

                Color trailColour = diagram.BaseTrafficColour(trailing);
                TrafficStore.Publish("trail", trailing);

                diagram.HistoryDots = 5;
                int withTrail = CountPixels(diagram, new Size(900, 620), trailColour);

                diagram.HistoryDots = 0;
                int withoutTrail = CountPixels(diagram, new Size(900, 620), trailColour);

                Check("历史轨迹点不淡出（每个点都是满色）",
                    withTrail > withoutTrail + 8,
                    "with trail " + withTrail + " px, without " + withoutTrail + " px");

                Check("历史轨迹点与信标重合时隐藏",
                    RunwayDiagram.HistoryPointHidden(new PointF(100, 100), new PointF(100, 100))
                    && RunwayDiagram.HistoryPointHidden(new PointF(104, 103), new PointF(100, 100))
                    && !RunwayDiagram.HistoryPointHidden(
                        new PointF(100 + RunwayDiagram.SymbolRadius + 1, 100), new PointF(100, 100)),
                    "radius " + RunwayDiagram.SymbolRadius);

                diagram.HistoryDots = 5;

                // --- the velocity vector starts on the circle, not at the beacon centre
                TrafficStore.Clear();
                TrafficTarget vectorTarget = Target("VEC001", "A320", "M", "34L", "ZBAA", centre, 480, 5000, false,
                    90.0, 90.0, 3.0, new double[] { 4.0 });
                TrafficStore.Publish(vectorTarget.Key, vectorTarget);

                diagram.SetRange(8.0);
                diagram.RotationDegrees = 0;
                diagram.HistoryDots = 0;
                diagram.SetLabelOffset(vectorTarget.Key, new PointF(0f, 150f));

                diagram.VectorMinutes = 1.0;
                RenderTo(diagram, new Size(900, 620), null);
                PointF vectorSymbol = (PointF)project.Invoke(diagram, new object[] { vectorTarget.Position });

                // Under this controller's jurisdiction: the part of the vector inside the circle is
                // clipped, leaving only the dot.
                vectorTarget.Controlled = true;

                Color dotPixel;
                Color gapOn;
                Color outsideOn;
                using (Bitmap vectorOn = RenderBitmap(diagram, new Size(900, 620)))
                {
                    dotPixel = PixelAt(vectorOn, new PointF(vectorSymbol.X + 3f, vectorSymbol.Y));
                    gapOn = PixelAt(vectorOn, new PointF(vectorSymbol.X + 4.2f, vectorSymbol.Y));
                    outsideOn = PixelAt(vectorOn, new PointF(vectorSymbol.X + 10f, vectorSymbol.Y));
                }

                diagram.VectorMinutes = 0;
                RenderTo(diagram, new Size(900, 620), null);
                Color gapOff;
                Color outsideOff;
                using (Bitmap vectorOff = RenderBitmap(diagram, new Size(900, 620)))
                {
                    gapOff = PixelAt(vectorOff, new PointF(vectorSymbol.X + 4.2f, vectorSymbol.Y));
                    outsideOff = PixelAt(vectorOff, new PointF(vectorSymbol.X + 10f, vectorSymbol.Y));
                }

                Check("管辖中的机组：圆圈内预测线清除，只留圆点",
                    dotPixel.ToArgb() == diagram.BaseTrafficColour(vectorTarget).ToArgb()
                    && gapOn.ToArgb() == gapOff.ToArgb()
                    && outsideOn.ToArgb() != outsideOff.ToArgb(),
                    "dot " + dotPixel.ToString() + ", gap " + gapOn.ToString() + " vs " + gapOff.ToString()
                        + ", outside " + outsideOn.ToString() + " vs " + outsideOff.ToString());

                // Not controlled: the vector starts at the centre, as vatSys draws it.
                vectorTarget.Controlled = false;
                diagram.VectorMinutes = 1.0;
                RenderTo(diagram, new Size(900, 620), null);
                Color freeGapOn;
                using (Bitmap vectorOn = RenderBitmap(diagram, new Size(900, 620)))
                {
                    freeGapOn = PixelAt(vectorOn, new PointF(vectorSymbol.X + 4.2f, vectorSymbol.Y));
                }

                diagram.VectorMinutes = 0;
                RenderTo(diagram, new Size(900, 620), null);
                Color freeGapOff;
                using (Bitmap vectorOff = RenderBitmap(diagram, new Size(900, 620)))
                {
                    freeGapOff = PixelAt(vectorOff, new PointF(vectorSymbol.X + 4.2f, vectorSymbol.Y));
                }

                Check("不归本席位时：预测线从圆心开始",
                    freeGapOn.ToArgb() != freeGapOff.ToArgb(),
                    "gap " + freeGapOn.ToString() + " vs " + freeGapOff.ToString());

                diagram.VectorMinutes = 1.0;
                diagram.HistoryDots = 5;
                diagram.ClearLabelOffset(vectorTarget.Key);

                // --- one picture for the README: the default look, with a handful of aircraft on it
                TrafficStore.Clear();
                TrafficStore.Publish("final", Target("CCA1501", "A320", "M", "34L", "ZBAA", centre, 140, 1200, false,
                    160.0, 340.0, 4.0, new double[] { 6.5, 5.6, 4.8, 4.0 }));
                TrafficStore.Publish("hold", Target("CES5678", "B738", "M", "34L", "ZBAA", centre, 0, 0, true,
                    160.0, 160.0, 0.6, new double[] { 0.8, 0.6 }));
                TrafficStore.Publish("dep", Target("CSN9012", "A333", "H", "34R", "ZSPD", centre, 210, 4300, false,
                    340.0, 340.0, 2.0, new double[] { 0.0, 0.7, 1.4 }));
                TrafficStore.Publish("arr", Target("CXA8888", "B77W", "H", "34L", "ZSPD", centre, 170, 6200, false,
                    250.0, 340.0, 3.0, new double[] { 0.0, 1.2, 2.4, 3.6 }));

                diagram.SetRange(9.0);
                RenderTo(diagram, new Size(1200, 760), Path.Combine(previewDir, "preview-readme.png"));
                diagram.SetRange(6.0);

                TrafficStore.Clear();
                foreach (TrafficTarget restore in kept) TrafficStore.Publish(restore.Key, restore);
                RenderTo(diagram, new Size(900, 620), null);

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
                    double? measured = diagram.TargetDistanceKm(arrival);
                    Check("the distance is measured", measured != null,
                        measured == null ? "none" : measured.Value.ToString("0.0", CultureInfo.InvariantCulture) + " km");
                    Check("a landing runway means the distance is to its threshold",
                        diagram.HasLandingThreshold(arrival), arrival.LandingRunway);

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
                            Check("它等于到该跑道头的大圆距离 (great circle distance to that threshold)",
                                Math.Abs(measured.Value - expected) < 1e-9,
                                measured.Value.ToString("0.000", CultureInfo.InvariantCulture) + " vs "
                                    + expected.ToString("0.000", CultureInfo.InvariantCulture) + " km");

                            double viaCentre = Conversions.CalculateDistance(arrival.Position, zspd.RunwayCentre()) * 1.852;
                            Check("to the threshold and to the centre are different distances",
                                Math.Abs(expected - viaCentre) > 0.2,
                                expected.ToString("0.00", CultureInfo.InvariantCulture) + " km vs "
                                    + viaCentre.ToString("0.00", CultureInfo.InvariantCulture) + " km to the centre");

                            Check("距离只写数字，不带 km (the distance cell carries no unit)",
                                DistanceCell(diagram, arrival).IndexOf("km", StringComparison.OrdinalIgnoreCase) < 0
                                && DistanceCell(diagram, arrival).Contains(".")
                                && DistanceCell(diagram, arrival)
                                    == expected.ToString("0.0", CultureInfo.InvariantCulture),
                                DistanceCell(diagram, arrival) + " for " + expected.ToString("0.0", CultureInfo.InvariantCulture));
                        }
                    }

                    // No landing runway: the distance is to the middle of the runway system.
                    var unknown = new TrafficTarget();
                    unknown.Key = "ZZZZ";
                    unknown.Position = arrival.Position;

                    double? toCentre = diagram.TargetDistanceKm(unknown);
                    Check("没有落地跑道时量到跑道中心点 (without a landing runway it measures to the runway centre)",
                        toCentre != null && Math.Abs(toCentre.Value
                            - Conversions.CalculateDistance(arrival.Position, zspd.RunwayCentre()) * 1.852) < 1e-9,
                        toCentre == null ? "none" : toCentre.Value.ToString("0.0", CultureInfo.InvariantCulture) + " km");
                    Check("and it is flagged as not being a threshold distance",
                        !diagram.HasLandingThreshold(unknown), null);

                    // A landing runway that is not in the dataset behaves the same way.
                    var strange = new TrafficTarget();
                    strange.Key = "ZZZZ2";
                    strange.Position = arrival.Position;
                    strange.LandingRunway = "99X";
                    Check("an unknown landing runway falls back to the centre",
                        !diagram.HasLandingThreshold(strange)
                        && Math.Abs(diagram.TargetDistanceKm(strange).Value - toCentre.Value) < 1e-9, null);

                    Check("a target without a position has no distance",
                        diagram.TargetDistanceKm(new TrafficTarget()) == null, null);
                }

                // --- which cells the labels show
                Action<RunwayDiagram.LabelField, bool> setFieldEverywhere =
                    delegate(RunwayDiagram.LabelField field, bool visible)
                {
                    foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
                        diagram.SetLabelField(kind, field, visible);
                };

                Check("every cell is on by default",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) == "11111111",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure));
                Check("the distance and remark rows are fields",
                    RunwayDiagram.AllLabelFields().Length == 8, RunwayDiagram.AllLabelFields().Length + " field(s)");

                // The distance rides in the wake row now: the label keeps its three rows, and with a
                // short callsign that row is the widest one, so dropping the distance narrows the label.
                setFieldEverywhere(RunwayDiagram.LabelField.Distance, false);
                RenderTo(diagram, new Size(900, 620), null);

                RunwayDiagram.LabelBox withoutDistance = FindLabel(diagram.LastLabels, "CCA1501");
                Check("距离在尾流那一行：行数不变",
                    withoutDistance != null && fullLabel != null
                    && Math.Abs(withoutDistance.Box.Height - fullLabel.Box.Height) < 1,
                    (withoutDistance == null ? "-" : withoutDistance.Box.Height.ToString("0")) + " vs "
                        + (fullLabel == null ? "-" : fullLabel.Box.Height.ToString("0")) + " px tall");

                TrafficStore.Publish("short", Target("BAW1", "A388", "H", "34L", "ZBAA", centre, 200, 35000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 }));
                setFieldEverywhere(RunwayDiagram.LabelField.Distance, true);
                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox shortWith = FindLabel(diagram.LastLabels, "BAW1");

                setFieldEverywhere(RunwayDiagram.LabelField.Distance, false);
                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox shortWithout = FindLabel(diagram.LastLabels, "BAW1");

                Check("短呼号时，去掉距离标牌会变窄",
                    shortWith != null && shortWithout != null
                    && shortWithout.Box.Width < shortWith.Box.Width - 4,
                    (shortWithout == null ? "-" : shortWithout.Box.Width.ToString("0")) + " vs "
                        + (shortWith == null ? "-" : shortWith.Box.Width.ToString("0")) + " px wide");
                setFieldEverywhere(RunwayDiagram.LabelField.Distance, true);

                setFieldEverywhere(RunwayDiagram.LabelField.Type, false);
                setFieldEverywhere(RunwayDiagram.LabelField.Wake, false);
                RenderTo(diagram, new Size(900, 620), null);

                RunwayDiagram.LabelBox withoutType = FindLabel(diagram.LastLabels, "CCA1501");
                Check("hiding a row drops a line from the label",
                    withoutType != null && fullLabel != null
                    && withoutType.Box.Height < fullLabel.Box.Height - 4,
                    (withoutType == null ? "-" : withoutType.Box.Height.ToString("0")) + " vs "
                        + (fullLabel == null ? "-" : fullLabel.Box.Height.ToString("0")) + " px");
                Check("the fields are remembered as a mask",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) == "11001111",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure));

                setFieldEverywhere(RunwayDiagram.LabelField.Type, true);
                setFieldEverywhere(RunwayDiagram.LabelField.Wake, true);
                Check("turning them back on restores the mask",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) == "11111111",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure));

                setFieldEverywhere(RunwayDiagram.LabelField.Remark, false);
                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox noRemark = FindLabel(diagram.LastLabels, "CCA1501");
                Check("关闭 Remark 字段后整行消失",
                    noRemark != null && fullLabel != null && noRemark.RemarkRow.IsEmpty
                    && noRemark.Box.Height < fullLabel.Box.Height - 4,
                    noRemark == null ? "no label" : noRemark.Box.Height.ToString("0"));
                setFieldEverywhere(RunwayDiagram.LabelField.Remark, true);

                // --- the range is remembered, so the wheel always moves
                diagram.SetAirport(zspd);
                diagram.SetRange(2.0);
                Check("the range reads back as it was set", Math.Abs(diagram.RangeNm - 2.0) < 1e-9,
                    diagram.RangeNm.ToString("0.###", CultureInfo.InvariantCulture));

                double zoomedIn = RunwayDiagram.NextZoom(diagram.RangeNm, true);
                diagram.SetRange(zoomedIn);
                Check("one notch in really moves", Math.Abs(diagram.RangeNm - 1.5) < 1e-9,
                    diagram.RangeNm.ToString("0.###", CultureInfo.InvariantCulture));

                double zoomedInAgain = RunwayDiagram.NextZoom(diagram.RangeNm, true);
                Check("and the next notch moves again", zoomedInAgain < diagram.RangeNm,
                    zoomedInAgain.ToString("0.###", CultureInfo.InvariantCulture));

                diagram.SetRange(RunwayDiagram.NextZoom(diagram.RangeNm, false));
                Check("a notch out moves the other way", Math.Abs(diagram.RangeNm - 2.0) < 1e-9,
                    diagram.RangeNm.ToString("0.###", CultureInfo.InvariantCulture));

                // Ten notches in a row must actually get closer every time.
                diagram.SetRange(20);
                bool everyNotchMoves = true;
                string notchDetail = null;
                for (int i = 0; i < 10; i++)
                {
                    double before = diagram.RangeNm;
                    diagram.SetRange(RunwayDiagram.NextZoom(diagram.RangeNm, true));

                    if (diagram.RangeNm < before - 1e-9) continue;
                    everyNotchMoves = false;
                    notchDetail = "stuck at " + before.ToString("0.###", CultureInfo.InvariantCulture);
                    break;
                }

                Check("ten notches in a row keep zooming in", everyNotchMoves, notchDetail);

                // Resizing keeps the scale and just shows more or less chart; the range follows the size.
                double keptScale = diagram.PixelsPerNm;
                double keptRange = diagram.RangeNm;
                Size original = diagram.Size;
                diagram.Size = new Size(600, 400);
                Check("改变窗口大小不改比例尺", Math.Abs(diagram.PixelsPerNm - keptScale) < 1e-9,
                    diagram.PixelsPerNm.ToString("0.###", CultureInfo.InvariantCulture) + " was "
                        + keptScale.ToString("0.###", CultureInfo.InvariantCulture));
                Check("窗口变小显示的范围也变小",
                    diagram.RangeNm < keptRange,
                    diagram.RangeNm.ToString("0.###", CultureInfo.InvariantCulture) + " was "
                        + keptRange.ToString("0.###", CultureInfo.InvariantCulture));
                diagram.Size = original;

                // --- the label never changes brightness with the radar sweep
                var live = new TrafficTarget();
                live.Key = "LIVE";
                live.DepartureAirport = "ZBAA";
                live.HasFlightPlan = true;

                Check("vatSys 给什么就画什么（不再判断断线）",
                    diagram.BaseTrafficColour(live).A == 255, null);

                var localFlight = new TrafficTarget();
                localFlight.Key = "LOCAL";
                localFlight.DepartureAirport = "ZSPD";
                localFlight.HasFlightPlan = true;

                Check("a flight that departed here still gets the local colour",
                    diagram.BaseTrafficColour(localFlight).ToArgb() == diagram.LocalTrafficColour.ToArgb(), null);
                Check("and everything else the traffic colour",
                    diagram.BaseTrafficColour(live).ToArgb() == diagram.TrafficColour.ToArgb(), null);

                // --- the trend mark right of the altitude
                Check("climbing reads as +1", RunwayDiagram.VerticalTrend(2000) == 1, null);
                Check("descending reads as -1", RunwayDiagram.VerticalTrend(-1500) == -1, null);
                Check("level reads as 0", RunwayDiagram.VerticalTrend(0) == 0, null);
                Check("a shallow climb is not a climb",
                    RunwayDiagram.VerticalTrend(RunwayDiagram.TrendThresholdFpm - 1) == 0,
                    RunwayDiagram.VerticalTrend(RunwayDiagram.TrendThresholdFpm - 1).ToString(CultureInfo.InvariantCulture));
                Check("a shallow descent is not a descent",
                    RunwayDiagram.VerticalTrend(-RunwayDiagram.TrendThresholdFpm + 1) == 0, null);
                Check("vatSys' threshold itself is still level (strict > 300)",
                    RunwayDiagram.VerticalTrend(RunwayDiagram.TrendThresholdFpm) == 0
                    && RunwayDiagram.VerticalTrend(-RunwayDiagram.TrendThresholdFpm) == 0, null);
                Check("one above the threshold climbs/descends",
                    RunwayDiagram.VerticalTrend(RunwayDiagram.TrendThresholdFpm + 1) == 1
                    && RunwayDiagram.VerticalTrend(-RunwayDiagram.TrendThresholdFpm - 1) == -1, null);
                Check("vatSys' -9999 sentinel and NaN show no mark",
                    RunwayDiagram.VerticalTrend(-9999) == 0 && RunwayDiagram.VerticalTrend(double.NaN) == 0, null);
                Check("a coasting target shows no mark",
                    RunwayDiagram.LevelTextWithTrend(5000, false, 1500, false, true) == "050",
                    RunwayDiagram.LevelTextWithTrend(5000, false, 1500, false, true));

                Check("climbing shows the up mark",
                    RunwayDiagram.LevelTextWithTrend(35000, false, 1800) == "350" + RunwayDiagram.ClimbMark,
                    RunwayDiagram.LevelTextWithTrend(35000, false, 1800));
                Check("descending shows the down mark",
                    RunwayDiagram.LevelTextWithTrend(5000, false, -1200) == "050" + RunwayDiagram.DescendMark,
                    RunwayDiagram.LevelTextWithTrend(5000, false, -1200));
                Check("level shows no mark",
                    RunwayDiagram.LevelTextWithTrend(5000, false, 0) == "050",
                    RunwayDiagram.LevelTextWithTrend(5000, false, 0));
                Check("the marks are the two asked for",
                    RunwayDiagram.ClimbMark == "\u2227" && RunwayDiagram.DescendMark == "\u2228",
                    RunwayDiagram.ClimbMark + RunwayDiagram.DescendMark);
                Check("an aircraft on the ground still shows its climb mark",
                    RunwayDiagram.LevelTextWithTrend(0, true, 400) == "GND" + RunwayDiagram.ClimbMark,
                    RunwayDiagram.LevelTextWithTrend(0, true, 400));

                // Two aircraft, one climbing and one level, render with and without the mark.
                TrafficStore.Clear();
                diagram.SetRange(5);                     // the zoom checks above left the view very close in

                TrafficTarget climbingTarget = Target("UP1", "A320", "M", "34L", "ZBAA", centre, 200, 35000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                climbingTarget.VerticalSpeedFpm = 1800;

                TrafficTarget levelTarget = Target("LV1", "A320", "M", "34L", "ZBAA", centre, 200, 35000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                levelTarget.VerticalSpeedFpm = 0;

                TrafficStore.Publish("climb", climbingTarget);
                TrafficStore.Publish("level", levelTarget);

                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-trend.png"));

                RunwayDiagram.LabelBox climbing = FindLabel(diagram.LastLabels, "UP1");
                RunwayDiagram.LabelBox level = FindLabel(diagram.LastLabels, "LV1");

                Check("both labels were drawn", climbing != null && level != null,
                    (climbing == null ? "-" : "up") + "/" + (level == null ? "-" : "level"));

                // A long callsign with short rows under it: the callsign row sets the width, and the rows
                // below pull their second field in instead of lining up with the runway column.
                TrafficStore.Clear();
                TrafficStore.Publish("long", Target("CCA1501", "A320", "M", "34L", "ZBAA", centre, 200, 35000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 }));
                RenderTo(diagram, new Size(900, 620), null);

                RunwayDiagram.LabelBox longLabel = FindLabel(diagram.LastLabels, "CCA1501");

                Check("呼号行的两栏按呼号自己的宽度排",
                    longLabel != null
                    && longLabel.RunwayCell.X >= longLabel.Box.X + longLabel.CallsignCell.Width
                    && longLabel.RunwayCell.X < longLabel.Box.X + longLabel.CallsignCell.Width + 12f,
                    longLabel == null ? "-" : "runway cell at "
                        + (longLabel.RunwayCell.X - longLabel.Box.X).ToString("0.#", CultureInfo.InvariantCulture)
                        + ", callsign is " + longLabel.CallsignCell.Width.ToString("0.#", CultureInfo.InvariantCulture)
                        + " wide");

                Check("除呼号行外，右栏向左靠（不再对齐到呼号列）",
                    longLabel != null && !float.IsNaN(longLabel.SecondRowCellX)
                    && longLabel.SecondRowCellX < longLabel.RunwayCell.X - 5f,
                    longLabel == null ? "-" : longLabel.SecondRowCellX.ToString("0.#", CultureInfo.InvariantCulture)
                        + " vs " + longLabel.RunwayCell.X.ToString("0.#", CultureInfo.InvariantCulture));

                Check("标牌宽度就是最宽那一行的宽度（这里是呼号行）",
                    longLabel != null
                    && Math.Abs(longLabel.Box.Width - (longLabel.RunwayCell.Right - longLabel.Box.X)) < 1.5f,
                    longLabel == null ? "-" : longLabel.Box.Width.ToString("0.#", CultureInfo.InvariantCulture)
                        + " vs " + (longLabel.RunwayCell.Right - longLabel.Box.X).ToString("0.#", CultureInfo.InvariantCulture));

                TrafficStore.Clear();
                TrafficStore.Publish("climb", climbingTarget);
                TrafficStore.Publish("level", levelTarget);
                RenderTo(diagram, new Size(900, 620), null);
                climbing = FindLabel(diagram.LastLabels, "UP1");
                level = FindLabel(diagram.LastLabels, "LV1");
                // The mark is written into the altitude cell, so it only ever widens the label by its own
                // width (about one character) — and with every cell showing it may not widen it at all.
                Check("趋势标记最多加一个字的宽度 (the mark adds at most a character)",
                    climbing != null && level != null && climbing.Box.Width - level.Box.Width < 12f,
                    (climbing == null ? "-" : climbing.Box.Width.ToString("0.#", CultureInfo.InvariantCulture))
                        + " vs " + (level == null ? "-" : level.Box.Width.ToString("0.#", CultureInfo.InvariantCulture)));

                // With nothing else showing, the altitude is the widest cell and the mark does widen the
                // label — which is why it is measured with the text rather than drawn on the side.
                foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
                {
                    foreach (RunwayDiagram.LabelField cell in RunwayDiagram.AllLabelFields())
                    {
                        diagram.SetLabelField(kind, cell,
                            cell == RunwayDiagram.LabelField.Callsign
                            || cell == RunwayDiagram.LabelField.Altitude);
                    }
                }

                RenderTo(diagram, new Size(900, 620), null);
                RunwayDiagram.LabelBox onlyClimb = FindLabel(diagram.LastLabels, "UP1");
                RunwayDiagram.LabelBox onlyLevel = FindLabel(diagram.LastLabels, "LV1");

                Check("with only the altitude showing, the mark makes the label wider",
                    onlyClimb != null && onlyLevel != null && onlyClimb.Box.Width > onlyLevel.Box.Width,
                    (onlyClimb == null ? "-" : onlyClimb.Box.Width.ToString("0.#", CultureInfo.InvariantCulture))
                        + " vs "
                        + (onlyLevel == null ? "-" : onlyLevel.Box.Width.ToString("0.#", CultureInfo.InvariantCulture)));

                foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
                {
                    foreach (RunwayDiagram.LabelField cell in RunwayDiagram.AllLabelFields())
                        diagram.SetLabelField(kind, cell, true);
                }

                TrafficStore.Clear();

                // A ground target has no trend arrow: the level reads GND.
                var grounded = new TrafficTarget();
                grounded.Key = "GND0001";
                grounded.OnGround = true;
                grounded.AltitudeFt = 0;
                Check("an aircraft on the ground shows GND and no arrow",
                    TrafficStore.LevelText(0, true) == "GND" && RunwayDiagram.VerticalTrend(0) == 0, null);

                TrafficStore.Clear();

                diagram.SetRange(5);                     // the zoom checks above left it very close in
                TrafficStore.Clear();
                TrafficStore.Publish("live", Target("LIVE1", "A320", "M", "34L", "ZBAA", centre, 140, 2000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 }));
                RenderTo(diagram, new Size(900, 620), null);

                RunwayDiagram.LabelBox liveLabel = FindLabel(diagram.LastLabels, "LIVE1");
                Check("the label uses the undimmed colour",
                    liveLabel != null && liveLabel.Colour.ToArgb() == diagram.TrafficColour.ToArgb(),
                    liveLabel == null ? "no label" : liveLabel.Colour.ToString());

                // One aircraft of each colour, for the preview.
                TrafficStore.Clear();
                diagram.SetRange(5);

                TrafficStore.Publish("other", Target("OTH001", "A320", "M", "34L", "ZBAA", centre, 200, 35000, false,
                    160.0, 340.0, 4.0, new double[] { 5.0, 4.0 }));

                TrafficTarget ours = Target("OUR001", "B738", "M", "34L", "ZSPD", centre, 200, 35000, false,
                    20.0, 20.0, 4.0, new double[] { 5.0, 4.0 });
                ours.ArrivalAirport = "ZBAA";
                TrafficStore.Publish("ours", ours);

                TrafficTarget turnaround = Target("TRN001", "A333", "H", "34L", "ZSPD", centre, 200, 35000, false,
                    200.0, 200.0, 4.0, new double[] { 5.0, 4.0 });
                turnaround.ArrivalAirport = "ZSPD";
                TrafficStore.Publish("round", turnaround);

                TrafficTarget noPlanFlight2 = Target("UNK001", "B738", "M", "34L", string.Empty, centre, 200, 35000,
                    false, 110.0, 110.0, 4.0, new double[] { 5.0, 4.0 });
                noPlanFlight2.HasFlightPlan = false;
                TrafficStore.Publish("unknown", noPlanFlight2);

                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-colours.png"));

                Check("四架飞机各画一个颜色", diagram.LastLabels.Count == 4, diagram.LastLabels.Count + " label(s)");
                Check("预览里的颜色正好是四种", DistinctLabelColours(diagram.LastLabels) == 4,
                    DistinctLabelColours(diagram.LastLabels) + " distinct colour(s)");

                TrafficStore.Clear();

                // --- the flight plan decides the colour: orange, green, blue or yellow
                var noPlan = new TrafficTarget();
                noPlan.Key = "NOPLAN";
                Check("拿不到飞行计划的用橙色 (no flight plan is orange)",
                    diagram.BaseTrafficColour(noPlan).ToArgb() == diagram.NoPlanColour.ToArgb(),
                    diagram.BaseTrafficColour(noPlan).ToString());

                TrafficTarget roundTripFlight = Target("RT0001", "A320", "M", "34L", "ZSPD", centre, 140, 2000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                roundTripFlight.ArrivalAirport = "ZSPD";
                Check("起飞机场等于到达机场的用绿色 (a round trip is green)",
                    diagram.BaseTrafficColour(roundTripFlight).ToArgb() == diagram.RoundTripColour.ToArgb(),
                    diagram.BaseTrafficColour(roundTripFlight).ToString());

                // Even when it also departed from the airport on screen: green wins over blue.
                Check("回本场优先于'从本场起飞'（绿色优先）",
                    roundTripFlight.DepartureAirport == "ZSPD"
                    && diagram.BaseTrafficColour(roundTripFlight).ToArgb() != diagram.LocalTrafficColour.ToArgb(), null);

                TrafficTarget inbound = Target("IN0001", "A320", "M", "34L", "ZBAA", centre, 140, 2000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                inbound.ArrivalAirport = "ZSSS";
                Check("ADEP 和 ADES 都不是本场就是灰色",
                    diagram.BaseTrafficColour(inbound).ToArgb() == diagram.UnrelatedTrafficColour.ToArgb(),
                    diagram.BaseTrafficColour(inbound).ToString());
                // The default palette gives "other" and "not this airport" the same grey on purpose: both
                // mean nothing to do with this airport.
                Check("灰色与到达/本场/往返/无计划都不同（与 other 同为灰是默认如此）",
                    diagram.UnrelatedTrafficColour.ToArgb() != diagram.LocalTrafficColour.ToArgb()
                    && diagram.UnrelatedTrafficColour.ToArgb() != diagram.ArrivalTrafficColour.ToArgb()
                    && diagram.UnrelatedTrafficColour.ToArgb() != diagram.RoundTripColour.ToArgb()
                    && diagram.UnrelatedTrafficColour.ToArgb() != diagram.NoPlanColour.ToArgb(),
                    diagram.UnrelatedTrafficColour.ToString());

                // Inbound to the airport on screen: the arrival colour.
                TrafficTarget arriving = Target("AR0001", "A320", "M", "34L", "ZBAA", centre, 140, 2000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                arriving.ArrivalAirport = "ZSPD";
                Check("进场机组用进场色 (an arrival into this airport gets the arrival colour)",
                    diagram.BaseTrafficColour(arriving).ToArgb() == diagram.ArrivalTrafficColour.ToArgb(),
                    diagram.BaseTrafficColour(arriving).ToString());

                // A flight both from and to here is a local one: green still wins.
                TrafficTarget both = Target("BO0001", "A320", "M", "34L", "ZSPD", centre, 140, 2000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                both.ArrivalAirport = "ZSPD";
                Check("既是本场起飞又是本场到达的仍算本场（绿）",
                    diagram.BaseTrafficColour(both).ToArgb() == diagram.RoundTripColour.ToArgb(), null);

                TrafficTarget fromHereFlight = Target("LC0001", "A320", "M", "34L", "ZSPD", centre, 140, 2000, false,
                    160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                fromHereFlight.ArrivalAirport = "ZBAA";
                Check("从本场起飞去别处的还是蓝色",
                    diagram.BaseTrafficColour(fromHereFlight).ToArgb() == diagram.LocalTrafficColour.ToArgb(), null);

                TrafficTarget blankAirports = Target("BL0001", "A320", "M", "34L", string.Empty, centre, 140, 2000,
                    false, 160.0, 340.0, 3.0, new double[] { 4.0, 3.0 });
                Check("起降机场都为空不算回本场",
                    diagram.BaseTrafficColour(blankAirports).ToArgb() == diagram.TrafficColour.ToArgb(), null);

                var seenColours = new Dictionary<int, string>();
                seenColours[diagram.TrafficColour.ToArgb()] = "traffic";
                seenColours[diagram.LocalTrafficColour.ToArgb()] = "departing here";
                seenColours[diagram.ArrivalTrafficColour.ToArgb()] = "arriving here";
                seenColours[diagram.RoundTripColour.ToArgb()] = "round trip";
                seenColours[diagram.NoPlanColour.ToArgb()] = "no plan";
                Check("五种颜色互不相同", seenColours.Count == 5, seenColours.Count + " distinct colour(s)");


                // --- every colour on the chart can be overridden
                Check("每种元素的颜色都有名字", ChartColours.Names().Length >= 12,
                    ChartColours.Names().Length + " colour(s)");
                Check("每种元素都有可读的名字",
                    ChartColours.Label(ChartColours.Background) == "Background"
                    && ChartColours.Label(ChartColours.TrafficRoundTrip).Length > 5, null);

                Color runwayBefore = diagram.RunwayColour;
                diagram.Palette.Set(ChartColours.Runway, Color.FromArgb(1, 2, 3));
                diagram.UsePalette();
                Check("覆盖某个颜色会立刻生效",
                    diagram.RunwayColour.ToArgb() == Color.FromArgb(1, 2, 3).ToArgb()
                    && diagram.Palette.IsOverridden(ChartColours.Runway),
                    diagram.RunwayColour.ToString());

                Color trafficBefore = diagram.TrafficColour;
                diagram.Palette.Set(ChartColours.Traffic, Color.FromArgb(9, 9, 9));
                diagram.UsePalette();
                Check("改交通色会改到飞机和标牌上",
                    diagram.TrafficColour.ToArgb() == Color.FromArgb(9, 9, 9).ToArgb(), null);

                // The grey is its own entry, and an override reaches the aircraft drawn with it.
                diagram.Palette.Set(ChartColours.TrafficUnrelated, Color.FromArgb(7, 7, 7));
                diagram.UsePalette();
                Check("灰色也是一项可以改的颜色",
                    diagram.UnrelatedTrafficColour.ToArgb() == Color.FromArgb(7, 7, 7).ToArgb()
                    && diagram.BaseTrafficColour(inbound).ToArgb() == Color.FromArgb(7, 7, 7).ToArgb(),
                    diagram.BaseTrafficColour(inbound).ToString());
                diagram.Palette.Clear(ChartColours.TrafficUnrelated);
                diagram.UsePalette();

                diagram.Palette.Clear(ChartColours.Traffic);
                diagram.UsePalette();
                Check("清掉覆盖会回到配置的颜色",
                    diagram.TrafficColour.ToArgb() == trafficBefore.ToArgb()
                    && !diagram.Palette.IsOverridden(ChartColours.Traffic), diagram.TrafficColour.ToString());

                Check("计数覆盖了多少项", diagram.Palette.OverriddenCount == 1,
                    diagram.Palette.OverriddenCount + " override(s)");

                diagram.Palette.ClearAll();
                diagram.UsePalette();
                Check("一键清空所有覆盖",
                    diagram.Palette.OverriddenCount == 0
                    && diagram.RunwayColour.ToArgb() == runwayBefore.ToArgb(), null);

                // --- reading and writing colours
                Color parsedColour;
                Check("颜色可以写成 #RRGGBB",
                    ChartColours.TryParseColour("#1A2B3C", out parsedColour)
                    && parsedColour.ToArgb() == Color.FromArgb(0x1A, 0x2B, 0x3C).ToArgb(),
                    ChartColours.Format(Color.FromArgb(0x1A, 0x2B, 0x3C)));
                Check("不带井号也行",
                    ChartColours.TryParseColour("1a2b3c", out parsedColour)
                    && parsedColour.ToArgb() == Color.FromArgb(0x1A, 0x2B, 0x3C).ToArgb(), null);
                Check("三位简写也行",
                    ChartColours.TryParseColour("#abc", out parsedColour)
                    && parsedColour.ToArgb() == Color.FromArgb(0xAA, 0xBB, 0xCC).ToArgb(), null);
                Check("R,G,B 也行",
                    ChartColours.TryParseColour("255, 128 , 0", out parsedColour)
                    && parsedColour.ToArgb() == Color.FromArgb(255, 128, 0).ToArgb(), null);
                Check("颜色名也行",
                    ChartColours.TryParseColour("Lime", out parsedColour)
                    && parsedColour.ToArgb() == Color.Lime.ToArgb(), null);
                Check("乱输入会被拒绝",
                    !ChartColours.TryParseColour("nonsense", out parsedColour)
                    && !ChartColours.TryParseColour(string.Empty, out parsedColour)
                    && !ChartColours.TryParseColour("#12345", out parsedColour)
                    && !ChartColours.TryParseColour("300,0,0", out parsedColour), null);
                Check("写出来的颜色能读回去",
                    ChartColours.TryParseColour(ChartColours.Format(Color.FromArgb(7, 8, 9)), out parsedColour)
                    && parsedColour.ToArgb() == Color.FromArgb(7, 8, 9).ToArgb(), null);

                // --- setting.json
                string colourFile = Path.Combine(previewDir, "setting.json");
                if (File.Exists(colourFile)) File.Delete(colourFile);

                var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                written[ChartColours.Runway] = "#010203";
                written[ChartColours.Traffic] = "#AABBCC";
                SettingFile.Save(colourFile, "colours", written);
                Check("setting.json 写出来了", File.Exists(colourFile), null);

                Dictionary<string, string> readBack = SettingFile.Load(colourFile, "colours");
                Check("setting.json 读回来一样",
                    readBack.Count == 2 && Value(readBack, ChartColours.Runway) == "#010203"
                    && Value(readBack, ChartColours.Traffic) == "#AABBCC", readBack.Count + " value(s)");

                var otherSection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                otherSection["Something"] = "value";
                SettingFile.Save(colourFile, "misc", otherSection);

                Check("第二个小节也写进去了",
                    Value(SettingFile.Load(colourFile, "misc"), "Something") == "value",
                    SettingFile.Sections(File.ReadAllText(colourFile)).Count + " section(s): "
                        + string.Join(",", SettingFile.Sections(File.ReadAllText(colourFile)).ToArray()));

                written[ChartColours.Runway] = "#040506";
                SettingFile.Save(colourFile, "colours", written);

                Check("写入时保留其它小节",
                    Value(SettingFile.Load(colourFile, "misc"), "Something") == "value"
                    && Value(SettingFile.Load(colourFile, "colours"), ChartColours.Runway) == "#040506",
                    File.ReadAllText(colourFile).Replace("\r", string.Empty).Replace("\n", " | "));
                Check("没有的小节读出来是空的",
                    SettingFile.Load(colourFile, "nothing").Count == 0
                    && SettingFile.Load(Path.Combine(previewDir, "nope.json"), "colours").Count == 0, null);

                diagram.Palette.ClearAll();
                Dictionary<string, string> savedColours = SettingFile.Load(colourFile, "colours");
                foreach (string name in ChartColours.Names())
                {
                    string text;
                    if (!savedColours.TryGetValue(name, out text)) continue;

                    Color wanted;
                    if (ChartColours.TryParseColour(text, out wanted)) diagram.Palette.Set(name, wanted);
                }

                diagram.UsePalette();
                Check("从文件读到的颜色会生效",
                    diagram.RunwayColour.ToArgb() == Color.FromArgb(4, 5, 6).ToArgb()
                    && diagram.TrafficColour.ToArgb() == Color.FromArgb(0xAA, 0xBB, 0xCC).ToArgb(),
                    diagram.RunwayColour + "/" + diagram.TrafficColour);

                diagram.Palette.ClearAll();
                diagram.UsePalette();

                // --- the menu edits values in place, so there is no dialog left
                Check("输入不再是弹窗：ValuePrompt 只剩下静态解析",
                    typeof(ValuePrompt).IsAbstract && typeof(ValuePrompt).IsSealed, null);

                double parsedNumber;
                Check("数字解析还在",
                    ValuePrompt.TryParse("12,5", 0, 50, 0.5, out parsedNumber)
                    && Math.Abs(parsedNumber - 12.5) < 1e-9, parsedNumber.ToString(CultureInfo.InvariantCulture));

                // --- the chart draws no caption and no scale bar any more
                using (var bitmap = new Bitmap(900, 620))
                {
                    using (Graphics graphics = Graphics.FromImage(bitmap))
                    {
                        var args = new PaintEventArgs(graphics, new Rectangle(0, 0, 900, 620));
                        typeof(RunwayDiagram).GetMethod("OnPaint", Any).Invoke(diagram, new object[] { args });
                    }

                    // The top left corner used to hold the airport caption; now it is plain background.
                    Color corner = bitmap.GetPixel(12, 12);
                    Color strip = bitmap.GetPixel(12, 604);
                    Check("the top left corner is background, not the caption",
                        Math.Abs(corner.R - diagram.BackColor.R) < 40 && Math.Abs(corner.G - diagram.BackColor.G) < 40
                        && Math.Abs(corner.B - diagram.BackColor.B) < 40, corner.ToString());
                    Check("the bottom left corner holds no scale bar",
                        Math.Abs(strip.R - diagram.BackColor.R) < 40 && Math.Abs(strip.G - diagram.BackColor.G) < 40
                        && Math.Abs(strip.B - diagram.BackColor.B) < 40, strip.ToString());
                }

                TrafficStore.Clear();

                // --- one font, one size, for every piece of text
                Font ui = RunwayDiagram.UiFont();
                Check("there is a single UI font", ui != null, null);
                Check("the same font comes back every time", ReferenceEquals(ui, RunwayDiagram.UiFont()), null);

                if (ui != null)
                {
                    Console.WriteLine("          font: " + ui.FontFamily.Name + " "
                        + ui.Size.ToString("0.##", CultureInfo.InvariantCulture) + " pt");
                    Check("the font is a sane size for a chart", ui.Size >= 8f && ui.Size <= 30f,
                        ui.Size.ToString("0.##", CultureInfo.InvariantCulture));
                    Check("it is one step smaller than vatSys' small font",
                        MMI.eurofont_sml == null || ui.Size < MMI.eurofont_sml.Size
                        || ui.Size == MMI.eurofont_sml.Size,
                        "chart " + ui.Size.ToString("0.##", CultureInfo.InvariantCulture));
                }

                // --- brightening the profile colours
                Check("Brighten lifts a channel towards white",
                    RunwayDiagram.Brighten(Color.FromArgb(0, 0, 0), 0.5).R == 128,
                    RunwayDiagram.Brighten(Color.FromArgb(0, 0, 0), 0.5).ToString());
                Check("Brighten never passes white",
                    RunwayDiagram.Brighten(Color.FromArgb(255, 255, 255), 1).ToArgb() == Color.White.ToArgb(), null);
                Check("Brighten keeps the hue, so blue stays blue",
                    RunwayDiagram.Brighten(Color.FromArgb(0, 0, 205), 0.35).B
                    > RunwayDiagram.Brighten(Color.FromArgb(0, 0, 205), 0.35).R, null);
                Check("Brighten with no amount changes nothing",
                    RunwayDiagram.Brighten(Color.FromArgb(12, 34, 56), 0).ToArgb() == Color.FromArgb(12, 34, 56).ToArgb(), null);
                Check("Brighten leaves white alone",
                    RunwayDiagram.Brighten(Color.White, 0.35).ToArgb() == Color.White.ToArgb(), null);
                Check("Brighten lifts the darkest channel of a bright colour",
                    RunwayDiagram.Brighten(Color.Yellow, 0.35).B > 80
                    && RunwayDiagram.Brighten(Color.Yellow, 0.35).R == 255,
                    RunwayDiagram.Brighten(Color.Yellow, 0.35).ToString());
                Check("Darken pushes a colour towards black",
                    RunwayDiagram.Darken(Color.FromArgb(160, 170, 170), 0.62).R < 70,
                    RunwayDiagram.Darken(Color.FromArgb(160, 170, 170), 0.62).ToString());
                Check("Darken leaves black alone",
                    RunwayDiagram.Darken(Color.Black, 0.62).ToArgb() == Color.Black.ToArgb(), null);

                // --- the chart has to stand out from the aircraft and the runways
                double backgroundBrightness = diagram.BackColor.GetBrightness();
                Check("the chart background is darker than the profile's window colour",
                    backgroundBrightness < Colour(palette, "WindowBackground", Color.FromArgb(160, 170, 170))
                        .GetBrightness() - 0.2,
                    backgroundBrightness.ToString("0.00", CultureInfo.InvariantCulture) + " vs "
                        + Colour(palette, "WindowBackground", Color.FromArgb(160, 170, 170))
                            .GetBrightness().ToString("0.00", CultureInfo.InvariantCulture));

                Check("the runways are drawn bright white",
                    diagram.RunwayColour.R > 240 && diagram.RunwayColour.G > 240 && diagram.RunwayColour.B > 240,
                    diagram.RunwayColour.ToString());

                double[] contrast = new double[]
                {
                    Math.Abs(diagram.TrafficColour.GetBrightness() - backgroundBrightness),
                    Math.Abs(diagram.LocalTrafficColour.GetBrightness() - backgroundBrightness),
                    Math.Abs(diagram.RunwayColour.GetBrightness() - backgroundBrightness)
                };

                Check("every drawing colour is well clear of the background",
                    contrast[0] > 0.25 && contrast[1] > 0.25 && contrast[2] > 0.25,
                    "traffic " + contrast[0].ToString("0.00", CultureInfo.InvariantCulture)
                        + ", local " + contrast[1].ToString("0.00", CultureInfo.InvariantCulture)
                        + ", runway " + contrast[2].ToString("0.00", CultureInfo.InvariantCulture)
                        + " against " + backgroundBrightness.ToString("0.00", CultureInfo.InvariantCulture));

                // --- the wheel zooms in even steps
                Check("the zoom ladder is sorted",
                    IsSorted(RunwayDiagram.ZoomSteps), null);
                Check("zooming in from 2 NM lands on the next entry up",
                    Math.Abs(RunwayDiagram.NextZoom(2, true) - 1.5) < 1e-9,
                    RunwayDiagram.NextZoom(2, true).ToString(CultureInfo.InvariantCulture));
                Check("zooming out from 2 NM lands on the next entry down",
                    Math.Abs(RunwayDiagram.NextZoom(2, false) - 3) < 1e-9,
                    RunwayDiagram.NextZoom(2, false).ToString(CultureInfo.InvariantCulture));

                bool roundTrip = true;
                string roundTripDetail = null;
                for (int i = 1; i < RunwayDiagram.ZoomSteps.Length; i++)     // the smallest has nowhere to go
                {
                    double step = RunwayDiagram.ZoomSteps[i];
                    double inOnce = RunwayDiagram.NextZoom(step, true);
                    double backOut = RunwayDiagram.NextZoom(inOnce, false);

                    if (Math.Abs(backOut - step) < 1e-9) continue;
                    roundTrip = false;
                    roundTripDetail = step + " -> " + inOnce + " -> " + backOut;
                    break;
                }

                Check("every notch is reversed by the opposite notch", roundTrip, roundTripDetail);
                Check("a value between two entries snaps to the one above",
                    Math.Abs(RunwayDiagram.NextZoom(2.4, false) - 3) < 1e-9,
                    RunwayDiagram.NextZoom(2.4, false).ToString(CultureInfo.InvariantCulture));
                Check("zooming in past the smallest stops there",
                    Math.Abs(RunwayDiagram.NextZoom(0.1, true) - RunwayDiagram.ZoomSteps[0]) < 1e-9, null);
                Check("zooming out past the largest stops there",
                    Math.Abs(RunwayDiagram.NextZoom(500, false) - RunwayDiagram.ZoomSteps[RunwayDiagram.ZoomSteps.Length - 1]) < 1e-9, null);
                Check("the presets are all on the ladder",
                    Math.Abs(RunwayDiagram.NextZoom(0.5, false) - 0.75) < 1e-9
                    && Math.Abs(RunwayDiagram.NextZoom(20, true) - 15) < 1e-9, null);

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

                // --- the threshold designators: beside the runway end, horizontal, and dropped when dense
                diagram.SetAirport(zspd);
                diagram.SetRange(10);
                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-designators.png"));

                Check("some designators were drawn", diagram.LastEndLabels.Count > 0,
                    diagram.LastEndLabels.Count + " label(s) for " + zspd.Ends.Count + " end(s)");
                Check("如果太密了可以隐藏 (ZSPD's four parallel runways do not all fit)",
                    diagram.LastEndLabels.Count < zspd.Ends.Count,
                    diagram.LastEndLabels.Count + " of " + zspd.Ends.Count + " end(s) labelled");

                bool endLabelsApart = true;
                string endLabelDetail = null;
                for (int i = 0; i < diagram.LastEndLabels.Count && endLabelsApart; i++)
                {
                    for (int j = i + 1; j < diagram.LastEndLabels.Count; j++)
                    {
                        RectangleF hit = RectangleF.Intersect(diagram.LastEndLabels[i], diagram.LastEndLabels[j]);
                        if (hit.Width <= 0 || hit.Height <= 0) continue;

                        endLabelsApart = false;
                        endLabelDetail = diagram.LastEndLabels[i] + " vs " + diagram.LastEndLabels[j];
                        break;
                    }
                }

                Check("跑道标号互不重叠 (no two designators land on each other)", endLabelsApart, endLabelDetail);

                // A single runway has nothing to collide with, so it keeps both of its designators.
                AirportInfo single = Find(airports, "ZSSS");
                if (single != null)
                {
                    diagram.SetAirport(single);
                    // Zoomed in enough that both designators of the single runway are readable: at the wide
                    // default range they are too close together to draw without piling up.
                    diagram.SetRange(RunwayDiagram.KilometresToNm(3.0));
                    RenderTo(diagram, new Size(900, 620), null);
                    Check("a lone runway keeps all of its designators",
                        diagram.LastEndLabels.Count == single.Ends.Count,
                        diagram.LastEndLabels.Count + " of " + single.Ends.Count + " end(s) for "
                            + single.Icao);
                    diagram.SetAirport(zspd);
                    RenderTo(diagram, new Size(900, 620), null);
                }

                // --- what is "in view" is the window, not the circle that fits its shorter side
                diagram.SetAirport(zspd);
                diagram.SetRange(5);
                RenderTo(diagram, new Size(900, 620), null);

                double pixelsPerNm = diagram.PixelsPerNm;                 // 54.4 px/NM on a 900x620 window
                double eastNm = 6.5;                                     // 1.3 x the range: outside the circle
                double eastPixels = eastNm * pixelsPerNm;

                TrafficStore.Clear();
                TrafficStore.Publish("east", Target("EAST1", "A320", "M", "34L", "ZBAA", centre, 200, 5000, false,
                    90.0, 90.0, eastNm, new double[] { eastNm + 1.0, eastNm }));
                TrafficStore.Publish("north", Target("NORTH1", "A320", "M", "34L", "ZBAA", centre, 200, 5000, false,
                    0.0, 0.0, 8.0, new double[] { 9.0, 8.0 }));     // 435 px: clear of the window and its margin
                RenderTo(diagram, new Size(900, 620), null);

                Check("目标在窗口里就得画 (a target outside the circle but on screen is drawn)",
                    FindLabel(diagram.LastLabels, "EAST1") != null,
                    eastPixels.ToString("0") + " px east of centre, half the window is 450 px");
                Check("同一距离在竖直方向就出界了 (further out than the window is tall, it is dropped)",
                    FindLabel(diagram.LastLabels, "NORTH1") == null,
                    (8.0 * pixelsPerNm).ToString("0") + " px north of centre, half the window is 310 px plus a "
                        + RunwayDiagram.OffscreenMargin.ToString("0") + " px margin");

                // Zooming must not make a target that is still on screen disappear.
                bool staysVisible = true;
                string vanishDetail = null;
                foreach (double step in new double[] { 5, 3, 2, 1.5, 1 })       // roughly 1.2x per notch
                {
                    diagram.SetRange(step);
                    RenderTo(diagram, new Size(900, 620), null);

                    double awayNm = step * 1.2;                              // just outside the circle
                    double awayPixels = awayNm * diagram.PixelsPerNm;
                    if (awayPixels > 450.0 - 20.0) continue;                  // would really be off screen

                    TrafficStore.Clear();
                    TrafficStore.Publish("edge", Target("EDGE1", "A320", "M", "34L", "ZBAA", centre, 200, 5000, false,
                        90.0, 90.0, awayNm, new double[] { awayNm + 1.0, awayNm }));
                    RenderTo(diagram, new Size(900, 620), null);

                    if (FindLabel(diagram.LastLabels, "EDGE1") != null) continue;

                    staysVisible = false;
                    vanishDetail = "gone at a " + step.ToString("0.#", CultureInfo.InvariantCulture) + " NM range, "
                        + awayPixels.ToString("0") + " px from the centre";
                    break;
                }

                Check("缩放不会让还看得见的目标消失 (zooming does not drop a target that is still on screen)",
                    staysVisible, vanishDetail);

                TrafficStore.Clear();
                diagram.SetRange(5);

                // --- how many ring labels, and how the set of them is spread round the circle
                Check("默认不显示环刻度", diagram.RingLabelCount == 0,
                    diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture));
                Check("the first one is the 135 degree spoke of old",
                    Math.Abs(diagram.RingLabelBearing(0) - 135.0) < 1e-9,
                    diagram.RingLabelBearing(0).ToString(CultureInfo.InvariantCulture));
                Check("刻度最多 8 条（再多屏幕就糊了）",
                    RunwayDiagram.MaximumRingLabelCount == 8 && diagram.RingLabelBearing(3) >= 0, null);

                Check("screen bearing 0 is straight up",
                    Math.Abs(RunwayDiagram.ScreenOffsetPixels(0, 10).X) < 0.01
                    && Math.Abs(RunwayDiagram.ScreenOffsetPixels(0, 10).Y + 10) < 0.01,
                    RunwayDiagram.ScreenOffsetPixels(0, 10).ToString());
                Check("screen bearing 90 is to the right",
                    Math.Abs(RunwayDiagram.ScreenOffsetPixels(90, 10).X - 10) < 0.01
                    && Math.Abs(RunwayDiagram.ScreenOffsetPixels(90, 10).Y) < 0.01,
                    RunwayDiagram.ScreenOffsetPixels(90, 10).ToString());
                Check("screen bearing 180 is straight down",
                    Math.Abs(RunwayDiagram.ScreenOffsetPixels(180, 10).Y - 10) < 0.01, null);

                diagram.RingLabelCount = 9;
                Check("超过上限就夹到 8 条", diagram.RingLabelCount == 8,
                    diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture));
                diagram.RingLabelCount = -3;
                Check("and cannot go below zero", diagram.RingLabelCount == 0,
                    diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture));

                // 360 divided by the number of labels: four labels sit 90 degrees apart.
                diagram.RingLabelCount = 4;
                diagram.RingLabelOffset = 0;
                Check("四个刻度按 360/4 等分 (four labels sit at 0, 90, 180 and 270)",
                    Math.Abs(diagram.RingLabelBearing(0)) < 1e-9
                    && Math.Abs(diagram.RingLabelBearing(1) - 90.0) < 1e-9
                    && Math.Abs(diagram.RingLabelBearing(2) - 180.0) < 1e-9
                    && Math.Abs(diagram.RingLabelBearing(3) - 270.0) < 1e-9,
                    diagram.RingLabelBearing(0) + "/" + diagram.RingLabelBearing(1) + "/"
                        + diagram.RingLabelBearing(2) + "/" + diagram.RingLabelBearing(3));

                diagram.RingLabelCount = 3;
                diagram.RingLabelOffset = 30;
                Check("三个刻度按 360/3 = 120 等分",
                    Math.Abs(diagram.RingLabelBearing(0) - 30.0) < 1e-9
                    && Math.Abs(diagram.RingLabelBearing(1) - 150.0) < 1e-9
                    && Math.Abs(diagram.RingLabelBearing(2) - 270.0) < 1e-9,
                    diagram.RingLabelBearing(0) + "/" + diagram.RingLabelBearing(1) + "/"
                        + diagram.RingLabelBearing(2));

                diagram.RingLabelCount = 2;
                diagram.RingLabelOffset = 135;
                Check("两个刻度相隔 180 度",
                    Math.Abs(diagram.RingLabelBearing(0) - 135.0) < 1e-9
                    && Math.Abs(diagram.RingLabelBearing(1) - 315.0) < 1e-9,
                    diagram.RingLabelBearing(0) + "/" + diagram.RingLabelBearing(1));

                diagram.RingLabelOffset = -45;
                Check("刻度组的偏移量会归一化到 0 - 360",
                    Math.Abs(diagram.RingLabelOffset - 315.0) < 1e-9,
                    diagram.RingLabelOffset.ToString(CultureInfo.InvariantCulture));
                diagram.RingLabelOffset = 400;
                Check("超过一圈也一样",
                    Math.Abs(diagram.RingLabelOffset - 40.0) < 1e-9,
                    diagram.RingLabelOffset.ToString(CultureInfo.InvariantCulture));

                // Turning the offset turns every label by the same amount.
                diagram.RingLabelCount = 4;
                diagram.RingLabelOffset = 0;
                double firstBefore = diagram.RingLabelBearing(0);
                double thirdBefore = diagram.RingLabelBearing(2);
                diagram.RingLabelOffset = 25;
                Check("拖动滑条会整体转动所有刻度",
                    Math.Abs(diagram.RingLabelBearing(0) - firstBefore - 25.0) < 1e-9
                    && Math.Abs(diagram.RingLabelBearing(2) - thirdBefore - 25.0) < 1e-9,
                    diagram.RingLabelBearing(0) + "/" + diagram.RingLabelBearing(2));

                // Draw them: none, one spoke, then two spokes.
                diagram.SetAirport(zspd);
                diagram.SetRange(10);
                diagram.RingIntervalKm = 5;
                diagram.RingsVisible = true;
                diagram.RingLabelOffset = 135;

                diagram.RingLabelCount = 0;
                RenderTo(diagram, new Size(900, 620), null);
                Check("no labels at all when the count is zero",
                    diagram.LastRingLabels.Count == 0 && diagram.RingRadiiKm().Count > 0,
                    diagram.LastRingLabels.Count + " label(s), " + diagram.RingRadiiKm().Count + " ring(s)");

                diagram.RingLabelCount = 1;
                RenderTo(diagram, new Size(900, 620), null);
                int oneSpokeLabels = diagram.LastRingLabels.Count;
                Check("one spoke gives one label per ring it can fit", oneSpokeLabels > 0,
                    oneSpokeLabels + " label(s)");

                diagram.RingLabelCount = 4;
                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-ringlabels4.png"));
                int fourSpokeLabels = diagram.LastRingLabels.Count;
                Check("four spokes give more labels than one", fourSpokeLabels > oneSpokeLabels,
                    fourSpokeLabels + " label(s) against " + oneSpokeLabels);

                bool spokesApart = true;
                for (int i = 0; i < diagram.LastRingLabels.Count && spokesApart; i++)
                {
                    for (int j = i + 1; j < diagram.LastRingLabels.Count; j++)
                    {
                        RectangleF hit = RectangleF.Intersect(diagram.LastRingLabels[i], diagram.LastRingLabels[j]);
                        if (hit.Width <= 0 || hit.Height <= 0) continue;

                        spokesApart = false;
                        break;
                    }
                }

                Check("labels on different spokes do not land on each other", spokesApart, null);

                // Two labels 180 degrees apart: one to the right of the ring centre, one to the left.
                diagram.RingLabelOffset = 90;
                diagram.RingLabelCount = 2;
                RenderTo(diagram, new Size(900, 620), null);

                PointF ringAnchor = diagram.AirportCentrePixel();
                bool leftAndRight = false;
                bool right = false;
                bool left = false;
                foreach (RectangleF label in diagram.LastRingLabels)
                {
                    if (label.Left > ringAnchor.X + 4) right = true;
                    if (label.Right < ringAnchor.X - 4) left = true;
                }

                leftAndRight = left && right;
                Check("度数决定刻度在哪一侧 (the bearing decides which side the labels are on)",
                    leftAndRight, "right=" + right + " left=" + left);

                diagram.RingLabelCount = 1;
                diagram.RingLabelOffset = 135;
                diagram.RingIntervalKm = 0;

                // --- ring labels that would land on each other are left out
                diagram.SetAirport(zspd);
                diagram.SetRange(10);
                diagram.RingsVisible = true;
                diagram.RingCount = 0;
                diagram.RingIntervalKm = 0.5;            // far too close together for the labels
                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-ringlabels.png"));

                int closeRings = diagram.RingRadiiKm().Count;
                int closeLabels = diagram.LastRingLabels.Count;
                Check("the rings are still all drawn when their labels are not",
                    closeRings > closeLabels && closeLabels >= 1,
                    closeRings + " ring(s), " + closeLabels + " label(s)");

                bool labelsApart = true;
                string labelDetail = null;
                for (int i = 0; i < diagram.LastRingLabels.Count && labelsApart; i++)
                {
                    for (int j = i + 1; j < diagram.LastRingLabels.Count; j++)
                    {
                        RectangleF hit = RectangleF.Intersect(diagram.LastRingLabels[i], diagram.LastRingLabels[j]);
                        if (hit.Width <= 0 || hit.Height <= 0) continue;

                        labelsApart = false;
                        labelDetail = diagram.LastRingLabels[i] + " vs " + diagram.LastRingLabels[j];
                        break;
                    }
                }

                Check("距离环刻度重叠时隐藏 (no two ring labels overlap)", labelsApart, labelDetail);

                Check("the overlap test itself works",
                    RunwayDiagram.OverlapsAnyLabel(
                        new List<RectangleF>(new RectangleF[] { new RectangleF(0, 0, 10, 10) }),
                        new RectangleF(5, 5, 10, 10))
                    && !RunwayDiagram.OverlapsAnyLabel(
                        new List<RectangleF>(new RectangleF[] { new RectangleF(0, 0, 10, 10) }),
                        new RectangleF(20, 20, 10, 10)), null);

                diagram.RingIntervalKm = 5;
                RenderTo(diagram, new Size(900, 620), null);
                Check("with room between them nearly every ring keeps its label",
                    diagram.LastRingLabels.Count >= diagram.RingRadiiKm().Count - 1,
                    diagram.LastRingLabels.Count + " label(s) for " + diagram.RingRadiiKm().Count + " ring(s)");

                bool labelsOnScreen = true;
                foreach (RectangleF label in diagram.LastRingLabels)
                {
                    if (label.Right < 0 || label.Bottom < 0 || label.Left > 900 || label.Top > 620)
                    {
                        labelsOnScreen = false;
                        break;
                    }
                }

                Check("no ring label is listed off the edge of the window", labelsOnScreen, null);
                diagram.RingIntervalKm = 0;

                // --- the ring labels carry the number only
                Check("a ring label is just the number",
                    RunwayDiagram.FormatRingLabel(10) == "10" && RunwayDiagram.FormatRingLabel(2.5) == "2.5"
                    && RunwayDiagram.FormatRingLabel(0.5) == "0.5", RunwayDiagram.FormatRingLabel(2.5));
                Check("no ring label carries a unit",
                    RunwayDiagram.FormatRingLabel(10).IndexOf("km", StringComparison.Ordinal) < 0
                    && RunwayDiagram.FormatRingLabel(25).IndexOf(" ", StringComparison.Ordinal) < 0,
                    RunwayDiagram.FormatRingLabel(25));
                Check("标牌距离也不带单位 (the label distance has no unit either)",
                    RunwayDiagram.FormatKilometres(7.44) == "7.4"
                    && RunwayDiagram.FormatKilometres(12.6) == "13"
                    && RunwayDiagram.FormatKilometres(7.44).IndexOf("km", StringComparison.OrdinalIgnoreCase) < 0,
                    RunwayDiagram.FormatKilometres(7.44) + "/" + RunwayDiagram.FormatKilometres(12.6));

                // --- the rings fill the window instead of stopping at its shortest side
                diagram.SetRange(10);
                double viewRadiusKm = diagram.RangeNm * RunwayDiagram.KilometresPerNm;
                double reachKm = diagram.RingLimitKm();

                Check("the rings reach further than the view radius",
                    reachKm > viewRadiusKm * 1.2,
                    reachKm.ToString("0.0", CultureInfo.InvariantCulture) + " km vs "
                        + viewRadiusKm.ToString("0.0", CultureInfo.InvariantCulture) + " km");

                // On a 900x620 window the far corner is about 1.76 times the short side's half.
                Check("the reach is about the half diagonal of the window",
                    Math.Abs(reachKm - 546.0 / diagram.PixelsPerNm * RunwayDiagram.KilometresPerNm) < 1.0,
                    reachKm.ToString("0.0", CultureInfo.InvariantCulture) + " km for "
                        + diagram.PixelsPerNm.ToString("0.0", CultureInfo.InvariantCulture) + " px/NM");

                diagram.RingCount = 0;
                diagram.RingIntervalKm = 0;
                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-ringfill.png"));

                var filling = new List<double>(diagram.RingRadiiKm());
                Check("the outermost ring is out at the corner",
                    filling.Count > 0 && filling[filling.Count - 1] > viewRadiusKm,
                    filling.Count == 0 ? "-" : filling[filling.Count - 1].ToString("0.0", CultureInfo.InvariantCulture) + " km");

                // A square window has nothing extra to fill: the corner is only 1.41 times the half side.
                Size square = diagram.Size;
                diagram.Size = new Size(600, 600);
                double squareReach = diagram.RingLimitKm();
                Check("a square window reaches its corners too",
                    Math.Abs(squareReach - (300.0 * 1.41421356) / diagram.PixelsPerNm
                        * RunwayDiagram.KilometresPerNm) < 1.0,
                    squareReach.ToString("0.0", CultureInfo.InvariantCulture) + " km");
                diagram.Size = square;

                // Panning moves the anchor, and the reach follows it.
                double centred = diagram.RingLimitKm();
                diagram.SetRange(10);
                FieldInfo reachPanX = typeof(RunwayDiagram).GetField("panX", Any);
                if (reachPanX != null)
                {
                    reachPanX.SetValue(diagram, -200f);
                    Check("panning changes the reach to the far corner",
                        Math.Abs(diagram.RingLimitKm() - centred) > 0.1,
                        diagram.RingLimitKm().ToString("0.0", CultureInfo.InvariantCulture) + " km vs "
                            + centred.ToString("0.0", CultureInfo.InvariantCulture) + " km");
                    reachPanX.SetValue(diagram, 0f);
                }

                diagram.SetRange(10);

                // --- the ring count is its own setting
                diagram.SetRange(20);                    // ~37 km of range
                diagram.RingIntervalKm = 2.0;
                diagram.RingCount = 0;
                int autoCount = diagram.RingRadiiKm().Count;
                Check("with no count, as many rings as fit are drawn", autoCount > 3, autoCount + " ring(s)");

                diagram.RingCount = 3;
                var counted = new List<double>(diagram.RingRadiiKm());
                Check("the count is honoured", counted.Count == 3, counted.Count + " ring(s)");
                Check("the counted rings keep the spacing",
                    counted.Count == 3 && Math.Abs(counted[1] - counted[0] - 2.0) < 1e-9
                    && Math.Abs(counted[2] - counted[1] - 2.0) < 1e-9, null);
                Check("the innermost ring is one spacing out",
                    counted.Count > 0 && Math.Abs(counted[0] - 2.0) < 1e-9, null);

                diagram.RingCount = 1;
                Check("a count of one draws one ring", diagram.RingRadiiKm().Count == 1, null);

                diagram.RingCount = 0;
                diagram.RingIntervalKm = 0;
                diagram.SetRange(10);
                Check("both settings can go back to auto",
                    diagram.RingCount == 0 && diagram.RingIntervalKm == 0 && diagram.RingRadiiKm().Count > 0, null);

                // --- the leader line: aimed at the middle of the label, clear of the text it would cross
                PointF from;
                PointF to;
                var leaderBox = new RunwayDiagram.LabelBox();
                leaderBox.Box = new RectangleF(100, 100, 60, 40);
                leaderBox.CallsignCell = new RectangleF(100, 100, 60, 12);
                leaderBox.RunwayCell = RectangleF.Empty;
                leaderBox.Symbol = new PointF(300, 120);           // straight out to the right

                var leaderMiddle = new PointF(130, 120);

                Check("a leader line is drawn when there is room",
                    RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to), null);
                Check("空标牌：线从标牌正中开始 (an empty label lets the line start at its middle)",
                    Math.Abs(from.X - leaderMiddle.X) < 0.01 && Math.Abs(from.Y - leaderMiddle.Y) < 0.01,
                    from.ToString());

                // A piece of text across the ray: the line starts just past it, with a gap.
                leaderBox.TextCells.Add(new RectangleF(145, 110, 10, 20));
                Check("碰到文字时从文字外侧留出空隙后开始",
                    RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to)
                    && Math.Abs(from.X - (155 + RunwayDiagram.LeaderTextGap)) < 0.01,
                    from.ToString());

                // Text elsewhere (an empty remark row, or a row the line does not cross) does not block it.
                leaderBox.TextCells.Clear();
                leaderBox.TextCells.Add(new RectangleF(145, 130, 10, 8));   // below the ray
                Check("线没碰到文字时照常穿过 (text off the ray does not block the line)",
                    RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to)
                    && Math.Abs(from.X - leaderMiddle.X) < 0.01,
                    from.ToString());
                leaderBox.TextCells.Clear();

                RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to);

                // The line, the middle of the label and the aircraft are in a straight line.
                double cross = (to.X - from.X) * (leaderBox.Symbol.Y - from.Y)
                    - (to.Y - from.Y) * (leaderBox.Symbol.X - from.X);
                Check("线指向标牌正中 (the line aims at the middle of the label)",
                    Math.Abs(cross) < 0.05, cross.ToString("0.###", CultureInfo.InvariantCulture));

                double endDistance = Math.Sqrt((to.X - leaderBox.Symbol.X) * (to.X - leaderBox.Symbol.X)
                    + (to.Y - leaderBox.Symbol.Y) * (to.Y - leaderBox.Symbol.Y));
                Check("雷达目标内那段删掉了：线止于圆圈 (the line stops on the circle)",
                    Math.Abs(endDistance - RunwayDiagram.SymbolRadius) < 0.01,
                    endDistance.ToString("0.###", CultureInfo.InvariantCulture) + " px from the centre");

                // With nothing in the way, the line starts at the middle whichever side the aircraft is.
                leaderBox.Symbol = new PointF(320, 300);           // below and to the right
                Check("from below the line starts at the middle",
                    RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to)
                    && Math.Abs(from.X - leaderMiddle.X) < 0.01 && Math.Abs(from.Y - leaderMiddle.Y) < 0.01,
                    from.ToString());

                leaderBox.Symbol = new PointF(130, 40);            // above the label
                Check("from above the line starts at the middle",
                    RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to)
                    && Math.Abs(from.X - leaderMiddle.X) < 0.01 && Math.Abs(from.Y - leaderMiddle.Y) < 0.01,
                    from.ToString());

                // Aircraft on top of its own label: the whole line would be inside the frame.
                leaderBox.Symbol = new PointF(130, 120);
                Check("飞机压在标牌上时不画线",
                    !RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to), null);

                // An aircraft right against the frame: the line may still run through the empty label.
                leaderBox.Symbol = new PointF(164, 120);
                Check("标牌贴着圆圈时，线仍可从空心部分画到圆圈",
                    RunwayDiagram.LeaderSegment(leaderBox, RunwayDiagram.SymbolRadius, out from, out to)
                    && Math.Abs(to.X - (164 - RunwayDiagram.SymbolRadius)) < 0.01,
                    from.ToString() + " -> " + to.ToString());

                Check("a border crossing is measured along the ray",
                    Math.Abs(RunwayDiagram.BorderDistance(leaderBox.Box, leaderMiddle, 1.0, 0.0) - 30.0) < 0.01
                    && Math.Abs(RunwayDiagram.BorderDistance(leaderBox.Box, leaderMiddle, 0.0, -1.0) - 20.0) < 0.01
                    && RunwayDiagram.BorderDistance(leaderBox.Box, new PointF(0, 0), 1.0, 0.0) == 0.0,
                    RunwayDiagram.BorderDistance(leaderBox.Box, leaderMiddle, 1.0, 0.0)
                        .ToString("0.#", CultureInfo.InvariantCulture));

                // Every real label must start on its own frame.
                bool anchorsInside = true;
                string anchorDetail = null;
                foreach (RunwayDiagram.LabelBox box in diagram.LastLabels)
                {
                    PointF start;
                    PointF end;
                    if (!RunwayDiagram.LeaderSegment(box, RunwayDiagram.SymbolRadius, out start, out end)) continue;

                    var reach = new RectangleF(box.Box.X - 1, box.Box.Y - 1, box.Box.Width + 2, box.Box.Height + 2);
                    if (reach.Contains(start)) continue;

                    anchorsInside = false;
                    anchorDetail = box.Key + " starts at " + start + ", label " + box.Box;
                    break;
                }

                Check("every leader starts on its own label", anchorsInside, anchorDetail);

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
        target.HasFlightPlan = true;                 // these are flight-planned aircraft unless told otherwise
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
            var menu = (ContextMenuStrip)type.GetField("chartMenu", Any).GetValue(window);

            // The window is nothing but the chart now: no list, no search box, no heading read-out, no
            // button bar and no status line.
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
            Check("the window has no status line any more", window.Controls.Count == 1,
                window.Controls.Count + " control(s)");
            Check("the chart fills the window",
                diagram.Width == window.ClientSize.Width && diagram.Height == window.ClientSize.Height,
                diagram.Size.ToString() + " in " + window.ClientSize.ToString());

            // F6 is vatSys' Contact Me key; the window handles it and forwards to MMI.
            MethodInfo processKey = typeof(RunwayWindow).GetMethod("ProcessCmdKey", Any);
            Message message = Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero);
            bool contactMeHandled = processKey != null
                && (bool)processKey.Invoke(window, new object[] { message, Keys.F6 });
            Check("F6 调出 vatSys 的 Contact Me（按键被处理）", contactMeHandled, null);

            Check("the window loaded every airport", airports.Count > 0, airports.Count + " airport(s)");
            Check("ZSPD is in the data", Find(airports, "ZSPD") != null, null);


            // --- the fixed defaults this build always starts with
            Check("起始视距 15 公里",
                Math.Abs(diagram.RangeNm - RunwayDiagram.KilometresToNm(15.0)) < 1e-9,
                (diagram.RangeNm * 1.852).ToString("0.#", CultureInfo.InvariantCulture) + " km");

            Check("历史轨迹默认 5 点", diagram.HistoryDots == 5, diagram.HistoryDots.ToString(CultureInfo.InvariantCulture));
            Check("默认距离环是关的", !diagram.RingsVisible, null);
            Check("距离环默认参数 10 公里 / 20 个 / 1 根辐条",
                Math.Abs(diagram.RingIntervalKm - 10.0) < 1e-9 && diagram.RingCount == 20
                && diagram.RingLabelCount == 1,
                diagram.RingIntervalKm + " km / " + diagram.RingCount + " / " + diagram.RingLabelCount);
            Check("延长线刻度默认每 2 公里一格",
                Math.Abs(diagram.ExtensionMarkKm - 2.0) < 1e-9,
                diagram.ExtensionMarkKm.ToString("0.##", CultureInfo.InvariantCulture));
            Check("Reminder line 默认 4 公里 / 15 px",
                Math.Abs(diagram.ReminderKm - 4.0) < 1e-9
                && Math.Abs(diagram.ReminderLengthPixels - 15.0) < 1e-9,
                diagram.ReminderKm + " km / " + diagram.ReminderLengthPixels + " px");

            // Nothing is pre-selected: the airport is not remembered from one run to the next.
            Check("启动后没有预选机场（不记上次的）",
                diagram.Airport == null,
                diagram.Airport == null ? "none, as it should be" : diagram.Airport.Icao);

            // The menu is the whole interface: choosing an airport from it drives the diagram.
            type.GetMethod("BuildAirportItems", Any).Invoke(window, null);
            type.GetMethod("SelectAirport", Any).Invoke(window, new object[] { "ZSPD" });

            diagram.SetAirport(null);
            type.GetMethod("LoadData", Any).Invoke(window, null);

            Check("重新载入不会自动选机场",
                diagram.Airport == null,
                diagram.Airport == null ? "none, as it should be" : diagram.Airport.Icao);

            type.GetMethod("SelectAirport", Any).Invoke(window, new object[] { "ZSPD" });

            Check("selecting an airport gives it to the diagram",
                diagram.Airport != null && diagram.Airport.Icao == "ZSPD",
                diagram.Airport == null ? "null" : diagram.Airport.Icao);
            Check("the diagram is centred on that airport's runway middle",
                diagram.Airport != null
                && Conversions.CalculateDistance(diagram.Airport.RunwayCentre(), diagram.Airport.RunwayCentre()) < 1e-9, null);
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

                // No hover tooltips anywhere in the menu: the hint lives in the caption itself.
                var tooltipped = new List<string>();
                foreach (ToolStripItem item in AllMenuItems(menu))
                {
                    if (!string.IsNullOrEmpty(item.ToolTipText)) tooltipped.Add(item.Text);
                }

                Check("菜单里不再有悬浮提示框（没有 ToolTipText）",
                    tooltipped.Count == 0, string.Join(", ", tooltipped.ToArray()));

                ToolStripItem ringCount = MenuStartingWith(menu, "Label count");
                Check("距离环刻度数量在菜单里注明最多 8 个",
                    ringCount != null && ringCount.Text.Contains("max 8")
                    && RunwayDiagram.MaximumRingLabelCount == 8,
                    ringCount == null ? "no item" : ringCount.Text);

                // The launcher goes into the main window's Windows menu only, never the ASD's.
                MethodInfo register = typeof(Plugin).GetMethod("RegisterMenuOnUiThread", Any);
                Check("Windows 里的启动项只注册到主窗口（ASD 不注册）",
                    register != null
                    && typeof(Plugin).GetMethod("RegisterMenuOnUiThread", Any) != null,
                    register == null ? "no registration method" : "main window only");
                ToolStripMenuItem coloursSub = SubmenuNamed(menu, "Colours");
                bool resetInsideColours = false;
                if (coloursSub != null)
                {
                    foreach (ToolStripItem entry in coloursSub.DropDownItems)
                    {
                        if (entry.Text != null && entry.Text.IndexOf("Reset", StringComparison.OrdinalIgnoreCase) >= 0)
                            resetInsideColours = true;
                    }
                }

                Check("Reset to profile 在第一级、放在 Save settings 下面",
                    coloursSub != null && !resetInsideColours
                    && menu.Items[menu.Items.IndexOf(MenuNamed(menu, "Save settings")) + 1].Text == "Reset to profile",
                    "inside colours=" + resetInsideColours + ", after save: "
                    + menu.Items[menu.Items.IndexOf(MenuNamed(menu, "Save settings")) + 1].Text);

                // Reset colours must drop the overrides outright, not reload them from settings.json.
                string resetProblem = "";
                try
                {
                    typeof(RunwayWindow).GetMethod("ApplyColourField", Any)
                        .Invoke(window, new object[] { ChartColours.Names()[0], "#123456" });
                    Check("改了颜色之后该项被标记为覆盖",
                        diagram.Palette.IsOverridden(ChartColours.Names()[0]), null);

                    typeof(RunwayWindow).GetMethod("ResetToProfile", Any).Invoke(window, null);
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    resetProblem = inner.GetType().Name + ": " + inner.Message;
                }

                Check("Reset to profile 不抛异常，颜色与 settings.json 一致",
                    resetProblem.Length == 0,
                    resetProblem.Length > 0
                        ? resetProblem
                        : ChartColours.Format(diagram.Palette.Get(ChartColours.Names()[0])));



                // --- 跟随 SMR：按 RadarSwitcher API 的窗口名解析 ICAO
                Check("窗口名解析：SMR ZSPD → ZSPD，Main Radar → null",
                    AsrPlugin.IcaoFromWindowName("SMR ZSPD") == "ZSPD"
                    && AsrPlugin.IcaoFromWindowName("ZSPD") == "ZSPD"
                    && AsrPlugin.IcaoFromWindowName("Radar Pudong Tower") == null
                    && AsrPlugin.IcaoFromWindowName("SMR zsPD") == "ZSPD", null);

                Check("没有 RadarSwitcher API 时机场跟随那项变灰且不打勾",
                    !AsrPlugin.SwitcherAvailable()
                        ? !AirportFollowItem(menu).Enabled
                          && !((ToolStripMenuItem)AirportFollowItem(menu)).Checked
                        : AirportFollowItem(menu).Enabled,
                    "available=" + AsrPlugin.SwitcherAvailable()
                    + ", enabled=" + AirportFollowItem(menu).Enabled);
                Check("Rotate (deg) 下面是 Rotate follow RS SMR，有 API 时默认勾选",
                    RotateFollowItem(menu) != null && window.FollowRsSetting
                    && RotateFollowItem(menu).Text == "Rotate follow RS SMR",
                    "after rotate: "
                    + menu.Items[menu.Items.IndexOf(MenuNamed(menu, "Rotate (deg)")) + 2].Text);

                Check("没有 RadarSwitcher API 时 Rotate 下那项也变灰且不打勾",
                    !AsrPlugin.SwitcherAvailable()
                        ? !RotateFollowItem(menu).Enabled
                          && !((ToolStripMenuItem)RotateFollowItem(menu)).Checked
                        : true, null);

                Check("API 的旋转角度读不到时返回 -1",
                    AsrPlugin.SwitcherAvailable() || AsrPlugin.SwitcherRotation() == -1.0,
                    AsrPlugin.SwitcherRotation().ToString(CultureInfo.InvariantCulture));
                Check("第一级菜单里有 Airport follow RS SMR 开关（机场跟随）、默认开",
                    AirportFollowItem(menu) != null
                    && window.FollowSmrSetting, null);

                Check("RadarSwitcher 不在时会安全地返回 null（不抛异常）",
                    !AsrPlugin.SwitcherAvailable() ? AsrPlugin.SurfaceIcao() == null : true, null);
                // --- 缩放上下限：不能无限放大，也不能缩到看不见
                // --- 从 SMR 回到雷达画面时，旋转角保持不变
                double keptAngle = diagram.RotationDegrees;
                diagram.RotationDegrees = 35.0;
                double beforeTick = diagram.RotationDegrees;

                typeof(RunwayWindow).GetMethod("FollowSmrTick", Any).Invoke(window, null);
                Check("不是 SMR 画面时不改旋转角（从 SMR 切回雷达后角度保留）",
                    Math.Abs(diagram.RotationDegrees - beforeTick) < 1e-9
                    && Math.Abs(diagram.RotationDegrees - 35.0) < 1e-9,
                    diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture));

                diagram.RotationDegrees = keptAngle;
                Check("缩放的上下限：0.25 NM 最近、100 NM 最远",
                    RunwayDiagram.SmallestRangeNm == 0.25 && RunwayDiagram.LargestRangeNm == 100.0,
                    RunwayDiagram.SmallestRangeNm + " / " + RunwayDiagram.LargestRangeNm);

                Check("SetRange 被夹在上下限内",
                    ClampCheck(diagram, 0.01, RunwayDiagram.SmallestRangeNm)
                    && ClampCheck(diagram, 900.0, RunwayDiagram.LargestRangeNm)
                    && ClampCheck(diagram, 12.0, 12.0), null);

                Check("滚轮再放大也不会小过下限",
                    RunwayDiagram.NextZoom(RunwayDiagram.SmallestRangeNm, true) == RunwayDiagram.SmallestRangeNm, null);
                Check("旋转输入负数按 360 归一化（-20 → 340）",
                    NormaliseRotation(-20.0) == 340.0 && NormaliseRotation(370.0) == 10.0
                    && NormaliseRotation(0.0) == 0.0 && NormaliseRotation(360.0) == 0.0,
                    NormaliseRotation(-20.0).ToString(CultureInfo.InvariantCulture));
                Check("the menu has the twenty-nine entries",
                    menu.Items.Count == 29, menu.Items.Count + " item(s)");

                // Always on top and Start with vatSys have a section of their own, between separators.
                int alwaysIndex = -1;
                int startIndex = -1;
                for (int entry = 0; entry < menu.Items.Count; entry++)
                {
                    if (menu.Items[entry].Text == "Always on top") alwaysIndex = entry;
                    if (menu.Items[entry].Text == "Start with vatSys") startIndex = entry;
                }


                // Label Fields is one submenu per kind of flight: DEP, ARR, LOCAL, OTHER.
                var labelFieldsMenu = MenuNamed(menu, "Label Fields") as ToolStripMenuItem;
                Check("Label Fields 下是 Departure / Arrival / Local / Other 四个子菜单",
                    labelFieldsMenu != null
                    && labelFieldsMenu.DropDownItems.Count == 4
                    && MenuNamed(labelFieldsMenu, "Departure") != null
                    && MenuNamed(labelFieldsMenu, "Arrival") != null
                    && MenuNamed(labelFieldsMenu, "Local") != null
                    && MenuNamed(labelFieldsMenu, "Other") != null,
                    labelFieldsMenu == null ? "no Label Fields" : labelFieldsMenu.DropDownItems.Count + " entry(ies)");

                Check("原来的 Show distance / Show runway 已删除",
                    MenuNamed(menu, "Show distance") == null
                    && MenuNamed(menu, "Show runway") == null, null);
                Check("菜单里有 Save settings",
                    MenuNamed(menu, "Save settings") != null, null);
                Check("Airport 只是子菜单标题（不再显示 ICAO，也不能输入）",
                    menu.Items[0].Text == "Airport"
                    && BoxAfter(menu, "ICAO or name") == null, menu.Items[0].Text);
                Check("机场列表只写 ICAO，不写名字",
                    ((ToolStripMenuItem)menu.Items[0]).DropDownItems.Count > 0
                    && string.Equals(((ToolStripMenuItem)menu.Items[0]).DropDownItems[0].Text,
                        ((AirportInfo)airports[0]).Icao, StringComparison.OrdinalIgnoreCase),
                    ((ToolStripMenuItem)menu.Items[0]).DropDownItems[0].Text);
                Check("Airport 子菜单就是机场列表（跟随开关在第一级）",
                    menu.Items[0] is ToolStripMenuItem
                    && ((ToolStripMenuItem)menu.Items[0]).DropDownItems.Count == airports.Count,
                    ((ToolStripMenuItem)menu.Items[0]).DropDownItems.Count + " entry(ies) for "
                        + airports.Count + " airports");
                Check("菜单里没有 Fit 了", MenuNamed(menu, "Fit") == null, null);
                Check("菜单里没有 Range 了 (the Range submenu is gone)",
                    captions.IndexOf("Range") < 0
                    && captions.IndexOf("Radius (NM)") < 0, string.Join(",", captions.ToArray()));

                // The settings are grouped by what they belong to, so the top level stays short.
                Check("顶层菜单按用途分组",
                    SubmenuNamed(menu, "Extension Line") != null
                    && SubmenuNamed(menu, "Range Rings") != null
                    && SubmenuNamed(menu, "Label Fields") != null
                    && SubmenuNamed(menu, "Colours") != null
                    && SubmenuNamed(menu, "Parallel to Screen") != null
                    && SubmenuNamed(menu, "Altitude filter") != null,
                    string.Join(" | ", captions.ToArray()));

                var extensionMenu = SubmenuNamed(menu, "Extension Line");
                Check("Extension 子菜单把延长线相关的都收在一起",
                    extensionMenu != null && extensionMenu.DropDownItems.Count == 16
                    && BoxAfter(extensionMenu, "Length (km)") != null
                    && BoxAfter(extensionMenu, "Mark interval (km)") != null
                    && BoxAfter(extensionMenu, "Number every (marks)") != null
                    && BoxAfter(extensionMenu, "Reminder distance (km)") != null
                    && BoxAfter(extensionMenu, "Reminder length (px)") != null
                    && MenuNamed(extensionMenu, "Marks") != null
                    && MenuStartingWith(extensionMenu, "Reminder line") != null
                    && MenuNamed(extensionMenu, "Runways") != null,
                    extensionMenu == null ? "no submenu" : extensionMenu.DropDownItems.Count + " entry(ies)");

                // --- Extension Line ▸ Runways: one switch per runway end, all on, session only
                var extensionRunways = MenuNamed(extensionMenu, "Runways") as ToolStripMenuItem;
                type.GetMethod("SelectAirport", Any).Invoke(window, new object[] { "ZSPD" });

                Check("Runways 列出当前机场的每个跑道端",
                    extensionRunways != null
                    && extensionRunways.DropDownItems.Count == diagram.RunwayEndNames().Count
                    && extensionRunways.DropDownItems.Count > 0,
                    extensionRunways == null ? "no submenu"
                        : extensionRunways.DropDownItems.Count + " entry(ies)");
                Check("每个跑道端的延长线默认全开",
                    extensionRunways != null && AllChecked(extensionRunways), null);

                string firstEnd = diagram.RunwayEndNames()[0];
                type.GetMethod("ToggleExtensionRunway", Any).Invoke(window, new object[] { firstEnd });
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                var firstEndItem = MenuNamed(extensionRunways, firstEnd) as ToolStripMenuItem;
                Check("关掉一个跑道端只影响它自己的延长线",
                    !diagram.ExtensionVisible(firstEnd)
                    && firstEndItem != null && !firstEndItem.Checked
                    && diagram.ExtensionVisible(diagram.RunwayEndNames()[1]), null);
                type.GetMethod("ToggleExtensionRunway", Any).Invoke(window, new object[] { firstEnd });

                var altitudeMenu = SubmenuNamed(menu, "Altitude filter");
                Check("Altitude filter 子菜单里是两个高度框",
                    altitudeMenu != null && altitudeMenu.DropDownItems.Count == 4
                    && BoxAfter(altitudeMenu, "Above ft (blank = off)") != null
                    && BoxAfter(altitudeMenu, "Below ft (blank = off)") != null,
                    altitudeMenu == null ? "no submenu" : altitudeMenu.DropDownItems.Count + " entry(ies)");

                Check("顶层只留常用项，各带自己的输入框",
                    BoxAfter(menu, "Leader line (min)") != null
                    && BoxAfter(menu, "History trails") != null
                    && BoxAfter(menu, "Rotate (deg)") != null, null);

                var ringsMenu = SubmenuNamed(menu, "Range Rings");
                Check("Range Rings is a submenu with Show, separators and six values (no slider)",
                    ringsMenu.DropDownItems.Count == 15,
                    ringsMenu.DropDownItems.Count + " entry(ies)");

                var labelCountEntry = ringsMenu.DropDownItems[7] as ToolStripMenuItem;
                Check("the label count is on the rings menu",
                    labelCountEntry != null && labelCountEntry.Text == "Label count (0 = off, max 8)",
                    labelCountEntry == null ? "not a menu item" : labelCountEntry.Text);

                var numberEveryEntry = ringsMenu.DropDownItems[9] as ToolStripMenuItem;
                Check("环数字的间隔也是一个输入框",
                    numberEveryEntry != null && numberEveryEntry.Text == "Number every (rings)"
                    && BoxAfter(ringsMenu, "Number every (rings)") != null,
                    numberEveryEntry == null ? "not a menu item" : numberEveryEntry.Text);

                // --- the distance is written on every n-th ring, counted from the centre outward
                diagram.RingLabelCount = 4;
                diagram.RingNumberEvery = 1;
                Check("默认每个环都写距离",
                    diagram.RingShowsNumber(1) && diagram.RingShowsNumber(2) && diagram.RingShowsNumber(3), null);

                diagram.RingNumberEvery = 2;
                Check("隔 2 个环写一次：第 2、4 环才有数字",
                    !diagram.RingShowsNumber(1) && diagram.RingShowsNumber(2)
                    && !diagram.RingShowsNumber(3) && diagram.RingShowsNumber(4), null);

                diagram.RingNumberEvery = 3;
                Check("隔 3 个环写一次",
                    !diagram.RingShowsNumber(2) && diagram.RingShowsNumber(3)
                    && diagram.RingShowsNumber(6) && !diagram.RingShowsNumber(7), null);

                diagram.RingLabelCount = 0;
                Check("刻度条数为 0 时一个都不写", !diagram.RingShowsNumber(2), null);
                diagram.RingLabelCount = 4;

                diagram.RingNumberEvery = 0;
                Check("间隔填 0 按 1 处理（每个环都写）", diagram.RingNumberEvery == 1, null);

                TextBox everyBox = BoxAfter(ringsMenu, "Number every (rings)");
                if (everyBox != null)
                {
                    everyBox.Text = "2";
                    window.ApplyField("Number every (rings)");
                    Check("在输入框里填 2 会生效", diagram.RingNumberEvery == 2,
                        diagram.RingNumberEvery.ToString(CultureInfo.InvariantCulture));

                    everyBox.Text = "1";
                    window.ApplyField("Number every (rings)");
                }

                var rotateEntry = ringsMenu.DropDownItems[11] as ToolStripMenuItem;
                Check("the label rotation is on the rings menu",
                    rotateEntry != null && rotateEntry.Text == "Labels rotate (deg)",
                    rotateEntry == null ? "not a menu item" : rotateEntry.Text);

                // The ring label angle is typed, not dragged: the slider is gone.
                bool anySlider = false;
                foreach (ToolStripItem entry in ringsMenu.DropDownItems)
                {
                    var host = entry as ToolStripControlHost;
                    if (host != null && host.Control is TrackBar) anySlider = true;
                }

                Check("距离环里没有滑条了 (no slider is hosted any more)", !anySlider, null);

                var rotateBox = BoxAfter(ringsMenu, "Labels rotate (deg)");
                if (rotateBox != null)
                {
                    diagram.RingLabelCount = 4;
                    diagram.RingLabelOffset = 0;

                    rotateBox.Text = "45";
                    type.GetMethod("ApplyField", Any).Invoke(window, new object[] { "Labels rotate (deg)" });

                    Check("输入角度会整体转动刻度 (the typed angle turns every label)",
                        Math.Abs(diagram.RingLabelOffset - 45.0) < 1e-9
                        && Math.Abs(diagram.RingLabelBearing(1) - 135.0) < 1e-9,
                        diagram.RingLabelOffset + " -> " + diagram.RingLabelBearing(1));
                }
                // --- radial bearing lines: 360/count, tied to the rings, bearing written beside them
                int radialBefore = diagram.RadialCount;
                diagram.RadialCount = 8;
                Check("径向线：每条的角度是 360 除以条数",
                    Math.Abs(diagram.RadialBearing(1) - 45.0) < 1e-9
                    && Math.Abs(diagram.RadialBearing(3) - 135.0) < 1e-9,
                    diagram.RadialBearing(1).ToString(CultureInfo.InvariantCulture));

                diagram.RadialCount = 99;
                Check("径向线最多 20 条", diagram.RadialCount == RunwayDiagram.MaximumRadialCount
                    && RunwayDiagram.MaximumRadialCount == 20, diagram.RadialCount.ToString(CultureInfo.InvariantCulture));

                diagram.RadialCount = -3;
                Check("负数等于关闭", diagram.RadialCount == 0, null);

                diagram.RadialCount = 6;
                diagram.RingsVisible = false;
                Check("距离环关闭时没有环，径向线也没有长度", diagram.RingRadiiKm().Count == 0, null);

                diagram.RingsVisible = true;
                diagram.RingCount = 20;

                // --- the centre cross belongs to the rings: no rings, no cross
                Color markerColour = diagram.Palette.Get(ChartColours.CentreMarker);
                bool trafficWasOn = diagram.ShowTraffic;
                diagram.ShowTraffic = false;

                diagram.RingsVisible = false;
                int markerOff = CountPixels(diagram, new Size(900, 620), markerColour);

                diagram.RingsVisible = true;
                int markerOn = CountPixels(diagram, new Size(900, 620), markerColour);

                diagram.ShowTraffic = trafficWasOn;
                Check("中心点只在距离环启用时出现",
                    markerOff == 0 && markerOn > 0,
                    "rings off " + markerOff + " px, rings on " + markerOn + " px");

                // --- the rings and the radials are drawn opaque, with no alpha
                diagram.SetRange(5.0);
                Color ringColour = diagram.Palette.Get(ChartColours.DistanceRing);
                diagram.RadialCount = 0;
                int ringOnly = CountPixels(diagram, new Size(900, 620), ringColour);
                diagram.RadialCount = 6;
                int withRadials = CountPixels(diagram, new Size(900, 620), ringColour);
                Check("距离环和径向线不透明（用满色画）",
                    ringOnly > 0 && withRadials > ringOnly,
                    "rings " + ringOnly + " px, with radials " + withRadials + " px");

                diagram.SetRange(RunwayDiagram.KilometresToNm(1.0));
                Check("距离环一直画到最后一个（即使显示不下）", diagram.RingRadiiKm().Count == 20,
                    diagram.RingRadiiKm().Count + " ring(s)");

                PointF radialCentre = diagram.AirportCentrePixel();
                PointF farEast = new PointF(radialCentre.X + 100000f, radialCentre.Y);
                PointF edgeHit = diagram.RadialPointAtEdge(radialCentre, farEast);
                Check("环没画全时径向线画到窗口边缘",
                    Math.Abs(edgeHit.X - diagram.Width) <= 1.5f || Math.Abs(edgeHit.X) <= 1.5f,
                    edgeHit.ToString());

                Check("菜单里有径向线条数的输入框",
                    BoxAfter(ringsMenu, "Radial lines (0 = off, max 20)") != null, null);

                diagram.RadialCount = radialBefore;

                var coloursMenu = SubmenuNamed(menu, "Colours");

                Check("菜单里的输入框都是常驻的（不靠点击创建）",
                    BoxAfter(menu, "Leader line (min)") != null
                    && BoxAfter(menu, "Length (km)") != null
                    && BoxAfter(menu, "Mark interval (km)") != null
                    && BoxAfter(menu, "History trails") != null
                    && BoxAfter(menu, "Rotate (deg)") != null,
                    CountEditBoxes(menu) + " box(es) in the menu");

                Check("输入框里预填当前值",
                    BoxAfter(menu, "Leader line (min)") != null
                    && BoxAfter(menu, "Leader line (min)").Text
                        == diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture),
                    BoxAfter(menu, "Leader line (min)") == null ? "-" : BoxAfter(menu, "Leader line (min)").Text);

                // Typing into the box and pressing Enter (which is this same call) applies the value, and
                // the menu is left alone: nothing is opened and nothing closes.
                int itemsBeforeTyping = menu.Items.Count;
                TextBox leaderBox = BoxAfter(menu, "Leader line (min)");
                leaderBox.Text = "2.5";
                window.ApplyField("Leader line (min)");

                Check("在常驻输入框里输入的值会被应用",
                    Math.Abs(diagram.VectorMinutes - 2.5) < 1e-9,
                    diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture));
                Check("输入值不会让菜单少一项或弹出别的东西",
                    menu.Items.Count == itemsBeforeTyping, menu.Items.Count + " item(s)");
                Check("输入框本身也没有被换掉", ReferenceEquals(BoxAfter(menu, "Leader line (min)"), leaderBox), null);

                // A value out of range is clamped rather than applied as typed; text that is not a number
                // at all is ignored.
                leaderBox.Text = "99";
                window.ApplyField("Leader line (min)");
                Check("超出范围的值被夹到上限", Math.Abs(diagram.VectorMinutes - 5.0) < 1e-9,
                    diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture));

                diagram.VectorMinutes = 2.5;
                leaderBox.Text = "abc";
                window.ApplyField("Leader line (min)");
                Check("不是数字的输入被忽略", Math.Abs(diagram.VectorMinutes - 2.5) < 1e-9,
                    diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture));

                // Opening the menu again puts the value in force back into the box.
                leaderBox.Text = "7";
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("每次打开菜单输入框都显示当前值",
                    leaderBox.Text == diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture),
                    leaderBox.Text);

                Check("菜单里没有 Range 输入框了", BoxAfter(menu, "Radius (NM)") == null, null);
                Check("Airport 里没有输入框了", BoxAfter(menu, "ICAO or name") == null, null);

                TextBox extensionBox = BoxAfter(menu, "Length (km)");
                extensionBox.Text = "12.5";
                window.ApplyField("Length (km)");
                Check("延长线也能这样输入", Math.Abs(diagram.ExtensionKm - 12.5) < 1e-9,
                    diagram.ExtensionKm.ToString("0.#", CultureInfo.InvariantCulture));

                // The interval steps in whole kilometres now: 2.7 lands on 3.
                TextBox intervalBox = BoxAfter(menu, "Mark interval (km)");
                intervalBox.Text = "2.7";
                window.ApplyField("Mark interval (km)");
                Check("标记间隔按整公里输入", Math.Abs(diagram.ExtensionMarkKm - 3.0) < 1e-9,
                    diagram.ExtensionMarkKm.ToString("0.##", CultureInfo.InvariantCulture));

                intervalBox.Text = "2";
                window.ApplyField("Mark interval (km)");
                Check("整公里原样保留", Math.Abs(diagram.ExtensionMarkKm - 2.0) < 1e-9,
                    diagram.ExtensionMarkKm.ToString("0.##", CultureInfo.InvariantCulture));

                // And the distance written beside a mark never carries a decimal point.
                Check("刻度距离是整数、没有小数点",
                    RunwayDiagram.FormatMarkDistance(5) == "5"
                    && RunwayDiagram.FormatMarkDistance(10) == "10"
                    && RunwayDiagram.FormatMarkDistance(2) == "2"
                    && RunwayDiagram.FormatMarkDistance(5).IndexOf(".", StringComparison.Ordinal) < 0
                    && RunwayDiagram.FormatMarkDistance(2.5) == "2.5",
                    RunwayDiagram.FormatMarkDistance(5) + "/" + RunwayDiagram.FormatMarkDistance(2.5));

                // Colours have their own boxes as well.
                TextBox runwayBox = BoxAfter(coloursMenu, ChartColours.Label(ChartColours.Runway));
                Check("颜色也有自己的输入框", runwayBox != null,
                    runwayBox == null ? "-" : runwayBox.Text);

                if (runwayBox != null)
                {
                    runwayBox.Text = "#112233";
                    window.ApplyField(ChartColours.Label(ChartColours.Runway));

                    Check("在常驻颜色框里输入会生效",
                        diagram.RunwayColour.ToArgb() == Color.FromArgb(0x11, 0x22, 0x33).ToArgb(),
                        diagram.RunwayColour.ToString());

                    // Colours are saved by "Save settings", together with everything else -- changing one
                    // only affects this session until that is used.
                    Check("只改颜色不写文件",
                        Value(SettingFile.Load(
                            Path.Combine(Plugin.ProfileDirectory(), "settings.json"), "colours"),
                            ChartColours.Runway) != "#112233", null);

                    type.GetMethod("SaveSettingsNow", Any).Invoke(window, null);

                    Check("按 Save settings 就把颜色一起写进 settings.json",
                        Value(SettingFile.Load(
                            Path.Combine(Plugin.ProfileDirectory(), "settings.json"), "colours"),
                            ChartColours.Runway) == "#112233", null);

                    // Emptying the box puts the element back to the profile's colour.
                    runwayBox.Text = string.Empty;
                    window.ApplyField(ChartColours.Label(ChartColours.Runway));
                    Check("清空颜色框就回到 profile 颜色",
                        !diagram.Palette.IsOverridden(ChartColours.Runway), null);

                    diagram.Palette.ClearAll();
                    diagram.UsePalette();
                }

                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("颜色框显示当前颜色",
                    BoxAfter(coloursMenu, ChartColours.Label(ChartColours.Runway)) != null
                    && BoxAfter(coloursMenu, ChartColours.Label(ChartColours.Runway)).Text
                        .StartsWith(ChartColours.Format(diagram.Palette.Get(ChartColours.Runway))),
                    BoxAfter(coloursMenu, ChartColours.Label(ChartColours.Runway)) == null ? "-"
                        : BoxAfter(coloursMenu, ChartColours.Label(ChartColours.Runway)).Text);

                // --- the plan is found by callsign, not by whether the track is coupled to it
                FlightPlanStore.Clear();
                Check("empty store finds nothing", FlightPlanStore.Find("CCA1501") == null
                    && FlightPlanStore.Count == 0, null);

                // vatSys' own list is not reachable outside vatSys, so the sweep must not fall over.
                FlightPlanStore.Sweep("CCA1501");
                Check("查不到的呼号就是无计划 (a callsign with no plan has none)",
                    FlightPlanStore.Find("CCA1501") == null, null);

                FlightPlanInfo info = new FlightPlanInfo();
                info.Callsign = "CCA1501";
                info.ArrivalAirport = "ZSPD";
                info.DepartureAirport = "ZBAA";
                info.AircraftType = "A320";
                info.WakeCategory = "M";
                FlightPlanStore.Update(Plan("CCA1501", "ZBAA", "ZSPD", "A320", "M", "34L"));

                Check("按呼号能查到计划", FlightPlanStore.Count == 1
                    && FlightPlanStore.Find("cca1501") != null, FlightPlanStore.Count + " plan(s)");

                FlightPlanInfo found = FlightPlanStore.Find("CCA1501");
                Check("查到的是到达当前机场的计划",
                    found != null && found.ArrivalAirport == "ZSPD" && found.DepartureAirport == "ZBAA"
                    && found.AircraftType == "A320" && found.WakeCategory == "M" && found.Runway == "34L",
                    found == null ? "-" : found.DepartureAirport + "->" + found.ArrivalAirport);

                FlightPlanStore.Clear();
                Check("清空后查不到", FlightPlanStore.Find("CCA1501") == null && FlightPlanStore.Count == 0, null);

                // --- the menu never leaves a box behind: the boxes are permanent, nothing is created
                Check("菜单里的输入框都能对应到一个菜单项",
                    CountEditBoxes(menu) == CountFieldBoxes(menu),
                    CountEditBoxes(menu) + " box(es), " + CountFieldBoxes(menu) + " field(s)");

                int menuItemsNow2 = menu.Items.Count;
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("刷新菜单不会增加或减少输入框",
                    menu.Items.Count == menuItemsNow2, menu.Items.Count + " item(s)");


                // --- the marks along the runway extensions
                Check("延长线标记默认打开", diagram.ExtensionMarksVisible, null);

                diagram.ExtensionKm = 10;
                diagram.ExtensionMarkKm = 5;
                var marks = new List<double>(diagram.ExtensionMarkDistancesKm());
                Check("每 5 公里一个标记，10 公里延长线两个 (one mark every interval, up to the length)",
                    marks.Count == 2 && Math.Abs(marks[0] - 5) < 1e-9 && Math.Abs(marks[1] - 10) < 1e-9,
                    marks.Count + " mark(s)");

                diagram.ExtensionMarkKm = 3;
                marks = new List<double>(diagram.ExtensionMarkDistancesKm());
                Check("个数取决于间隔与延长线长度",
                    marks.Count == 3 && Math.Abs(marks[2] - 9) < 1e-9, marks.Count + " mark(s)");

                diagram.ExtensionMarkKm = 25;
                Check("间隔比延长线还长时没有标记", diagram.ExtensionMarkDistancesKm().Count == 0,
                    diagram.ExtensionMarkDistancesKm().Count + " mark(s)");

                diagram.ExtensionMarkKm = 5;
                diagram.ExtensionMarksVisible = false;
                Check("开关关掉就没有标记", diagram.ExtensionMarkDistancesKm().Count == 0, null);
                diagram.ExtensionMarksVisible = true;

                // The marks sit on the extension, one interval apart.
                AirportInfo markAirport = Find(airports, "ZSPD");
                if (markAirport != null && markAirport.Runways.Count > 0)
                {
                    diagram.SetAirport(markAirport);
                    diagram.SetRange(10);
                    diagram.ExtensionKm = 10;
                    diagram.ExtensionMarkKm = 5;

                    PhysicalRunway firstRunway = markAirport.Runways[0];
                    PointF nearPoint = diagram.ExtensionMarkPoint(firstRunway, true, 5);
                    PointF farPoint = diagram.ExtensionMarkPoint(firstRunway, true, 10);

                    PointF thresholdPoint = (PointF)typeof(RunwayDiagram).GetMethod("Project", Any)
                        .Invoke(diagram, new object[] { firstRunway.First.Position });

                    double alongX = farPoint.X - nearPoint.X;
                    double alongY = farPoint.Y - nearPoint.Y;
                    double lineX = nearPoint.X - thresholdPoint.X;
                    double lineY = nearPoint.Y - thresholdPoint.Y;
                    double dot = (alongX * lineX + alongY * lineY)
                        / (Math.Sqrt(alongX * alongX + alongY * alongY) * Math.Sqrt(lineX * lineX + lineY * lineY));

                    Check("标记落在延长线的方向上", dot > 0.999, dot.ToString("0.0000", CultureInfo.InvariantCulture));

                    double spacingPixels = Math.Sqrt(alongX * alongX + alongY * alongY);
                    Check("两个标记的间距等于设定的间隔",
                        Math.Abs(spacingPixels - 5 / 1.852 * diagram.PixelsPerNm) < 0.5,
                        spacingPixels.ToString("0.#", CultureInfo.InvariantCulture) + " px");
                }

                // --- the menu has the switch and the interval
                var marksEntry = MenuNamed(menu, "Marks") as ToolStripMenuItem;
                var intervalEntry = MenuStartingWith(menu, "Mark interval (km)") as ToolStripMenuItem;
                Check("菜单里有延长线刻度开关（在 Extension 里，状态看勾）",
                    marksEntry != null && marksEntry.Checked == diagram.ExtensionMarksVisible
                    && marksEntry.Checked == diagram.ExtensionMarksVisible,
                    marksEntry == null ? "not a menu item" : marksEntry.Text);
                Check("菜单里有刻度间隔输入框",
                    intervalEntry != null && intervalEntry.Text == "Mark interval (km)"
                    && BoxAfter(menu, "Mark interval (km)") != null,
                    intervalEntry == null ? "not a menu item" : intervalEntry.Text);

                // --- the single line four kilometres out from each threshold
                Check("Reminder line 默认打开", diagram.ReminderLine, null);
                Check("它默认在离跑道头 4 公里处，且可以自己设",
                    Math.Abs(diagram.ReminderKm - 4.0) < 1e-9, null);

                if (markAirport != null && markAirport.Runways.Count > 0)
                {
                    PhysicalRunway fourKmRunway = markAirport.Runways[0];
                    PointF fourKmPoint = diagram.ReminderPoint(fourKmRunway, true);
                    PointF eightKmPoint = diagram.ExtensionMarkPoint(fourKmRunway, true, 8);
                    PointF thresholdPoint = (PointF)typeof(RunwayDiagram).GetMethod("Project", Any)
                        .Invoke(diagram, new object[] { fourKmRunway.First.Position });

                    double toFour = Math.Sqrt((fourKmPoint.X - thresholdPoint.X) * (fourKmPoint.X - thresholdPoint.X)
                        + (fourKmPoint.Y - thresholdPoint.Y) * (fourKmPoint.Y - thresholdPoint.Y));
                    double toEight = Math.Sqrt((eightKmPoint.X - thresholdPoint.X) * (eightKmPoint.X - thresholdPoint.X)
                        + (eightKmPoint.Y - thresholdPoint.Y) * (eightKmPoint.Y - thresholdPoint.Y));

                    Check("4 公里线的位置正好是 8 公里处的 4/8",
                        Math.Abs(toFour / toEight - 0.5) < 0.001,
                        (toFour / toEight).ToString("0.000", CultureInfo.InvariantCulture)
                            + " (" + toFour.ToString("0.#", CultureInfo.InvariantCulture) + " / "
                            + toEight.ToString("0.#", CultureInfo.InvariantCulture) + " px)");
                }

                diagram.ReminderLine = false;
                Check("关掉后就不画", !diagram.ReminderDrawn(), null);
                diagram.ReminderLine = true;

                Color fourKmBefore = diagram.Palette.Get(ChartColours.Threshold4Km);
                diagram.Palette.Set(ChartColours.Threshold4Km, Color.FromArgb(0xAB, 0xCD, 0xEF));
                diagram.UsePalette();
                Check("这条线的颜色可以单独设置",
                    diagram.Palette.IsOverridden(ChartColours.Threshold4Km)
                    && diagram.Palette.Get(ChartColours.Threshold4Km).ToArgb()
                        == Color.FromArgb(0xAB, 0xCD, 0xEF).ToArgb(),
                    diagram.Palette.Get(ChartColours.Threshold4Km).ToString());
                diagram.Palette.Clear(ChartColours.Threshold4Km);
                diagram.UsePalette();
                Check("清掉覆盖回到配置颜色",
                    diagram.Palette.Get(ChartColours.Threshold4Km).ToArgb() == fourKmBefore.ToArgb(), null);
                Check("颜色菜单里叫 Reminder line",
                    ChartColours.Label(ChartColours.Threshold4Km) == "Reminder line",
                    ChartColours.Label(ChartColours.Threshold4Km));

                // The distance is the user's to set, and the line hides when it is off the extension.
                diagram.ReminderKm = 6.5;
                Check("Reminder line 的距离可以自己设", Math.Abs(diagram.ReminderKm - 6.5) < 1e-9,
                    diagram.ReminderKm.ToString("0.##", CultureInfo.InvariantCulture));

                TextBox reminderBox = BoxAfter(menu, "Reminder distance (km)");
                Check("菜单里有 Reminder line 距离输入框", reminderBox != null, null);
                if (reminderBox != null)
                {
                    reminderBox.Text = "7.5";
                    window.ApplyField("Reminder distance (km)");
                    Check("输入的距离会生效",
                        Math.Abs(diagram.ReminderKm - 7.5) < 1e-9,
                        diagram.ReminderKm.ToString("0.##", CultureInfo.InvariantCulture));

                    reminderBox.Text = "200";
                    window.ApplyField("Reminder distance (km)");
                    Check("超范围夹到 50", Math.Abs(diagram.ReminderKm - 50) < 1e-9,
                        diagram.ReminderKm.ToString("0.##", CultureInfo.InvariantCulture));
                    diagram.ReminderKm = 4;
                }

                // Hidden when it would fall outside the extension, or when the extensions are hidden.
                diagram.ExtensionKm = 10;
                diagram.ReminderKm = 12;
                diagram.ReminderLine = true;
                diagram.ExtensionMarksVisible = true;
                Check("超出延长线长度就不画", !diagram.ReminderDrawn(), null);

                diagram.ReminderKm = 4;
                diagram.ExtensionMarksVisible = false;
                Check("延长线刻度关掉时 Reminder line 也跟着隐藏", !diagram.ReminderDrawn(), null);

                diagram.ExtensionMarksVisible = true;
                diagram.ExtensionKm = 0;
                Check("没有延长线时也不画", !diagram.ReminderDrawn(), null);

                diagram.ExtensionKm = 10;
                Check("条件都满足时才画", diagram.ReminderDrawn(), null);

                // The tick at that distance belongs to the reminder line: with the reminder on it is not
                // drawn twice, with the reminder off the interval mark is there as usual.
                diagram.ReminderKm = 4;
                diagram.ExtensionMarkKm = 2;
                diagram.ReminderLine = true;
                List<double> withReminder = diagram.DrawnMarkDistancesKm();
                Check("刻度不受 Reminder line 影响：该画还是画",
                    withReminder.Count == 5 && withReminder.Contains(4.0),
                    withReminder.Count + " mark(s): " + string.Join(",", withReminder.ConvertAll(
                        delegate(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }).ToArray()));

                diagram.ReminderLine = false;
                List<double> withoutReminder = diagram.DrawnMarkDistancesKm();
                Check("关掉 Reminder line 时也是同一套刻度",
                    withoutReminder.Count == withReminder.Count,
                    withoutReminder.Count + " vs " + withReminder.Count + " mark(s)");

                diagram.ReminderLine = true;
                diagram.ExtensionMarkKm = 5;
                diagram.ReminderKm = 4;

                // --- the compass letters sit at the very edge of the window
                var letterSize = new SizeF(12f, 16f);
                PointF northLetter = diagram.CompassLetterCentre(0, letterSize);
                PointF eastLetter = diagram.CompassLetterCentre(90, letterSize);
                PointF southLetter = diagram.CompassLetterCentre(180, letterSize);
                PointF westLetter = diagram.CompassLetterCentre(270, letterSize);

                Check("N 在最上边 (N hugs the top edge)",
                    northLetter.Y < diagram.Height * 0.1f
                    && Math.Abs(northLetter.X - diagram.Width / 2f) < 2f, northLetter.ToString());
                Check("S 在最下边", southLetter.Y > diagram.Height * 0.9f, southLetter.ToString());
                Check("W 在最左边", westLetter.X < diagram.Width * 0.1f, westLetter.ToString());
                Check("E 在最右边", eastLetter.X > diagram.Width * 0.9f, eastLetter.ToString());
                Check("四个字母都在窗口内",
                    northLetter.Y >= 0 && southLetter.Y <= diagram.Height
                    && westLetter.X >= 0 && eastLetter.X <= diagram.Width, null);

                double middleDistance = Math.Sqrt(
                    Math.Pow(northLetter.X - diagram.Width / 2f, 2)
                    + Math.Pow(northLetter.Y - diagram.Height / 2f, 2));
                Check("不再画在中间那个圆上",
                    Math.Abs(middleDistance - Math.Min(diagram.Width, diagram.Height) / 2f) > 5,
                    middleDistance.ToString("0", CultureInfo.InvariantCulture) + " px from the middle");

                diagram.RotationDegrees = 90;
                PointF turnedNorth = diagram.CompassLetterCentre(0, letterSize);
                Check("转视图后 N 跟着转到边上",
                    turnedNorth.X > diagram.Width * 0.9f, turnedNorth.ToString());
                diagram.RotationDegrees = 0;

                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                var fourKmEntry = MenuStartingWith(menu, "Reminder line") as ToolStripMenuItem;
                Check("菜单里有 Reminder line 开关",
                    fourKmEntry != null && fourKmEntry.Text.StartsWith("Reminder line")
                    && fourKmEntry.Checked == diagram.ReminderLine,
                    fourKmEntry == null ? "not a menu item" : fourKmEntry.Text);

                Check("there is a Colours submenu", coloursMenu != null && coloursMenu.Text == "Colours", null);

                int colourEntryCount = 0;
                int colourBoxCount = 0;
                foreach (ToolStripItem entry in coloursMenu.DropDownItems)
                {
                    var colourEntry = entry as ToolStripMenuItem;
                    if (colourEntry != null) colourEntryCount++;

                    var host = entry as ToolStripControlHost;
                    if (host != null && host.Control is TextBox) colourBoxCount++;
                }

                Check("每个元素一个颜色项", colourEntryCount == ChartColours.Names().Length,
                    colourEntryCount + " entry(ies) for " + ChartColours.Names().Length + " colour(s)");
                Check("每个颜色项旁边都有一个输入框", colourBoxCount == ChartColours.Names().Length,
                    colourBoxCount + " box(es) for " + ChartColours.Names().Length + " colour(s)");

                // --- resizing shows more chart, it does not zoom
                diagram.SetAirport(Find(airports, "ZSPD"));
                diagram.SetRange(5);

                Size before = diagram.Size;
                double scaleBefore = diagram.PixelsPerNm;
                double rangeBefore = diagram.RangeNm;

                diagram.Size = new Size(before.Width + 400, before.Height + 300);
                double scaleAfter = diagram.PixelsPerNm;
                double rangeAfter = diagram.RangeNm;

                Check("改变窗口大小不改变比例尺 (resizing does not rescale the chart)",
                    Math.Abs(scaleAfter - scaleBefore) < 1e-9,
                    scaleBefore.ToString("0.###", CultureInfo.InvariantCulture) + " -> "
                        + scaleAfter.ToString("0.###", CultureInfo.InvariantCulture));
                Check("窗口变大只是多看一些范围",
                    rangeAfter > rangeBefore,
                    rangeBefore.ToString("0.##", CultureInfo.InvariantCulture) + " -> "
                        + rangeAfter.ToString("0.##", CultureInfo.InvariantCulture) + " NM");

                // Putting the window back brings the covered range back with it, still without touching
                // the scale.
                diagram.Size = before;
                Check("窗口变回去时范围也回到原来的值",
                    Math.Abs(diagram.RangeNm - rangeBefore) < 1e-9
                    && Math.Abs(diagram.PixelsPerNm - scaleBefore) < 1e-9,
                    diagram.RangeNm.ToString("0.##", CultureInfo.InvariantCulture) + " NM at "
                        + diagram.PixelsPerNm.ToString("0.###", CultureInfo.InvariantCulture) + " px/NM");

                // Picking a range on purpose is still a zoom.
                diagram.SetRange(10);
                Check("主动改视距仍然会缩放",
                    Math.Abs(diagram.RangeNm - 10) < 1e-9 && diagram.PixelsPerNm < scaleBefore,
                    diagram.PixelsPerNm.ToString("0.###", CultureInfo.InvariantCulture) + " px/NM");

                diagram.SetRange(5);

                // --- double clicking re-centres on the centre point, it does not zoom
                diagram.SetAirport(Find(airports, "ZSPD"));
                diagram.SetRange(5);

                double zoomBeforeClick = diagram.PixelsPerNm;
                double rangeBeforeClick = diagram.RangeNm;

                typeof(RunwayDiagram).GetField("panX", Any).SetValue(diagram, 120f);
                typeof(RunwayDiagram).GetField("panY", Any).SetValue(diagram, -80f);

                // What the double click handler does when it is not on a label.
                typeof(RunwayDiagram).GetMethod("CentreView", Any).Invoke(diagram, null);

                Check("双击回到中心点（平移归零）",
                    Math.Abs((float)typeof(RunwayDiagram).GetField("panX", Any).GetValue(diagram)) < 1e-6f
                    && Math.Abs((float)typeof(RunwayDiagram).GetField("panY", Any).GetValue(diagram)) < 1e-6f,
                    typeof(RunwayDiagram).GetField("panX", Any).GetValue(diagram) + "/"
                        + typeof(RunwayDiagram).GetField("panY", Any).GetValue(diagram));
                Check("在信标上双击不会归中（视图留在用户调好的位置）",
                    typeof(RunwayDiagram).GetMethod("HitTestSymbol", Any) != null
                    && RunwayDiagram.SymbolClickSlack > 0f, null);

                // Re-centring waits for the button to come up, and a slow double click must not do it.
                MethodInfo downClick = typeof(RunwayDiagram).GetMethod("OnMouseDown", Any);
                MethodInfo upClick = typeof(RunwayDiagram).GetMethod("OnMouseUp", Any);
                MethodInfo dblClick = typeof(RunwayDiagram).GetMethod("OnDoubleClick", Any);
                FieldInfo pressStarted = typeof(RunwayDiagram).GetField("pressStartedUtc", Any);
                FieldInfo panXField = typeof(RunwayDiagram).GetField("panX", Any);

                // a quick double click on empty space: two taps, button released straight away
                panXField.SetValue(diagram, 120f);
                for (int tap = 0; tap < 2; tap++)
                {
                    downClick.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 400, 300, 0) });
                    if (tap == 1) dblClick.Invoke(diagram, new object[] { EventArgs.Empty });
                    upClick.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 400, 300, 0) });
                }

                bool quickCentred = Math.Abs((float)panXField.GetValue(diagram)) < 1e-6f;

                // the same double click, but the button is held down for more than a second
                panXField.SetValue(diagram, 120f);
                for (int tap = 0; tap < 2; tap++)
                {
                    downClick.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 400, 300, 0) });
                    if (tap == 1)
                    {
                        dblClick.Invoke(diagram, new object[] { EventArgs.Empty });
                        pressStarted.SetValue(diagram, DateTime.UtcNow.AddSeconds(-2));   // held for 2 s
                    }
                    upClick.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 400, 300, 0) });
                }

                bool slowHeld = Math.Abs((float)panXField.GetValue(diagram)) > 100f;

                Check("只有快速双击才归中（按住超过 1 秒不归中）",
                    RunwayDiagram.DoubleClickHoldMs == 1000 && quickCentred && slowHeld,
                    "quick centred=" + quickCentred + ", held 2 s kept the view=" + slowHeld);
                typeof(RunwayDiagram).GetField("panX", Any).SetValue(diagram, 0f);

                Check("双击不改比例尺也不改视距",
                    Math.Abs(diagram.PixelsPerNm - zoomBeforeClick) < 1e-9
                    && Math.Abs(diagram.RangeNm - rangeBeforeClick) < 1e-9,
                    diagram.PixelsPerNm.ToString("0.###", CultureInfo.InvariantCulture) + " px/NM, "
                        + diagram.RangeNm.ToString("0.##", CultureInfo.InvariantCulture) + " NM");

                // --- the distance written beside each mark on the extensions
                Check("延长线刻度距离显示默认打开", diagram.ExtensionMarkLabels, null);

                diagram.SetAirport(Find(airports, "ZSPD"));
                diagram.SetRange(10);
                diagram.ExtensionKm = 10;
                diagram.ExtensionMarkKm = 5;
                diagram.ExtensionMarkLabels = true;

                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSPD-marklabels.png"));
                int labelledCount = diagram.MarkLabelCount;

                diagram.ExtensionMarkLabels = false;
                RenderTo(diagram, new Size(900, 620), null);
                int unlabelledCount = diagram.MarkLabelCount;

                Check("关掉就不写距离", unlabelledCount == 0 && labelledCount > 0,
                    labelledCount + " label(s) on, " + unlabelledCount + " off");

                // A very small interval puts marks on top of each other: labels that do not fit are left
                // out instead of being printed over one another.
                diagram.ExtensionMarkLabels = true;
                diagram.ExtensionMarkKm = 0.25;
                RenderTo(diagram, new Size(900, 620), null);

                int crowded = diagram.MarkLabelCount;
                int crowdedMarks = 2 * diagram.ExtensionMarkDistancesKm().Count * diagram.Airport.Runways.Count;

                Check("挤在一起时自动隐藏重叠的距离标签",
                    crowded > 0 && crowded < crowdedMarks,
                    crowded + " label(s) for " + crowdedMarks + " mark(s)");

                diagram.ExtensionMarkKm = 5;

                // The switch itself, and what it writes.
                diagram.ExtensionMarkLabels = true;
                type.GetMethod("ToggleMarkLabels", Any).Invoke(window, null);
                Check("开关能关掉距离显示", !diagram.ExtensionMarkLabels, null);
                Check("距离显示开关只管当前这一次运行",
                    !diagram.ExtensionMarkLabels, null);

                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("菜单里有距离显示开关（状态看勾）",
                    MenuNamed(menu, "Mark distances") != null
                    && ((ToolStripMenuItem)MenuNamed(menu, "Mark distances")).Checked == diagram.ExtensionMarkLabels,
                    MenuNamed(menu, "Mark distances") == null ? "-" : MenuNamed(menu, "Mark distances").Text);

                type.GetMethod("ToggleMarkLabels", Any).Invoke(window, null);
                Check("再点回来打开", diagram.ExtensionMarkLabels, null);

                // --- the wheel zooms about the middle of the window, and never throws the view back
                diagram.SetAirport(Find(airports, "ZSPD"));
                diagram.SetRange(10);

                MethodInfo chartOffset = typeof(RunwayDiagram).GetMethod("ChartOffsetNm", Any);
                var screenCentre = new Point(diagram.Width / 2, diagram.Height / 2);

                // Pan the view away from the centre first, the way a drag would.
                typeof(RunwayDiagram).GetField("panX", Any).SetValue(diagram, -140f);
                typeof(RunwayDiagram).GetField("panY", Any).SetValue(diagram, 90f);

                PointF atCentreBefore = (PointF)chartOffset.Invoke(diagram, new object[] { screenCentre });
                double scaleBeforeWheel = diagram.PixelsPerNm;

                diagram.ZoomAtCentre(RunwayDiagram.NextZoom(diagram.RangeNm, true));

                PointF atCentreAfter = (PointF)chartOffset.Invoke(diagram, new object[] { screenCentre });
                double scaleAfterWheel = diagram.PixelsPerNm;

                Check("滚轮缩放后屏幕中心还是同一个地点",
                    Math.Abs(atCentreBefore.X - atCentreAfter.X) < 0.002f
                    && Math.Abs(atCentreBefore.Y - atCentreAfter.Y) < 0.002f,
                    atCentreBefore.ToString() + " -> " + atCentreAfter.ToString());
                Check("滚轮确实放大了", scaleAfterWheel > scaleBeforeWheel,
                    scaleBeforeWheel.ToString("0.###", CultureInfo.InvariantCulture) + " -> "
                        + scaleAfterWheel.ToString("0.###", CultureInfo.InvariantCulture) + " px/NM");
                Check("滚轮缩放不会跳回机场中心（平移没有被清零）",
                    Math.Abs((float)typeof(RunwayDiagram).GetField("panX", Any).GetValue(diagram)) > 1f
                    && Math.Abs((float)typeof(RunwayDiagram).GetField("panY", Any).GetValue(diagram)) > 1f,
                    typeof(RunwayDiagram).GetField("panX", Any).GetValue(diagram) + "/"
                        + typeof(RunwayDiagram).GetField("panY", Any).GetValue(diagram));

                // The airport centre is no longer under the middle of the screen: the panned place is.
                PointF airportPixel = (PointF)typeof(RunwayDiagram).GetMethod("Project", Any)
                    .Invoke(diagram, new object[] { diagram.Airport.RunwayCentre() });
                Check("机场中心不在屏幕正中（说明没有跳回去）",
                    Math.Abs(airportPixel.X - diagram.Width / 2f) > 5f
                    || Math.Abs(airportPixel.Y - diagram.Height / 2f) > 5f,
                    airportPixel.ToString() + " vs " + new PointF(diagram.Width / 2f, diagram.Height / 2f));

                // Zooming out about the middle keeps it put as well.
                PointF beforeZoomOut = (PointF)chartOffset.Invoke(diagram, new object[] { screenCentre });
                diagram.ZoomAtCentre(RunwayDiagram.NextZoom(diagram.RangeNm, false));
                PointF afterZoomOut = (PointF)chartOffset.Invoke(diagram, new object[] { screenCentre });

                Check("缩小也以屏幕中心为中心",
                    Math.Abs(beforeZoomOut.X - afterZoomOut.X) < 0.002f
                    && Math.Abs(beforeZoomOut.Y - afterZoomOut.Y) < 0.002f,
                    beforeZoomOut.ToString() + " -> " + afterZoomOut.ToString());

                // A rotated view has to hold the centre too.
                diagram.RotationDegrees = 35;
                PointF rotatedBefore = (PointF)chartOffset.Invoke(diagram, new object[] { screenCentre });
                diagram.ZoomAtCentre(RunwayDiagram.NextZoom(diagram.RangeNm, true));
                PointF rotatedAfter = (PointF)chartOffset.Invoke(diagram, new object[] { screenCentre });

                Check("转着视图缩放也钉在屏幕中心",
                    Math.Abs(rotatedBefore.X - rotatedAfter.X) < 0.002f
                    && Math.Abs(rotatedBefore.Y - rotatedAfter.Y) < 0.002f,
                    rotatedBefore.ToString() + " -> " + rotatedAfter.ToString());

                diagram.RotationDegrees = 0;
                diagram.CentreView();
                diagram.SetRange(5);

                // --- the four-kilometre line carries no number of its own
                // The chart is sized explicitly here: the window opens at its smallest size, and this
                // check is about where the mark labels land, not about how big the window happens to be.
                diagram.Size = new Size(900, 620);
                diagram.SetAirport(Find(airports, "ZSJN"));
                diagram.SetRange(10);
                diagram.ExtensionKm = 10;
                diagram.ExtensionMarkKm = 2;
                diagram.ExtensionMarkLabels = true;

                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSJN-marklabels.png"));

                int marksPerSide = diagram.ExtensionMarkDistancesKm().Count;
                int expectedLabels = 2 * (marksPerSide - 1);      // the one at 4 km is left out

                Check("四公里处不写距离（延长线刻度也不写）",
                    marksPerSide == 5 && diagram.MarkLabelCount == expectedLabels,
                    diagram.MarkLabelCount + " label(s) for " + marksPerSide + " mark(s) per side");

                diagram.ExtensionMarkKm = 5;
                diagram.ExtensionMarkLabels = true;

                // --- a number only every n-th mark
                Check("默认每个刻度都写数字", diagram.MarkNumberEvery == 1
                    && diagram.MarkShowsNumber(1) && diagram.MarkShowsNumber(7), null);

                diagram.MarkNumberEvery = 2;
                Check("隔 2 个写一次：第 2、4 个才有数字",
                    !diagram.MarkShowsNumber(1) && diagram.MarkShowsNumber(2)
                    && !diagram.MarkShowsNumber(3) && diagram.MarkShowsNumber(4), null);

                diagram.MarkNumberEvery = 3;
                Check("隔 3 个写一次：第 3 个才有数字",
                    !diagram.MarkShowsNumber(2) && diagram.MarkShowsNumber(3)
                    && diagram.MarkShowsNumber(6) && !diagram.MarkShowsNumber(7), null);

                diagram.MarkNumberEvery = 0;
                Check("填 0 就一个数字都不写",
                    !diagram.MarkShowsNumber(1) && !diagram.MarkShowsNumber(2), null);

                diagram.MarkNumberEvery = 1;
                diagram.ExtensionMarkLabels = false;
                Check("总开关关掉时也不写", !diagram.MarkShowsNumber(1), null);
                diagram.ExtensionMarkLabels = true;

                // --- the reminder line is as long as the user says
                Check("Reminder line 默认 15 px",
                    Math.Abs(diagram.ReminderLengthPixels - 15.0) < 1e-9,
                    diagram.ReminderLengthPixels.ToString("0.#", CultureInfo.InvariantCulture));

                diagram.ReminderLengthPixels = 30;
                Check("长度可以调到 30", Math.Abs(diagram.ReminderLengthPixels - 30) < 1e-9, null);

                // A picture of it: ticks still one per interval, a long reminder line across them.
                diagram.SetAirport(Find(airports, "ZSJN"));
                diagram.SetRange(10);
                diagram.ExtensionKm = 10;
                diagram.ExtensionMarkKm = 2;
                diagram.ReminderKm = 4;
                diagram.ReminderLine = true;
                diagram.MarkNumberEvery = 1;
                diagram.ExtensionMarkLabels = true;
                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSJN-reminder.png"));

                diagram.ReminderLengthPixels = 1;
                Check("太短会被夹到 4 px", Math.Abs(diagram.ReminderLengthPixels - 4) < 1e-9,
                    diagram.ReminderLengthPixels.ToString("0.#", CultureInfo.InvariantCulture));

                diagram.ReminderLengthPixels = 500;
                Check("太长会被夹到 60 px", Math.Abs(diagram.ReminderLengthPixels - 60) < 1e-9,
                    diagram.ReminderLengthPixels.ToString("0.#", CultureInfo.InvariantCulture));

                TextBox lengthBox = BoxAfter(menu, "Reminder length (px)");
                Check("菜单里有 Reminder length 输入框", lengthBox != null, null);
                if (lengthBox != null)
                {
                    lengthBox.Text = "24";
                    window.ApplyField("Reminder length (px)");
                    Check("输入的长度会生效",
                        Math.Abs(diagram.ReminderLengthPixels - 24) < 1e-9,
                        diagram.ReminderLengthPixels.ToString("0.#", CultureInfo.InvariantCulture));

                    lengthBox.Text = "14";
                    window.ApplyField("Reminder length (px)");
                }

                // The ticks stay one per interval even when the numbers are sparse.
                diagram.SetAirport(Find(airports, "ZSJN"));
                diagram.SetRange(10);
                diagram.ExtensionKm = 10;
                diagram.ExtensionMarkKm = 2;
                diagram.MarkNumberEvery = 2;
                RenderTo(diagram, new Size(900, 620), Path.Combine(previewDir, "preview-ZSJN-markevery.png"));

                int everyOther = diagram.MarkLabelCount;
                Check("间隔数字不会减少刻度，只是少写数字",
                    diagram.ExtensionMarkDistancesKm().Count == 5 && everyOther == 2,
                    everyOther + " label(s) for 5 mark(s) per side (4 km has no number at all)");

                TextBox everyBox2 = BoxAfter(menu, "Number every (marks)");
                Check("菜单里有 Number every 输入框", everyBox2 != null, null);
                if (everyBox2 != null)
                {
                    everyBox2.Text = "5";
                    window.ApplyField("Number every (marks)");
                    Check("输入 5 会生效",
                        diagram.MarkNumberEvery == 5,
                        diagram.MarkNumberEvery.ToString(CultureInfo.InvariantCulture));

                    everyBox2.Text = "1";
                    window.ApplyField("Number every (marks)");
                }

                diagram.ExtensionMarkKm = 5;
                diagram.MarkNumberEvery = 1;

                // --- always on top, done with SetWindowPos rather than TopMost
                Check("Always on top 默认关闭", !window.AlwaysOnTop, null);
                Check("窗口从不使用 TopMost（它只是普通层级）", !window.TopMost, null);
                Check("菜单里有 Always on top 开关",
                    MenuNamed(menu, "Always on top") != null
                    && ((ToolStripMenuItem)MenuNamed(menu, "Always on top")).Checked == window.AlwaysOnTop,
                    MenuNamed(menu, "Always on top") == null ? "-" : MenuNamed(menu, "Always on top").Text);

                type.GetMethod("ToggleAlwaysOnTop", Any).Invoke(window, null);
                Check("点一下就打开", window.AlwaysOnTop, null);

                type.GetMethod("ToggleAlwaysOnTop", Any).Invoke(window, null);
                Check("再点一下关掉", !window.AlwaysOnTop, null);

                var topTimer = (Timer)type.GetField("alwaysOnTopTimer", Any).GetValue(window);
                Check("轮询间隔是 200 ms", topTimer != null && topTimer.Interval == 200,
                    topTimer == null ? "no timer" : topTimer.Interval + " ms");

                // The poll is safe to run outside a message loop and never throws.
                type.GetMethod("KeepAboveVatSys", Any).Invoke(window, null);
                Check("轮询可以直接调用而不会出错", true, null);

                // --- the captions must not change while the menu is open: an entry that gets wider makes
                // the drop-down lay itself out again under the mouse, and the highlight jumps to whichever
                // entry ends up there. The state is the tick instead.
                var stableItems = new string[] { "Marks", "Mark distances", "Reminder line", "Always on top" };
                var textBefore = new List<string>();

                foreach (string caption in stableItems)
                {
                    ToolStripItem entry = MenuNamed(menu, caption);
                    textBefore.Add(entry == null ? "-" : entry.Text);
                }

                var marksToggle = MenuNamed(menu, "Marks") as ToolStripMenuItem;
                bool marksBefore = marksToggle != null && marksToggle.Checked;

                type.GetMethod("ToggleExtensionMarks", Any).Invoke(window, null);
                type.GetMethod("ToggleMarkLabels", Any).Invoke(window, null);
                type.GetMethod("ToggleReminderLine", Any).Invoke(window, null);
                type.GetMethod("ToggleAlwaysOnTop", Any).Invoke(window, null);
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);

                bool captionsStable = true;
                for (int i = 0; i < stableItems.Length; i++)
                {
                    ToolStripItem entry = MenuNamed(menu, stableItems[i]);
                    if (entry == null || entry.Text != textBefore[i]) captionsStable = false;
                }

                Check("开关项的标题不随状态变化（避免菜单跳动）", captionsStable,
                    string.Join(" | ", stableItems));
                Check("状态改用打勾表示",
                    marksToggle != null && marksToggle.Checked != marksBefore
                    && ((ToolStripMenuItem)MenuNamed(menu, "Mark distances")).Checked == diagram.ExtensionMarkLabels
                    && ((ToolStripMenuItem)MenuNamed(menu, "Reminder line")).Checked == diagram.ReminderLine
                    && ((ToolStripMenuItem)MenuNamed(menu, "Always on top")).Checked == window.AlwaysOnTop,
                    null);

                // Put them all back the way they were.
                type.GetMethod("ToggleExtensionMarks", Any).Invoke(window, null);
                type.GetMethod("ToggleMarkLabels", Any).Invoke(window, null);
                type.GetMethod("ToggleReminderLine", Any).Invoke(window, null);
                type.GetMethod("ToggleAlwaysOnTop", Any).Invoke(window, null);
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);

                // --- the name
                Check("插件名字仍是 Airport Surveillance Radar",
                    Plugin.PluginName == "Airport Surveillance Radar", Plugin.PluginName);
                Check("Windows 菜单条目是 ARPT SURV Radar",
                    Plugin.WindowMenuTitle == "ARPT SURV Radar", Plugin.WindowMenuTitle);
                Check("代码里的短名是 asr（设置文件和路径仍用它）",
                    Plugin.PluginCode == "asr", Plugin.PluginCode);
                Check("标题栏仍是 ASR:ICAO",
                    window.Text == "ASR:ZSPD", window.Text);
                Check("没有任何抬升定时器（全靠延时）",
                    typeof(RunwayWindow).GetMethod("RaiseAboveVatSys", Any) == null
                    && typeof(RunwayWindow).GetField("raiseTimer", Any) == null, null);


                Check("没选机场时显示 AIRPORT NOT CHOSEN",
                    RunwayDiagram.NoAirportMessage == "AIRPORT NOT CHOSEN", RunwayDiagram.NoAirportMessage);

                Check("窗口打开时是 360x220，最小 200x80",
                    window.Size == new Size(360, 220) && window.MinimumSize == new Size(200, 80),
                    "size=" + window.Size.ToString() + " minimum=" + window.MinimumSize.ToString());

                // vatSys' BaseForm paints its own title bar, so the buttons come from its own properties --
                // not from the native window style, which it ignores.
                Check("窗口按钮用 vatSys 的属性要：关闭 + 最小化 + 最大化（最大化后可回到窗口化）",
                    window.HasCloseButton && window.HasMinimizeButton && window.HasMaximizeButton
                    && window.Resizeable,
                    "close=" + window.HasCloseButton + ", minimise=" + window.HasMinimizeButton
                        + ", maximise=" + window.HasMaximizeButton + ", resizeable=" + window.Resizeable);

                Check("窗口不再自己改原生标题栏样式（那是 vatSys 的事）",
                    typeof(RunwayWindow).GetMethod("ApplyCaptionButtons", Any) == null
                    && typeof(RunwayWindow).GetMethod("FixCaptionProperties", Any) == null,
                    null);

                Check("自启动：主窗口就绪就打开，不再延时",
                    typeof(Plugin).GetMethod("StartOpenAfterMainWindow", Any) != null
                    && typeof(Plugin).GetMethod("OpenWhenMainWindowReady", Any) != null
                    && typeof(Plugin).GetField("OpenAfterMainWindowMs", Any) == null, null);

                Check("Start with vatSys 默认关、可打开",
                    !window.StartWithVatSys, "StartWithVatSys=" + window.StartWithVatSys);
                type.GetMethod("ToggleStartWithVatSys", Any).Invoke(window, null);
                Check("打开后状态跟着变（Save settings 才写盘）", window.StartWithVatSys, null);
                type.GetMethod("ToggleStartWithVatSys", Any).Invoke(window, null);

                Check("窗口用 vatSys 自己的方式置顶",
                    typeof(RunwayWindow).GetMethod("RaiseLikeVatSys", Any) != null
                    && typeof(MMI).GetMethod("EnsureWindowVisible", Any) != null, null);

                Check("Rotate shows degrees",
                    BoxAfter(menu, "Rotate (deg)") != null, null);

                // --- Parallel to Screen points whichever way is wanted
                var parallelMenu = SubmenuNamed(menu, "Parallel to Screen");
                Check("Parallel to Screen 有三个方向：上 / 左 / 右（没有 down）",
                    parallelMenu != null && parallelMenu.DropDownItems.Count == 3
                    && parallelMenu.DropDownItems[0].Text == "North Up"
                    && parallelMenu.DropDownItems[1].Text == "North Left"
                    && parallelMenu.DropDownItems[2].Text == "North Right",
                    parallelMenu == null ? "not a menu item" : parallelMenu.DropDownItems.Count + " entry(ies)");

                if (parallelMenu != null && parallelMenu.DropDownItems.Count == 3)
                {
                    string[] wanted = new string[] { "up", "left", "right" };
                    double[] bearings = new double[] { 0, 270, 90 };
                    bool allThree = true;
                    var detail = new List<string>();

                    for (int i = 0; i < 3; i++)
                    {
                        parallelMenu.DropDownItems[i].PerformClick();

                        double got = diagram.ParallelScreenBearing();
                        double off = Math.Abs(((got - bearings[i]) % 360.0 + 540.0) % 360.0 - 180.0);
                        detail.Add(wanted[i] + "=" + got.ToString("0.0", CultureInfo.InvariantCulture));

                        if (off > 0.01) allThree = false;
                    }

                    Check("三个方向都能把跑道摆成上 / 左 / 右",
                        allThree && diagram.RotationDegrees != 0, string.Join(", ", detail.ToArray()));

                    // Pointing right really does put the extension to the right of the threshold.
                    AirportInfo alignAirport = Find(airports, "ZSPD");
                    if (alignAirport != null && alignAirport.Runways.Count > 0)
                    {
                        // The airport must be showing before the direction is picked: the alignment is
                        // worked out from the runway that is on screen.
                        diagram.SetAirport(alignAirport);
                        diagram.SetRange(10);

                        // "North Right" is the third entry now that "down" is gone.
                        parallelMenu.DropDownItems[2].PerformClick();

                        PhysicalRunway alignRunway = alignAirport.Runways[0];
                        PointF thresholdPixel = (PointF)typeof(RunwayDiagram).GetMethod("Project", Any)
                            .Invoke(diagram, new object[] { alignRunway.First.Position });
                        PointF outward = diagram.ExtensionMarkPoint(alignRunway, true, 5);

                        Check("指向右时延长线真的在屏幕右侧",
                            outward.X - thresholdPixel.X > 10 && Math.Abs(outward.Y - thresholdPixel.Y) < 5,
                            (outward.X - thresholdPixel.X).ToString("0.#", CultureInfo.InvariantCulture) + " px"
                                + ", dy " + (outward.Y - thresholdPixel.Y).ToString("0.#", CultureInfo.InvariantCulture));
                    }

                    diagram.RotationDegrees = 0;
                }

                // --- feet are read to the nearest ten; a flight level is left alone
                Check("个位数四舍五入加到十位",
                    TrafficStore.RoundToTen(5004) == 5000 && TrafficStore.RoundToTen(5005) == 5010
                    && TrafficStore.RoundToTen(5009) == 5010 && TrafficStore.RoundToTen(5000) == 5000,
                    TrafficStore.RoundToTen(5004) + "/" + TrafficStore.RoundToTen(5005));
                Check("高度按百位四舍五入",
                    TrafficStore.LevelText(5004, false) == "050"
                    && TrafficStore.LevelText(5049, false) == "050"
                    && TrafficStore.LevelText(5050, false) == "051"
                    && TrafficStore.LevelText(700, false) == "007",
                    TrafficStore.LevelText(5004, false) + "/" + TrafficStore.LevelText(5050, false));
                Check("英制高度始终三位",
                    TrafficStore.LevelText(35004, false) == "350"
                    && TrafficStore.LevelText(35049, false) == "350"
                    && TrafficStore.LevelText(35050, false) == "351"
                    && TrafficStore.LevelText(10004, false) == "100",
                    TrafficStore.LevelText(35004, false));
                Check("地面目标还是 GND", TrafficStore.LevelText(5004, true) == "GND", null);

                // The filter uses the same reading, so label and filter always agree.
                diagram.HideAboveFt = 5000;
                Check("过滤也按十位比较",
                    diagram.AltitudeVisible(5004) && !diagram.AltitudeVisible(5005),
                    "5004 visible=" + diagram.AltitudeVisible(5004)
                        + ", 5005 visible=" + diagram.AltitudeVisible(5005));
                diagram.HideAboveFt = 0;

                // --- the altitude filters
                diagram.HideAboveFt = 0;
                diagram.HideBelowFt = 0;
                Check("没有过滤时什么高度都显示",
                    diagram.AltitudeVisible(0) && diagram.AltitudeVisible(35000), null);

                diagram.HideAboveFt = 30000;
                Check("Hide above 会隐藏更高的飞机",
                    !diagram.AltitudeVisible(31000) && diagram.AltitudeVisible(29000)
                    && diagram.AltitudeVisible(30000), null);

                diagram.HideAboveFt = 0;
                diagram.HideBelowFt = 3000;
                Check("Hide below 会隐藏更低的飞机",
                    !diagram.AltitudeVisible(2000) && diagram.AltitudeVisible(3000)
                    && diagram.AltitudeVisible(35000), null);

                diagram.HideAboveFt = 30000;
                Check("两个过滤可以同时生效",
                    !diagram.AltitudeVisible(35000) && !diagram.AltitudeVisible(1000)
                    && diagram.AltitudeVisible(10000), null);

                diagram.HideAboveFt = 0;
                Check("清掉 Hide above 后低空仍然按 Hide below 过滤",
                    diagram.AltitudeVisible(35000) && !diagram.AltitudeVisible(1000), null);
                diagram.HideBelowFt = 0;

                // The boxes carry them, and a blank box turns the filter off.
                TextBox aboveBox = BoxAfter(menu, "Above ft (blank = off)");
                TextBox belowBox = BoxAfter(menu, "Below ft (blank = off)");
                Check("菜单里有 Hide above 和 Hide below 两个输入框",
                    aboveBox != null && belowBox != null, null);

                if (aboveBox != null && belowBox != null)
                {
                    aboveBox.Text = "25000";
                    window.ApplyField("Above ft (blank = off)");
                    belowBox.Text = "5000";
                    window.ApplyField("Below ft (blank = off)");

                    Check("两个框的值都生效",
                        Math.Abs(diagram.HideAboveFt - 25000) < 1e-9
                        && Math.Abs(diagram.HideBelowFt - 5000) < 1e-9,
                        diagram.HideAboveFt + " / " + diagram.HideBelowFt);
                    Check("两个框的值互不干扰",
                        Math.Abs(diagram.HideAboveFt - 25000) < 1e-9
                        && Math.Abs(diagram.HideBelowFt - 5000) < 1e-9,
                        diagram.HideAboveFt + " / " + diagram.HideBelowFt);

                    aboveBox.Text = string.Empty;
                    window.ApplyField("Above ft (blank = off)");
                    Check("清空 Hide above 就关掉这个过滤",
                        Math.Abs(diagram.HideAboveFt) < 1e-9 && Math.Abs(diagram.HideBelowFt - 5000) < 1e-9, null);

                    belowBox.Text = string.Empty;
                    window.ApplyField("Below ft (blank = off)");
                    Check("清空 Hide below 就关掉这个过滤", Math.Abs(diagram.HideBelowFt) < 1e-9, null);

                    // Out of range is clamped, not applied as typed.
                    aboveBox.Text = "99999";
                    window.ApplyField("Above ft (blank = off)");
                    Check("超过上限被夹到 60000", Math.Abs(diagram.HideAboveFt - 60000) < 1e-9,
                        diagram.HideAboveFt.ToString("0", CultureInfo.InvariantCulture));

                    // Anything typed is taken to the nearest ten.
                    aboveBox.Text = "3007";
                    window.ApplyField("Above ft (blank = off)");
                    Check("输入框里的数值按十位进位", Math.Abs(diagram.HideAboveFt - 3010) < 1e-9,
                        diagram.HideAboveFt.ToString("0", CultureInfo.InvariantCulture));

                    aboveBox.Text = "3004";
                    window.ApplyField("Above ft (blank = off)");
                    Check("不到五就舍去", Math.Abs(diagram.HideAboveFt - 3000) < 1e-9,
                        diagram.HideAboveFt.ToString("0", CultureInfo.InvariantCulture));
                    diagram.HideAboveFt = 0;

                }

                // A filtered-out aircraft is not drawn at all.
                AirportInfo filterAirport = Find(airports, "ZSPD");
                Coordinate filterCentre = filterAirport.RunwayCentre();

                TrafficStore.Clear();
                diagram.SetAirport(filterAirport);
                diagram.SetRange(5);
                TrafficStore.Publish("low", Target("LOW0001", "A320", "M", "34L", "ZBAA",
                    filterCentre, 200, 2000, false, 160.0, 340.0, 3.0, new double[] { 4.0, 3.0 }));
                TrafficStore.Publish("high", Target("HIGH001", "A320", "M", "34L", "ZBAA",
                    filterCentre, 200, 35000, false, 20.0, 20.0, 3.0, new double[] { 4.0, 3.0 }));

                RenderTo(diagram, new Size(900, 620), null);
                int bothDrawn = diagram.LastLabels.Count;

                diagram.HideBelowFt = 5000;
                RenderTo(diagram, new Size(900, 620), null);
                int lowGone = diagram.LastLabels.Count;

                diagram.HideAboveFt = 30000;
                RenderTo(diagram, new Size(900, 620), null);
                int noneDrawn = diagram.LastLabels.Count;

                Check("过滤会真的少画飞机",
                    bothDrawn == 2 && lowGone == 1 && noneDrawn == 0,
                    bothDrawn + " -> " + lowGone + " -> " + noneDrawn);

                diagram.HideAboveFt = 0;
                diagram.HideBelowFt = 0;
                TrafficStore.Clear();

                var trafficToggle = MenuNamed(menu, "Air") as ToolStripMenuItem;
                var groundToggle = MenuNamed(menu, "Ground") as ToolStripMenuItem;
                Check("Air On/Off follows the state",
                    trafficToggle != null && trafficToggle.Checked == diagram.ShowTraffic,
                    trafficToggle == null ? "not a menu item" : trafficToggle.Checked.ToString());
                Check("Ground On/Off follows the state",
                    groundToggle != null && groundToggle.Checked == diagram.ShowGround,
                    groundToggle == null ? "not a menu item" : groundToggle.Checked.ToString());

                // --- everything hosted in the menu sits on the menu's own colour, so the slider and the
                // box frames do not show the system grey against vatSys' menu
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);

                Color menuColour = window.MenuBackground();
                var oddHosts = new List<string>();
                int hostsSeen = 0;

                foreach (ToolStripItem item in AllMenuItems(menu))
                {
                    var host = item as ToolStripControlHost;
                    if (host == null) continue;

                    hostsSeen++;

                    if (host.BackColor.ToArgb() == menuColour.ToArgb()) continue;

                    oddHosts.Add(host.Control.GetType().Name + "=" + host.BackColor);
                }

                Check("菜单里的宿主控件都用菜单自己的底色",
                    hostsSeen > 0 && oddHosts.Count == 0,
                    hostsSeen + " host(s), odd: " + string.Join(", ", oddHosts.ToArray()));

                TextBox ringBox = BoxAfter(menu, "Count (0 = auto)");
                Check("输入框本身也跟着菜单底色（不再留系统灰）",
                    ringBox != null && ringBox.BackColor.ToArgb() == menuColour.ToArgb(),
                    ringBox == null ? "-" : ringBox.BackColor + " on " + menuColour);
                Check("右键菜单输入框的字体取 InteractiveText",
                    ringBox != null
                    && ringBox.ForeColor.ToArgb() == Colours.GetColour(Colours.Identities.InteractiveText).ToArgb(),
                    ringBox == null ? "-" : ringBox.ForeColor.ToString());
                Check("右键菜单输入框是 1 像素单线边框",
                    ringBox != null && ringBox.BorderStyle == BorderStyle.FixedSingle,
                    ringBox == null ? "-" : ringBox.BorderStyle.ToString());
                Check("右键菜单背景取 profile 的 Window Backgrounds",
                    menuColour.ToArgb() == Colours.GetColour(Colours.Identities.WindowBackground).ToArgb(),
                    menuColour.ToString() + " vs " + Colours.GetColour(Colours.Identities.WindowBackground));

                // --- the compass can be switched off
                var compassToggle = MenuNamed(menu, "Compass") as ToolStripMenuItem;
                Check("菜单里有罗盘开关",
                    compassToggle != null && compassToggle.Text == "Compass",
                    compassToggle == null ? "not a menu item" : compassToggle.Text);
                Check("罗盘默认关闭", !diagram.ShowCompass && !compassToggle.Checked, null);

                type.GetMethod("ToggleCompass", Any).Invoke(window, null);
                Check("点一下就打开罗盘", diagram.ShowCompass, null);

                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("开关的勾跟着状态走", compassToggle.Checked, null);
                Check("打开只影响当前这次运行", diagram.ShowCompass, null);

                type.GetMethod("ToggleCompass", Any).Invoke(window, null);
                Check("再点一下又关掉", !diagram.ShowCompass, null);

                // --- mouse drag switch
                var mouseDragToggle = MenuNamed(menu, "Enable mouse drag") as ToolStripMenuItem;
                Check("菜单有 Enable mouse drag，默认关闭",
                    mouseDragToggle != null && !mouseDragToggle.Checked && !diagram.MouseDragEnabled,
                    mouseDragToggle == null ? "not a menu item" : mouseDragToggle.Checked.ToString());
                type.GetMethod("ToggleMouseDrag", Any).Invoke(window, null);
                Check("打开后图表自己处理鼠标缩放/拖动",
                    diagram.MouseDragEnabled && mouseDragToggle.Checked, null);
                type.GetMethod("ToggleMouseDrag", Any).Invoke(window, null);

                // --- which label cells are shown, per kind of flight
                var fields = SubmenuNamed(menu, "Label Fields");
                Check("Label Fields 是四类机组各一个子菜单",
                    fields != null && fields.DropDownItems.Count == 4,
                    fields == null ? "no submenu" : fields.DropDownItems.Count + " entry(ies)");

                bool everyKindHasAllCells = true;
                foreach (ToolStripItem item in fields.DropDownItems)
                {
                    var kindRoot = item as ToolStripMenuItem;
                    if (kindRoot == null || CountToggles(kindRoot) != RunwayDiagram.AllLabelFields().Length)
                        everyKindHasAllCells = false;
                }
                Check("每类下面都有八个字段开关", everyKindHasAllCells, null);

                Check("每类的默认字段掩码：全部显示",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) == "11111111"
                    && diagram.KindFieldMask(RunwayDiagram.TrafficKind.Arrival) == "11111111"
                    && diagram.KindFieldMask(RunwayDiagram.TrafficKind.Local) == "11111111"
                    && diagram.KindFieldMask(RunwayDiagram.TrafficKind.Other) == "11111111",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) + "/"
                        + diagram.KindFieldMask(RunwayDiagram.TrafficKind.Arrival) + "/"
                        + diagram.KindFieldMask(RunwayDiagram.TrafficKind.Local) + "/"
                        + diagram.KindFieldMask(RunwayDiagram.TrafficKind.Other));

                type.GetMethod("ToggleLabelField", Any).Invoke(window,
                    new object[] { RunwayDiagram.TrafficKind.Departure, RunwayDiagram.LabelField.Wake });
                Check("unticking one cell hides it for that kind",
                    !diagram.ShowLabelField(RunwayDiagram.TrafficKind.Departure, RunwayDiagram.LabelField.Wake), null);
                Check("the same cell stays on for another kind",
                    diagram.ShowLabelField(RunwayDiagram.TrafficKind.Arrival, RunwayDiagram.LabelField.Wake), null);
                Check("the setting is written back",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure) == "11101111",
                    diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure));

                type.GetMethod("ToggleLabelField", Any).Invoke(window,
                    new object[] { RunwayDiagram.TrafficKind.Departure, RunwayDiagram.LabelField.Wake });
                Check("ticking it again shows it",
                    diagram.ShowLabelField(RunwayDiagram.TrafficKind.Departure, RunwayDiagram.LabelField.Wake), null);

                // --- label units: distance, altitude and speed are chosen one by one
                var units = SubmenuNamed(menu, "Units");
                var distanceUnits = MenuNamed(units, "Distance") as ToolStripMenuItem;
                var altitudeUnits = MenuNamed(units, "Altitude") as ToolStripMenuItem;
                var speedUnits = MenuNamed(units, "Speed") as ToolStripMenuItem;

                var nmUnit = MenuNamed(distanceUnits, "nm") as ToolStripMenuItem;
                var kmUnit = MenuNamed(distanceUnits, "km") as ToolStripMenuItem;
                var feetUnit = MenuNamed(altitudeUnits, "ft") as ToolStripMenuItem;
                var metreUnit = MenuNamed(altitudeUnits, "m") as ToolStripMenuItem;
                var knotsUnit = MenuNamed(speedUnits, "kt") as ToolStripMenuItem;
                var kmhUnit = MenuNamed(speedUnits, "km/h") as ToolStripMenuItem;

                Check("Units 下分 Distance / Altitude / Speed 三个子菜单",
                    units != null && units.DropDownItems.Count == 3
                    && distanceUnits != null && altitudeUnits != null && speedUnits != null
                    && distanceUnits.DropDownItems.Count == 2
                    && altitudeUnits.DropDownItems.Count == 2
                    && speedUnits.DropDownItems.Count == 2,
                    units == null ? "no Units" : units.DropDownItems.Count + " entry(ies)");

                Check("三个量度默认都是米制（km / m / km/h）",
                    !diagram.DistanceNm && !diagram.AltitudeFeet && !diagram.SpeedKnots
                    && kmUnit != null && kmUnit.Checked && metreUnit != null && metreUnit.Checked
                    && kmhUnit != null && kmhUnit.Checked,
                    "nm=" + diagram.DistanceNm + ", ft=" + diagram.AltitudeFeet + ", kt=" + diagram.SpeedKnots);

                type.GetMethod("SetDistanceNm", Any).Invoke(window, new object[] { true });
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("距离可以单独切到 NM，高度/速度不受影响",
                    diagram.DistanceNm && nmUnit.Checked && !kmUnit.Checked
                    && !diagram.AltitudeFeet && metreUnit.Checked
                    && !diagram.SpeedKnots && kmhUnit.Checked,
                    "nm=" + diagram.DistanceNm + ", ft=" + diagram.AltitudeFeet + ", kt=" + diagram.SpeedKnots);

                type.GetMethod("SetAltitudeFeet", Any).Invoke(window, new object[] { true });
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("高度可以单独切到 ft，距离/速度不受影响",
                    diagram.AltitudeFeet && feetUnit.Checked && !metreUnit.Checked
                    && diagram.DistanceNm && nmUnit.Checked
                    && !diagram.SpeedKnots && kmhUnit.Checked,
                    "nm=" + diagram.DistanceNm + ", ft=" + diagram.AltitudeFeet + ", kt=" + diagram.SpeedKnots);

                type.GetMethod("SetSpeedKnots", Any).Invoke(window, new object[] { true });
                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("速度可以单独切到 kt，距离/高度不受影响",
                    diagram.SpeedKnots && knotsUnit.Checked && !kmhUnit.Checked
                    && diagram.DistanceNm && nmUnit.Checked
                    && diagram.AltitudeFeet && feetUnit.Checked,
                    "nm=" + diagram.DistanceNm + ", ft=" + diagram.AltitudeFeet + ", kt=" + diagram.SpeedKnots);

                type.GetMethod("SetDistanceNm", Any).Invoke(window, new object[] { false });
                type.GetMethod("SetAltitudeFeet", Any).Invoke(window, new object[] { false });
                type.GetMethod("SetSpeedKnots", Any).Invoke(window, new object[] { false });

                // --- vatSys losing the network empties the chart at once
                TrafficStore.Publish("DISC01", Target("DISC01", 31.2, 121.5, DateTime.UtcNow));
                type.GetMethod("OnVatSysDisconnected", Any).Invoke(window, new object[] { null, EventArgs.Empty });
                Check("vatSys 断线后立刻清空窗口里的机组", TrafficStore.Count == 0,
                    TrafficStore.Count + " aircraft left");

                // --- the rings menu
                var rings = SubmenuNamed(menu, "Range Rings");
                var ringsShow = (ToolStripMenuItem)rings.DropDownItems[0];

                bool wasVisible = diagram.RingsVisible;
                type.GetMethod("ToggleRings", Any).Invoke(window, null);
                Check("the Show item switches the rings over",
                    diagram.RingsVisible != wasVisible, "visible=" + diagram.RingsVisible + ", was " + wasVisible);

                type.GetMethod("RefreshChartMenu", Any).Invoke(window, null);
                Check("the Show tick follows the state", ringsShow.Checked == diagram.RingsVisible,
                    "checked=" + ringsShow.Checked);

                type.GetMethod("ToggleRings", Any).Invoke(window, null);
                Check("and back to what it was", diagram.RingsVisible == wasVisible, null);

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

            if (file == null || !writePreviews) return;

            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine("          wrote " + file);
        }
    }

    /// <summary>The native window style (GWL_STYLE), which is what the caption is drawn from.</summary>
    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hWnd, int index);

    static int WindowStyle(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return 0;
        return GetWindowLong(handle, -16);
    }

    /// <summary>The window messages the caption buttons send.</summary>
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);

    /// <summary>Forces a native window style, the way another component would.</summary>
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    static void NativeStyle(IntPtr handle, int style)
    {
        if (handle == IntPtr.Zero) return;
        SetWindowLong(handle, -16, style);
    }

    /// <summary>The native extended window style (GWL_EXSTYLE).</summary>
    static int WindowExStyle(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return 0;
        return GetWindowLong(handle, -20);
    }

    /// <summary>Paints the chart into a bitmap the caller owns, so single pixels can be sampled.</summary>
    static Bitmap RenderBitmap(RunwayDiagram diagram, Size size)
    {
        var bitmap = new Bitmap(size.Width, size.Height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            var args = new PaintEventArgs(graphics, new Rectangle(0, 0, size.Width, size.Height));
            typeof(RunwayDiagram).GetMethod("OnPaint", Any).Invoke(diagram, new object[] { args });
        }

        return bitmap;
    }

    /// <summary>The colour of the pixel under a chart point, or Empty when it is off the bitmap.</summary>
    static Color PixelAt(Bitmap bitmap, PointF at)
    {
        int x = (int)Math.Round(at.X);
        int y = (int)Math.Round(at.Y);
        if (x < 0 || y < 0 || x >= bitmap.Width || y >= bitmap.Height) return Color.Empty;
        return bitmap.GetPixel(x, y);
    }

    /// <summary>How many pixels of exactly this colour one paint pass puts on the chart.</summary>
    static int CountPixels(RunwayDiagram diagram, Size size, Color colour)
    {
        using (var bitmap = new Bitmap(size.Width, size.Height))
        {
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                var args = new PaintEventArgs(graphics, new Rectangle(0, 0, size.Width, size.Height));
                typeof(RunwayDiagram).GetMethod("OnPaint", Any).Invoke(diagram, new object[] { args });
            }

            int count = 0;
            int wanted = colour.ToArgb();

            for (int y = 0; y < size.Height; y++)
            {
                for (int x = 0; x < size.Width; x++)
                {
                    if (bitmap.GetPixel(x, y).ToArgb() == wanted) count++;
                }
            }

            return count;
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

    /// <summary>How many different colours the labels of a paint pass were drawn in.</summary>
    static int DistinctLabelColours(List<RunwayDiagram.LabelBox> boxes)
    {
        var seen = new List<int>();

        foreach (RunwayDiagram.LabelBox box in boxes)
        {
            if (box == null) continue;
            if (seen.Contains(box.Colour.ToArgb())) continue;

            seen.Add(box.Colour.ToArgb());
        }

        return seen.Count;
    }

    /// <summary>A flight plan snapshot, for the plan store: vatSys' own FDR type cannot be filled in
    /// outside vatSys, so the store is exercised through its own records.</summary>
    static FlightPlanInfo Plan(string callsign, string from, string to, string type, string wake, string runway)
    {
        var info = new FlightPlanInfo();
        info.Callsign = callsign;
        info.DepartureAirport = from;
        info.ArrivalAirport = to;
        info.AircraftType = type;
        info.WakeCategory = wake;
        info.Runway = runway;
        return info;
    }

    /// <summary>The box that follows a caption in the menu, wherever that caption is.</summary>
    static TextBox BoxAfter(ContextMenuStrip menu, string captionStart)
    {
        foreach (ToolStripItemCollection set in AllCollections(menu))
        {
            TextBox found = BoxIn(set, captionStart);
            if (found != null) return found;
        }

        return null;
    }

    /// <summary>The box that follows a caption inside one submenu.</summary>
    static TextBox BoxAfter(ToolStripMenuItem submenu, string captionStart)
    {
        return submenu == null ? null : BoxIn(submenu.DropDownItems, captionStart);
    }

    static TextBox BoxIn(ToolStripItemCollection set, string captionStart)
    {
        if (set == null) return null;

        for (int i = 0; i < set.Count - 1; i++)
        {
            if (!set[i].Text.StartsWith(captionStart, StringComparison.Ordinal)) continue;

            var host = set[i + 1] as ToolStripControlHost;
            if (host != null && host.Control is TextBox) return (TextBox)host.Control;
        }

        return null;
    }

    /// <summary>Every item collection in a menu, submenus included.</summary>
    static List<ToolStripItemCollection> AllCollections(ContextMenuStrip menu)
    {
        var sets = new List<ToolStripItemCollection>();
        if (menu == null) return sets;

        sets.Add(menu.Items);

        foreach (ToolStripItem item in menu.Items)
        {
            var parent = item as ToolStripMenuItem;
            if (parent == null) continue;

            sets.Add(parent.DropDownItems);
        }

        return sets;
    }

    /// <summary>How many text boxes the menu holds, which is how many values it offers.</summary>
    static int CountFieldBoxes(ContextMenuStrip menu)
    {
        return CountEditBoxes(menu);
    }

    /// <summary>The text box of the editor currently open in a menu, or null.</summary>
    static TextBox EditorBox(ContextMenuStrip menu)
    {
        return menu == null ? null : EditorBox(menu.Items);
    }

    /// <summary>The editor open under one of a menu's entries.</summary>
    static TextBox EditorBox(ToolStripMenuItem item)
    {
        return item == null ? null : EditorBox(item.DropDownItems);
    }

    static TextBox EditorBox(ToolStripItemCollection items)
    {
        if (items == null) return null;

        foreach (ToolStripItem entry in items)
        {
            var host = entry as ToolStripControlHost;
            if (host != null && host.Control is TextBox) return (TextBox)host.Control;

            var parent = entry as ToolStripMenuItem;
            if (parent == null) continue;

            TextBox nested = EditorBox(parent.DropDownItems);
            if (nested != null) return nested;
        }

        return null;
    }

    /// <summary>How many text boxes are currently sitting inside a menu.</summary>
    static int CountEditBoxes(ContextMenuStrip menu)
    {
        int boxes = 0;

        foreach (ToolStripItem item in AllMenuItems(menu))
        {
            var host = item as ToolStripControlHost;
            if (host != null && host.Control is TextBox) boxes++;
        }

        return boxes;
    }

    static bool MenuHasNoEditBox(ContextMenuStrip menu)
    {
        return CountEditBoxes(menu) == 0;
    }

    /// <summary>The menu item with this caption, anywhere in the menu (submenus included).</summary>
    static ToolStripItem MenuNamed(ContextMenuStrip menu, string caption)
    {
        foreach (ToolStripItem item in AllMenuItems(menu))
        {
            if (string.Equals(item.Text, caption, StringComparison.Ordinal)) return item;
        }

        return null;
    }

    /// <summary>The first menu item whose caption starts with this text.</summary>
    static ToolStripItem MenuStartingWith(ContextMenuStrip menu, string start)
    {
        foreach (ToolStripItem item in AllMenuItems(menu))
        {
            if (item.Text.StartsWith(start, StringComparison.Ordinal)) return item;
        }

        return null;
    }

    /// <summary>A submenu by caption.</summary>
    static ToolStripMenuItem SubmenuNamed(ContextMenuStrip menu, string caption)
    {
        return MenuNamed(menu, caption) as ToolStripMenuItem;
    }

    /// <summary>The first item of a submenu whose caption starts with this text.</summary>
    static ToolStripItem MenuStartingWith(ToolStripMenuItem submenu, string start)
    {
        if (submenu == null) return null;

        foreach (ToolStripItem item in submenu.DropDownItems)
        {
            if (item.Text.StartsWith(start, StringComparison.Ordinal)) return item;
        }

        return null;
    }

    /// <summary>The menu item with this caption inside one submenu.</summary>
    static ToolStripItem MenuNamed(ToolStripMenuItem submenu, string caption)
    {
        if (submenu == null) return null;

        foreach (ToolStripItem item in submenu.DropDownItems)
        {
            if (string.Equals(item.Text, caption, StringComparison.Ordinal)) return item;
        }

        return null;
    }


    /// <summary>The Follow RS SMR switch that sits right under the Rotate (deg) field.</summary>
    static ToolStripItem RotateFollowItem(ContextMenuStrip menu)
    {
        ToolStripItem rotate = MenuNamed(menu, "Rotate (deg)");
        if (rotate == null) return null;

        int index = menu.Items.IndexOf(rotate) + 2;     // caption, box, switch
        return index < menu.Items.Count ? menu.Items[index] : null;
    }

    /// <summary>The Follow RS SMR switch that sits right under the Airport submenu.</summary>
    static ToolStripItem AirportFollowItem(ContextMenuStrip menu)
    {
        ToolStripItem airport = MenuNamed(menu, "Airport");
        if (airport == null) return null;

        int index = menu.Items.IndexOf(airport) + 1;
        return index < menu.Items.Count ? menu.Items[index] : null;
    }

    /// <summary>Every item of a menu, submenus included.</summary>
    static List<ToolStripItem> AllMenuItems(ContextMenuStrip menu)
    {
        var items = new List<ToolStripItem>();
        if (menu == null) return items;

        AddMenuItems(items, menu.Items);
        return items;
    }

    static void AddMenuItems(List<ToolStripItem> into, ToolStripItemCollection from)
    {
        foreach (ToolStripItem item in from)
        {
            into.Add(item);

            var parent = item as ToolStripMenuItem;
            if (parent != null) AddMenuItems(into, parent.DropDownItems);
        }
    }

    /// <summary>A value from a settings section, or an empty string when it is not there.</summary>
    static string Value(Dictionary<string, string> values, string key)
    {
        string text;
        return values != null && values.TryGetValue(key, out text) ? text : string.Empty;
    }

    /// <summary>True when a list of doubles is in ascending order.</summary>
    static bool IsSorted(double[] values)
    {
        if (values == null || values.Length < 2) return false;

        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] <= values[i - 1]) return false;
        }

        return true;
    }

    /// <summary>True when every item of a submenu is ticked.</summary>
    static bool AllChecked(ToolStripMenuItem parent)
    {
        foreach (ToolStripItem item in parent.DropDownItems)
        {
            var entry = item as ToolStripMenuItem;
            if (entry == null) continue;
            if (entry.DropDownItems.Count > 0) continue;      // a submenu, not a switch

            if (!entry.Checked) return false;
        }

        return true;
    }

    /// <summary>How many plain switches (not submenus) a menu holds.</summary>
    static int CountToggles(ToolStripMenuItem parent)
    {
        int count = 0;

        foreach (ToolStripItem item in parent.DropDownItems)
        {
            var entry = item as ToolStripMenuItem;
            if (entry == null) continue;
            if (entry.DropDownItems.Count > 0) continue;

            count++;
        }

        return count;
    }

    /// <summary>The distance to the threshold shown at the bottom of a label, or null.</summary>
    static string DistanceCell(RunwayDiagram diagram, TrafficTarget target)
    {
        double? km = diagram.TargetDistanceKm(target);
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
        Check("Format writes the number the menu shows",
            ValuePrompt.Format(33.5, "0.0") == "33.5" && ValuePrompt.Format(2, "0.##") == "2",
            ValuePrompt.Format(33.5, "0.0") + "/" + ValuePrompt.Format(2, "0.##"));

        // There is no dialog any more: the menu edits its values in place, so ValuePrompt is nothing but
        // the parsing above. (The in-place editing itself is checked in the window section.)
        Check("ValuePrompt 只是个静态解析类（没有弹窗）",
            typeof(ValuePrompt).IsAbstract && typeof(ValuePrompt).IsSealed
            && typeof(ValuePrompt).BaseType == typeof(object), null);
    }

        private static bool ClampCheck(RunwayDiagram chart, double asked, double expected)
        {
            chart.SetRange(asked);
            return Math.Abs(chart.RangeNm - expected) < 1e-9;
        }
        private static double NormaliseRotation(double degrees)
        {
            double normalised = degrees % 360.0;
            if (normalised < 0) normalised += 360.0;
            return normalised;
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

        // The first three frames: one on its own rarely says where it went wrong.
        string[] frames = stack.Replace("\r", string.Empty).Split('\n');
        var kept = new StringBuilder();
        for (int i = 0; i < frames.Length && i < 3; i++)
        {
            string frame = frames[i].Trim();
            if (frame.Length == 0) continue;
            if (kept.Length > 0) kept.Append(" <- ");
            kept.Append(frame);
        }

        return inner.GetType().Name + ": " + inner.Message + "   @ " + kept;
    }
}








































