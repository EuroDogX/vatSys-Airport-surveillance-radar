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
            // A track is not always coupled to its plan, so the chart keeps its own copy of the plans
            // and looks the callsign up in it.
            FlightPlanStore.Update(updated);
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
    /// The chart window: the runway picture and nothing else. Every setting — including which airport
    /// is shown — is in the right-click menu.
    /// </summary>
    internal sealed class RunwayWindow : BaseForm
    {
        private readonly RunwayDiagram diagram;
        private readonly Timer trafficTimer;
        private ContextMenuStrip chartMenu;

        private ToolStripMenuItem airportRoot;
        private ToolStripMenuItem rangeRoot;
        private ToolStripMenuItem fitItem;
        private ToolStripMenuItem leaderItem;
        private ToolStripMenuItem extensionItem;
        private ToolStripMenuItem extensionMarksItem;
        private ToolStripMenuItem extensionMarkIntervalItem;
        private ToolStripMenuItem fourKmItem;
        private ToolStripMenuItem historyItem;
        private ToolStripMenuItem ringsRoot;
        private ToolStripMenuItem ringsShowItem;
        private ToolStripMenuItem ringsCountItem;
        private ToolStripMenuItem ringsIntervalItem;
        private ToolStripMenuItem ringsLabelCountItem;
        private ToolStripMenuItem ringsLabelRotateItem;
        private TrackBar ringsLabelSlider;
        private ToolStripControlHost ringsLabelHost;
        private bool ringsSliderBusy;

        // Every value in the menu, each with its own box; they are created once and reused.
        private readonly List<MenuField> menuFields = new List<MenuField>();
        private ToolStripMenuItem airportField;
        private ToolStripMenuItem rangeField;
        private bool fillingFields;
        private ToolStripMenuItem fieldsRoot;
        private ToolStripMenuItem coloursRoot;
        private ToolStripMenuItem coloursResetItem;
        private Dictionary<string, ToolStripMenuItem> colourItems;
        private ToolStripMenuItem rotateItem;
        private ToolStripMenuItem parallelItem;
        private ToolStripMenuItem trafficItem;
        private ToolStripMenuItem groundItem;
        private ToolStripMenuItem compassItem;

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
            BackColor = background;

            // --- the chart is the window
            diagram = new RunwayDiagram();
            diagram.Location = new Point(0, 0);
            diagram.Size = new Size(ClientSize.Width, ClientSize.Height);
            diagram.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            diagram.ApplyTheme();
            diagram.ViewChanged += delegate { Repaint(); };

            // --- the right-click menu is the whole user interface
            BuildChartMenu();

            // --- the chart is repainted while traffic moves; a stopped window does no work
            trafficTimer = new Timer();
            trafficTimer.Interval = 500;
            trafficTimer.Tick += delegate
            {
                if (diagram.ShowTraffic && Visible) diagram.Invalidate();
            };
            trafficTimer.Start();

            Controls.Add(diagram);

            Load += delegate { LoadData(); };
            VisibleChanged += delegate { if (Visible) trafficTimer.Start(); else trafficTimer.Stop(); };
            FormClosed += delegate { trafficTimer.Stop(); trafficTimer.Dispose(); };
        }

        // ------------------------------------------------------------------ the right-click menu

        /// <summary>Builds the menu: it is the whole user interface of this window.</summary>
        private void BuildChartMenu()
        {
            chartMenu = new ContextMenuStrip();
            chartMenu.Opening += delegate { RefreshChartMenu(); };

            airportRoot = new ToolStripMenuItem("Airport");
            rangeRoot = new ToolStripMenuItem("Range");

            fitItem = new ToolStripMenuItem("Fit");
            fitItem.Click += delegate { diagram.Fit(); Repaint(); };

            // Every value has a text box of its own, right there in the menu: one click into the box and
            // you are typing. Nothing is created by the click, so the menu never has to be held open.
            leaderItem = AddField(null, "Leader line (min)", 60,
                delegate { return ValuePrompt.Format(diagram.VectorMinutes, "0.0"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 5, 0.5, out value)) return;

                    diagram.VectorMinutes = value;
                    AirportRunwaysPlugin.SaveSetting("vector",
                        diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture));
                    Repaint();
                });

            extensionItem = AddField(null, "Extension (km)", 60,
                delegate { return ValuePrompt.Format(diagram.ExtensionKm, "0.#"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 100, 0.1, out value)) return;

                    diagram.ExtensionKm = value;
                    AirportRunwaysPlugin.SaveSetting("extension",
                        diagram.ExtensionKm.ToString("0.#", CultureInfo.InvariantCulture));
                    Repaint();
                });

            extensionMarksItem = new ToolStripMenuItem("Extension marks");
            extensionMarksItem.CheckOnClick = false;
            extensionMarksItem.Click += delegate { ToggleExtensionMarks(); };

            extensionMarkIntervalItem = AddField(null, "Mark interval (km)", 60,
                delegate { return ValuePrompt.Format(diagram.ExtensionMarkKm, "0.##"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0.1, 50, 0.1, out value)) return;

                    diagram.ExtensionMarkKm = value;
                    AirportRunwaysPlugin.SaveSetting("markinterval",
                        diagram.ExtensionMarkKm.ToString("0.##", CultureInfo.InvariantCulture));
                    Repaint();
                });

            fourKmItem = new ToolStripMenuItem("4 km mark");
            fourKmItem.CheckOnClick = false;
            fourKmItem.Click += delegate { ToggleFourKmMark(); };

            historyItem = AddField(null, "History trails", 60,
                delegate { return diagram.HistoryDots.ToString(CultureInfo.InvariantCulture); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 20, 1, out value)) return;

                    diagram.HistoryDots = (int)Math.Round(value);
                    AirportRunwaysPlugin.SaveSetting("dots", diagram.HistoryDots.ToString(CultureInfo.InvariantCulture));
                    Repaint();
                });

            ringsRoot = new ToolStripMenuItem("Range Rings");

            ringsShowItem = new ToolStripMenuItem("Show");
            ringsShowItem.CheckOnClick = false;
            ringsShowItem.Click += delegate { ToggleRings(); };

            ringsCountItem = AddField(null, "Ring count (0 = auto)", 60,
                delegate
                {
                    return diagram.RingCount > 0
                        ? diagram.RingCount.ToString(CultureInfo.InvariantCulture)
                        : "0";
                },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, RunwayDiagram.MaximumRingCount, 1, out value)) return;

                    SetRingCount((int)Math.Round(value));
                });

            ringsIntervalItem = AddField(null, "Spacing km (0 = auto)", 60,
                delegate { return ValuePrompt.Format(diagram.RingIntervalKm, "0.##"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 50, 0.1, out value)) return;

                    SetRingSpacing(value);
                });

            ringsLabelRotateItem = AddField(null, "Labels rotate (deg)", 60,
                delegate { return ValuePrompt.Format(diagram.RingLabelOffset, "0.#"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 360, 1, out value)) return;

                    diagram.RingLabelOffset = value;
                    AirportRunwaysPlugin.SaveSetting("ringoffset",
                        diagram.RingLabelOffset.ToString("0.#", CultureInfo.InvariantCulture));
                    Repaint();
                });

            ringsLabelCountItem = AddField(null, "Label count (0 - 4)", 60,
                delegate { return diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, RunwayDiagram.MaximumRingLabelCount, 1, out value)) return;

                    diagram.RingLabelCount = (int)Math.Round(value);
                    AirportRunwaysPlugin.SaveSetting("ringlabels",
                        diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture));
                    Repaint();
                });

            ringsRoot.DropDownItems.Add(ringsShowItem);
            ringsRoot.DropDownItems.Add(new ToolStripSeparator());
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Ring count (0 = auto)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Spacing km (0 = auto)"));
            ringsRoot.DropDownItems.Add(new ToolStripSeparator());
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Label count (0 - 4)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Labels rotate (deg)"));

            // One slider for all of them as well, for dragging the whole set round.
            ringsLabelSlider = new TrackBar();
            ringsLabelSlider.Minimum = 0;
            ringsLabelSlider.Maximum = 360;
            ringsLabelSlider.TickFrequency = 30;
            ringsLabelSlider.SmallChange = 1;
            ringsLabelSlider.LargeChange = 15;
            ringsLabelSlider.ValueChanged += delegate { RingSliderMoved(); };

            var sliderHost = new ToolStripControlHost(ringsLabelSlider);
            sliderHost.AutoSize = false;
            sliderHost.Width = 220;
            sliderHost.Height = 42;
            sliderHost.Margin = new Padding(6, 0, 6, 2);
            ringsLabelHost = sliderHost;
            ringsRoot.DropDownItems.Add(sliderHost);

            fieldsRoot = new ToolStripMenuItem("Label Fields");
            foreach (RunwayDiagram.LabelField field in RunwayDiagram.AllLabelFields())
            {
                RunwayDiagram.LabelField captured = field;

                var item = new ToolStripMenuItem(RunwayDiagram.FieldName(captured));
                item.CheckOnClick = false;
                item.Click += delegate { ToggleLabelField(captured); };
                fieldsRoot.DropDownItems.Add(item);
            }

            // Every colour on the chart: its own box, holding "#RRGGBB". An empty box means "whatever the
            // profile uses", which is also how one goes back to the profile's colour.
            coloursRoot = new ToolStripMenuItem("Colours");
            colourItems = new Dictionary<string, ToolStripMenuItem>(StringComparer.OrdinalIgnoreCase);

            foreach (string name in ChartColours.Names())
            {
                string captured = name;

                ToolStripMenuItem caption = AddField(coloursRoot.DropDownItems, ChartColours.Label(captured), 76,
                    delegate { return ColourFieldText(captured); },
                    delegate(string text) { ApplyColourField(captured, text); });

                colourItems[captured] = caption;
            }

            coloursResetItem = new ToolStripMenuItem("Reset all to the profile");
            coloursResetItem.Click += delegate { ResetColours(); };
            coloursRoot.DropDownItems.Add(new ToolStripSeparator());
            coloursRoot.DropDownItems.Add(coloursResetItem);

            rotateItem = AddField(null, "Rotate (deg)", 60,
                delegate { return ValuePrompt.Format(diagram.RotationDegrees, "0.0"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, -360, 360, 0.1, out value)) return;

                    diagram.RotationDegrees = value;
                    AirportRunwaysPlugin.SaveSetting("rotation",
                        diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture));
                    Repaint();
                });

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

            compassItem = new ToolStripMenuItem("Compass On/Off");
            compassItem.CheckOnClick = false;
            compassItem.Click += delegate { ToggleCompass(); };

            chartMenu.Items.Add(airportRoot);
            chartMenu.Items.Add(rangeRoot);
            chartMenu.Items.Add(fitItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            AddFieldTo(chartMenu.Items, FieldFor("Leader line (min)"));
            AddFieldTo(chartMenu.Items, FieldFor("Extension (km)"));
            chartMenu.Items.Add(extensionMarksItem);
            AddFieldTo(chartMenu.Items, FieldFor("Mark interval (km)"));
            chartMenu.Items.Add(fourKmItem);
            AddFieldTo(chartMenu.Items, FieldFor("History trails"));
            chartMenu.Items.Add(ringsRoot);
            chartMenu.Items.Add(fieldsRoot);
            chartMenu.Items.Add(coloursRoot);
            chartMenu.Items.Add(new ToolStripSeparator());
            AddFieldTo(chartMenu.Items, FieldFor("Rotate (deg)"));
            chartMenu.Items.Add(parallelItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(trafficItem);
            chartMenu.Items.Add(groundItem);
            chartMenu.Items.Add(compassItem);

            diagram.ContextMenuStrip = chartMenu;

            // The same menu anywhere in the window, not just on the chart.
            ContextMenuStrip = chartMenu;
        }

        /// <summary>The airport list, with a way to type an ICAO instead of scrolling through it.</summary>
        private void BuildAirportItems()
        {
            if (airportItemsBuilt) return;
            airportItemsBuilt = true;

            airportRoot.DropDownItems.Clear();

            // Type an ICAO or a name into the box and press Enter.
            airportField = AddField(airportRoot.DropDownItems, "ICAO or name", 110,
                delegate { return diagram.Airport == null ? string.Empty : diagram.Airport.Icao; },
                delegate(string text) { ShowAirport(text); });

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

        /// <summary>Shows the first airport matching an ICAO, an ICAO prefix or part of a name.</summary>
        private void ShowAirport(string typed)
        {
            string wanted = typed == null ? string.Empty : typed.Trim();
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
                Repaint();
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

            // Or type the radius in nautical miles.
            rangeField = AddField(rangeRoot.DropDownItems, "Radius (NM)", 60,
                delegate { return ValuePrompt.Format(diagram.RangeNm, "0.##"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0.1, 200, 0.1, out value)) return;

                    SetRange(value);
                });
        }

        private void SetRange(double nm)
        {
            diagram.SetRange(nm);
            AirportRunwaysPlugin.SaveSetting("range", nm.ToString("0.##", CultureInfo.InvariantCulture));
            Repaint();
        }

        private void ToggleRings()
        {
            diagram.RingsVisible = !diagram.RingsVisible;
            AirportRunwaysPlugin.SaveSetting("rings", diagram.RingsVisible ? "1" : "0");
            Repaint();
        }

        private void SetRingSpacing(double kilometres)
        {
            diagram.RingIntervalKm = kilometres;
            AirportRunwaysPlugin.SaveSetting("ringspacing",
                diagram.RingIntervalKm.ToString("0.##", CultureInfo.InvariantCulture));
            Repaint();
        }

        /// <summary>How many rings; 0 means as many as fit inside the range.</summary>
        private void SetRingCount(int count)
        {
            diagram.RingCount = count;
            AirportRunwaysPlugin.SaveSetting("ringcount", diagram.RingCount.ToString(CultureInfo.InvariantCulture));
            Repaint();
        }

        /// <summary>Reads a typed number; text that is not one is logged and ignored.</summary>
        private static bool NumberInRange(string text, double minimum, double maximum, double step, out double value)
        {
            if (ValuePrompt.TryParse(text, minimum, maximum, step, out value)) return true;

            AirportRunwaysPlugin.Log("menu: \"" + (text ?? string.Empty) + "\" is not a number in "
                + minimum.ToString(CultureInfo.InvariantCulture) + " - "
                + maximum.ToString(CultureInfo.InvariantCulture));
            return false;
        }

        /// <summary>The slider in the menu: one drag turns every ring label round the chart.</summary>
        private void RingSliderMoved()
        {
            if (ringsSliderBusy || ringsLabelSlider == null) return;

            diagram.RingLabelOffset = ringsLabelSlider.Value;
            AirportRunwaysPlugin.SaveSetting("ringoffset",
                diagram.RingLabelOffset.ToString("0.#", CultureInfo.InvariantCulture));
            Repaint();
        }

        private void ToggleLabelField(RunwayDiagram.LabelField field)
        {
            diagram.SetLabelField(field, !diagram.ShowLabelField(field));
            AirportRunwaysPlugin.SaveSetting("labelfields", diagram.LabelFieldMask());
            Repaint();
        }

        private void ToggleTraffic()
        {
            diagram.ShowTraffic = !diagram.ShowTraffic;
            AirportRunwaysPlugin.SaveSetting("traffic", diagram.ShowTraffic ? "1" : "0");
            Repaint();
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

            extensionMarksItem.Checked = diagram.ExtensionMarksVisible;
            extensionMarksItem.Text = "Extension marks: " + (diagram.ExtensionMarksVisible ? "on" : "off")
                + " (" + diagram.ExtensionMarkDistancesKm().Count + " per side)";

            fourKmItem.Checked = diagram.Threshold4KmVisible;
            fourKmItem.Text = "4 km mark: " + (diagram.Threshold4KmVisible ? "on" : "off");

            ringsShowItem.Checked = diagram.RingsVisible;

            if (ringsLabelSlider != null)
            {
                ringsLabelSlider.Enabled = diagram.RingLabelCount > 0;

                int wanted = (int)Math.Round(diagram.RingLabelOffset) % 360;
                if (wanted < 0) wanted += 360;

                if (ringsLabelSlider.Value != wanted)
                {
                    // Setting the slider raises ValueChanged, which must not write the setting back.
                    ringsSliderBusy = true;
                    try
                    {
                        ringsLabelSlider.Value = wanted;
                    }
                    finally
                    {
                        ringsSliderBusy = false;
                    }
                }
            }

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

            trafficItem.Checked = diagram.ShowTraffic;
            groundItem.Checked = diagram.ShowGround;
            compassItem.Checked = diagram.ShowCompass;

            // The colours: each entry marks the ones the user changed.
            if (colourItems != null)
            {
                foreach (KeyValuePair<string, ToolStripMenuItem> pair in colourItems)
                {
                    pair.Value.Text = ChartColours.Label(pair.Key)
                        + (diagram.Palette.IsOverridden(pair.Key) ? "  *" : string.Empty);
                }
            }

            coloursResetItem.Text = diagram.Palette.OverriddenCount == 0
                ? "Reset all to the profile"
                : "Reset all to the profile (" + diagram.Palette.OverriddenCount + " changed)";

            // Every box shows the value in force, and every hosted control sits on the menu's colour.
            FillFields();
            ApplyHostColours();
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
            Repaint();
        }

        /// <summary>Marks along the runway extensions: on or off.</summary>
        private void ToggleExtensionMarks()
        {
            diagram.ExtensionMarksVisible = !diagram.ExtensionMarksVisible;
            extensionMarksItem.Checked = diagram.ExtensionMarksVisible;

            AirportRunwaysPlugin.SaveSetting("extmarks", diagram.ExtensionMarksVisible ? "1" : "0");
            Repaint();
        }

        /// <summary>The single line four kilometres out from every threshold: on or off.</summary>
        private void ToggleFourKmMark()
        {
            diagram.Threshold4KmVisible = !diagram.Threshold4KmVisible;
            fourKmItem.Checked = diagram.Threshold4KmVisible;

            AirportRunwaysPlugin.SaveSetting("fourkm", diagram.Threshold4KmVisible ? "1" : "0");
            Repaint();
        }

        /// <summary>
        /// Edits one of the chart colours. The box takes "#RRGGBB", "RRGGBB" or "R,G,B", and an empty box
        /// puts the element back to the colour the profile gives it.
        /// </summary>
        private void ApplyColourField(string name, string text)
        {
            if (text == null || text.Trim().Length == 0)
            {
                diagram.Palette.Clear(name);
            }
            else
            {
                Color wanted;
                if (!ChartColours.TryParseColour(text, out wanted))
                {
                    AirportRunwaysPlugin.Log("colours: \"" + text + "\" is not a colour");
                    return;
                }

                diagram.Palette.Set(name, wanted);
            }

            diagram.UsePalette();
            SaveColours();
            Repaint();
        }

        /// <summary>What a colour box shows: the colour in force, and a star when it was overridden.</summary>
        private string ColourFieldText(string name)
        {
            return ChartColours.Format(diagram.Palette.Get(name))
                + (diagram.Palette.IsOverridden(name) ? "  *" : string.Empty);
        }

        private void ResetColours()
        {
            diagram.Palette.ClearAll();
            diagram.UsePalette();
            SaveColours();
            Repaint();
        }

        /// <summary>Writes the overridden colours to setting.json, next to the plug-in.</summary>
        private void SaveColours()
        {
            try
            {
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (string name in ChartColours.Names())
                {
                    if (!diagram.Palette.IsOverridden(name)) continue;

                    values[name] = ChartColours.Format(diagram.Palette.Get(name));
                }

                SettingFile.Save(ColoursPath(), "colours", values);
            }
            catch (Exception ex)
            {
                AirportRunwaysPlugin.Log("could not write setting.json: " + AirportRunwaysPlugin.Describe(ex));
            }
        }

        /// <summary>Reads the colours back out of setting.json, if the user has ever changed any.</summary>
        private void LoadColours()
        {
            try
            {
                Dictionary<string, string> saved = SettingFile.Load(ColoursPath(), "colours");
                if (saved.Count == 0) return;

                foreach (string name in ChartColours.Names())
                {
                    string text;
                    if (!saved.TryGetValue(name, out text)) continue;

                    Color colour;
                    if (!ChartColours.TryParseColour(text, out colour))
                    {
                        AirportRunwaysPlugin.Log("colours: ignoring \"" + text + "\" for " + name);
                        continue;
                    }

                    diagram.Palette.Set(name, colour);
                }

                diagram.UsePalette();
            }
            catch (Exception ex)
            {
                AirportRunwaysPlugin.Log("could not read setting.json: " + AirportRunwaysPlugin.Describe(ex));
            }
        }

        private static string ColoursPath()
        {
            return SettingFile.PathFor(AirportRunwaysPlugin.PluginDirectory());
        }

        /// <summary>Ground traffic on or off.</summary>
        private void ToggleGround()
        {
            diagram.ShowGround = !diagram.ShowGround;
            groundItem.Checked = diagram.ShowGround;

            AirportRunwaysPlugin.SaveSetting("ground", diagram.ShowGround ? "1" : "0");
            Repaint();
        }

        /// <summary>The compass letters round the edge of the window, on or off.</summary>
        private void ToggleCompass()
        {
            diagram.ShowCompass = !diagram.ShowCompass;
            compassItem.Checked = diagram.ShowCompass;

            AirportRunwaysPlugin.SaveSetting("compass", diagram.ShowCompass ? "1" : "0");
            Repaint();
        }

        // ------------------------------------------------------------------ the values in the menu

        /// <summary>
        /// One value in the menu: a caption and a text box that lives in the menu all the time.
        ///
        /// The box is not created by a click, so nothing has to keep the menu open and no second drop-down
        /// is ever shown. Clicking into a box types straight into it, Enter (or leaving the box) applies
        /// what is there, and opening the menu fills every box with the value in force.
        /// </summary>
        internal sealed class MenuField
        {
            internal string Key = string.Empty;
            internal ToolStripMenuItem Caption;
            internal TextBox Box;
            internal ToolStripControlHost Host;
            internal Func<string> Read;
            internal Action<string> Write;
        }

        /// <summary>Makes a caption and its box, and adds them to a collection.</summary>
        private ToolStripMenuItem AddField(ToolStripItemCollection into, string caption, int width,
            Func<string> read, Action<string> apply)
        {
            var field = new MenuField();
            field.Key = caption;
            field.Read = read;
            field.Write = apply;

            field.Caption = new ToolStripMenuItem(caption);
            field.Caption.Click += delegate { if (field.Box != null) field.Box.Focus(); };

            field.Box = new TextBox();
            field.Box.Width = Math.Max(40, width);

            field.Host = new ToolStripControlHost(field.Box);
            field.Host.AutoSize = false;
            field.Host.Width = Math.Max(40, width) + 16;
            field.Host.Height = 22;
            field.Host.Margin = new Padding(2, 0, 2, 0);

            field.Box.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    ApplyField(field.Key);
                }
            };

            // Clicking away applies as well, so nothing typed is lost when the menu closes.
            field.Box.LostFocus += delegate { if (!fillingFields) ApplyField(field.Key); };

            menuFields.Add(field);

            if (into != null) AddFieldTo(into, field);

            return field.Caption;
        }

        /// <summary>Puts a field's caption and box next to each other in a collection.</summary>
        private static void AddFieldTo(ToolStripItemCollection into, MenuField field)
        {
            into.Add(field.Caption);
            into.Add(field.Host);
        }

        /// <summary>Finds the field behind one of the captions.</summary>
        private MenuField FieldFor(string key)
        {
            foreach (MenuField field in menuFields)
            {
                if (string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase)) return field;
            }

            return null;
        }

        /// <summary>Applies whatever is typed in one field. The box calls this on Enter.</summary>
        internal void ApplyField(string key)
        {
            MenuField field = FieldFor(key);
            if (field == null || field.Write == null) return;

            field.Write(field.Box == null ? string.Empty : field.Box.Text);
        }

        /// <summary>Puts the value in force into one box, without applying it back.</summary>
        internal void FillField(string key)        {
            MenuField field = FieldFor(key);
            if (field == null || field.Box == null || field.Read == null) return;

            fillingFields = true;
            try
            {
                field.Box.Text = field.Read();
            }
            finally
            {
                fillingFields = false;
            }
        }

        /// <summary>Every box, filled with the value in force.</summary>
        private void FillFields()
        {
            foreach (MenuField field in menuFields) FillField(field.Key);
        }

        /// <summary>
        /// The colour vatSys paints behind its menu entries.
        ///
        /// A hosted control (a slider, a text box frame) otherwise shows the system's own grey, which
        /// stands out against the menu. The renderer may shade the background without touching
        /// <see cref="Control.BackColor"/>, so the renderer is asked to draw a patch and the result is
        /// read back — whatever vatSys uses, a hosted control can then match it.
        /// </summary>
        internal Color MenuBackground()
        {
            ToolStrip menu = chartMenu;
            if (menu == null) return ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control);

            try
            {
                using (var patch = new Bitmap(32, 64))
                using (Graphics g = Graphics.FromImage(patch))
                {
                    g.Clear(menu.BackColor);

                    var bounds = new Rectangle(0, 0, patch.Width, patch.Height);
                    menu.Renderer.DrawToolStripBackground(
                        new ToolStripRenderEventArgs(g, menu, bounds, menu.BackColor));

                    // Sampled in the middle: a shaded background is not one flat colour.
                    return patch.GetPixel(patch.Width / 2, patch.Height / 2);
                }
            }
            catch (Exception ex)
            {
                AirportRunwaysPlugin.Log("could not read the menu colour: " + AirportRunwaysPlugin.Describe(ex));
                return menu.BackColor;
            }
        }

        /// <summary>Gives every control hosted in the menu the menu's own background.</summary>
        private void ApplyHostColours()
        {
            Color background = MenuBackground();

            foreach (MenuField field in menuFields)
            {
                if (field.Host != null) field.Host.BackColor = background;
            }

            if (ringsLabelHost != null) ringsLabelHost.BackColor = background;
            if (ringsLabelSlider != null) ringsLabelSlider.BackColor = background;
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

        /// <summary>The one font the window uses, the same size as everything on the chart.</summary>
        private static Font BodyFont()
        {
            return RunwayDiagram.UiFont();
        }

        // ------------------------------------------------------------------ data

        private void LoadData()
        {
            try
            {
                airports = AirportRunwaysPlugin.Airports(out dataNote);

                // The colours the user has changed, if any, live in setting.json.
                LoadColours();

                string wanted = AirportRunwaysPlugin.LoadSetting("airport", string.Empty);

                // The extension is stored in kilometres, the unit the menu asks in.
                double extension;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("extension", "10"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out extension))
                {
                    diagram.ExtensionKm = extension;
                }

                // The marks along the extensions: on or off, and how far apart.
                diagram.ExtensionMarksVisible = AirportRunwaysPlugin.LoadSetting("extmarks", "1") != "0";

                double markInterval;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("markinterval", "5"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out markInterval))
                {
                    diagram.ExtensionMarkKm = markInterval;
                }

                // The single line four kilometres out from each threshold.
                diagram.Threshold4KmVisible = AirportRunwaysPlugin.LoadSetting("fourkm", "1") != "0";

                // The compass letters at the edge of the window.
                diagram.ShowCompass = AirportRunwaysPlugin.LoadSetting("compass", "1") != "0";
                compassItem.Checked = diagram.ShowCompass;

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

                int ringTotal;
                if (int.TryParse(AirportRunwaysPlugin.LoadSetting("ringcount", "0"),
                        NumberStyles.Integer, CultureInfo.InvariantCulture, out ringTotal))
                {
                    diagram.RingCount = ringTotal;
                }

                // How many ring labels, and which way the set of them points.
                int ringLabels;
                if (int.TryParse(AirportRunwaysPlugin.LoadSetting("ringlabels", "1"),
                        NumberStyles.Integer, CultureInfo.InvariantCulture, out ringLabels))
                {
                    diagram.RingLabelCount = ringLabels;
                }

                double ringOffset;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("ringoffset", "135"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out ringOffset))
                {
                    diagram.RingLabelOffset = ringOffset;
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

                Repaint();
            }
            catch (Exception ex)
            {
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
            Repaint();
        }

        // ------------------------------------------------------------------ painting

        /// <summary>
        /// Repaints the chart. The window used to carry a status line under the chart; it is gone, so
        /// this only has to make sure the picture is up to date after a setting changed.
        /// </summary>
        private void Repaint()
        {
            diagram.Invalidate();
        }
    }
}
