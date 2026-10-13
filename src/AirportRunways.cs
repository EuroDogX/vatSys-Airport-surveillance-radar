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
        private ToolStripMenuItem fitItem;
        private ToolStripMenuItem leaderItem;
        private ToolStripMenuItem extensionItem;
        private ToolStripMenuItem extensionMarksItem;
        private ToolStripMenuItem extensionMarkIntervalItem;
        private ToolStripMenuItem markLabelsItem;
        private ToolStripMenuItem reminderItem;
        private ToolStripMenuItem reminderKmItem;
        private ToolStripMenuItem reminderLengthItem;
        private ToolStripMenuItem historyItem;
        private ToolStripMenuItem ringsRoot;
        private ToolStripMenuItem ringsShowItem;
        private ToolStripMenuItem ringsCountItem;
        private ToolStripMenuItem ringsIntervalItem;
        private ToolStripMenuItem ringsLabelCountItem;
        private ToolStripMenuItem ringsLabelEveryItem;
        private ToolStripMenuItem ringsLabelRotateItem;
        private TrackBar ringsLabelSlider;
        private ToolStripControlHost ringsLabelHost;
        private bool ringsSliderBusy;

        // Every value in the menu, each with its own box; they are created once and reused.
        private readonly List<MenuField> menuFields = new List<MenuField>();
        private ToolStripMenuItem airportField;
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
        private ToolStripMenuItem alwaysOnTopItem;
        private ToolStripMenuItem markEveryItem;
        private ToolStripMenuItem hideAboveItem;
        private ToolStripMenuItem hideBelowItem;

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
                    // Whole kilometres: one mark per kilometre is the finest the menu asks for.
                    if (!NumberInRange(text, 1, 50, 1, out value)) return;

                    diagram.ExtensionMarkKm = value;
                    AirportRunwaysPlugin.SaveSetting("markinterval",
                        diagram.ExtensionMarkKm.ToString("0.##", CultureInfo.InvariantCulture));
                    Repaint();
                });

            markLabelsItem = new ToolStripMenuItem("Mark distances");
            markLabelsItem.CheckOnClick = false;
            markLabelsItem.Click += delegate { ToggleMarkLabels(); };

            reminderItem = new ToolStripMenuItem("Reminder line");
            reminderItem.CheckOnClick = false;
            reminderItem.Click += delegate { ToggleReminderLine(); };

            reminderKmItem = AddField(null, "Reminder line (km)", 60,
                delegate { return ValuePrompt.Format(diagram.ReminderKm, "0.##"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0.1, 50, 0.1, out value)) return;

                    diagram.ReminderKm = value;
                    AirportRunwaysPlugin.SaveSetting("reminderkm",
                        diagram.ReminderKm.ToString("0.##", CultureInfo.InvariantCulture));
                    Repaint();
                });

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

            ringsLabelCountItem = AddField(null, "Label count (0 = off)", 60,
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

            // The same thing said the other way round: the angle between one ring label and the next.
            ringsLabelEveryItem = AddField(null, "Label every (deg)", 60,
                delegate { return ValuePrompt.Format(diagram.RingLabelEveryDeg, "0.#"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, 360, 1, out value)) return;

                    diagram.RingLabelEveryDeg = value;
                    AirportRunwaysPlugin.SaveSetting("ringlabels",
                        diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture));
                    Repaint();
                });

            ringsRoot.DropDownItems.Add(ringsShowItem);
            ringsRoot.DropDownItems.Add(new ToolStripSeparator());
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Ring count (0 = auto)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Spacing km (0 = auto)"));
            ringsRoot.DropDownItems.Add(new ToolStripSeparator());
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Label count (0 = off)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Label every (deg)"));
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
                "turn the view so the runway runs along a screen edge";

            string[] directions = new string[] { "Pointing up", "Pointing right", "Pointing down", "Pointing left" };
            double[] screenBearings = new double[] { 0, 90, 180, 270 };

            for (int i = 0; i < directions.Length; i++)
            {
                double wanted = screenBearings[i];

                var direction = new ToolStripMenuItem(directions[i]);
                direction.Click += delegate { AlignParallelToScreen(wanted); };
                parallelItem.DropDownItems.Add(direction);
            }

            trafficItem = new ToolStripMenuItem("Traffic On/Off");
            trafficItem.CheckOnClick = false;
            trafficItem.Click += delegate { ToggleTraffic(); };

            groundItem = new ToolStripMenuItem("Ground On/Off");
            groundItem.CheckOnClick = false;
            groundItem.Click += delegate { ToggleGround(); };

            compassItem = new ToolStripMenuItem("Compass On/Off");
            compassItem.CheckOnClick = false;
            compassItem.Click += delegate { ToggleCompass(); };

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
                    AirportRunwaysPlugin.SaveSetting("markevery",
                        diagram.MarkNumberEvery.ToString(CultureInfo.InvariantCulture));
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
                    AirportRunwaysPlugin.SaveSetting("reminderlen",
                        diagram.ReminderLengthPixels.ToString("0.#", CultureInfo.InvariantCulture));
                    Repaint();
                });

            // The two altitude filters are separate, so both can be in force at once.
            hideAboveItem = AddField(null, "Hide above ft (blank = off)", 70,
                delegate
                {
                    return diagram.HideAboveFt > 0
                        ? diagram.HideAboveFt.ToString("0", CultureInfo.InvariantCulture)
                        : string.Empty;
                },
                delegate(string text) { SetAltitudeFilter(true, text); });

            hideBelowItem = AddField(null, "Hide below ft (blank = off)", 70,
                delegate
                {
                    return diagram.HideBelowFt > 0
                        ? diagram.HideBelowFt.ToString("0", CultureInfo.InvariantCulture)
                        : string.Empty;
                },
                delegate(string text) { SetAltitudeFilter(false, text); });

            chartMenu.Items.Add(airportRoot);
            chartMenu.Items.Add(fitItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            AddFieldTo(chartMenu.Items, FieldFor("Leader line (min)"));
            AddFieldTo(chartMenu.Items, FieldFor("Extension (km)"));
            chartMenu.Items.Add(extensionMarksItem);
            AddFieldTo(chartMenu.Items, FieldFor("Mark interval (km)"));
            chartMenu.Items.Add(markLabelsItem);
            chartMenu.Items.Add(reminderItem);
            AddFieldTo(chartMenu.Items, FieldFor("Reminder line (km)"));
            AddFieldTo(chartMenu.Items, FieldFor("Reminder length (px)"));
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
            AddFieldTo(chartMenu.Items, FieldFor("Number every (marks)"));
            chartMenu.Items.Add(alwaysOnTopItem);
            AddFieldTo(chartMenu.Items, FieldFor("Hide above ft (blank = off)"));
            AddFieldTo(chartMenu.Items, FieldFor("Hide below ft (blank = off)"));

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

            markLabelsItem.Checked = diagram.ExtensionMarkLabels;
            markLabelsItem.Text = "Mark distances: " + (diagram.ExtensionMarkLabels ? "on" : "off");

            reminderItem.Checked = diagram.ReminderLine;
            reminderItem.Text = "Reminder line: " + (diagram.ReminderLine ? "on" : "off")
                + (diagram.ReminderDrawn() ? string.Empty : " (hidden)");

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
            alwaysOnTopItem.Checked = alwaysOnTop;
            alwaysOnTopItem.Text = "Always on top: " + (alwaysOnTop ? "on" : "off");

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
        /// Turns the view so the runway runs parallel to a screen edge, pointing the way asked for:
        /// 0° up, 90° right, 180° down, 270° left.
        /// </summary>
        private void AlignParallelToScreen(double screenBearingDeg)
        {
            if (!diagram.AlignParallelToScreen(screenBearingDeg))
            {
                AirportRunwaysPlugin.Log("Parallel to Screen: no runway to align to");
                return;
            }

            AirportRunwaysPlugin.SaveSetting("rotation", diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture));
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
                AirportRunwaysPlugin.SaveSetting("hideabove", feet.ToString("0", CultureInfo.InvariantCulture));
            }
            else
            {
                diagram.HideBelowFt = feet;
                AirportRunwaysPlugin.SaveSetting("hidebelow", feet.ToString("0", CultureInfo.InvariantCulture));
            }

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

        /// <summary>The distance written beside each mark on the extensions: on or off.</summary>
        private void ToggleMarkLabels()
        {
            diagram.ExtensionMarkLabels = !diagram.ExtensionMarkLabels;
            markLabelsItem.Checked = diagram.ExtensionMarkLabels;

            AirportRunwaysPlugin.SaveSetting("marklabels", diagram.ExtensionMarkLabels ? "1" : "0");
            Repaint();
        }

        /// <summary>The extra line out along the extensions, at whatever distance is set: on or off.</summary>
        private void ToggleReminderLine()
        {
            diagram.ReminderLine = !diagram.ReminderLine;
            reminderItem.Checked = diagram.ReminderLine;

            AirportRunwaysPlugin.SaveSetting("reminder", diagram.ReminderLine ? "1" : "0");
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
        private static readonly IntPtr HwndTop = IntPtr.Zero;

        private Timer alwaysOnTopTimer;
        private bool alwaysOnTop = true;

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

            AirportRunwaysPlugin.SaveSetting("ontop", alwaysOnTop ? "1" : "0");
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

            try
            {
                if (!VatSysWindowIsAbove()) return;

                SetWindowPos(Handle, HwndTop, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch (Exception ex)
            {
                AirportRunwaysPlugin.Log("always on top: " + AirportRunwaysPlugin.Describe(ex));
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

                // Whether the distance is written beside each mark on the extensions.
                diagram.ExtensionMarkLabels = AirportRunwaysPlugin.LoadSetting("marklabels", "1") != "0";
                markLabelsItem.Checked = diagram.ExtensionMarkLabels;

                // The reminder line: on or off, and how far out it is drawn. The old "fourkm" key is
                // still read so an existing setting keeps working.
                diagram.ReminderLine =
                    AirportRunwaysPlugin.LoadSetting("reminder", AirportRunwaysPlugin.LoadSetting("fourkm", "1")) != "0";

                double reminderLength;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("reminderlen", "14"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out reminderLength))
                {
                    diagram.ReminderLengthPixels = reminderLength;
                }

                double reminderKm;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("reminderkm", "4"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out reminderKm))
                {
                    diagram.ReminderKm = reminderKm;
                }

                // Keep the window above vatSys' other windows, and how often a mark writes its distance.
                alwaysOnTop = AirportRunwaysPlugin.LoadSetting("ontop", "1") != "0";
                alwaysOnTopItem.Checked = alwaysOnTop;

                int markEvery;
                if (int.TryParse(AirportRunwaysPlugin.LoadSetting("markevery", "1"),
                        NumberStyles.Integer, CultureInfo.InvariantCulture, out markEvery))
                {
                    diagram.MarkNumberEvery = markEvery;
                }

                // The compass letters at the edge of the window.
                diagram.ShowCompass = AirportRunwaysPlugin.LoadSetting("compass", "1") != "0";
                compassItem.Checked = diagram.ShowCompass;
            alwaysOnTopItem.Checked = alwaysOnTop;
            alwaysOnTopItem.Text = "Always on top: " + (alwaysOnTop ? "on" : "off");

                // The altitude filters: 0 (or no value) means the filter is off.
                double hideAbove;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("hideabove", "0"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out hideAbove))
                {
                    diagram.HideAboveFt = hideAbove;
                }

                double hideBelow;
                if (double.TryParse(AirportRunwaysPlugin.LoadSetting("hidebelow", "0"),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out hideBelow))
                {
                    diagram.HideBelowFt = hideBelow;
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
