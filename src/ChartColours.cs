// ChartColours.cs — the colour of everything drawn on the chart, by name.
//
// Every entry starts as the colour the profile itself uses (see RunwayDiagram.ApplyTheme); the user can
// override any of them from the right-click menu, and everything is kept in settings.json next to
// the plug-in. Nothing here depends on vatSys, so the self test can check the parsing and the file
// round trip on its own.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

namespace Asr
{
    internal sealed class ChartColours
    {
        internal const string Background = "Background";
        internal const string Runway = "Runway";
        internal const string ExtensionLine = "ExtensionLine";
        internal const string ExtensionMark = "ExtensionMark";
        internal const string Threshold4Km = "Threshold4Km";
        internal const string DistanceRing = "DistanceRing";
        internal const string RingNumber = "RingNumber";
        internal const string Compass = "Compass";
        internal const string CentreMarker = "CentreMarker";
        internal const string RunwayNumber = "RunwayNumber";
        internal const string Traffic = "Traffic";
        internal const string TrafficArrival = "TrafficArrival";
        internal const string TrafficLocal = "TrafficLocal";
        internal const string TrafficRoundTrip = "TrafficRoundTrip";
        internal const string TrafficNoPlan = "TrafficNoPlan";
        internal const string TrafficUnrelated = "TrafficUnrelated";
        internal const string TrafficTransNotify = "TrafficTransNotify";

        /// <summary>Every element, in the order the menu lists them.</summary>
        private static readonly string[] order = new string[]
        {
            Background,
            Runway,
            ExtensionLine,
            ExtensionMark,
            Threshold4Km,
            DistanceRing,
            RingNumber,
            Compass,
            CentreMarker,
            RunwayNumber,
            Traffic,
            TrafficArrival,
            TrafficLocal,
            TrafficRoundTrip,
            TrafficNoPlan,
            TrafficUnrelated,
            TrafficTransNotify,
        };

        /// <summary>
        /// The colours the chart is meant to look like, whatever the profile's own palette says. They are the
        /// defaults the menu starts from; an override wins, and only a name with no entry here falls back to
        /// the profile's colour.
        /// </summary>
        private static readonly Dictionary<string, Color> builtIn = BuiltInTable();

        private static Dictionary<string, Color> BuiltInTable()
        {
            var colours = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

            colours[Background] = Color.FromArgb(0x14, 0x14, 0x14);
            colours[Runway] = Color.FromArgb(0xFF, 0xFF, 0xFF);
            colours[ExtensionLine] = Color.FromArgb(0x80, 0x80, 0x80);
            colours[ExtensionMark] = Color.FromArgb(0x33, 0x34, 0x34);
            colours[Threshold4Km] = Color.FromArgb(0xAE, 0x04, 0x04);
            colours[DistanceRing] = Color.FromArgb(0x54, 0x55, 0x56);
            colours[RingNumber] = Color.FromArgb(0x33, 0x34, 0x34);
            colours[Compass] = Color.FromArgb(0xFF, 0xFF, 0xFF);
            colours[CentreMarker] = Color.FromArgb(0xFF, 0xFF, 0xFF);
            colours[RunwayNumber] = Color.FromArgb(0xA3, 0xA2, 0xA2);
            colours[Traffic] = Color.FromArgb(0x96, 0x96, 0x96);
            colours[TrafficArrival] = Color.FromArgb(0xFA, 0xEF, 0x3B);
            colours[TrafficLocal] = Color.FromArgb(0x00, 0xB4, 0xFF);
            colours[TrafficRoundTrip] = Color.FromArgb(0x22, 0xB1, 0x4C);
            colours[TrafficNoPlan] = Color.FromArgb(0xFF, 0x9C, 0x37);
            colours[TrafficUnrelated] = Color.FromArgb(0x96, 0x96, 0x96);

            // The transfer notification. White, like vatSys' own post-jurisdiction flash; the menu can
            // override it like any other colour.
            colours[TrafficTransNotify] = Color.FromArgb(0xFF, 0xFF, 0xFF);

            return colours;
        }

        /// <summary>The name the menu shows for one element.</summary>
        internal static string Label(string name)
        {
            switch (name)
            {
                case Background: return "Background";
                case Runway: return "Runway";
                case ExtensionLine: return "Extension line";
                case ExtensionMark: return "Extension marks";
                case Threshold4Km: return "Reminder line";
                case DistanceRing: return "Distance rings";
                case RingNumber: return "Ring numbers";
                case Compass: return "Compass N/E/S/W";
                case CentreMarker: return "Centre marker";
                case RunwayNumber: return "Runway numbers";
                case Traffic: return "Traffic (other)";
                case TrafficArrival: return "Traffic (arriving here)";
                case TrafficLocal: return "Traffic (departing here)";
                case TrafficRoundTrip: return "Traffic (local, back here)";
                case TrafficNoPlan: return "Traffic (no flight plan)";
                case TrafficUnrelated: return "Traffic (not this airport)";
                case TrafficTransNotify: return "Traffic (transnotify)";
                default: return name;
            }
        }

        internal static string[] Names()
        {
            return (string[])order.Clone();
        }

        /// <summary>The colour the profile gives an element, before any override.</summary>
        private readonly Dictionary<string, Color> themed =
            new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The colour the user asked for, when they have.</summary>
        private readonly Dictionary<string, Color> chosen =
            new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        /// <summary>What was asked for last, already resolved.</summary>
        private readonly Dictionary<string, Color> effective =
            new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Records the colour the profile gives an element and works out the effective one.</summary>
        internal void SetThemed(string name, Color colour)
        {
            themed[name] = colour;
            Resolve(name);
        }

        /// <summary>Overrides one element.</summary>
        internal void Set(string name, Color colour)
        {
            chosen[name] = colour;
            Resolve(name);
        }

        /// <summary>Drops the override, putting the element back to the profile's colour.</summary>
        internal void Clear(string name)
        {
            chosen.Remove(name);
            Resolve(name);
        }

        internal void ClearAll()
        {
            chosen.Clear();

            foreach (string name in order) Resolve(name);
        }

        internal bool IsOverridden(string name)
        {
            return chosen.ContainsKey(name);
        }

        internal Color Get(string name)
        {
            Color colour;
            return effective.TryGetValue(name, out colour) ? colour : Color.Empty;
        }

        private void Resolve(string name)
        {
            Color colour;

            if (chosen.TryGetValue(name, out colour))
            {
                effective[name] = colour;
                return;
            }

            // The chart has its own look; the profile is only a fallback for a name without one.
            if (builtIn.TryGetValue(name, out colour))
            {
                effective[name] = colour;
                return;
            }

            effective[name] = themed.TryGetValue(name, out colour) ? colour : Color.Empty;
        }

        /// <summary>How many elements have been overridden.</summary>
        internal int OverriddenCount
        {
            get { return chosen.Count; }
        }

        /// <summary>"#RRGGBB", the form the settings file and the menu both use.</summary>
        internal static string Format(Color colour)
        {
            return "#"
                + colour.R.ToString("X2", CultureInfo.InvariantCulture)
                + colour.G.ToString("X2", CultureInfo.InvariantCulture)
                + colour.B.ToString("X2", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Reads a colour the user typed: "#RRGGBB", "RRGGBB", "R,G,B", or one of a few plain names.
        /// </summary>
        internal static bool TryParseColour(string text, out Color colour)
        {
            colour = Color.Empty;
            if (text == null) return false;

            string trimmed = text.Trim();
            if (trimmed.Length == 0) return false;

            if (trimmed.StartsWith("#", StringComparison.Ordinal)) trimmed = trimmed.Substring(1);

            // R,G,B
            if (trimmed.IndexOf(',') >= 0)
            {
                string[] parts = trimmed.Split(',');
                if (parts.Length != 3) return false;

                int red;
                int green;
                int blue;

                if (!TryChannel(parts[0], out red)) return false;
                if (!TryChannel(parts[1], out green)) return false;
                if (!TryChannel(parts[2], out blue)) return false;

                colour = Color.FromArgb(red, green, blue);
                return true;
            }

            // A named colour, for the obvious ones.
            Color named = Color.FromName(trimmed);
            if (named.A != 0 && (named.R != 0 || named.G != 0 || named.B != 0
                || string.Equals(trimmed, "black", StringComparison.OrdinalIgnoreCase)))
            {
                colour = Color.FromArgb(named.R, named.G, named.B);
                return true;
            }

            if (trimmed.Length != 6 && trimmed.Length != 3) return false;

            if (trimmed.Length == 3)
            {
                trimmed = new string(new char[]
                {
                    trimmed[0], trimmed[0], trimmed[1], trimmed[1], trimmed[2], trimmed[2]
                });
            }

            int value;
            if (!int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)) return false;

            colour = Color.FromArgb((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF);
            return true;
        }

        private static bool TryChannel(string text, out int channel)
        {
            channel = 0;

            int value;
            if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return false;
            if (value < 0 || value > 255) return false;

            channel = value;
            return true;
        }
    }

    /// <summary>
    /// The settings file: settings.json, one flat object of sections of key/value strings. It holds the
    /// menu settings and the colour overrides, and it is only ever written by this plug-in and read back
    /// by it, so the reader only has to cope with what is written here — but it still tolerates extra
    /// whitespace, comments of the // kind, and unknown keys.
    /// </summary>
    internal static class SettingFile
    {
        /// <summary>The one file every setting lives in, next to the DLL.</summary>
        internal static string PathFor(string directory)
        {
            return Path.Combine(directory ?? ".", "settings.json");
        }

        /// <summary>The file the colours used to live in; read once so an existing choice is not lost.</summary>
        internal static string LegacyPathFor(string directory)
        {
            return Path.Combine(directory ?? ".", "setting.json");
        }

        /// <summary>Reads one section; an empty dictionary when the file or the section is missing.</summary>
        internal static Dictionary<string, string> Load(string path, string section)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return values;

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch
            {
                return values;
            }

            string body = SectionBody(text, section);
            if (body == null) return values;

            int index = 0;
            while (index < body.Length)
            {
                int keyStart = body.IndexOf('"', index);
                if (keyStart < 0) break;

                int keyEnd = body.IndexOf('"', keyStart + 1);
                if (keyEnd < 0) break;

                int colon = body.IndexOf(':', keyEnd);
                if (colon < 0) break;

                int valueStart = body.IndexOf('"', colon);
                if (valueStart < 0) break;

                // A key's value starts right after its own colon; anything further away is a different
                // entry altogether and must not be read as this one's value.
                if (NextNonSpace(body, colon + 1) != valueStart) break;

                int valueEnd = body.IndexOf('"', valueStart + 1);
                if (valueEnd < 0) break;

                values[body.Substring(keyStart + 1, keyEnd - keyStart - 1)] =
                    body.Substring(valueStart + 1, valueEnd - valueStart - 1);

                index = valueEnd + 1;
            }

            return values;
        }

        /// <summary>The first position at or after <paramref name="at"/> that is not a space.</summary>
        private static int NextNonSpace(string text, int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            return at;
        }

        /// <summary>The text between the braces of one section, comments and all.</summary>
        private static string SectionBody(string text, string section)
        {
            if (string.IsNullOrEmpty(section)) return null;

            string clean = StripComments(text);

            int at = clean.IndexOf("\"" + section + "\"", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;

            int open = clean.IndexOf('{', at);
            if (open < 0) return null;

            int close = clean.IndexOf('}', open);
            if (close < 0) return null;

            return clean.Substring(open + 1, close - open - 1);
        }

        /// <summary>Drops the // comments, which may well contain quotes of their own.</summary>
        internal static string StripComments(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("//", StringComparison.Ordinal) < 0) return text;

            var clean = new StringBuilder();
            foreach (string line in text.Split('\n'))
            {
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                clean.Append(comment < 0 ? line : line.Substring(0, comment));
                clean.Append('\n');
            }

            return clean.ToString();
        }

        /// <summary>Writes one section, replacing whatever was there before.</summary>
        internal static void Save(string path, string section, IDictionary<string, string> values)
        {
            var text = new StringBuilder();
            text.AppendLine("{");
            text.AppendLine("  // Written by the Airport Surveillance Radar plug-in. Sections: settings, colours (\"#RRGGBB\").");

            // Keep the colours that other sections of the file hold.
            var others = new List<string>();
            if (File.Exists(path))
            {
                try
                {
                    string existing = File.ReadAllText(path);
                    foreach (string name in Sections(existing))
                    {
                        if (string.Equals(name, section, StringComparison.OrdinalIgnoreCase)) continue;
                        others.Add(name);
                    }

                    foreach (string name in others)
                    {
                        text.AppendLine("  \"" + name + "\": {");
                        Dictionary<string, string> kept = Load(path, name);
                        int i = 0;
                        foreach (KeyValuePair<string, string> pair in kept)
                        {
                            string comma = ++i < kept.Count ? "," : string.Empty;
                            text.AppendLine("    \"" + pair.Key + "\": \"" + pair.Value + "\"" + comma);
                        }

                        text.AppendLine("  },");
                    }
                }
                catch
                {
                }
            }

            text.AppendLine("  \"" + section + "\": {");

            int written = 0;
            foreach (KeyValuePair<string, string> pair in values)
            {
                written++;
                string comma = written < values.Count ? "," : string.Empty;
                text.AppendLine("    \"" + pair.Key + "\": \"" + pair.Value + "\"" + comma);
            }

            text.AppendLine("  }");
            text.AppendLine("}");

            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory)) Directory.CreateDirectory(directory);

            File.WriteAllText(path, text.ToString());
        }

        /// <summary>The section names of a settings file, in the order they appear.</summary>
        internal static List<string> Sections(string text)
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(text)) return names;

            string clean = StripComments(text);

            int index = 0;
            while (index < clean.Length)
            {
                int keyStart = clean.IndexOf('"', index);
                if (keyStart < 0) break;

                int keyEnd = clean.IndexOf('"', keyStart + 1);
                if (keyEnd < 0) break;

                int colon = clean.IndexOf(':', keyEnd);
                if (colon < 0) break;

                // The colon has to belong to this name: a value like "#AABBCC" is followed by a comma or
                // the end of its section, never by a colon of its own.
                if (NextNonSpace(clean, keyEnd + 1) != colon)
                {
                    index = keyEnd + 1;
                    continue;
                }

                // Only a name whose value opens a brace is a section; a plain "key": "value" is not.
                int open = NextNonSpace(clean, colon + 1);
                if (open >= clean.Length || clean[open] != '{')
                {
                    index = keyEnd + 1;
                    continue;
                }

                names.Add(clean.Substring(keyStart + 1, keyEnd - keyStart - 1));
                index = open + 1;
            }

            return names;
        }
    }
}


