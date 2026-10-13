// Aerodrome Radar — a window that shows an airport's runway layout.
//
// Pick an airport from the menu; the window centres on the middle
// the runway system and draws every runway as a filled strip with its designators at the thresholds
// and the centreline extended past both ends. Runway headings are *measured* from the threshold
// coordinates (vatsys.Conversions.CalculateTrack), never taken from the painted number — the readout
// under the list shows both, so the difference is visible at a glance.
//
//     Main window -> Tools -> Aerodrome Radar
//     ASD window  -> Tools -> Aerodrome Radar
//
// Log: AerodromeRadar.log next to the DLL.
// Settings: one settings.json next to the DLL, written by "Save settings" in the menu and read back on
// the next start. The colours live in the same file, in their own section, written as soon as they change.
// Until "Save settings" is used, the window starts from the defaults in ApplyDefaultSettings().

using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using vatsys;
using vatsys.Plugin;

namespace AerodromeRadarPlugin
{
    [Export(typeof(IPlugin))]
    public class AerodromeRadarPlugin : IPlugin
    {
        internal const string PluginName = "Aerodrome Radar";
        internal const string ConfigFileName = "AerodromeRadar.config";      // read once, from the build before settings.json
        internal const string LegacyConfigFileName = "AirportRunways.config";  // and once from the name before that
        internal const string LogFileName = "AerodromeRadar.log";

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

        public AerodromeRadarPlugin()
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
                        item.Name = "AerodromeRadarPlugin_Launcher";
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

        /// <summary>The section of settings.json that holds the menu settings.</summary>
        internal const string SettingsSection = "settings";

        /// <summary>
        /// Reads the saved settings out of settings.json. Nothing is written back except by "Save
        /// settings" in the menu; the colours live in the same file, in their own section.
        /// </summary>
        internal static Dictionary<string, string> LoadSettings()
        {
            Dictionary<string, string> values =
                SettingFile.Load(SettingFile.PathFor(PluginDirectory()), SettingsSection);

            if (values.Count > 0) return values;

            // Nothing in settings.json yet: read the key=value file used before it, once, so an
            // existing choice keeps working.
            try
            {
                string legacy = Path.Combine(PluginDirectory(), ConfigFileName);
                if (!File.Exists(legacy)) legacy = Path.Combine(PluginDirectory(), LegacyConfigFileName);
                if (!File.Exists(legacy)) return values;

                foreach (string line in File.ReadAllLines(legacy))
                {
                    if (line == null) continue;

                    int separator = line.IndexOf('=');
                    if (separator <= 0) continue;

                    values[line.Substring(0, separator).Trim()] = line.Substring(separator + 1).Trim();
                }
            }
            catch (Exception ex)
            {
                Log("could not read " + ConfigFileName + ": " + Describe(ex));
            }

            return values;
        }

        /// <summary>Writes every setting in one go; that is what the menu's "Save settings" does.</summary>
        internal static bool SaveSettings(IDictionary<string, string> values)
        {
            try
            {
                SettingFile.Save(SettingFile.PathFor(PluginDirectory()), SettingsSection, values);
                return true;
            }
            catch (Exception ex)
            {
                Log("could not write " + SettingFile.PathFor(PluginDirectory()) + ": " + Describe(ex));
                return false;
            }
        }

        // Settings are only written when "Save settings" is used: a change in the menu lasts for the
        // session, and the saved file — when there is one — is what the next start begins with. Colours
        // are separate and are kept in setting.json as soon as they are changed.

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
        private ToolStripMenuItem leaderItem;
        private ToolStripMenuItem extensionItem;
        private ToolStripMenuItem extensionMarksItem;
        private ToolStripMenuItem extensionMarkIntervalItem;
        private ToolStripMenuItem markLabelsItem;
        private ToolStripMenuItem reminderItem;
        private ToolStripMenuItem reminderKmItem;
        private ToolStripMenuItem reminderLengthItem;
        private ToolStripMenuItem historyItem;
        private ToolStripMenuItem extensionRoot;
        private ToolStripMenuItem altitudeRoot;
        private ToolStripMenuItem ringsRoot;
        private ToolStripMenuItem ringsShowItem;
        private ToolStripMenuItem ringsCountItem;
        private ToolStripMenuItem ringsIntervalItem;
        private ToolStripMenuItem ringsLabelCountItem;
        private ToolStripMenuItem ringsNumberEveryItem;
        private ToolStripMenuItem ringsLabelRotateItem;
        private TrackBar ringsLabelSlider;
        private ToolStripControlHost ringsLabelHost;
        private bool ringsSliderBusy;

        // Every value in the menu, each with its own box; they are created once and reused.
        private readonly List<MenuField> menuFields = new List<MenuField>();
        private bool fillingFields;
        private ToolStripMenuItem fieldsRoot;
        private ToolStripMenuItem distanceRoot;
        private ToolStripMenuItem runwayRoot;
        private ToolStripMenuItem coloursRoot;
        private ToolStripMenuItem coloursResetItem;
        private Dictionary<string, ToolStripMenuItem> colourItems;
        private ToolStripMenuItem rotateItem;
        private ToolStripMenuItem parallelItem;
        private ToolStripMenuItem trafficItem;
        private ToolStripMenuItem groundItem;
        private ToolStripMenuItem compassItem;
        private ToolStripMenuItem alwaysOnTopItem;
        private ToolStripMenuItem saveSettingsItem;
        private ToolStripMenuItem markEveryItem;
        private ToolStripMenuItem hideAboveItem;
        private ToolStripMenuItem hideBelowItem;

        private List<AirportInfo> airports = new List<AirportInfo>();
        private string dataNote;
        private bool airportItemsBuilt;

        internal RunwayWindow()
        {
            Text = AerodromeRadarPlugin.PluginName;

            // The window opens at its smallest size: a chart is glanced at far more often than it is
            // studied, and it is resized by dragging when it is not.
            MinimumSize = new Size(480, 320);
            Size = MinimumSize;
            HideOnClose = true;

            // vatSys' tool windows come with a close button only. This one asks for the minimise box as
            // well — no maximise: the window is meant to stay a window, and the chart is zoomed with the
            // wheel instead. The border style is set first, since a fixed tool window ignores the box.
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = true;
            MaximizeBox = false;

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
            VisibleChanged += delegate
            {
                if (Visible) trafficTimer.Start();
                else trafficTimer.Stop();

                // The poll only runs while the window is on screen.
                StartOrStopAlwaysOnTop();
            };

            FormClosed += delegate
            {
                trafficTimer.Stop();
                trafficTimer.Dispose();

                if (alwaysOnTopTimer != null)
                {
                    alwaysOnTopTimer.Stop();
                    alwaysOnTopTimer.Dispose();
                }
            };
        }

        // ------------------------------------------------------------------ the right-click menu

        /// <summary>Builds the menu: it is the whole user interface of this window.</summary>
        private void BuildChartMenu()
        {
            chartMenu = new ContextMenuStrip();
            chartMenu.Opening += delegate { RefreshChartMenu(); };

            airportRoot = new ToolStripMenuItem("Airport");

            // Every value has a text box of its own, right there in the menu: one click into the box and
            // you are typing. Nothing is created by the click, so the menu never has to be held open.
            leaderItem = AddField(null, "Leader line (min)", 60,
                delegate { return ValuePrompt.Format(diagram.VectorMinutes, "0.0"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 5, 0.5, out value)) return;

                    diagram.VectorMinutes = value;
                    Repaint();
                });

            extensionItem = AddField(null, "Length (km)", 60,
                delegate { return ValuePrompt.Format(diagram.ExtensionKm, "0.#"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 100, 0.1, out value)) return;

                    diagram.ExtensionKm = value;
                    Repaint();
                });

            extensionMarksItem = new ToolStripMenuItem("Marks");
            extensionMarksItem.CheckOnClick = false;
            extensionMarksItem.Click += delegate { ToggleExtensionMarks(); };

            extensionMarkIntervalItem = AddField(null, "Mark interval (km)", 60,
                delegate { return ValuePrompt.Format(diagram.ExtensionMarkKm, "0.##"); },
                delegate(string text)
                {
                    double value;
                    // Whole kilometres: one mark per kilometre is the finest the menu asks for.
                    if (!NumberInRange(text, 1, 50, 1, out value)) return;

                    diagram.ExtensionMarkKm = value;
                    Repaint();
                });

            markLabelsItem = new ToolStripMenuItem("Mark distances");
            markLabelsItem.CheckOnClick = false;
            markLabelsItem.Click += delegate { ToggleMarkLabels(); };

            reminderItem = new ToolStripMenuItem("Reminder line");
            reminderItem.CheckOnClick = false;
            reminderItem.Click += delegate { ToggleReminderLine(); };

            reminderKmItem = AddField(null, "Reminder distance (km)", 60,
                delegate { return ValuePrompt.Format(diagram.ReminderKm, "0.##"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0.1, 50, 0.1, out value)) return;

                    diagram.ReminderKm = value;
                    Repaint();
                });

            historyItem = AddField(null, "History trails", 60,
                delegate { return diagram.HistoryDots.ToString(CultureInfo.InvariantCulture); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 20, 1, out value)) return;

                    diagram.HistoryDots = (int)Math.Round(value);
                    Repaint();
                });

            // The extension settings live together, the way they read on the chart: the line, the ticks,
            // their numbers, then the reminder line.
            extensionRoot = new ToolStripMenuItem("Extension Line");

            ringsRoot = new ToolStripMenuItem("Range Rings");

            ringsShowItem = new ToolStripMenuItem("Show");
            ringsShowItem.CheckOnClick = false;
            ringsShowItem.Click += delegate { ToggleRings(); };

            ringsCountItem = AddField(null, "Count (0 = auto)", 60,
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
                    Repaint();
                });

            ringsLabelCountItem = AddField(null, "Label count (0 = off)", 60,
                delegate { return diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, RunwayDiagram.MaximumRingLabelCount, 1, out value)) return;

                    diagram.RingLabelCount = (int)Math.Round(value);
                    RefreshRingSlider();
                    Repaint();
                });

            // How often a ring writes its distance: every ring, every second one, and so on.
            ringsNumberEveryItem = AddField(null, "Number every (rings)", 60,
                delegate { return diagram.RingNumberEvery.ToString(CultureInfo.InvariantCulture); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 1, 20, 1, out value)) return;

                    diagram.RingNumberEvery = (int)Math.Round(value);
                    Repaint();
                });

            ringsRoot.DropDownItems.Add(ringsShowItem);
            ringsRoot.DropDownItems.Add(new ToolStripSeparator());
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Count (0 = auto)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Spacing km (0 = auto)"));
            ringsRoot.DropDownItems.Add(new ToolStripSeparator());
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Label count (0 = off)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Number every (rings)"));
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

            // The distance and the runway can be switched per kind of flight: a departure, an arrival, a
            // local one, or one that is neither. The field switches above still have to be on for the cell
            // to exist at all, so these live underneath them.
            distanceRoot = new ToolStripMenuItem("Show distance");
            runwayRoot = new ToolStripMenuItem("Show runway");

            foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
            {
                RunwayDiagram.TrafficKind capturedDistance = kind;
                var distanceItem = new ToolStripMenuItem(RunwayDiagram.KindName(capturedDistance));
                distanceItem.CheckOnClick = false;
                distanceItem.Click += delegate { ToggleDistanceKind(capturedDistance); };
                distanceRoot.DropDownItems.Add(distanceItem);

                RunwayDiagram.TrafficKind capturedRunway = kind;
                var runwayItem = new ToolStripMenuItem(RunwayDiagram.KindName(capturedRunway));
                runwayItem.CheckOnClick = false;
                runwayItem.Click += delegate { ToggleRunwayKind(capturedRunway); };
                runwayRoot.DropDownItems.Add(runwayItem);
            }

            fieldsRoot.DropDownItems.Add(new ToolStripSeparator());
            fieldsRoot.DropDownItems.Add(distanceRoot);
            fieldsRoot.DropDownItems.Add(runwayRoot);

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
                    Repaint();
                });

            parallelItem = new ToolStripMenuItem("Parallel to Screen");
            parallelItem.ToolTipText =
                "turn the view so the runway runs along a screen edge";

            string[] directions = new string[] { "North Up", "North Right", "North Down", "North Left" };
            double[] screenBearings = new double[] { 0, 90, 180, 270 };

            for (int i = 0; i < directions.Length; i++)
            {
                double wanted = screenBearings[i];

                var direction = new ToolStripMenuItem(directions[i]);
                direction.Click += delegate { AlignParallelToScreen(wanted); };
                parallelItem.DropDownItems.Add(direction);
            }

            trafficItem = new ToolStripMenuItem("Traffic");
            trafficItem.CheckOnClick = false;
            trafficItem.Click += delegate { ToggleTraffic(); };

            groundItem = new ToolStripMenuItem("Ground");
            groundItem.CheckOnClick = false;
            groundItem.Click += delegate { ToggleGround(); };

            compassItem = new ToolStripMenuItem("Compass");
            compassItem.CheckOnClick = false;
            compassItem.Click += delegate { ToggleCompass(); };

            saveSettingsItem = new ToolStripMenuItem("Save settings");
            saveSettingsItem.ToolTipText = "write every setting below, and the colours, into settings.json,"
                + " so the next start begins with them";
            saveSettingsItem.Click += delegate { SaveSettingsNow(); };

            alwaysOnTopItem = new ToolStripMenuItem("Always on top");
            alwaysOnTopItem.CheckOnClick = false;
            alwaysOnTopItem.ToolTipText =
                "keep this window above vatSys' other windows, without making it a topmost window";
            alwaysOnTopItem.Click += delegate { ToggleAlwaysOnTop(); };

            // How often the distance is written along an extension: 1 = every mark.
            markEveryItem = AddField(null, "Number every (marks)", 60,
                delegate { return diagram.MarkNumberEvery.ToString(CultureInfo.InvariantCulture); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 20, 1, out value)) return;

                    diagram.MarkNumberEvery = (int)Math.Round(value);
                    Repaint();
                });

            // How long the reminder line is, in pixels across the extension.
            reminderLengthItem = AddField(null, "Reminder length (px)", 60,
                delegate { return ValuePrompt.Format(diagram.ReminderLengthPixels, "0.#"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 4, 60, 1, out value)) return;

                    diagram.ReminderLengthPixels = value;
                    Repaint();
                });

            altitudeRoot = new ToolStripMenuItem("Altitude filter");

            // The two altitude filters are separate, so both can be in force at once.
            hideAboveItem = AddField(null, "Above ft (blank = off)", 70,
                delegate
                {
                    return diagram.HideAboveFt > 0
                        ? diagram.HideAboveFt.ToString("0", CultureInfo.InvariantCulture)
                        : string.Empty;
                },
                delegate(string text) { SetAltitudeFilter(true, text); });

            hideBelowItem = AddField(null, "Below ft (blank = off)", 70,
                delegate
                {
                    return diagram.HideBelowFt > 0
                        ? diagram.HideBelowFt.ToString("0", CultureInfo.InvariantCulture)
                        : string.Empty;
                },
                delegate(string text) { SetAltitudeFilter(false, text); });

            // --- the extension: the line, its ticks, their numbers, then the reminder line
            AddFieldTo(extensionRoot.DropDownItems, FieldFor("Length (km)"));
            extensionRoot.DropDownItems.Add(extensionMarksItem);
            AddFieldTo(extensionRoot.DropDownItems, FieldFor("Mark interval (km)"));
            extensionRoot.DropDownItems.Add(markLabelsItem);
            AddFieldTo(extensionRoot.DropDownItems, FieldFor("Number every (marks)"));
            extensionRoot.DropDownItems.Add(new ToolStripSeparator());
            extensionRoot.DropDownItems.Add(reminderItem);
            AddFieldTo(extensionRoot.DropDownItems, FieldFor("Reminder distance (km)"));
            AddFieldTo(extensionRoot.DropDownItems, FieldFor("Reminder length (px)"));

            // --- the altitude filters, together, so the chart toggles stay readable
            AddFieldTo(altitudeRoot.DropDownItems, FieldFor("Above ft (blank = off)"));
            AddFieldTo(altitudeRoot.DropDownItems, FieldFor("Below ft (blank = off)"));

            chartMenu.Items.Add(airportRoot);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(extensionRoot);
            chartMenu.Items.Add(ringsRoot);
            chartMenu.Items.Add(fieldsRoot);
            chartMenu.Items.Add(coloursRoot);
            chartMenu.Items.Add(new ToolStripSeparator());
            AddFieldTo(chartMenu.Items, FieldFor("Leader line (min)"));
            AddFieldTo(chartMenu.Items, FieldFor("History trails"));
            AddFieldTo(chartMenu.Items, FieldFor("Rotate (deg)"));
            chartMenu.Items.Add(parallelItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(trafficItem);
            chartMenu.Items.Add(groundItem);
            chartMenu.Items.Add(compassItem);
            chartMenu.Items.Add(altitudeRoot);
            chartMenu.Items.Add(alwaysOnTopItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(saveSettingsItem);

            diagram.ContextMenuStrip = chartMenu;

            // The same menu anywhere in the window, not just on the chart.
            ContextMenuStrip = chartMenu;
        }

        /// <summary>The airport list — the only way in, there is no typed search any more.</summary>
        private void BuildAirportItems()
        {
            if (airportItemsBuilt) return;
            airportItemsBuilt = true;

            airportRoot.DropDownItems.Clear();

            foreach (AirportInfo airport in airports)
            {
                string icao = airport.Icao;

                var item = new ToolStripMenuItem(icao + "  " + airport.Name);
                item.CheckOnClick = false;
                item.Click += delegate { SelectAirport(icao); };
                airportRoot.DropDownItems.Add(item);
            }
        }

        /// <summary>The range rings, on or off.</summary>
        private void ToggleDistanceKind(RunwayDiagram.TrafficKind kind)
        {
            diagram.SetShowsDistance(kind, !diagram.ShowsDistance(kind));
            Repaint();
        }

        private void ToggleRunwayKind(RunwayDiagram.TrafficKind kind)
        {
            diagram.SetShowsRunway(kind, !diagram.ShowsRunway(kind));
            Repaint();
        }

        private void ToggleRings()
        {
            diagram.RingsVisible = !diagram.RingsVisible;
            Repaint();
        }

        private void SetRingSpacing(double kilometres)
        {
            diagram.RingIntervalKm = kilometres;
            Repaint();
        }

        /// <summary>How many rings; 0 means as many as fit inside the range.</summary>
        /// <summary>
        /// Keeps the slider in step with the ring labels: it is only usable while there are some, and it
        /// shows the angle in force. Called whenever the count or the angle changes, so the slider works
        /// straight after a count is typed into the menu rather than only the next time the menu opens.
        /// </summary>
        private void RefreshRingSlider()
        {
            if (ringsLabelSlider == null) return;

            ringsLabelSlider.Enabled = diagram.RingLabelCount > 0;

            int wanted = (int)Math.Round(diagram.RingLabelOffset) % 360;
            if (wanted < 0) wanted += 360;

            if (ringsLabelSlider.Value == wanted) return;

            // Setting the slider raises ValueChanged, which must not write the value back.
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

        private void SetRingCount(int count)
        {
            diagram.RingCount = count;
            Repaint();
        }

        /// <summary>Reads a typed number; text that is not one is logged and ignored.</summary>
        private static bool NumberInRange(string text, double minimum, double maximum, double step, out double value)
        {
            if (ValuePrompt.TryParse(text, minimum, maximum, step, out value)) return true;

            AerodromeRadarPlugin.Log("menu: \"" + (text ?? string.Empty) + "\" is not a number in "
                + minimum.ToString(CultureInfo.InvariantCulture) + " - "
                + maximum.ToString(CultureInfo.InvariantCulture));
            return false;
        }

        /// <summary>The slider in the menu: one drag turns every ring label round the chart.</summary>
        private void RingSliderMoved()
        {
            if (ringsSliderBusy || ringsLabelSlider == null) return;

            diagram.RingLabelOffset = ringsLabelSlider.Value;
            Repaint();
        }

        private void ToggleLabelField(RunwayDiagram.LabelField field)
        {
            diagram.SetLabelField(field, !diagram.ShowLabelField(field));
            Repaint();
        }

        private void ToggleTraffic()
        {
            diagram.ShowTraffic = !diagram.ShowTraffic;
            Repaint();
        }

        // ------------------------------------------------------------------ the right-click menu

        /// <summary>The captions carry the value in force, so they are refreshed as the menu opens.</summary>
        private void RefreshChartMenu()
        {
            BuildAirportItems();

            airportRoot.ToolTipText = diagram.Airport == null
                ? "pick the airport to draw"
                : "showing " + diagram.Airport.Icao;

            foreach (ToolStripItem item in airportRoot.DropDownItems)
            {
                var entry = item as ToolStripMenuItem;
                if (entry == null) continue;

                entry.Checked = diagram.Airport != null && entry.Text.StartsWith(diagram.Airport.Icao + "  ");
            }

            // Captions stay put while the menu is open: an entry whose text got wider would make the
            // drop-down lay itself out again under the mouse, and the highlight would jump to whichever
            // entry ended up under it. The state is the tick, and the detail is in the tooltip.
            extensionMarksItem.Checked = diagram.ExtensionMarksVisible;
            extensionMarksItem.ToolTipText = "marks along the extensions: "
                + (diagram.ExtensionMarksVisible ? "on" : "off") + ", "
                + diagram.ExtensionMarkDistancesKm().Count + " per side";

            markLabelsItem.Checked = diagram.ExtensionMarkLabels;
            markLabelsItem.ToolTipText = "write the distance beside each mark: "
                + (diagram.ExtensionMarkLabels ? "on" : "off");

            reminderItem.Checked = diagram.ReminderLine;
            reminderItem.ToolTipText = "reminder line: " + (diagram.ReminderLine ? "on" : "off")
                + (diagram.ReminderDrawn() ? ", drawn" : ", hidden");

            ringsShowItem.Checked = diagram.RingsVisible;

            RefreshRingSlider();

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

            // The per-kind switches: distance and runway, each with a tick for every kind of flight.
            foreach (ToolStripItem item in distanceRoot.DropDownItems)
            {
                var entry = item as ToolStripMenuItem;
                if (entry == null) continue;

                foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
                {
                    if (entry.Text != RunwayDiagram.KindName(kind)) continue;

                    entry.Checked = diagram.ShowsDistance(kind);
                    entry.ToolTipText = "distance in the label for " + RunwayDiagram.KindName(kind).ToLowerInvariant()
                        + ": " + (diagram.ShowsDistance(kind) ? "on" : "off");
                    break;
                }
            }

            foreach (ToolStripItem item in runwayRoot.DropDownItems)
            {
                var entry = item as ToolStripMenuItem;
                if (entry == null) continue;

                foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
                {
                    if (entry.Text != RunwayDiagram.KindName(kind)) continue;

                    entry.Checked = diagram.ShowsRunway(kind);
                    entry.ToolTipText = "runway in the label for " + RunwayDiagram.KindName(kind).ToLowerInvariant()
                        + ": " + (diagram.ShowsRunway(kind) ? "on" : "off");
                    break;
                }
            }

            trafficItem.Checked = diagram.ShowTraffic;
            trafficItem.ToolTipText = "show traffic: " + (diagram.ShowTraffic ? "on" : "off");
            groundItem.Checked = diagram.ShowGround;
            groundItem.ToolTipText = "show aircraft on the ground: " + (diagram.ShowGround ? "on" : "off");
            compassItem.Checked = diagram.ShowCompass;
            compassItem.ToolTipText = "compass letters: " + (diagram.ShowCompass ? "on" : "off");
            alwaysOnTopItem.Checked = alwaysOnTop;
            alwaysOnTopItem.ToolTipText = "keep this window above vatSys' windows: "
                + (alwaysOnTop ? "on" : "off");

            // The colours: each entry marks the ones the user changed.
            if (colourItems != null)
            {
                foreach (KeyValuePair<string, ToolStripMenuItem> pair in colourItems)
                {
                    pair.Value.Text = ChartColours.Label(pair.Key)
                        + (diagram.Palette.IsOverridden(pair.Key) ? "  *" : string.Empty);
                }
            }

            coloursResetItem.ToolTipText = diagram.Palette.OverriddenCount == 0
                ? "no colour has been changed"
                : diagram.Palette.OverriddenCount + " colour(s) changed";

            // Every box shows the value in force, and every hosted control sits on the menu's colour.
            FillFields();
            ApplyHostColours();
        }

        /// <summary>
        /// Turns the view so the runway runs parallel to a screen edge, pointing the way asked for:
        /// 0° up, 90° right, 180° down, 270° left.
        /// </summary>
        private void AlignParallelToScreen(double screenBearingDeg)
        {
            if (!diagram.AlignParallelToScreen(screenBearingDeg))
            {
                AerodromeRadarPlugin.Log("Parallel to Screen: no runway to align to");
                return;
            }

            Repaint();
        }

        /// <summary>
        /// Hides aircraft above or below a level. An empty box turns that filter off; the two filters do
        /// not interfere, so both can be set at once.
        /// </summary>
        private void SetAltitudeFilter(bool above, string text)
        {
            double feet = 0;

            string typed = text == null ? string.Empty : text.Trim();
            if (typed.Length > 0)
            {
                // Feet to the nearest ten: the ones digit carries into the tens.
                if (!NumberInRange(typed, 100, 60000, 10, out feet)) return;
            }

            if (above)
            {
                diagram.HideAboveFt = feet;
            }
            else
            {
                diagram.HideBelowFt = feet;
            }

            Repaint();
        }

        /// <summary>Marks along the runway extensions: on or off.</summary>
        private void ToggleExtensionMarks()
        {
            diagram.ExtensionMarksVisible = !diagram.ExtensionMarksVisible;
            extensionMarksItem.Checked = diagram.ExtensionMarksVisible;

            Repaint();
        }

        /// <summary>The distance written beside each mark on the extensions: on or off.</summary>
        private void ToggleMarkLabels()
        {
            diagram.ExtensionMarkLabels = !diagram.ExtensionMarkLabels;
            markLabelsItem.Checked = diagram.ExtensionMarkLabels;

            Repaint();
        }

        /// <summary>The extra line out along the extensions, at whatever distance is set: on or off.</summary>
        private void ToggleReminderLine()
        {
            diagram.ReminderLine = !diagram.ReminderLine;
            reminderItem.Checked = diagram.ReminderLine;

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
                    AerodromeRadarPlugin.Log("colours: \"" + text + "\" is not a colour");
                    return;
                }

                diagram.Palette.Set(name, wanted);
            }

            diagram.UsePalette();
            coloursChanged = true;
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
            coloursChanged = true;
            Repaint();
        }

        /// <summary>The overridden colours, ready to go into the colours section of settings.json.</summary>
        private Dictionary<string, string> ColourValues()
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (string name in ChartColours.Names())
            {
                if (!diagram.Palette.IsOverridden(name)) continue;

                values[name] = ChartColours.Format(diagram.Palette.Get(name));
            }

            return values;
        }

        /// <summary>Reads the colour overrides back out of settings.json, if there are any.</summary>
        private void LoadColours()
        {
            try
            {
                Dictionary<string, string> saved = SettingFile.Load(ColoursPath(), "colours");

                if (saved.Count == 0)
                {
                    // The colours used to live in setting.json (singular); read them once so an existing
                    // choice is not lost — the next change writes them into settings.json.
                    string legacy = SettingFile.LegacyPathFor(AerodromeRadarPlugin.PluginDirectory());
                    if (!string.Equals(legacy, ColoursPath(), StringComparison.OrdinalIgnoreCase))
                        saved = SettingFile.Load(legacy, "colours");
                }

                if (saved.Count == 0) return;

                foreach (string name in ChartColours.Names())
                {
                    string text;
                    if (!saved.TryGetValue(name, out text)) continue;

                    Color colour;
                    if (!ChartColours.TryParseColour(text, out colour))
                    {
                        AerodromeRadarPlugin.Log("colours: ignoring \"" + text + "\" for " + name);
                        continue;
                    }

                    diagram.Palette.Set(name, colour);
                }

                diagram.UsePalette();
            }
            catch (Exception ex)
            {
                AerodromeRadarPlugin.Log("could not read setting.json: " + AerodromeRadarPlugin.Describe(ex));
            }
        }

        private static string ColoursPath()
        {
            return SettingFile.PathFor(AerodromeRadarPlugin.PluginDirectory());
        }

        /// <summary>Ground traffic on or off.</summary>
        private void ToggleGround()
        {
            diagram.ShowGround = !diagram.ShowGround;
            groundItem.Checked = diagram.ShowGround;

            Repaint();
        }

        /// <summary>The compass letters round the edge of the window, on or off.</summary>
        private void ToggleCompass()
        {
            diagram.ShowCompass = !diagram.ShowCompass;
            compassItem.Checked = diagram.ShowCompass;

            Repaint();
        }

        // ------------------------------------------------------------------ always on top

        // Never TopMost: vatSys' own windows are ordinary windows, and a topmost one of ours would float
        // above every other application on the desktop. Instead the window is lifted back to the top of
        // the *normal* z-order band whenever one of vatSys' windows has got in front of it — so it stays
        // above vatSys, and vatSys as a whole stays where it belongs on the desktop.

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y,
            int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private const uint GwHwndPrev = 3;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpFrameChanged = 0x0020;
        private static readonly IntPtr HwndTop = IntPtr.Zero;

        // ------------------------------------------------------------------ the caption buttons

        // vatSys' BaseForm sets up its own window style, and the WinForms MinimizeBox / MaximizeBox
        // properties are only a request: BaseForm re-applies its own border and drops the two boxes.
        // The native style is what actually decides, so put the bits back on the real window.

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

        private const int GwlStyle = -16;
        private const int WsMinimizeBox = 0x00020000;
        private const int WsMaximizeBox = 0x00010000;
        private const int WsThickFrame = 0x00040000;
        private const int WsSysMenu = 0x00080000;

        /// <summary>
        /// Keeps the window's caption buttons as intended: a minimise box and a close box, no maximise.
        ///
        /// Two things have to agree, which is why this runs again and again: the managed properties,
        /// because WinForms recomputes the window style from them (vatSys' BaseForm styles the window
        /// itself while it sets it up), and the native style bits, which are what the caption is drawn
        /// from. It is idempotent and returns at once when both are right, so the message loop can call it.
        /// </summary>
        private void ApplyCaptionButtons()
        {
            try
            {
                if (!MinimizeBox) MinimizeBox = true;
                if (MaximizeBox) MaximizeBox = false;

                IntPtr handle = Handle;
                if (handle == IntPtr.Zero) return;

                int style = GetWindowLong(handle, GwlStyle);
                int wanted = (style | WsSysMenu | WsMinimizeBox | WsThickFrame) & ~WsMaximizeBox;

                if (wanted == style) return;

                SetWindowLong(handle, GwlStyle, wanted);
                SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);

                AerodromeRadarPlugin.Log("caption buttons: style " + style.ToString("X8") + " -> "
                    + GetWindowLong(handle, GwlStyle).ToString("X8")
                    + ", MinimizeBox=" + MinimizeBox + ", MaximizeBox=" + MaximizeBox);
            }
            catch (Exception ex)
            {
                AerodromeRadarPlugin.Log("could not set the caption buttons: " + AerodromeRadarPlugin.Describe(ex));
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyCaptionButtons();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyCaptionButtons();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) ApplyCaptionButtons();
        }

        /// <summary>
        /// The caption is drawn from the native style, so check the bits again whenever the window is
        /// about to be painted or has just been restyled: a style change made anywhere else would
        /// otherwise take the maximise box away again.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            if (m.Msg == WmNcPaint || m.Msg == WmStyleChanged || m.Msg == WmWindowPosChanged || m.Msg == WmActivateApp)
                ApplyCaptionButtons();
        }

        private const int WmNcPaint = 0x0085;
        private const int WmStyleChanged = 0x007C;
        private const int WmWindowPosChanged = 0x0047;
        private const int WmActivateApp = 0x001C;

        private Timer alwaysOnTopTimer;
        private bool alwaysOnTop = true;
        private DateTime savedAt;

        /// <summary>True when a colour has been changed but "Save settings" has not been used since.</summary>
        private bool coloursChanged;

        /// <summary>Always on top: on or off. Read by the poll, so the self test can drive it.</summary>
        internal bool AlwaysOnTop
        {
            get { return alwaysOnTop; }
        }

        /// <summary>Starts or stops the poll that keeps this window above vatSys' other windows.</summary>
        private void ToggleAlwaysOnTop()
        {
            alwaysOnTop = !alwaysOnTop;
            alwaysOnTopItem.Checked = alwaysOnTop;

            StartOrStopAlwaysOnTop();
        }

        private void StartOrStopAlwaysOnTop()
        {
            if (alwaysOnTopTimer == null)
            {
                alwaysOnTopTimer = new Timer();
                alwaysOnTopTimer.Interval = 200;
                alwaysOnTopTimer.Tick += delegate { KeepAboveVatSys(); };
            }

            if (alwaysOnTop && Visible) alwaysOnTopTimer.Start();
            else alwaysOnTopTimer.Stop();

            if (alwaysOnTop && Visible) KeepAboveVatSys();
        }

        /// <summary>
        /// One poll: if a window of this process (vatSys) sits above ours in the z-order, ours is put at
        /// the top of the ordinary band again, without being activated.
        /// </summary>
        internal void KeepAboveVatSys()
        {
            if (!alwaysOnTop || !Visible || !IsHandleCreated) return;

            // Never touch the z-order while one of our menus is open: raising the window can disturb the
            // open drop-down and move the highlight under the mouse.
            if (chartMenu != null && chartMenu.Visible) return;

            try
            {
                if (!VatSysWindowIsAbove()) return;

                SetWindowPos(Handle, HwndTop, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch (Exception ex)
            {
                AerodromeRadarPlugin.Log("always on top: " + AerodromeRadarPlugin.Describe(ex));
            }
        }

        /// <summary>True when a window belonging to vatSys is above this one in the z-order.</summary>
        internal bool VatSysWindowIsAbove()
        {
            int mine = Process.GetCurrentProcess().Id;
            IntPtr above = GetWindow(Handle, GwHwndPrev);

            // Walk up the z-order; a few dozen windows is plenty for vatSys.
            for (int guard = 0; above != IntPtr.Zero && guard < 200; guard++)
            {
                uint owner;
                GetWindowThreadProcessId(above, out owner);

                if (owner == (uint)mine) return true;

                above = GetWindow(above, GwHwndPrev);
            }

            return false;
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
                AerodromeRadarPlugin.Log("could not read the menu colour: " + AerodromeRadarPlugin.Describe(ex));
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
                airports = AerodromeRadarPlugin.Airports(out dataNote);

                // The colours the user has changed, if any, live in setting.json.
                LoadColours();

                ApplyDefaultSettings();
                LoadSavedSettings();

                RefreshRingSlider();
                Repaint();
            }
            catch (Exception ex)
            {
                AerodromeRadarPlugin.Log("LoadData failed: " + AerodromeRadarPlugin.Describe(ex));
            }
        }

        /// <summary>
        /// The settings the window always starts with.
        ///
        /// Nothing is read from disk and nothing is written back: closing vatSys throws away whatever was
        /// changed in the menu, so every start looks the same. The colour overrides are the one thing
        /// that is kept, in setting.json.
        /// </summary>
        private void ApplyDefaultSettings()
        {
            // --- the extension line, its marks, and the reminder line
            diagram.ExtensionKm = DefaultExtensionKm;
            diagram.ExtensionMarksVisible = true;
            diagram.ExtensionMarkKm = DefaultMarkIntervalKm;
            diagram.ExtensionMarkLabels = true;
            diagram.MarkNumberEvery = 1;

            diagram.ReminderLine = true;
            diagram.ReminderKm = DefaultReminderKm;
            diagram.ReminderLengthPixels = DefaultReminderLengthPixels;

            // --- the rings: off, and set up for the moment they are switched on
            diagram.RingsVisible = false;
            diagram.RingIntervalKm = DefaultRingSpacingKm;
            diagram.RingCount = DefaultRingCount;
            diagram.RingLabelCount = 0;
            diagram.RingLabelOffset = 135.0;
            diagram.RingNumberEvery = 1;

            // --- the rest
            diagram.VectorMinutes = 1.0;
            diagram.HistoryDots = DefaultHistoryDots;
            diagram.SetRange(RunwayDiagram.KilometresToNm(DefaultRangeKm));
            diagram.RotationDegrees = 0.0;
            diagram.SetLabelFieldMask("1111111");
            foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
            {
                diagram.SetShowsDistance(kind, true);
                diagram.SetShowsRunway(kind, true);
            }
            diagram.ShowTraffic = true;
            diagram.ShowGround = true;
            diagram.ShowCompass = true;
            diagram.HideAboveFt = 0;
            diagram.HideBelowFt = 0;

            alwaysOnTop = true;
        }
        // The defaults this build always starts with.
        internal const double DefaultExtensionKm = 10.0;
        internal const double DefaultMarkIntervalKm = 2.0;
        internal const double DefaultReminderKm = 4.0;
        internal const double DefaultReminderLengthPixels = 15.0;
        internal const double DefaultRingSpacingKm = 10.0;
        internal const int DefaultRingCount = 20;
        internal const int DefaultHistoryDots = 5;
        internal const double DefaultRangeKm = 20.0;

        /// <summary>
        /// Writes every setting the menu can change, in one file. This is the only place that writes:
        /// a change in the menu lasts for the session until "Save settings" is used.
        /// </summary>
        private void SaveSettingsNow()
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            values["extension"] = diagram.ExtensionKm.ToString("0.#", CultureInfo.InvariantCulture);
            values["extmarks"] = diagram.ExtensionMarksVisible ? "1" : "0";
            values["markinterval"] = diagram.ExtensionMarkKm.ToString("0.##", CultureInfo.InvariantCulture);
            values["marklabels"] = diagram.ExtensionMarkLabels ? "1" : "0";
            values["markevery"] = diagram.MarkNumberEvery.ToString(CultureInfo.InvariantCulture);

            values["reminder"] = diagram.ReminderLine ? "1" : "0";
            values["reminderkm"] = diagram.ReminderKm.ToString("0.##", CultureInfo.InvariantCulture);
            values["reminderlen"] = diagram.ReminderLengthPixels.ToString("0.#", CultureInfo.InvariantCulture);

            values["rings"] = diagram.RingsVisible ? "1" : "0";
            values["ringspacing"] = diagram.RingIntervalKm.ToString("0.##", CultureInfo.InvariantCulture);
            values["ringcount"] = diagram.RingCount.ToString(CultureInfo.InvariantCulture);
            values["ringlabels"] = diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture);
            values["ringoffset"] = diagram.RingLabelOffset.ToString("0.#", CultureInfo.InvariantCulture);
            values["ringnumberevery"] = diagram.RingNumberEvery.ToString(CultureInfo.InvariantCulture);

            values["vector"] = diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture);
            values["dots"] = diagram.HistoryDots.ToString(CultureInfo.InvariantCulture);
            values["rotation"] = diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture);
            values["range"] = diagram.RangeNm.ToString("0.##", CultureInfo.InvariantCulture);
            values["labelfields"] = diagram.LabelFieldMask();
            values["distancekinds"] = diagram.DistanceKindMask.ToString(CultureInfo.InvariantCulture);
            values["runwaykinds"] = diagram.RunwayKindMask.ToString(CultureInfo.InvariantCulture);

            values["traffic"] = diagram.ShowTraffic ? "1" : "0";
            values["ground"] = diagram.ShowGround ? "1" : "0";
            values["compass"] = diagram.ShowCompass ? "1" : "0";
            values["ontop"] = alwaysOnTop ? "1" : "0";

            values["hideabove"] = diagram.HideAboveFt.ToString("0", CultureInfo.InvariantCulture);
            values["hidebelow"] = diagram.HideBelowFt.ToString("0", CultureInfo.InvariantCulture);

            bool saved = AerodromeRadarPlugin.SaveSettings(values);

            // The colours go into the same file, in their own section, so one click keeps everything.
            if (saved)
            {
                try
                {
                    SettingFile.Save(ColoursPath(), "colours", ColourValues());
                    coloursChanged = false;
                }
                catch (Exception ex)
                {
                    saved = false;
                    AerodromeRadarPlugin.Log("could not write the colours: " + AerodromeRadarPlugin.Describe(ex));
                }
            }

            savedAt = saved ? DateTime.Now : savedAt;

            AerodromeRadarPlugin.Log(saved
                ? "settings and colours saved (" + values.Count + " entries)"
                : "settings could not be saved");

            saveSettingsItem.ToolTipText = saved
                ? "settings and colours saved at " + savedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : "could not write settings.json — see the log";
        }

        /// <summary>
        /// Puts the saved settings back over the defaults. Called at the end of the startup defaults, so
        /// a saved file wins and everything else stays at the build's defaults.
        /// </summary>
        private void LoadSavedSettings()
        {
            Dictionary<string, string> saved = AerodromeRadarPlugin.LoadSettings();
            if (saved.Count == 0) return;

            double number;
            int whole;
            string text;

            if (TryNumber(saved, "extension", out number)) diagram.ExtensionKm = number;
            if (saved.TryGetValue("extmarks", out text)) diagram.ExtensionMarksVisible = text != "0";
            if (TryNumber(saved, "markinterval", out number)) diagram.ExtensionMarkKm = number;
            if (saved.TryGetValue("marklabels", out text)) diagram.ExtensionMarkLabels = text != "0";
            if (TryWhole(saved, "markevery", out whole)) diagram.MarkNumberEvery = whole;

            if (saved.TryGetValue("reminder", out text)) diagram.ReminderLine = text != "0";
            if (TryNumber(saved, "reminderkm", out number)) diagram.ReminderKm = number;
            if (TryNumber(saved, "reminderlen", out number)) diagram.ReminderLengthPixels = number;

            if (saved.TryGetValue("rings", out text)) diagram.RingsVisible = text != "0";
            if (TryNumber(saved, "ringspacing", out number)) diagram.RingIntervalKm = number;
            if (TryWhole(saved, "ringcount", out whole)) diagram.RingCount = whole;
            if (TryWhole(saved, "ringlabels", out whole)) diagram.RingLabelCount = whole;
            if (TryNumber(saved, "ringoffset", out number)) diagram.RingLabelOffset = number;
            if (TryWhole(saved, "ringnumberevery", out whole)) diagram.RingNumberEvery = whole;

            if (TryNumber(saved, "vector", out number)) diagram.VectorMinutes = number;
            if (TryWhole(saved, "dots", out whole)) diagram.HistoryDots = whole;
            if (TryNumber(saved, "rotation", out number)) diagram.RotationDegrees = number;
            if (TryNumber(saved, "range", out number)) diagram.SetRange(number);
            if (saved.TryGetValue("labelfields", out text)) diagram.SetLabelFieldMask(text);
            if (TryWhole(saved, "distancekinds", out whole)) diagram.DistanceKindMask = whole;
            if (TryWhole(saved, "runwaykinds", out whole)) diagram.RunwayKindMask = whole;

            if (saved.TryGetValue("traffic", out text)) diagram.ShowTraffic = text != "0";
            if (saved.TryGetValue("ground", out text)) diagram.ShowGround = text != "0";
            if (saved.TryGetValue("compass", out text)) diagram.ShowCompass = text != "0";
            if (saved.TryGetValue("ontop", out text)) alwaysOnTop = text != "0";

            if (TryNumber(saved, "hideabove", out number)) diagram.HideAboveFt = number;
            if (TryNumber(saved, "hidebelow", out number)) diagram.HideBelowFt = number;

            AerodromeRadarPlugin.Log("settings loaded (" + saved.Count + " entries)");
        }

        private static bool TryNumber(Dictionary<string, string> values, string key, out double number)
        {
            string text;
            number = 0;

            return values.TryGetValue(key, out text)
                && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }

        private static bool TryWhole(Dictionary<string, string> values, string key, out int whole)
        {
            string text;
            whole = 0;

            return values.TryGetValue(key, out text)
                && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out whole);
        }

        /// <summary>Shows an airport by ICAO; the airport submenu lands here.</summary>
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
