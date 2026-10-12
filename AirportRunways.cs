// AirportRunways — a window that shows an airport's runway layout.
//
// Pick an airport from the list in the profile's Airspace.xml; the window centres on the middle of
// the runway system and draws every runway as a filled strip with its designators at the thresholds
// and the centreline extended past both ends. Runway headings are *measured* from the threshold
// coordinates (vatsys.Conversions.CalculateTrack), never taken from the painted number — the readout
// under the list shows both, so the difference is visible at a glance.
//
//     Main window -> Tools -> Airport Runways
//     ASD window  -> Tools -> Airport Runways
//
// Log: AirportRunways.log next to the DLL.
// Settings: AirportRunways.config (last airport, zoom range, extension length).

using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using vatsys;
using vatsys.Plugin;

namespace AirportRunwaysPlugin
{
    [Export(typeof(IPlugin))]
    public class AirportRunwaysPlugin : IPlugin
    {
        internal const string PluginName = "Airport Runways";
        internal const string LogFileName = "AirportRunways.log";
        internal const string ConfigFileName = "AirportRunways.config";

        private const int MaxLogBytes = 512 * 1024;

        private static readonly object Gate = new object();
        private static readonly List<ToolStripMenuItem> MenuItems = new List<ToolStripMenuItem>();

        private static RunwayWindow window;
        private static List<AirportInfo> airports;
        private static string dataNote;
        private static string loadedFrom;
        private static bool loadAttempted;

        public string Name
        {
            get { return PluginName; }
        }

        public void OnFDRUpdate(FDP2.FDR updated)
        {
        }

        public void OnRadarTrackUpdate(RDP.RadarTrack updated)
        {
            // vatSys calls this for every track update, possibly on a background thread; the store
            // locks and hands the painting code immutable snapshots.
            TrafficStore.Update(updated);
        }

        public AirportRunwaysPlugin()
        {
            try
            {
                Log("plug-in constructed");
                TryRegisterMenu();
            }
            catch (Exception ex)
            {
                Log("constructor failed: " + Describe(ex));
            }
        }

        // ------------------------------------------------------------------ data

        /// <summary>
        /// The airports of the profile's Airspace.xml. Loaded once, on the first window; the parse of
        /// the ~650 kB file takes a moment, so it does not happen during vatSys' start-up.
        /// </summary>
        internal static List<AirportInfo> Airports(out string note)
        {
            return Airports(null, out note);
        }

        /// <summary>
        /// As above, but reading a specific file when one is given. The plug-in normally finds the
        /// profile's Airspace.xml by itself; the self test, which runs outside vatSys, passes the path.
        /// </summary>
        internal static List<AirportInfo> Airports(string filePath, out string note)
        {
            lock (Gate)
            {
                // An explicit path supersedes whatever was loaded before.
                if (filePath != null && !string.Equals(loadedFrom, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    loadAttempted = false;
                }

                if (!loadAttempted)
                {
                    loadAttempted = true;

                    try
                    {
                        var started = DateTime.Now;
                        string path = filePath;
                        if (path == null) path = AirspaceReader.FindAirspaceFile(PluginDirectory(), out dataNote);

                        if (path == null)
                        {
                            airports = new List<AirportInfo>();
                            Log("ERROR: " + dataNote);
                        }
                        else
                        {
                            airports = AirspaceReader.Load(path);
                            loadedFrom = path;
                            dataNote = (filePath == null ? dataNote + ", " : string.Empty)
                                + airports.Count + " airports";
                            Log("loaded " + airports.Count + " airports from " + path
                                + " in " + (int)(DateTime.Now - started).TotalMilliseconds + " ms");

                            foreach (AirportInfo airport in airports) LogHeadings(airport);
                        }
                    }
                    catch (Exception ex)
                    {
                        airports = new List<AirportInfo>();
                        dataNote = "could not read Airspace.xml: " + Describe(ex);
                        Log("ERROR: " + dataNote);
                    }
                }

                note = dataNote;
                return airports;
            }
        }

        /// <summary>Logs the measured heading next to the one the designator suggests.</summary>
        private static void LogHeadings(AirportInfo airport)
        {
            foreach (PhysicalRunway runway in airport.Runways)
            {
                double difference = Math.Abs(AngleDifference(runway.TrueHeadingDeg, runway.DesignatorDegrees));
                if (difference < 0.5) continue;                 // only worth a line when it differs

                Log("  " + airport.Icao + " " + runway.Label + ": measured "
                    + FormatDegrees(runway.TrueHeadingDeg) + ", designator implies "
                    + FormatDegrees(runway.DesignatorDegrees) + " (" + difference.ToString("0.#") + " deg apart)");
            }

            foreach (RunwayEnd end in airport.UnpairedEnds)
                Log("  " + airport.Icao + " " + end.Name + ": no reciprocal end in Airspace.xml");
        }

        internal static double AngleDifference(double a, double b)
        {
            double difference = Math.Abs(a - b) % 360.0;
            return difference > 180.0 ? 360.0 - difference : difference;
        }

        internal static string FormatDegrees(double degrees)
        {
            double value = degrees % 360.0;
            if (value < 0) value += 360.0;
            return value.ToString("000.0", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ menu

        internal static bool TryRegisterMenu()
        {
            lock (Gate)
            {
                if (MenuItems.Count > 0) return true;
            }

            Form main = MainFormIfReady();
            if (main != null)
            {
                try
                {
                    main.BeginInvoke((Action)RegisterMenuOnUiThread);
                    return true;
                }
                catch (Exception ex)
                {
                    Log("could not marshal the menu registration onto the UI thread: " + Describe(ex));
                }
            }

            RegisterMenuOnUiThread();
            return true;
        }

        /// <summary>
        /// One entry in the main window's Tools menu and one in the ASD window's. vatSys filters the
        /// shared plug-in list per window, so each needs its own item - a ToolStripItem can only have
        /// one parent.
        /// </summary>
        private static void RegisterMenuOnUiThread()
        {
            lock (Gate)
            {
                if (MenuItems.Count > 0) return;

                try
                {
                    foreach (CustomToolStripMenuItemWindowType type in new CustomToolStripMenuItemWindowType[]
                    {
                        CustomToolStripMenuItemWindowType.Main,
                        CustomToolStripMenuItemWindowType.ASD
                    })
                    {
                        var item = new ToolStripMenuItem(PluginName);
                        item.Name = "AirportRunwaysPlugin_Launcher";
                        item.ToolTipText = "Runway layout of an airport, with the centreline extensions";
                        item.Click += delegate { ShowWindow(); };

                        MMI.AddCustomMenuItem(new CustomToolStripMenuItem(
                            type, CustomToolStripMenuItemCategory.Tools, item));
                        MenuItems.Add(item);
                    }

                    Log("Tools -> " + PluginName + " registered (main and ASD windows)");
                }
                catch (Exception ex)
                {
                    Log("could not register the menu item: " + Describe(ex));
                }
            }
        }

        internal static void ShowWindow()
        {
            try
            {
                if (window == null || window.IsDisposed)
                {
                    window = new RunwayWindow();
                    Form main = MainFormIfReady();
                    if (main != null) window.Owner = main;
                    Log("window created");
                }

                window.Show();
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.BringToFront();
                window.Activate();
            }
            catch (Exception ex)
            {
                Log("could not open the window: " + Describe(ex));
            }
        }

        internal static Form MainFormIfReady()
        {
            try
            {
                foreach (Form form in Application.OpenForms)
                {
                    if (form == null) continue;
                    if (!string.Equals(form.Name, "MainForm", StringComparison.OrdinalIgnoreCase)) continue;
                    if (form.IsDisposed || form.Disposing || !form.IsHandleCreated) return null;
                    return form;
                }
            }
            catch
            {
            }

            return null;
        }

        // ------------------------------------------------------------------ settings

        internal static string PluginDirectory()
        {
            try
            {
                string location = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(location)) return Path.GetDirectoryName(location);
            }
            catch
            {
            }

            return Environment.CurrentDirectory;
        }

        private static string SettingsPath()
        {
            return Path.Combine(PluginDirectory(), ConfigFileName);
        }

        internal static string LoadSetting(string key, string fallback)
        {
            try
            {
                string path = SettingsPath();
                if (!File.Exists(path)) return fallback;

                foreach (string line in File.ReadAllLines(path))
                {
                    if (line == null) continue;

                    int separator = line.IndexOf('=');
                    if (separator <= 0) continue;
                    if (!string.Equals(line.Substring(0, separator).Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;

                    return line.Substring(separator + 1).Trim();
                }
            }
            catch (Exception ex)
            {
                Log("could not read " + ConfigFileName + ": " + Describe(ex));
            }

            return fallback;
        }

        internal static void SaveSetting(string key, string value)
        {
            try
            {
                string path = SettingsPath();
                var values = new List<string>();
                var seen = new List<string>();

                if (File.Exists(path))
                {
                    foreach (string line in File.ReadAllLines(path))
                    {
                        if (line == null) continue;

                        int separator = line.IndexOf('=');
                        if (separator <= 0) continue;

                        string existing = line.Substring(0, separator).Trim();
                        if (string.Equals(existing, key, StringComparison.OrdinalIgnoreCase)) continue;
                        if (seen.Contains(existing.ToLowerInvariant())) continue;

                        seen.Add(existing.ToLowerInvariant());
                        values.Add(existing + "=" + line.Substring(separator + 1).Trim());
                    }
                }

                values.Add(key + "=" + value);
                File.WriteAllLines(path, values.ToArray(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log("could not write " + ConfigFileName + ": " + Describe(ex));
            }
        }

        // ------------------------------------------------------------------ log

        internal static void Log(string message)
        {
            try
            {
                string path = Path.Combine(PluginDirectory(), LogFileName);

                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxLogBytes)
                {
                    try { File.Delete(path); }
                    catch { }
                }

                using (var writer = new StreamWriter(path, true, new UTF8Encoding(false)))
                {
                    writer.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                        + "  " + message);
                }
            }
            catch
            {
            }
        }

        internal static string Describe(Exception ex)
        {
            if (ex == null) return "unknown error";

            Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            return inner.GetType().Name + ": " + inner.Message;
        }
    }

    /// <summary>The window: an airport list on the left, the runway diagram on the right.</summary>
    /// <summary>
    /// The chart window: the runway picture and a one line status bar, nothing else. Every setting —
    /// including which airport is shown — is in the right-click menu.
    /// </summary>
    internal sealed class RunwayWindow : BaseForm
    {
        private const int StatusHeight = 22;

        private readonly RunwayDiagram diagram;
        private readonly Label status;
        private readonly Timer trafficTimer;
        private readonly ContextMenuStrip chartMenu;

        private readonly ToolStripMenuItem airportRoot;
        private readonly ToolStripMenuItem rangeRoot;
        private readonly ToolStripMenuItem fitItem;
        private readonly ToolStripMenuItem leaderItem;
        private readonly ToolStripMenuItem extensionItem;
        private readonly ToolStripMenuItem historyItem;
        private readonly ToolStripMenuItem ringsRoot;
        private readonly ToolStripMenuItem ringsShowItem;
        private readonly ToolStripMenuItem ringsAutoItem;
        private readonly ToolStripMenuItem ringsIntervalItem;
        private readonly ToolStripMenuItem fieldsRoot;
        private readonly ToolStripMenuItem rotateItem;
        private readonly ToolStripMenuItem parallelItem;
        private readonly ToolStripMenuItem trafficItem;
        private readonly ToolStripMenuItem groundItem;

        private List<AirportInfo> airports = new List<AirportInfo>();
        private string dataNote;
        private bool airportItemsBuilt;

        internal RunwayWindow()
        {
            Text = AirportRunwaysPlugin.PluginName;
            ClientSize = new Size(960, 600);
            MinimumSize = new Size(480, 320);
            HideOnClose = true;

            // vatSys' own windows close on a middle click; on a chart that is being panned and poked at
            // that is far too easy to hit, so this window does not.
            MiddleClickClose = false;

            Color background = ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control);
            Color dim = ThemeColour(Colours.Identities.NonInteractiveText, SystemColors.GrayText);
            BackColor = background;

            Font body = BodyFont();

            // --- the chart fills the window
            diagram = new RunwayDiagram();
            diagram.Location = new Point(0, 0);
            diagram.Size = new Size(ClientSize.Width, ClientSize.Height - StatusHeight);
            diagram.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            diagram.ApplyTheme();
            diagram.ViewChanged += delegate { UpdateStatus(); };

            status = new Label();
            status.Location = new Point(6, ClientSize.Height - StatusHeight + 2);
            status.Size = new Size(ClientSize.Width - 12, StatusHeight - 5);
            status.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            status.Font = body;
            status.ForeColor = dim;
            status.BackColor = background;
            status.Text = "loading Airspace.xml ...";

            // --- the right-click menu is the whole user interface
            chartMenu = new ContextMenuStrip();
            chartMenu.Opening += delegate { RefreshChartMenu(); };

            airportRoot = new ToolStripMenuItem("Airport");
            rangeRoot = new ToolStripMenuItem("Range");

            fitItem = new ToolStripMenuItem("Fit");
            fitItem.Click += delegate { diagram.Fit(); UpdateStatus(); };

            leaderItem = new ToolStripMenuItem("Leader Line:");
            leaderItem.Click += delegate { AskLeaderLine(); };

            extensionItem = new ToolStripMenuItem("Extension Line:");
            extensionItem.Click += delegate { AskExtension(); };

            historyItem = new ToolStripMenuItem("History Trails:");
            historyItem.Click += delegate { AskHistoryTrails(); };

            ringsRoot = new ToolStripMenuItem("Range Rings");

            ringsShowItem = new ToolStripMenuItem("Show");
            ringsShowItem.CheckOnClick = false;
            ringsShowItem.Click += delegate { ToggleRings(); };

            ringsAutoItem = new ToolStripMenuItem("Auto spacing");
            ringsAutoItem.Click += delegate { SetRingSpacing(0); };

            ringsIntervalItem = new ToolStripMenuItem("Spacing:");
            ringsIntervalItem.Click += delegate { AskRingSpacing(); };

            ringsRoot.DropDownItems.Add(ringsShowItem);
            ringsRoot.DropDownItems.Add(new ToolStripSeparator());
            ringsRoot.DropDownItems.Add(ringsAutoItem);
            ringsRoot.DropDownItems.Add(ringsIntervalItem);

            fieldsRoot = new ToolStripMenuItem("Label Fields");
            foreach (RunwayDiagram.LabelField field in RunwayDiagram.AllLabelFields())
            {
                RunwayDiagram.LabelField captured = field;

                var item = new ToolStripMenuItem(RunwayDiagram.FieldName(captured));
                item.CheckOnClick = false;
                item.Click += delegate { ToggleLabelField(captured); };
                fieldsRoot.DropDownItems.Add(item);
            }

            rotateItem = new ToolStripMenuItem("Rotate:");
            rotateItem.Click += delegate { AskRotation(); };

            parallelItem = new ToolStripMenuItem("Parallel to Screen");
            parallelItem.ToolTipText =
                "turn the view so the northward runway extension runs along the bottom, pointing right";
            parallelItem.Click += delegate { AlignParallelToScreen(); };

            trafficItem = new ToolStripMenuItem("Traffic On/Off");
            trafficItem.CheckOnClick = false;
            trafficItem.Click += delegate { ToggleTraffic(); };

            groundItem = new ToolStripMenuItem("Ground On/Off");
            groundItem.CheckOnClick = false;
            groundItem.Click += delegate { ToggleGround(); };

            chartMenu.Items.Add(airportRoot);
            chartMenu.Items.Add(rangeRoot);
            chartMenu.Items.Add(fitItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(leaderItem);
            chartMenu.Items.Add(extensionItem);
            chartMenu.Items.Add(historyItem);
            chartMenu.Items.Add(ringsRoot);
            chartMenu.Items.Add(fieldsRoot);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(rotateItem);
            chartMenu.Items.Add(parallelItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(trafficItem);
            chartMenu.Items.Add(groundItem);

            diagram.ContextMenuStrip = chartMenu;

            // The same menu anywhere in the window, not just on the chart.
            ContextMenuStrip = chartMenu;

            // --- the chart is repainted while traffic moves; a stopped window does no work
            trafficTimer = new Timer();
            trafficTimer.Interval = 500;
            trafficTimer.Tick += delegate
            {
                if (diagram.ShowTraffic && Visible) diagram.Invalidate();
            };
            trafficTimer.Start();

            Controls.Add(diagram);
            Controls.Add(status);

            Load += delegate { LoadData(); };
            VisibleChanged += delegate { if (Visible) trafficTimer.Start(); else trafficTimer.Stop(); };
            FormClosed += delegate { trafficTimer.Stop(); trafficTimer.Dispose(); };
        }

        /// <summary>The airport list, with a way to type an ICAO instead of scrolling through it.</summary>
        private void BuildAirportItems()
        {
            if (airportItemsBuilt) return;
            airportItemsBuilt = true;

            airportRoot.DropDownItems.Clear();

            var type = new ToolStripMenuItem("Type an ICAO or a name ...");
            type.Click += delegate { AskAirport(); };
            airportRoot.DropDownItems.Add(type);
            airportRoot.DropDownItems.Add(new ToolStripSeparator());

            foreach (AirportInfo airport in airports)
            {
                string icao = airport.Icao;

                var item = new ToolStripMenuItem(icao + "  " + airport.Name);
                item.CheckOnClick = false;
                item.Click += delegate { SelectAirport(icao); };
                airportRoot.DropDownItems.Add(item);
            }
        }

        /// <summary>Asks for an ICAO or part of a name and shows the first airport that matches.</summary>
        private void AskAirport()
        {
            string current = diagram.Airport == null ? string.Empty : diagram.Airport.Icao;
            string typed = ValuePrompt.AskText(this, "Airport", "ICAO code or part of the name:", current);
            if (typed == null) return;

            string wanted = typed.Trim();
            if (wanted.Length == 0) return;

            AirportInfo match = null;
            foreach (AirportInfo airport in airports)
            {
                if (!string.Equals(airport.Icao, wanted, StringComparison.OrdinalIgnoreCase)) continue;

                match = airport;
                break;
            }

            if (match == null)
            {
                foreach (AirportInfo airport in airports)
                {
                    if (airport.Icao == null || airport.Icao.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    match = airport;
                    break;
                }
            }

            if (match == null)
            {
                foreach (AirportInfo airport in airports)
                {
                    if (airport.Name == null || airport.Name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    match = airport;
                    break;
                }
            }

            if (match == null)
            {
                AirportRunwaysPlugin.Log("Airport: nothing matches \"" + wanted + "\"");
                UpdateStatus();
                return;
            }

            SelectAirport(match.Icao);
        }

        /// <summary>The range buttons of old, now a submenu.</summary>
        private void BuildRangeItems()
        {
            if (rangeRoot.DropDownItems.Count > 0) return;

            string[] ranges = new string[] { "0.5", "1", "2", "5", "10", "20" };
            foreach (string range in ranges)
            {
                double nm;
                if (!double.TryParse(range, NumberStyles.Float, CultureInfo.InvariantCulture, out nm)) continue;

                double wanted = nm;
                var item = new ToolStripMenuItem(range + " NM");
                item.Click += delegate { SetRange(wanted); };
                rangeRoot.DropDownItems.Add(item);
            }

            rangeRoot.DropDownItems.Add(new ToolStripSeparator());

            var typed = new ToolStripMenuItem("Type a range ...");
            typed.Click += delegate { AskRange(); };
            rangeRoot.DropDownItems.Add(typed);
        }

        private void SetRange(double nm)
        {
            diagram.SetRange(nm);
            AirportRunwaysPlugin.SaveSetting("range", nm.ToString("0.##", CultureInfo.InvariantCulture));
            UpdateStatus();
        }

        private void AskRange()
        {
            double value;
            if (!ValuePrompt.TryAsk(this, "Range", "View radius in nautical miles:",
                    diagram.RangeNm, 0.1, 200, 0.1, out value)) return;

            SetRange(value);
        }

        private void ToggleRings()
        {
            diagram.RingsVisible = !diagram.RingsVisible;
            AirportRunwaysPlugin.SaveSetting("rings", diagram.RingsVisible ? "1" : "0");
            UpdateStatus();
        }

        private void SetRingSpacing(double kilometres)
        {
            diagram.RingIntervalKm = kilometres;
            AirportRunwaysPlugin.SaveSetting("ringspacing",
                diagram.RingIntervalKm.ToString("0.##", CultureInfo.InvariantCulture));
            UpdateStatus();
        }

        private void AskRingSpacing()
        {
            double current = diagram.RingIntervalKm > 0
                ? diagram.RingIntervalKm
                : RunwayDiagram.NiceKilometres(diagram.RangeNm * RunwayDiagram.KilometresPerNm / 3.0);

            double value;
            if (!ValuePrompt.TryAsk(this, "Range Rings", "Ring spacing in kilometres:",
                    current, 0.1, 50, 0.1, out value)) return;

            SetRingSpacing(value);
        }

        private void ToggleLabelField(RunwayDiagram.LabelField field)
        {
            diagram.SetLabelField(field, !diagram.ShowLabelField(field));
            AirportRunwaysPlugin.SaveSetting("labelfields", diagram.LabelFieldMask());
            UpdateStatus();
        }

        private void ToggleTraffic()
        {
            diagram.ShowTraffic = !diagram.ShowTraffic;
            AirportRunwaysPlugin.SaveSetting("traffic", diagram.ShowTraffic ? "1" : "0");
            UpdateStatus();
        }

        // ------------------------------------------------------------------ the right-click menu

        /// <summary>The captions carry the value in force, so they are refreshed as the menu opens.</summary>
        private void RefreshChartMenu()
        {
            BuildAirportItems();
            BuildRangeItems();

            airportRoot.Text = diagram.Airport == null ? "Airport: -" : "Airport: " + diagram.Airport.Icao;

            foreach (ToolStripItem item in airportRoot.DropDownItems)
            {
                var entry = item as ToolStripMenuItem;
                if (entry == null) continue;

                entry.Checked = diagram.Airport != null && entry.Text.StartsWith(diagram.Airport.Icao + "  ");
            }

            leaderItem.Text = "Leader Line: "
                + diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture) + " min";
            extensionItem.Text = "Extension Line: "
                + diagram.ExtensionKm.ToString("0.#", CultureInfo.InvariantCulture) + " km";
            historyItem.Text = "History Trails: " + diagram.HistoryDots;

            ringsShowItem.Checked = diagram.RingsVisible;
            ringsAutoItem.Checked = diagram.RingIntervalKm <= 0;
            ringsIntervalItem.Text = "Spacing: " + (diagram.RingIntervalKm > 0
                ? diagram.RingIntervalKm.ToString("0.##", CultureInfo.InvariantCulture) + " km"
                : "auto");

            foreach (ToolStripItem item in fieldsRoot.DropDownItems)
            {
                var entry = item as ToolStripMenuItem;
                if (entry == null) continue;

                foreach (RunwayDiagram.LabelField field in RunwayDiagram.AllLabelFields())
                {
                    if (entry.Text != RunwayDiagram.FieldName(field)) continue;

                    entry.Checked = diagram.ShowLabelField(field);
                    break;
                }
            }

            rotateItem.Text = "Rotate: " + diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture) + "\u00B0";
            trafficItem.Checked = diagram.ShowTraffic;
            groundItem.Checked = diagram.ShowGround;
        }

        /// <summary>The screen angle in degrees, in tenths of a degree.</summary>
        private void AskRotation()
        {
            double value;
            if (!ValuePrompt.TryAsk(this, "Rotate",
                    "Screen angle in degrees (clockwise, 0 = north up):",
                    diagram.RotationDegrees, -360, 360, 0.1, out value)) return;

            diagram.RotationDegrees = value;
            AirportRunwaysPlugin.SaveSetting("rotation", diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture));
            UpdateStatus();
        }

        /// <summary>
        /// Turns the view so the extension of the runway end pointing north lies along the bottom of
        /// the screen towards the right.
        /// </summary>
        private void AlignParallelToScreen()
        {
            if (!diagram.AlignParallelToScreen())
            {
                AirportRunwaysPlugin.Log("Parallel to Screen: no runway to align to");
                return;
            }

            AirportRunwaysPlugin.SaveSetting("rotation", diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture));
            UpdateStatus();
        }

        /// <summary>Leader line in minutes, in half-minute steps (the prediction line's length).</summary>
        private void AskLeaderLine()
        {
            double value;
            if (!ValuePrompt.TryAsk(this, "Leader Line",
                    "Leader line in minutes (0.5 steps):", diagram.VectorMinutes, 0, 5, 0.5, out value)) return;

            diagram.VectorMinutes = value;
            AirportRunwaysPlugin.SaveSetting("vector", diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture));
            UpdateStatus();
        }

        /// <summary>Runway centreline extension in kilometres.</summary>
        private void AskExtension()
        {
            double value;
            if (!ValuePrompt.TryAsk(this, "Extension Line",
                    "Runway centreline extension in kilometres:", diagram.ExtensionKm, 0, 100, 0.1, out value)) return;

            diagram.ExtensionKm = value;
            AirportRunwaysPlugin.SaveSetting("extension", diagram.ExtensionKm.ToString("0.#", CultureInfo.InvariantCulture));
            UpdateStatus();
        }

        /// <summary>History trail dots, whole dots only.</summary>
        private void AskHistoryTrails()
        {
            double value;
            if (!ValuePrompt.TryAsk(this, "History Trails",
                    "Number of history trail dots (0 - 20):", diagram.HistoryDots, 0, 20, 1, out value)) return;

            diagram.HistoryDots = (int)Math.Round(value);
            AirportRunwaysPlugin.SaveSetting("dots", diagram.HistoryDots.ToString(CultureInfo.InvariantCulture));
            UpdateStatus();
        }

        /// <summary>Ground traffic on or off.</summary>
        private void ToggleGround()
        {
            diagram.ShowGround = !diagram.ShowGround;
            groundItem.Checked = diagram.ShowGround;

            AirportRunwaysPlugin.SaveSetting("ground", diagram.ShowGround ? "1" : "0");
            UpdateStatus();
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

        /// <summary>vatSys' window font, one size smaller, like the chart's own text.</summary>
        private static Font BodyFont()
        {
            try
            {
                if (MMI.eurofont_winverysml != null) return RunwayDiagram.Smaller(MMI.eurofont_winverysml, 1f);
            }
            catch
            {
            }

            return SystemFonts.DefaultFont;
        }

        // ------------------------------------------------------------------ data

        private void LoadData()
        {
            try
            {
                airports = AirportRunwaysPlugin.Airports(out dataNote);

                string wanted = AirportRunwaysPlugin.LoadSetting("airport", string.Empty);

                // The extension is stored in kilometres, the unit the menu asks in.
                double extension;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("extension", "10"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out extension))
                {
                    diagram.ExtensionKm = extension;
                }

                // The leader line is stored in minutes, in half-minute steps.
                double leader;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("vector",
                        diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture)),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out leader))
                {
                    diagram.VectorMinutes = ValuePrompt.Snap(leader, 0.5);
                }

                // The screen angle, in degrees (0 = north up).
                double rotation;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("rotation", "0"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out rotation))
                {
                    diagram.RotationDegrees = rotation;
                }

                // The range rings: on or off, and how far apart (0 = a round number).
                diagram.RingsVisible = AirportRunwaysPlugin.LoadSetting("rings", "1") != "0";

                double spacing;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("ringspacing", "0"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out spacing))
                {
                    diagram.RingIntervalKm = spacing;
                }

                // Which cells the labels show.
                diagram.SetLabelFieldMask(AirportRunwaysPlugin.LoadSetting("labelfields", "1111111"));

                // Traffic settings. The defaults come from vatSys' own MMI.HistoryDots / MMI.VelocityVectors.
                diagram.ShowTraffic = AirportRunwaysPlugin.LoadSetting("traffic", "1") != "0";
                diagram.ShowGround = AirportRunwaysPlugin.LoadSetting("ground", "1") != "0";

                int historyCount;
                if (int.TryParse(AirportRunwaysPlugin.LoadSetting("dots", diagram.HistoryDots.ToString(
                        CultureInfo.InvariantCulture)), NumberStyles.Integer, CultureInfo.InvariantCulture, out historyCount))
                {
                    diagram.HistoryDots = historyCount;
                }

                double range;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("range", string.Empty),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out range))
                {
                    diagram.SetRange(range);
                }

                if (wanted.Length > 0) SelectAirport(wanted);
                else if (airports.Count > 0) SelectAirport(airports[0].Icao);

                UpdateStatus();
            }
            catch (Exception ex)
            {
                status.Text = "could not load the airport data: " + AirportRunwaysPlugin.Describe(ex);
                AirportRunwaysPlugin.Log("LoadData failed: " + AirportRunwaysPlugin.Describe(ex));
            }
        }

        /// <summary>Shows an airport by ICAO; the airport submenu and the typed prompt both land here.</summary>
        private void SelectAirport(string icao)
        {
            if (string.IsNullOrEmpty(icao)) return;

            AirportInfo chosen = null;
            foreach (AirportInfo airport in airports)
            {
                if (!string.Equals(airport.Icao, icao, StringComparison.OrdinalIgnoreCase)) continue;

                chosen = airport;
                break;
            }

            if (chosen == null) return;

            diagram.SetAirport(chosen);
            AirportRunwaysPlugin.SaveSetting("airport", chosen.Icao);
            UpdateStatus();
        }

        // ------------------------------------------------------------------ painting

        private void UpdateStatus()
        {
            AirportInfo airport = diagram.Airport;

            if (airport == null)
            {
                status.Text = airports.Count == 0
                    ? "no airport data (" + (dataNote ?? "Airspace.xml not found") + ") - right-click to choose"
                    : airports.Count + " airports - right-click to choose one";
                return;
            }

            double longest = airport.LongestRunwayNm() * 1852.0;

            // How much traffic there is, and how much of it the view can show.
            List<TrafficTarget> targets = TrafficStore.Snapshot();
            int inView = 0;
            Coordinate centre = airport.RunwayCentre();

            foreach (TrafficTarget target in targets)
            {
                if (target == null || target.Position == null) continue;
                if (DiagramGeometry.WithinRange(centre, diagram.RangeNm, target.Position, 1.15)) inView++;
            }

            string trafficText = diagram.ShowTraffic
                ? "traffic " + inView + " of " + targets.Count + " in view, leader "
                    + diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture) + " min, dots "
                    + diagram.HistoryDots
                    + (diagram.ShowGround ? string.Empty : ", ground hidden")
                : "traffic off";

            string ringsText = diagram.RingsVisible
                ? "rings " + (diagram.RingIntervalKm > 0
                    ? diagram.RingIntervalKm.ToString("0.##", CultureInfo.InvariantCulture) + " km"
                    : "auto")
                : "rings off";

            status.Text = airport.Icao + " " + airport.Name
                + "  -  range " + RunwayDiagram.FormatDistance(diagram.RangeNm)
                + "  -  longest runway " + Math.Round(longest) + " m"
                + "  -  extension " + diagram.ExtensionKm.ToString("0.#", CultureInfo.InvariantCulture) + " km"
                + "  -  " + ringsText
                + "  -  rotation " + diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture) + " deg"
                + "  -  " + trafficText;
        }
    }
}
