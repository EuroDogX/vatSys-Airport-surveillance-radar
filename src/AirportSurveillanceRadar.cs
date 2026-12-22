// Airport Surveillance Radar — a window that shows an airport's runway layout.
//
// Pick an airport from the menu; the window centres on the middle
// the runway system and draws every runway as a filled strip with its designators at the thresholds
// and the centreline extended past both ends. Runway headings are *measured* from the threshold
// coordinates (vatsys.Conversions.CalculateTrack), never taken from the painted number — the readout
// under the list shows both, so the difference is visible at a glance.
//
//     Main window -> Windows -> Airport Surveillance Radar
//     (the child windows share the same list, and get no second entry)
//
// Settings: one settings.json in the profile folder (%LOCALAPPDATA%\Sawbe.com\AirportSurvilianceRadarProfile),
// written by "Save settings" in the menu and read back on the next start. The colours live in the same file,
// in their own section, written as soon as they change.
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

namespace Asr
{
    [Export(typeof(IPlugin))]
    public class AsrPlugin : IPlugin
    {
        internal const string PluginName = "Airport Surveillance Radar";

        /// <summary>The caption in vatSys' Windows menu; the window's own title stays "ASR".</summary>
        internal const string WindowMenuTitle = "ARPT SURV Radar";

        /// <summary>The short name used in code, as "asr"; settings keys and paths keep using it.</summary>
        internal const string PluginCode = "asr";
        internal const string ConfigFileName = "AirportSurveillanceRadar.config";      // read once, from the build before settings.json
        internal const string LegacyConfigFileName = "AirportRunways.config";  // and once from the name before that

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

            // A handoff is a change to the plan, not to the track, and radar updates are much slower:
            // read the handoff state here and repaint at once, so the transfer shows as it happens.
            if (TrafficStore.RefreshHandoff(updated)) RepaintChart();
        }

        /// <summary>Repaints the chart on the UI thread, if it is open. Safe from a vatSys callback.</summary>
        internal static void RepaintChart()
        {
            RunwayWindow chart = window;
            if (chart == null) return;

            try
            {
                MMI.InvokeOnGUI(delegate { chart.Repaint(); });
            }
            catch
            {
            }
        }

        public void OnRadarTrackUpdate(RDP.RadarTrack updated)
        {
            // vatSys calls this for every track update, possibly on a background thread; the store
            // locks and hands the painting code immutable snapshots.
            TrafficStore.Update(updated);
        }

        public AsrPlugin()
        {
            try
            {
                TryRegisterMenu();
            }
            catch (Exception ex)
            {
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
                        }
                        else
                        {
                            airports = AirspaceReader.Load(path);
                            loadedFrom = path;
                            dataNote = (filePath == null ? dataNote + ", " : string.Empty)
                                + airports.Count + " airports";

                        }
                    }
                    catch (Exception ex)
                    {
                        airports = new List<AirportInfo>();
                        dataNote = "could not read Airspace.xml: " + Describe(ex);
                    }
                }

                note = dataNote;
                return airports;
            }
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
                }
            }

            RegisterMenuOnUiThread();
            return true;
        }

        /// <summary>
        /// One entry, in the main window's Windows menu only. The ASD and the other child windows share that
        /// same plug-in list, so an entry there would only be a duplicate.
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
                        CustomToolStripMenuItemWindowType.Main
                    })
                    {
                        var item = new ToolStripMenuItem(WindowMenuTitle);
                        item.Name = "AirportSurveillanceRadarPlugin_Launcher";
                        item.Click += delegate { ShowWindow(); };

                        MMI.AddCustomMenuItem(new CustomToolStripMenuItem(
                            type, CustomToolStripMenuItemCategory.Windows, item));
                        MenuItems.Add(item);
                    }

                    // "Start with vatSys": wait until its main window is really up, then a few seconds more,
                    // and open. The window is shown through vatSys' own Show(owner) and EnsureWindowVisible,
                    // so it comes up where its own tool windows do.
                    if (StartWithVatSysSetting()) StartOpenAfterMainWindow();

                }
                catch (Exception ex)
                {
                }
            }
        }

        /// <summary>True unless settings.json says not to start with vatSys.</summary>
        private static bool StartWithVatSysSetting()
        {
            try
            {
                string value;
                if (LoadSettings().TryGetValue("openonstart", out value)) return value != "0";

                return true;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>How often to look for that main window, while it is not there yet.</summary>
        private const int MainWindowPollMs = 200;

        private static Timer openTimer;
        private static bool openStarted;

        /// <summary>
        /// Opens the chart as soon as vatSys' main window is up and visible, with no further delay. Called
        /// on the UI thread from the menu registration, so the timer ticks on the UI thread.
        /// </summary>
        private static void StartOpenAfterMainWindow()
        {
            if (openStarted) return;
            openStarted = true;

            try
            {
                openTimer = new Timer();
                openTimer.Interval = MainWindowPollMs;
                openTimer.Tick += delegate { OpenWhenMainWindowReady(); };
                openTimer.Start();
            }
            catch (Exception ex)
            {
            }
        }

        private static void OpenWhenMainWindowReady()
        {
            try
            {
                Form main = MainFormIfReady();
                if (main == null || !main.Visible) return;          // not up yet; keep looking

                openTimer.Stop();
                ShowWindow();
            }
            catch (Exception ex)
            {
            }
        }

        internal static void ShowWindow()
        {
            try
            {
                if (window == null || window.IsDisposed)
                {
                    // No Owner and no TopMost: the window is a vatSys BaseForm, and vatSys knows how to put
                    // one of those where it belongs (see ShowWindowForVatSys below).
                    window = new RunwayWindow();
                    Form main = MainFormIfReady();
                    if (main != null) window.Show(main);
                }
                else
                {
                    window.Show();
                }

                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.RaiseLikeVatSys();
            }
            catch (Exception ex)
            {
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

        /// <summary>
        /// Where the plug-in's profile (settings.json) lives:
        /// %LOCALAPPDATA%\Sawbe.com\AirportSurvilianceRadarProfile. The spellings are the ones the
        /// profile has always used. The self test overrides it with ASR_PROFILE_DIR so a test run
        /// never touches the user's real profile.
        /// </summary>
        internal static string ProfileDirectory()
        {
            try
            {
                string overrideDirectory = Environment.GetEnvironmentVariable("ASR_PROFILE_DIR");
                if (!string.IsNullOrEmpty(overrideDirectory)) return overrideDirectory;

                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local)) local = Environment.CurrentDirectory;
                return Path.Combine(local, "Sawbe.com", "AirportSurvilianceRadarProfile");
            }
            catch
            {
                return PluginDirectory();
            }
        }

        /// <summary>The old settings.json next to the DLL, copied to the new profile once if present.</summary>
        internal static void MigrateLegacySettings()
        {
            try
            {
                string current = SettingFile.PathFor(ProfileDirectory());
                string old = SettingFile.PathFor(PluginDirectory());
                if (string.Equals(current, old, StringComparison.OrdinalIgnoreCase)) return;
                if (File.Exists(current) || !File.Exists(old)) return;

                string directory = Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    Directory.CreateDirectory(directory);
                File.Copy(old, current);
            }
            catch
            {
            }
        }
        // ------------------------------------------------------------------ RadarSwitcher

        private static Type switcherApi;
        private static Action switcherHandler;
        private static RunwayWindow openWindow;

        /// <summary>
        /// RadarSwitcher.RadarSwitcherApi, found among the loaded assemblies. Null when the plug-in is not
        /// installed, which is not an error: the chart simply does not follow then.
        /// </summary>
        private static Type SwitcherApi()
        {
            if (switcherApi != null) return switcherApi;

            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly == null) continue;
                    if (assembly.GetName().Name != "RadarSwitcher") continue;

                    switcherApi = assembly.GetType("RadarSwitcher.RadarSwitcherApi", false);
                    return switcherApi;
                }
            }
            catch (Exception)
            {
                // Following is optional.
            }

            return null;
        }

        internal static bool SwitcherAvailable()
        {
            return SwitcherApi() != null;
        }

        private static object SwitcherValue(string name)
        {
            Type api = SwitcherApi();
            if (api == null) return null;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;

            PropertyInfo property = api.GetProperty(name, flags);
            if (property != null && property.CanRead) return property.GetValue(null, null);

            FieldInfo field = api.GetField(name, flags);
            return field == null ? null : field.GetValue(null);
        }

        /// <summary>Any numeric value as a double; NaN when it is null or not a number.</summary>
        private static double SwitcherNumber(object value)
        {
            if (value == null) return double.NaN;

            try
            {
                if (value is double || value is float || value is int || value is long
                    || value is short || value is decimal)
                {
                    return Convert.ToDouble(value, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception)
            {
                // Falls through to NaN.
            }

            return double.NaN;
        }

        /// <summary>True while the switcher is showing one of its SMR (ground) windows.</summary>
        internal static bool SwitcherIsSurface()
        {
            object value = SwitcherValue("IsSurface");
            return value is bool && (bool)value;
        }

        /// <summary>The switcher's active window name, e.g. "Main Radar" or "SMR ZSPD".</summary>
        internal static string SwitcherActiveName()
        {
            return SwitcherValue("ActiveWindowName") as string;
        }

        /// <summary>The rotation the switcher is drawing with (0..359 clockwise), or -1 when it is not known.</summary>
        internal static double SwitcherRotation()
        {
            double value = SwitcherNumber(SwitcherValue("ActiveRotationDegrees"));
            if (double.IsNaN(value)) return -1.0;

            value = value % 360.0;
            if (value < 0.0) value += 360.0;

            return value;
        }

        internal static void HookSwitcher(RunwayWindow window)
        {
            openWindow = window;

            Type api = SwitcherApi();
            if (api == null || switcherHandler != null) return;

            try
            {
                EventInfo changed = api.GetEvent("Changed", BindingFlags.Public | BindingFlags.Static);
                if (changed == null) return;

                switcherHandler = delegate
                {
                    RunwayWindow target = openWindow;
                    if (target != null) target.OnSwitcherChanged();
                };

                changed.AddEventHandler(null, switcherHandler);
            }
            catch (Exception)
            {
                switcherHandler = null;
            }
        }

        internal static void UnhookSwitcher()
        {
            openWindow = null;

            Type api = SwitcherApi();
            if (api == null || switcherHandler == null) return;

            try
            {
                EventInfo changed = api.GetEvent("Changed", BindingFlags.Public | BindingFlags.Static);
                if (changed != null) changed.RemoveEventHandler(null, switcherHandler);
            }
            catch (Exception)
            {
                // A handler that cannot be removed dies with the assembly.
            }

            switcherHandler = null;
        }

        /// <summary>
        /// The ICAO of the airport the SMR window is showing, or null when a radar picture is up. The seat
        /// name is the ICAO in this profile ("SMR ZSPD"); vatSys' own seat is used as a fallback.
        /// </summary>
        internal static string SurfaceIcao()
        {
            if (SwitcherAvailable())
            {
                if (!SwitcherIsSurface()) return null;              // a radar window: leave the chart alone

                string fromName = IcaoFromWindowName(SwitcherActiveName());
                if (fromName != null) return fromName;
            }

            return NormaliseIcao(SeatIcao());
        }

        /// <summary>"SMR ZSPD" or "ZSPD" gives ZSPD; the last four-letter word of a longer name wins.</summary>
        internal static string IcaoFromWindowName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            string[] parts = name.Split(new char[] { ' ', '_', '-', '(', ')', '/', ':', ',', '.' },
                StringSplitOptions.RemoveEmptyEntries);

            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string icao = NormaliseIcao(parts[i]);
                if (icao != null && parts[i].Length == 4) return icao;
            }

            return null;
        }

        /// <summary>Four letters or digits: "ZSPD_TWR" is taken as ZSPD; anything else gives null.</summary>
        internal static string NormaliseIcao(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            var letters = new StringBuilder();
            foreach (char c in text.ToUpperInvariant())
            {
                if (!char.IsLetterOrDigit(c)) continue;

                letters.Append(c);
                if (letters.Length == 4) break;
            }

            return letters.Length == 4 ? letters.ToString() : null;
        }

        /// <summary>vatSys' own seat for the airport code, used when the window name does not carry one.</summary>
        private static string SeatIcao()
        {
            try
            {
                object asd = null;

                foreach (Form form in Application.OpenForms)
                {
                    if (form == null || form.GetType().FullName != "vatsys.MainForm") continue;

                    FieldInfo field = form.GetType().GetField("ASD",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (field != null) asd = field.GetValue(form);

                    if (asd == null)
                    {
                        PropertyInfo property = form.GetType().GetProperty("ASD",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (property != null) asd = property.GetValue(form, null);
                    }

                    break;
                }

                if (asd == null) return null;

                PropertyInfo positionProperty = asd.GetType().GetProperty("DisplayPosition",
                    BindingFlags.Instance | BindingFlags.Public);
                if (positionProperty == null) return null;

                object position = positionProperty.GetValue(asd, null);
                if (position == null) return null;

                Type type = position.GetType();

                string icao = NormaliseIcao(ReadText(position, type, "ASMGCSAirport"));
                if (icao == null) icao = NormaliseIcao(ReadText(position, type, "Name"));

                return icao;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string ReadText(object instance, Type type, string name)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (property == null) return null;

            return property.GetValue(instance, null) as string;
        }

        /// <summary>The section of settings.json that holds the menu settings.</summary>
        internal const string SettingsSection = "settings";

        /// <summary>
        /// Reads the saved settings out of settings.json. Nothing is written back except by "Save
        /// settings" in the menu; the colours live in the same file, in their own section.
        /// </summary>
        internal static Dictionary<string, string> LoadSettings()
        {
            MigrateLegacySettings();
            Dictionary<string, string> values =
                SettingFile.Load(SettingFile.PathFor(ProfileDirectory()), SettingsSection);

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
            }

            return values;
        }

        /// <summary>Writes every setting in one go; that is what the menu's "Save settings" does.</summary>
        internal static bool SaveSettings(IDictionary<string, string> values)
        {
            try
            {
                SettingFile.Save(SettingFile.PathFor(ProfileDirectory()), SettingsSection, values);
                return true;
            }
            catch (Exception ex)
            {
                return false;
            }
        }

        // Settings are only written when "Save settings" is used: a change in the menu lasts for the
        // session, and the saved file — when there is one — is what the next start begins with. Colours
        // are separate and are kept in setting.json as soon as they are changed.

        // ------------------------------------------------------------------ log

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
        private ToolStripMenuItem extensionRunwaysRoot;
        private ToolStripMenuItem altitudeRoot;
        private ToolStripMenuItem ringsRoot;
        private ToolStripMenuItem ringsShowItem;
        private ToolStripMenuItem ringsCountItem;
        private ToolStripMenuItem ringsIntervalItem;
        private ToolStripMenuItem ringsLabelCountItem;
        private ToolStripMenuItem ringsNumberEveryItem;
        private ToolStripMenuItem ringsLabelRotateItem;
        private ToolStripMenuItem radialItem;

        // Every value in the menu, each with its own box; they are created once and reused.
        private readonly List<MenuField> menuFields = new List<MenuField>();
        private bool fillingFields;
        private ToolStripMenuItem fieldsRoot;
        private ToolStripMenuItem unitsRoot;
        private ToolStripMenuItem unitsDistanceRoot;
        private ToolStripMenuItem unitsAltitudeRoot;
        private ToolStripMenuItem unitsSpeedRoot;
        private ToolStripMenuItem distanceNmItem;
        private ToolStripMenuItem distanceKmItem;
        private ToolStripMenuItem altitudeFeetItem;
        private ToolStripMenuItem altitudeMetreItem;
        private ToolStripMenuItem speedKnotsItem;
        private ToolStripMenuItem speedKmhItem;
        private ToolStripMenuItem coloursRoot;
        private ToolStripMenuItem coloursResetItem;
        private Dictionary<string, ToolStripMenuItem> colourItems;
        private ToolStripMenuItem rotateItem;
        private ToolStripMenuItem parallelItem;
        private ToolStripMenuItem trafficItem;
        private ToolStripMenuItem groundItem;
        private ToolStripMenuItem compassItem;
        private ToolStripMenuItem mouseDragItem;
        private ToolStripMenuItem alwaysOnTopItem;
        private ToolStripMenuItem saveSettingsItem;
        private ToolStripMenuItem startWithVatSysItem;
        private ToolStripMenuItem followSmrItem;
        private ToolStripMenuItem followRsItem;
        private ToolStripMenuItem markEveryItem;
        private ToolStripMenuItem hideAboveItem;
        private ToolStripMenuItem hideBelowItem;

        private List<AirportInfo> airports = new List<AirportInfo>();
        private string dataNote;
        private bool airportItemsBuilt;

        internal RunwayWindow()
        {
            Text = AsrPlugin.PluginCode.ToUpperInvariant();

            // Opens at 360x220 - a chart glanced at rather than studied - and can be dragged from 200x80
            // up. The position and size are written to settings.json when vatSys itself is closed and
            // applied the next time the window opens.

            MinimumSize = new Size(200, 80);
            Size = new Size(360, 220);
            ApplySavedWindowBounds();
            HideOnClose = true;

            // vatSys' BaseForm paints its own title bar, so the buttons are asked for through its own
            // properties rather than through the window style. Close, minimise and maximise: the maximise
            // button turns into the "back to a window" button while the window is maximised, which is
            // vatSys' own behaviour.
            HasCloseButton = true;
            HasMinimizeButton = true;
            HasMaximizeButton = true;
            Resizeable = true;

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

            AsrPlugin.HookSwitcher(this);
            VisibleChanged += delegate
            {
                if (Visible) trafficTimer.Start();
                else trafficTimer.Stop();

                // The poll only runs while the window is on screen.
                StartOrStopFollowSmr();
                StartOrStopAlwaysOnTop();
            };

            Application.ApplicationExit += OnApplicationExit;

            FormClosed += delegate
            {
                Application.ApplicationExit -= OnApplicationExit;
                trafficTimer.Stop();
                trafficTimer.Dispose();

                try
                {
                    Network.Disconnected -= OnVatSysDisconnected;
                }
                catch
                {
                }

                if (alwaysOnTopTimer != null)
                {
                    alwaysOnTopTimer.Stop();
                    alwaysOnTopTimer.Dispose();
                }

                AsrPlugin.UnhookSwitcher();

                if (followSmrTimer != null)
                {
                    followSmrTimer.Stop();
                    followSmrTimer.Dispose();
                    followSmrTimer = null;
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

            radialItem = AddField(null, "Radial lines (0 = off, max 20)", 60,
                delegate { return diagram.RadialCount.ToString(CultureInfo.InvariantCulture); },
                delegate(string typed)
                {
                    double value;
                    if (!NumberInRange(typed, 0, RunwayDiagram.MaximumRadialCount, 1, out value)) return;

                    diagram.RadialCount = (int)value;
                    Repaint();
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

            ringsLabelCountItem = AddField(null, "Label count (0 = off, max 8)", 60,
                delegate { return diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, 0, RunwayDiagram.MaximumRingLabelCount, 1, out value)) return;

                    diagram.RingLabelCount = (int)Math.Round(value);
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
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Label count (0 = off, max 8)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Number every (rings)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Labels rotate (deg)"));
            AddFieldTo(ringsRoot.DropDownItems, FieldFor("Radial lines (0 = off, max 20)"));

            fieldsRoot = new ToolStripMenuItem("Label Fields");

            foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
            {
                RunwayDiagram.TrafficKind capturedKind = kind;
                var kindRoot = new ToolStripMenuItem(RunwayDiagram.KindMenuName(capturedKind));

                foreach (RunwayDiagram.LabelField field in RunwayDiagram.AllLabelFields())
                {
                    RunwayDiagram.LabelField capturedField = field;

                    var item = new ToolStripMenuItem(RunwayDiagram.FieldName(capturedField));
                    item.CheckOnClick = false;
                    item.Click += delegate { ToggleLabelField(capturedKind, capturedField); };
                    kindRoot.DropDownItems.Add(item);
                }

                fieldsRoot.DropDownItems.Add(kindRoot);
            }

            // The three label units are chosen one by one: distance (NM / KM), altitude (ft / m) and
            // speed (kt / km/h). None of them drags the other two along.
            unitsRoot = new ToolStripMenuItem("Units");

            unitsDistanceRoot = new ToolStripMenuItem("Distance");
            distanceNmItem = new ToolStripMenuItem("nm");
            distanceKmItem = new ToolStripMenuItem("km");
            distanceNmItem.CheckOnClick = false;
            distanceKmItem.CheckOnClick = false;
            distanceNmItem.Click += delegate { SetDistanceNm(true); };
            distanceKmItem.Click += delegate { SetDistanceNm(false); };
            unitsDistanceRoot.DropDownItems.Add(distanceNmItem);
            unitsDistanceRoot.DropDownItems.Add(distanceKmItem);

            unitsAltitudeRoot = new ToolStripMenuItem("Altitude");
            altitudeFeetItem = new ToolStripMenuItem("ft");
            altitudeMetreItem = new ToolStripMenuItem("m");
            altitudeFeetItem.CheckOnClick = false;
            altitudeMetreItem.CheckOnClick = false;
            altitudeFeetItem.Click += delegate { SetAltitudeFeet(true); };
            altitudeMetreItem.Click += delegate { SetAltitudeFeet(false); };
            unitsAltitudeRoot.DropDownItems.Add(altitudeFeetItem);
            unitsAltitudeRoot.DropDownItems.Add(altitudeMetreItem);

            unitsSpeedRoot = new ToolStripMenuItem("Speed");
            speedKnotsItem = new ToolStripMenuItem("kt");
            speedKmhItem = new ToolStripMenuItem("km/h");
            speedKnotsItem.CheckOnClick = false;
            speedKmhItem.CheckOnClick = false;
            speedKnotsItem.Click += delegate { SetSpeedKnots(true); };
            speedKmhItem.Click += delegate { SetSpeedKnots(false); };
            unitsSpeedRoot.DropDownItems.Add(speedKnotsItem);
            unitsSpeedRoot.DropDownItems.Add(speedKmhItem);

            unitsRoot.DropDownItems.Add(unitsDistanceRoot);
            unitsRoot.DropDownItems.Add(unitsAltitudeRoot);
            unitsRoot.DropDownItems.Add(unitsSpeedRoot);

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

            coloursResetItem = new ToolStripMenuItem("Reset to profile");
            coloursResetItem.Click += delegate { ResetToProfile(); };

            rotateItem = AddField(null, "Rotate (deg)", 60,
                delegate { return ValuePrompt.Format(diagram.RotationDegrees, "0"); },
                delegate(string text)
                {
                    double value;
                    if (!NumberInRange(text, -360, 360, 0.1, out value)) return;

                    diagram.RotationDegrees = value;
                    Repaint();
                });

            // Follow RS: takes the rotation from RadarSwitcher, so the chart turns the way its surface does.
            followRsItem = new ToolStripMenuItem("Rotate follow RS SMR");
            followRsItem.CheckOnClick = false;
            followRsItem.Click += delegate { ToggleFollowRs(); };

            // The airport switch sits at the top level: while an SMR window is showing, the chart follows its
            // airport; a radar picture leaves the airport alone.
            followSmrItem = new ToolStripMenuItem("Airport follow RS SMR");
            followSmrItem.CheckOnClick = false;
            followSmrItem.Click += delegate { ToggleFollowSmr(); };

            parallelItem = new ToolStripMenuItem("Parallel to Screen");

            // Three presets only: up, left and right. There is no "down" — the runway pointing down the
            // screen is the same picture as up, just read from the other end.
            string[] directions = new string[] { "North Up", "North Left", "North Right" };
            double[] screenBearings = new double[] { 0, 270, 90 };

            for (int i = 0; i < directions.Length; i++)
            {
                double wanted = screenBearings[i];

                var direction = new ToolStripMenuItem(directions[i]);
                direction.Click += delegate { AlignParallelToScreen(wanted); };
                parallelItem.DropDownItems.Add(direction);
            }

            trafficItem = new ToolStripMenuItem("Air");
            trafficItem.CheckOnClick = false;
            trafficItem.Click += delegate { ToggleTraffic(); };

            groundItem = new ToolStripMenuItem("Ground");
            groundItem.CheckOnClick = false;
            groundItem.Click += delegate { ToggleGround(); };

            compassItem = new ToolStripMenuItem("Compass");
            compassItem.CheckOnClick = false;
            compassItem.Click += delegate { ToggleCompass(); };

            mouseDragItem = new ToolStripMenuItem("Enable mouse drag");
            mouseDragItem.CheckOnClick = false;
            mouseDragItem.Click += delegate { ToggleMouseDrag(); };

            startWithVatSysItem = new ToolStripMenuItem("Start with vatSys");
            startWithVatSysItem.Click += delegate { ToggleStartWithVatSys(); };

            saveSettingsItem = new ToolStripMenuItem("Save settings");
            saveSettingsItem.Click += delegate { SaveSettingsNow(); };

            alwaysOnTopItem = new ToolStripMenuItem("Always on top");
            alwaysOnTopItem.CheckOnClick = false;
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

            // Which runways keep their extension: one tick per runway end, all ticked by default. The
            // parent is only a heading; it is not a switch itself.
            extensionRunwaysRoot = new ToolStripMenuItem("Runways");
            extensionRoot.DropDownItems.Add(new ToolStripSeparator());
            extensionRoot.DropDownItems.Add(extensionRunwaysRoot);

            // --- the altitude filters, together, so the chart toggles stay readable
            AddFieldTo(altitudeRoot.DropDownItems, FieldFor("Above ft (blank = off)"));
            AddFieldTo(altitudeRoot.DropDownItems, FieldFor("Below ft (blank = off)"));

            chartMenu.Items.Add(airportRoot);
            chartMenu.Items.Add(followSmrItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(extensionRoot);
            chartMenu.Items.Add(ringsRoot);
            chartMenu.Items.Add(fieldsRoot);
            chartMenu.Items.Add(unitsRoot);
            chartMenu.Items.Add(coloursRoot);
            chartMenu.Items.Add(new ToolStripSeparator());
            AddFieldTo(chartMenu.Items, FieldFor("Leader line (min)"));
            AddFieldTo(chartMenu.Items, FieldFor("History trails"));
            AddFieldTo(chartMenu.Items, FieldFor("Rotate (deg)"));
            chartMenu.Items.Add(followRsItem);
            chartMenu.Items.Add(parallelItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(trafficItem);
            chartMenu.Items.Add(groundItem);
            chartMenu.Items.Add(compassItem);
            chartMenu.Items.Add(altitudeRoot);

            // The two window switches share a section of their own, away from the chart settings.
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(alwaysOnTopItem);
            chartMenu.Items.Add(startWithVatSysItem);
            chartMenu.Items.Add(mouseDragItem);
            chartMenu.Items.Add(new ToolStripSeparator());
            chartMenu.Items.Add(saveSettingsItem);
            chartMenu.Items.Add(coloursResetItem);

            diagram.ContextMenuStrip = chartMenu;

            // Handoffs flash: the phase is turned over twice a second, and only while something is
            // actually flashing, so the chart is not repainted for nothing. That is an incoming handoff
            // (until it is accepted), or a flight handed off by this controller during the 13 seconds
            // after the receiver accepted it.
            // The timer runs at twice the flash rate: a handoff that arrives hides its label at once, and
            // the label then blinks for half a second at a time.
            flashTimer = new Timer();
            flashTimer.Interval = 250;
            // The timer also keeps the chart's idea of what is selected in step with vatSys, so a click in
            // the main radar (or the ASD) rings the aircraft on this chart as well.
            flashTimer.Tick += delegate
            {
                SyncSelectionFromVatSys();

                if (!Visible) return;

                // Handoffs are driven by the flight plans, not by the tracks; re-read them here as a
                // safety net, so a missed plan callback cannot leave a stale state on the chart for
                // longer than one tick.
                if (TrafficStore.RefreshHandoffs()) Repaint();

                if (!TrafficStore.AnyHandoffFlashing())
                {
                    // Nothing is flashing any more: make sure the labels are back in the visible half at
                    // once, instead of waiting for the next thing that repaints the chart.
                    flashTick = 0;
                    flashingSeen = false;

                    if (!diagram.FlashPhase) diagram.FlashPhase = true;

                    return;
                }

                if (!flashingSeen)
                {
                    // A handoff has just appeared: start with the hidden half so it is noticed immediately.
                    flashingSeen = true;
                    flashTick = 0;
                    diagram.FlashPhase = false;
                    return;
                }

                if (++flashTick % 2 == 0) diagram.FlashPhase = !diagram.FlashPhase;
            };
            flashTimer.Start();

            // Clicks on the chart that vatSys has to act on: the callsign opens its aircraft menu, the
            // symbol selects the aircraft, the remark row opens the operator-data editor.
            diagram.AircraftMenuRequested += delegate(TrafficTarget target, Point at) { OpenAircraftMenu(target, at); };
            diagram.TargetSelectRequested += delegate(TrafficTarget target) { SelectAircraft(target); };
            diagram.RemarkRequested += delegate(TrafficTarget target, Point at) { EditRemark(target, at); };

            // A middle click on the beam of a flight handed off and accepted puts it back to normal:
            // the flash stops and the beam and label are drawn at full strength again.
            diagram.HandoffAcknowledged += delegate(TrafficTarget target)
            {
                if (target == null) return;
                if (TrafficStore.Acknowledge(target.Key)) Repaint();
            };

            // The same menu anywhere in the window, not just on the chart.
            ContextMenuStrip = chartMenu;
            ApplyMenuTheme(chartMenu);

            // vatSys dropping the network makes every aircraft on the chart stale: clear them at once.
            try
            {
                Network.Disconnected += OnVatSysDisconnected;
            }
            catch
            {
            }
        }

        /// <summary>
        /// The network went away: no aircraft on the chart is current any more, so the chart is emptied
        /// immediately rather than waiting for the 30-second timeout.
        /// </summary>
        private void OnVatSysDisconnected(object sender, EventArgs e)
        {
            TrafficStore.Clear();

            try
            {
                if (IsDisposed || !IsHandleCreated) return;

                BeginInvoke(new MethodInvoker(Repaint));
            }
            catch
            {
            }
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

                // The ICAO alone: the name is long, and the list is easier to scan without it.
                var item = new ToolStripMenuItem(icao);
                item.CheckOnClick = false;
                item.Click += delegate { SelectAirport(icao); };
                airportRoot.DropDownItems.Add(item);
            }
        }

        /// <summary>The range rings, on or off.</summary>

        /// <summary>Whether the window opens a few seconds after vatSys has started.</summary>
        internal bool StartWithVatSys
        {
            get { return startWithVatSys; }
        }

        private void ToggleStartWithVatSys()
        {
            startWithVatSys = !startWithVatSys;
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
        private void SetRingCount(int count)
        {
            diagram.RingCount = count;
            Repaint();
        }

        /// <summary>Reads a typed number; text that is not one is logged and ignored.</summary>
        private static bool NumberInRange(string text, double minimum, double maximum, double step, out double value)
        {
            if (ValuePrompt.TryParse(text, minimum, maximum, step, out value)) return true;

            return false;
        }

        private void ToggleLabelField(RunwayDiagram.TrafficKind kind, RunwayDiagram.LabelField field)
        {
            diagram.SetLabelField(kind, field, !diagram.ShowLabelField(kind, field));
            Repaint();
        }

        /// <summary>The three label units, each chosen on its own.</summary>
        private void SetDistanceNm(bool nauticalMiles)
        {
            diagram.DistanceNm = nauticalMiles;
            Repaint();
        }

        private void SetAltitudeFeet(bool feet)
        {
            diagram.AltitudeFeet = feet;
            Repaint();
        }

        private void SetSpeedKnots(bool knots)
        {
            diagram.SpeedKnots = knots;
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

            foreach (ToolStripItem item in airportRoot.DropDownItems)
            {
                var entry = item as ToolStripMenuItem;
                if (entry == null) continue;

                entry.Checked = diagram.Airport != null && entry.Text == diagram.Airport.Icao;
            }

            // Captions stay put while the menu is open: an entry whose text got wider would make the
            // drop-down lay itself out again under the mouse, and the highlight would jump to whichever
            // entry ended up under it. The state is the tick, and the detail is in the tooltip.
            extensionMarksItem.Checked = diagram.ExtensionMarksVisible;

            foreach (ToolStripItem item in extensionRunwaysRoot.DropDownItems)
            {
                var entry = item as ToolStripMenuItem;
                if (entry != null) entry.Checked = diagram.ExtensionVisible(entry.Text);
            }

            markLabelsItem.Checked = diagram.ExtensionMarkLabels;

            reminderItem.Checked = diagram.ReminderLine;

            ringsShowItem.Checked = diagram.RingsVisible;

            // No RadarSwitcher, or no window name from it: there is nothing to follow, so the switches are
            // greyed out (and never ticked) rather than quietly doing nothing.
            bool canFollow = AsrPlugin.SwitcherAvailable()
                && !string.IsNullOrEmpty(AsrPlugin.SwitcherActiveName());

            if (followSmrItem != null)
            {
                followSmrItem.Enabled = canFollow;
                followSmrItem.Checked = followSmr && canFollow;
            }

            if (followRsItem != null)
            {
                followRsItem.Enabled = canFollow;
                followRsItem.Checked = followRs && canFollow;
            }
            // Label Fields: one submenu per kind of flight, each with a tick per cell.
            foreach (ToolStripItem kindItem in fieldsRoot.DropDownItems)
            {
                var kindRoot = kindItem as ToolStripMenuItem;
                if (kindRoot == null) continue;

                foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
                {
                    if (kindRoot.Text != RunwayDiagram.KindMenuName(kind)) continue;

                    foreach (ToolStripItem fieldItem in kindRoot.DropDownItems)
                    {
                        var entry = fieldItem as ToolStripMenuItem;
                        if (entry == null) continue;

                        foreach (RunwayDiagram.LabelField field in RunwayDiagram.AllLabelFields())
                        {
                            if (entry.Text != RunwayDiagram.FieldName(field)) continue;

                            entry.Checked = diagram.ShowLabelField(kind, field);
                            break;
                        }
                    }

                    break;
                }
            }

            distanceNmItem.Checked = diagram.DistanceNm;
            distanceKmItem.Checked = !diagram.DistanceNm;
            altitudeFeetItem.Checked = diagram.AltitudeFeet;
            altitudeMetreItem.Checked = !diagram.AltitudeFeet;
            speedKnotsItem.Checked = diagram.SpeedKnots;
            speedKmhItem.Checked = !diagram.SpeedKnots;

            trafficItem.Checked = diagram.ShowTraffic;
            groundItem.Checked = diagram.ShowGround;
            compassItem.Checked = diagram.ShowCompass;
            mouseDragItem.Checked = diagram.MouseDragEnabled;

            startWithVatSysItem.Checked = startWithVatSys;
            alwaysOnTopItem.Checked = alwaysOnTop;

            // The colours: each entry marks the ones the user changed.
            if (colourItems != null)
            {
                foreach (KeyValuePair<string, ToolStripMenuItem> pair in colourItems)
                {
                    pair.Value.Text = ChartColours.Label(pair.Key)
                        + (diagram.Palette.IsOverridden(pair.Key) ? "  *" : string.Empty);
                }
            }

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

        /// <summary>Fills the extension Runways submenu with the current airport's runway ends.</summary>
        private void BuildExtensionRunwayItems()
        {
            if (extensionRunwaysRoot == null) return;

            extensionRunwaysRoot.DropDownItems.Clear();

            foreach (string name in diagram.RunwayEndNames())
            {
                string captured = name;

                var item = new ToolStripMenuItem(captured);
                item.CheckOnClick = false;
                item.Checked = diagram.ExtensionVisible(captured);
                item.Click += delegate { ToggleExtensionRunway(captured); };
                extensionRunwaysRoot.DropDownItems.Add(item);
            }

            extensionRunwaysRoot.Enabled = extensionRunwaysRoot.DropDownItems.Count > 0;
        }

        /// <summary>Turns the centreline extension beyond one runway end on or off.</summary>
        private void ToggleExtensionRunway(string runwayEnd)
        {
            diagram.SetExtensionVisible(runwayEnd, !diagram.ExtensionVisible(runwayEnd));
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

        /// <summary>
        /// Back to the profile: both sections of settings.json in the profile folder are read again - the colours
        /// from "colours", everything else from "settings" - exactly as a start would. Nothing is written.
        /// </summary>
        private void ResetToProfile()
        {
            try
            {
                LoadColours();              // colours, from the colours section
                diagram.UsePalette();

                ApplyDefaultSettings();     // then the defaults
                LoadSavedSettings();        // and the settings section on top

                try
                {
                    RefreshChartMenu();
                }
                catch (Exception)
                {
                    // The menu is rebuilt the next time it opens anyway.
                }

                Repaint();
            }
            catch (Exception)
            {
                // A settings file that cannot be read leaves the chart as it is.
            }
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
                AsrPlugin.MigrateLegacySettings();
                Dictionary<string, string> saved = SettingFile.Load(ColoursPath(), "colours");

                if (saved.Count == 0)
                {
                    // The colours used to live in setting.json (singular); read them once so an existing
                    // choice is not lost — the next change writes them into settings.json.
                    string legacy = SettingFile.LegacyPathFor(AsrPlugin.PluginDirectory());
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
                        continue;
                    }

                    diagram.Palette.Set(name, colour);
                }

                diagram.UsePalette();
            }
            catch (Exception ex)
            {
            }
        }

        private static string ColoursPath()
        {
            return SettingFile.PathFor(AsrPlugin.ProfileDirectory());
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

        /// <summary>Chart mouse zoom/drag on or off; off leaves the mouse to the vatSys conventions.</summary>
        private void ToggleMouseDrag()
        {
            diagram.MouseDragEnabled = !diagram.MouseDragEnabled;
            mouseDragItem.Checked = diagram.MouseDragEnabled;
            Repaint();
        }

        // ------------------------------------------------------------------ clicks that vatSys owns

        // The chart only says which aircraft was clicked; what happens next is vatSys' own doing, which is
        // why these live here rather than in the control. Everything runs on the UI thread, inside a mouse
        // click, and is defensive: in the self test (or before vatSys is up) the calls simply do nothing.

        /// <summary>The live vatSys track for a snapshot, found through the aircraft it belongs to.</summary>
        private static Track TrackOf(TrafficTarget target)
        {
            if (target == null) return null;

            try
            {
                // vatSys looks a track up from whatever object it is handed, and which one works depends
                // on how the aircraft reached us, so each is tried in turn.
                if (target.Pilot != null)
                {
                    Track byPilot = MMI.FindTrack(target.Pilot);
                    if (byPilot != null) return byPilot;
                }

                if (target.Radar != null)
                {
                    Track byRadar = MMI.FindTrack(target.Radar);
                    if (byRadar != null) return byRadar;
                }

                if (target.Fdr != null)
                {
                    Track byPlan = MMI.FindTrack(target.Fdr);
                    if (byPlan != null) return byPlan;
                }

                if (!string.IsNullOrEmpty(target.Callsign))
                {
                    Track byCallsign = MMI.FindTrack(target.Callsign);
                    if (byCallsign != null) return byCallsign;
                }

                return null;
            }
            catch (Exception ex)
            {
                return null;
            }
        }

        /// <summary>Left click on a label's callsign: vatSys' own aircraft menu, at the mouse.</summary>
        private void OpenAircraftMenu(TrafficTarget target, Point at)
        {
            try
            {
                Track track = TrackOf(target);
                if (track == null)
                {
                    return;
                }

                MMI.OpenAircraftMenu(track, PointToScreen(at), false);
            }
            catch (Exception ex)
            {
            }
        }

        /// <summary>
        /// F6 opens vatSys' own "Contact Me" menu for the selected aircraft, exactly as the ASD does.
        /// The menu belongs to vatSys; this window only forwards the key and the selection.
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F6)
            {
                OpenContactMe();
                return true;
            }

            // Mouse drag off: the vatSys radar keys (range and pan) drive this chart instead.
            if (diagram != null && !diagram.MouseDragEnabled && diagram.HandleVatSysKey(keyData))
            {
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OpenContactMe()
        {
            try
            {
                Track selected = MMI.SelectedTrack;
                if (selected == null || selected.GetPilot() == null) return;

                MMI.OpenContactMeMenu(selected);
            }
            catch (Exception ex)
            {
            }
        }

        /// <summary>Left click on a position symbol: select the aircraft, the way the ASD does.</summary>
        private void SelectAircraft(TrafficTarget target)
        {
            try
            {
                Track track = TrackOf(target);
                if (track == null) return;

                MMI.SelectOrDeselectTrack(track);

                // The chart shows the selection too, so a click gives an answer even when the ASD window
                // is not on screen.
                diagram.SelectedKey = ReferenceEquals(MMI.SelectedTrack, track) ? target.Key : null;
            }
            catch (Exception ex)
            {
            }
        }

        /// <summary>
        /// Follows vatSys' own selection: whatever is selected in the main radar or the ASD wears the ring
        /// on this chart too, and it goes away again when nothing is selected. Cheap enough to run on every
        /// tick of the flash timer, because the tracks are compared by their flight plan, pilot or radar
        /// track rather than by looking each one up.
        /// </summary>
        private void SyncSelectionFromVatSys()
        {
            try
            {
                Track selected = MMI.SelectedTrack;

                string wanted = null;
                if (selected != null)
                {
                    FDP2.FDR fdr = selected.GetFDR();
                    RDP.RadarTrack radar = selected.GetRadarTrack();
                    NetworkPilot pilot = selected.GetPilot();

                    foreach (TrafficTarget target in TrafficStore.Snapshot())
                    {
                        if (target == null) continue;

                        bool same = (fdr != null && ReferenceEquals(target.Fdr, fdr))
                            || (radar != null && ReferenceEquals(target.Radar, radar))
                            || (pilot != null && ReferenceEquals(target.Pilot, pilot));

                        if (!same) continue;

                        wanted = target.Key;
                        break;
                    }
                }

                if (string.Equals(diagram.SelectedKey, wanted, StringComparison.OrdinalIgnoreCase)) return;

                diagram.SelectedKey = wanted;
            }
            catch (Exception ex)
            {
            }
        }

        /// <summary>Left click on the label's remark row: edit the operator data, as the ASD's popup does.</summary>
        private void EditRemark(TrafficTarget target, Point at)
        {
            if (target == null || target.ControlledByOther) return;

            editingRemark = true;                       // the box must not be covered by the lift
            try
            {
                TrafficTarget edited = target;
                remarkPrompt = RemarkPrompt.Open(this, target.Label, target.Remark, PointToScreen(at),
                    ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control),
                    ThemeColour(Colours.Identities.PopupASDWindowBorderFocused, Color.Cyan),
                    ThemeColour(Colours.Identities.InteractiveText, SystemColors.ControlText),
                    delegate(string text) { ApplyRemark(edited, text); },
                    delegate { editingRemark = false; remarkPrompt = null; });
            }
            catch (Exception ex)
            {
                editingRemark = false;
            }
        }

        /// <summary>Puts typed operator data on the flight and shows it on the chart at once.</summary>
        private void ApplyRemark(TrafficTarget target, string text)
        {
            try
            {
                FDP2.FDR fdr = target.Fdr;
                if (fdr == null)
                {
                    Track track = TrackOf(target);
                    if (track != null) fdr = track.GetFDR();
                }

                if (fdr == null)
                {
                    return;
                }

                fdr.LabelOpData = text ?? string.Empty;
                TrafficStore.SetRemark(target.Key, text);
                diagram.Invalidate();
            }
            catch (Exception ex)
            {
            }
        }

        /// <summary>
        /// vatSys' own way of putting one of its windows where it belongs: it takes care of activation and
        /// of keeping it above the main window, exactly as it does for its own tool windows.
        /// </summary>
        internal void RaiseLikeVatSys()
        {
            try
            {
                MMI.EnsureWindowVisible(this);
            }
            catch (Exception ex)
            {
            }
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

        private bool applyingCaptions;
        private Timer flashTimer;
        private int flashTick;
        private bool flashingSeen;
        private bool editingRemark;
        private RemarkPrompt remarkPrompt;
        private Timer followSmrTimer;
        private Timer alwaysOnTopTimer;
        private bool alwaysOnTop = true;
        private DateTime savedAt;

        /// <summary>True when a colour has been changed but "Save settings" has not been used since.</summary>
        private bool coloursChanged;

        /// <summary>Open the window after vatSys has started; settings.json holds the answer.</summary>
        private bool startWithVatSys = false;

        /// <summary>Always on top: on or off. Read by the poll, so the self test can drive it.</summary>
        internal bool AlwaysOnTop
        {
            get { return alwaysOnTop; }
        }

        /// <summary>Starts or stops the poll that keeps this window above vatSys' other windows.</summary>
        private void ToggleAlwaysOnTop()
        {
            alwaysOnTop = !alwaysOnTop;

            startWithVatSysItem.Checked = startWithVatSys;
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
            if (editingRemark) return;                  // the remark editor must not be covered

            try
            {
                if (!VatSysWindowIsAbove()) return;

                SetWindowPos(Handle, HwndTop, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch (Exception ex)
            {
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

            // One flat pixel on every side, horizontal and vertical alike; the default 3D frame is
            // heavier than the rest of the menu.
            field.Box.BorderStyle = BorderStyle.FixedSingle;

            // The menu text colour comes from the profile's Interactive Text, like every other item in
            // the menu; the boxes use the same colour.
            field.Box.ForeColor = ThemeColour(Colours.Identities.InteractiveText, Color.White);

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
        /// Gives the menu the profile's own look: the background comes from Window Backgrounds, the text
        /// from Interactive Text / Generic Text, exactly as vatSys paints its own menus. The renderer is
        /// installed on the context menu and on every submenu it owns.
        /// </summary>
        private static void ApplyMenuTheme(ToolStrip strip)
        {
            if (strip == null) return;

            if (!(strip.Renderer is ChartMenuRenderer))
            {
                strip.Renderer = new ChartMenuRenderer();
                strip.BackColor = ChartMenuRenderer.MenuColour();
            }

            foreach (ToolStripItem item in strip.Items)
            {
                var entry = item as ToolStripMenuItem;
                if (entry == null) continue;

                ApplyMenuTheme(entry.DropDown);
            }
        }

        /// <summary>The menu painter: vatSys' menu colours, taken from the profile.</summary>
        private sealed class ChartMenuRenderer : ToolStripSystemRenderer
        {
            internal static Color MenuColour()
            {
                return ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control);
            }

            private static Color ButtonColour()
            {
                return ThemeColour(Colours.Identities.WindowButtonDepressed, SystemColors.ControlDark);
            }

            private static Color TextColour()
            {
                // Every menu item - captions, values, arrows and check marks - uses the profile's
                // Interactive Text colour, the same as vatSys' own menus.
                return ThemeColour(Colours.Identities.InteractiveText, SystemColors.ControlText);
            }

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                e.Graphics.Clear(MenuColour());
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                e.Graphics.Clear((e.Item.Selected || e.Item.Pressed) ? ButtonColour() : MenuColour());
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle,
                    TextColour(), e.TextFormat);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = TextColour();
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Rectangle r = e.ImageRectangle;
                if (r.IsEmpty || r.Width <= 0 || r.Height <= 0)
                {
                    base.OnRenderItemCheck(e);
                    return;
                }

                using (var pen = new Pen(TextColour(), 1.8f))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;

                    e.Graphics.DrawLines(pen, new PointF[]
                    {
                        new PointF(r.Left + r.Width * 0.20f, r.Top + r.Height * 0.50f),
                        new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
                        new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.26f)
                    });
                }
            }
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

        /// <summary>
        /// Restores the normal position and size saved when vatSys was last closed. Sizes below the
        /// window's minimum, and positions entirely off the virtual screen, are ignored.
        /// </summary>
        private void ApplySavedWindowBounds()
        {
            try
            {
                Dictionary<string, string> saved = AsrPlugin.LoadSettings();
                string xText, yText, wText, hText;
                if (!saved.TryGetValue("windowx", out xText)
                    || !saved.TryGetValue("windowy", out yText)
                    || !saved.TryGetValue("windoww", out wText)
                    || !saved.TryGetValue("windowh", out hText)) return;

                int x, y, w, h;
                if (!int.TryParse(xText, NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
                    || !int.TryParse(yText, NumberStyles.Integer, CultureInfo.InvariantCulture, out y)
                    || !int.TryParse(wText, NumberStyles.Integer, CultureInfo.InvariantCulture, out w)
                    || !int.TryParse(hText, NumberStyles.Integer, CultureInfo.InvariantCulture, out h)) return;

                if (w < MinimumSize.Width || h < MinimumSize.Height) return;

                Rectangle screen = SystemInformation.VirtualScreen;
                if (w > screen.Width) w = screen.Width;
                if (h > screen.Height) h = screen.Height;
                if (x + w < screen.Left + 80) x = screen.Left;
                if (y + h < screen.Top + 40) y = screen.Top;
                if (x > screen.Right - 80) x = screen.Right - 80;
                if (y > screen.Bottom - 40) y = screen.Bottom - 40;

                Bounds = new Rectangle(x, y, w, h);
                StartPosition = FormStartPosition.Manual;
            }
            catch
            {
            }
        }

        /// <summary>Writes the normal window position/size into settings.json when vatSys closes.</summary>
        private void SaveWindowBounds()
        {
            try
            {
                Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                if (bounds.Width < MinimumSize.Width || bounds.Height < MinimumSize.Height) return;

                Dictionary<string, string> values = AsrPlugin.LoadSettings();
                values["windowx"] = bounds.X.ToString(CultureInfo.InvariantCulture);
                values["windowy"] = bounds.Y.ToString(CultureInfo.InvariantCulture);
                values["windoww"] = bounds.Width.ToString(CultureInfo.InvariantCulture);
                values["windowh"] = bounds.Height.ToString(CultureInfo.InvariantCulture);
                AsrPlugin.SaveSettings(values);
            }
            catch
            {
            }
        }

        /// <summary>
        /// vatSys sets BaseForm.AppClosing before it closes every window. That is the shutdown event
        /// this plug-in listens to; closing the chart normally (HideOnClose) does not save anything.
        /// </summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (BaseForm.AppClosing) SaveWindowBounds();
            base.OnFormClosing(e);
        }

        private void OnApplicationExit(object sender, EventArgs e)
        {
            if (BaseForm.AppClosing && !IsDisposed) SaveWindowBounds();
        }

        private void LoadData()
        {
            try
            {
                airports = AsrPlugin.Airports(out dataNote);

                // The colours the user has changed, if any, live in setting.json.
                LoadColours();

                ApplyDefaultSettings();
                LoadSavedSettings();
                UpdateTitle();

                string startWith;
                if (AsrPlugin.LoadSettings().TryGetValue("openonstart", out startWith))
                    startWithVatSys = startWith != "0";

                    Repaint();
            }
            catch (Exception ex)
            {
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
            diagram.ExtensionKm = DefaultExtensionKm;                 // 50 km
            diagram.ExtensionMarksVisible = true;
            diagram.ExtensionMarkKm = DefaultMarkIntervalKm;          // 2 km
            diagram.ExtensionMarkLabels = true;
            diagram.MarkNumberEvery = 1;

            diagram.ReminderLine = true;
            diagram.ReminderKm = DefaultReminderKm;                   // 4 km
            diagram.ReminderLengthPixels = DefaultReminderLengthPixels;   // 15 px

            // --- the rings: off, and set up for the moment they are switched on
            diagram.RingsVisible = false;
            diagram.RingIntervalKm = DefaultRingSpacingKm;            // 10 km
            diagram.RingCount = DefaultRingCount;                     // 20
            diagram.RingLabelCount = DefaultRingLabelCount;           // 1 spoke
            diagram.RingLabelOffset = 135.0;
            diagram.RingNumberEvery = 1;
            diagram.RadialCount = 0;

            // --- the rest
            diagram.VectorMinutes = 1.0;
            diagram.HistoryDots = DefaultHistoryDots;                 // 5
            diagram.DistanceNm = false;                               // km
            diagram.AltitudeFeet = false;                             // m
            diagram.SpeedKnots = false;                               // km/h
            diagram.SetRange(RunwayDiagram.KilometresToNm(DefaultRangeKm));
            diagram.RotationDegrees = 0.0;
            // Every kind starts with every label cell showing; the per-kind switches are there to trim
            // that down, not to impose a default subset.
            diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Departure, "11111111");
            diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Arrival, "11111111");
            diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Local, "11111111");
            diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Other, "11111111");

            diagram.ShowTraffic = true;
            diagram.ShowGround = false;
            diagram.ShowCompass = false;
            diagram.MouseDragEnabled = false;
            diagram.HideAboveFt = 0;
            diagram.HideBelowFt = 0;

            followSmr = true;
            followRs = true;
            alwaysOnTop = false;
            startWithVatSys = false;
        }
        // The defaults this build always starts with.
        internal const double DefaultExtensionKm = 50.0;
        internal const double DefaultMarkIntervalKm = 2.0;
        internal const double DefaultReminderKm = 4.0;
        internal const double DefaultReminderLengthPixels = 15.0;
        internal const double DefaultRingSpacingKm = 10.0;
        internal const int DefaultRingCount = 20;
        internal const int DefaultRingLabelCount = 1;
        internal const int DefaultHistoryDots = 5;
        internal const double DefaultRangeKm = 15.0;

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
            values["radials"] = diagram.RadialCount.ToString(CultureInfo.InvariantCulture);
            values["ringlabels"] = diagram.RingLabelCount.ToString(CultureInfo.InvariantCulture);
            values["ringoffset"] = diagram.RingLabelOffset.ToString("0.#", CultureInfo.InvariantCulture);
            values["ringnumberevery"] = diagram.RingNumberEvery.ToString(CultureInfo.InvariantCulture);

            values["vector"] = diagram.VectorMinutes.ToString("0.0", CultureInfo.InvariantCulture);
            values["dots"] = diagram.HistoryDots.ToString(CultureInfo.InvariantCulture);
            values["rotation"] = diagram.RotationDegrees.ToString("0.0", CultureInfo.InvariantCulture);
            values["unitdistance"] = diagram.DistanceNm ? "nm" : "km";
            values["unitaltitude"] = diagram.AltitudeFeet ? "ft" : "m";
            values["unitspeed"] = diagram.SpeedKnots ? "kt" : "kmh";

            values["fieldsdep"] = diagram.KindFieldMask(RunwayDiagram.TrafficKind.Departure);
            values["fieldsarr"] = diagram.KindFieldMask(RunwayDiagram.TrafficKind.Arrival);
            values["fieldslocal"] = diagram.KindFieldMask(RunwayDiagram.TrafficKind.Local);
            values["fieldsother"] = diagram.KindFieldMask(RunwayDiagram.TrafficKind.Other);

            values["traffic"] = diagram.ShowTraffic ? "1" : "0";
            values["ground"] = diagram.ShowGround ? "1" : "0";
            values["compass"] = diagram.ShowCompass ? "1" : "0";
            values["mousedrag"] = diagram.MouseDragEnabled ? "1" : "0";
            values["followsmr"] = followSmr ? "1" : "0";
            values["followrs"] = followRs ? "1" : "0";
            values["ontop"] = alwaysOnTop ? "1" : "0";
            values["openonstart"] = startWithVatSys ? "1" : "0";

            values["hideabove"] = diagram.HideAboveFt.ToString("0", CultureInfo.InvariantCulture);
            values["hidebelow"] = diagram.HideBelowFt.ToString("0", CultureInfo.InvariantCulture);

            Rectangle savedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            values["windowx"] = savedBounds.X.ToString(CultureInfo.InvariantCulture);
            values["windowy"] = savedBounds.Y.ToString(CultureInfo.InvariantCulture);
            values["windoww"] = savedBounds.Width.ToString(CultureInfo.InvariantCulture);
            values["windowh"] = savedBounds.Height.ToString(CultureInfo.InvariantCulture);

            bool saved = AsrPlugin.SaveSettings(values);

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
                }
            }

            savedAt = saved ? DateTime.Now : savedAt;

        }

        /// <summary>
        /// Puts the saved settings back over the defaults. Called at the end of the startup defaults, so
        /// a saved file wins and everything else stays at the build's defaults.
        /// </summary>
        private void LoadSavedSettings()
        {
            Dictionary<string, string> saved = AsrPlugin.LoadSettings();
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
            if (TryWhole(saved, "radials", out whole)) diagram.RadialCount = whole;
            if (TryNumber(saved, "ringoffset", out number)) diagram.RingLabelOffset = number;
            if (TryWhole(saved, "ringnumberevery", out whole)) diagram.RingNumberEvery = whole;

            if (TryNumber(saved, "vector", out number)) diagram.VectorMinutes = number;
            if (TryWhole(saved, "dots", out whole)) diagram.HistoryDots = whole;
            if (TryNumber(saved, "rotation", out number)) diagram.RotationDegrees = number;
            bool perUnit = saved.ContainsKey("unitdistance") || saved.ContainsKey("unitaltitude")
                || saved.ContainsKey("unitspeed");

            if (perUnit)
            {
                if (saved.TryGetValue("unitdistance", out text))
                    diagram.DistanceNm = string.Equals(text, "nm", StringComparison.OrdinalIgnoreCase);
                if (saved.TryGetValue("unitaltitude", out text))
                    diagram.AltitudeFeet = string.Equals(text, "ft", StringComparison.OrdinalIgnoreCase);
                if (saved.TryGetValue("unitspeed", out text))
                    diagram.SpeedKnots = string.Equals(text, "kt", StringComparison.OrdinalIgnoreCase);
            }
            else if (saved.TryGetValue("units", out text))
            {
                // Files written when one switch drove all three units.
                bool imperial = string.Equals(text, "imperial", StringComparison.OrdinalIgnoreCase);
                diagram.DistanceNm = imperial;
                diagram.AltitudeFeet = imperial;
                diagram.SpeedKnots = imperial;
            }

            bool perKindFields = saved.ContainsKey("fieldsdep") || saved.ContainsKey("fieldsarr")
                || saved.ContainsKey("fieldslocal") || saved.ContainsKey("fieldsother");

            if (perKindFields)
            {
                if (saved.TryGetValue("fieldsdep", out text))
                    diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Departure, text);
                if (saved.TryGetValue("fieldsarr", out text))
                    diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Arrival, text);
                if (saved.TryGetValue("fieldslocal", out text))
                    diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Local, text);
                if (saved.TryGetValue("fieldsother", out text))
                    diagram.SetKindFieldMask(RunwayDiagram.TrafficKind.Other, text);
            }
            else
            {
                // Files written before the per-kind fields: one global mask, plus the old per-kind
                // switches for the distance and the runway.
                string global;
                bool hasGlobal = saved.TryGetValue("labelfields", out global);

                int oldDistance;
                bool hasDistance = TryWhole(saved, "distancekinds", out oldDistance);

                int oldRunway;
                bool hasRunway = TryWhole(saved, "runwaykinds", out oldRunway);

                foreach (RunwayDiagram.TrafficKind kind in RunwayDiagram.AllTrafficKinds())
                {
                    if (hasGlobal) diagram.SetKindFieldMask(kind, global);

                    if (hasDistance && (oldDistance & (int)kind) == 0)
                        diagram.SetLabelField(kind, RunwayDiagram.LabelField.Distance, false);

                    if (hasRunway && (oldRunway & (int)kind) == 0)
                        diagram.SetLabelField(kind, RunwayDiagram.LabelField.LandingRunway, false);
                }
            }

            if (saved.TryGetValue("traffic", out text)) diagram.ShowTraffic = text != "0";
            if (saved.TryGetValue("ground", out text)) diagram.ShowGround = text != "0";
            if (saved.TryGetValue("compass", out text)) diagram.ShowCompass = text != "0";
            if (saved.TryGetValue("mousedrag", out text)) diagram.MouseDragEnabled = text != "0";
            if (saved.TryGetValue("ontop", out text)) alwaysOnTop = text != "0";
            if (saved.TryGetValue("followsmr", out text)) followSmr = text != "0";
            if (saved.TryGetValue("followrs", out text)) followRs = text != "0";
            if (saved.TryGetValue("openonstart", out text)) startWithVatSys = text != "0";

            if (TryNumber(saved, "hideabove", out number)) diagram.HideAboveFt = number;
            if (TryNumber(saved, "hidebelow", out number)) diagram.HideBelowFt = number;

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

        /// <summary>The title bar: "ASR:ZSPD" with an airport, just "ASR" without one.</summary>
        private void UpdateTitle()
        {
            string code = AsrPlugin.PluginCode.ToUpperInvariant();
            Text = diagram.Airport == null ? code : code + ":" + diagram.Airport.Icao;
        }

        /// <summary>True while the chart follows the SMR window's airport.</summary>
        private bool followSmr = true;

        /// <summary>True while the rotation follows the one RadarSwitcher draws with.</summary>
        private bool followRs = true;

        /// <summary>How often the seat is looked at as a backstop, in milliseconds.</summary>
        internal const int FollowSmrPollMs = 200;

        /// <summary>Read by the self test.</summary>
        internal bool FollowSmrSetting
        {
            get { return followSmr; }
        }

        /// <summary>Read by the self test.</summary>
        internal bool FollowRsSetting
        {
            get { return followRs; }
        }

        private void ToggleFollowSmr()
        {
            if (!followSmrItem.Enabled) return;

            followSmr = !followSmr;

            followSmrItem.Checked = followSmr;
            StartOrStopFollowSmr();
        }

        private void ToggleFollowRs()
        {
            if (!followRsItem.Enabled) return;

            followRs = !followRs;

            followRsItem.Checked = followRs;
            StartOrStopFollowSmr();

            if (followRs) FollowSmrTick();
        }

        private void StartOrStopFollowSmr()
        {
            if (followSmrTimer == null)
            {
                followSmrTimer = new Timer();
                followSmrTimer.Interval = FollowSmrPollMs;
                followSmrTimer.Tick += delegate { FollowSmrTick(); };
            }

            if ((followSmr || followRs) && Visible) followSmrTimer.Start();
            else followSmrTimer.Stop();

            if ((followSmr || followRs) && Visible) FollowSmrTick();
        }

        /// <summary>The switcher changed window: follow it at once, without waiting for the poll.</summary>
        internal void OnSwitcherChanged()
        {
            if (!followSmr && !followRs) return;

            FollowSmrTick();
        }

        /// <summary>
        /// One look: the rotation follows the switcher's, and while an SMR window is showing the chart moves to
        /// its airport. A radar picture leaves the airport exactly where it is.
        /// </summary>
        private void FollowSmrTick()
        {
            if (!followSmr && !followRs) return;

            try
            {
                if (followRs)
                {
                    // Only an SMR picture carries a rotation worth following. The moment the switcher goes
                    // back to a radar window the chart keeps the angle it had, instead of snapping to north up.
                    if (AsrPlugin.SwitcherIsSurface())
                    {
                        double rotation = AsrPlugin.SwitcherRotation();
                        if (rotation >= 0.0 && Math.Abs(diagram.RotationDegrees - rotation) > 0.05)
                        {
                            diagram.RotationDegrees = rotation;     // the setter repaints
                        }
                    }
                }

                if (!followSmr) return;

                string icao = AsrPlugin.SurfaceIcao();
                if (icao == null) return;

                if (diagram.Airport != null
                    && string.Equals(diagram.Airport.Icao, icao, StringComparison.OrdinalIgnoreCase)) return;

                SelectAirport(icao);        // ignores an ICAO that is not in Airspace.xml
            }
            catch (Exception)
            {
                // Nothing to do: the chart simply stays as it is.
            }
        }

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
            BuildExtensionRunwayItems();
            UpdateTitle();

            Repaint();
        }

        // ------------------------------------------------------------------ painting

        /// <summary>
        /// Repaints the chart. The window used to carry a status line under the chart; it is gone, so
        /// this only has to make sure the picture is up to date after a setting changed.
        /// </summary>
        internal void Repaint()
        {
            diagram.Invalidate();
        }
    }
}




