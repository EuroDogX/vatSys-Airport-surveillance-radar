// ValuePrompt.cs — the number and colour parsing behind the menu's in-place entries.
//
// The right-click menu now edits values where they sit (see RunwayWindow.BeginEdit), so there is no
// dialog here any more; what is left is the parsing, which the self test can exercise on its own.

using System;
using System.Globalization;

namespace AerodromeRadarPlugin
{
    internal static class ValuePrompt
    {
        /// <summary>
        /// "10", "10.5", "10,5" and " 10 " are all accepted; anything else is rejected. The result is
        /// clamped into the allowed range.
        /// </summary>
        internal static bool TryParse(string text, double minimum, double maximum, out double value)
        {
            return TryParse(text, minimum, maximum, 0, out value);
        }

        /// <summary>
        /// As above, but the value is first snapped to <paramref name="step"/> (0.5 for the leader line,
        /// which is entered in half minutes; 1 for the history dots).
        /// </summary>
        internal static bool TryParse(string text, double minimum, double maximum, double step, out double value)
        {
            value = 0;
            if (text == null) return false;

            string trimmed = text.Trim().Replace(',', '.');
            if (trimmed.Length == 0) return false;

            double parsed;
            if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return false;
            if (double.IsNaN(parsed) || double.IsInfinity(parsed)) return false;

            value = Math.Max(minimum, Math.Min(maximum, Snap(parsed, step)));
            return true;
        }

        /// <summary>Rounds to the nearest multiple of the step; a step of 0 or less leaves it alone.</summary>
        internal static double Snap(double value, double step)
        {
            if (step <= 0) return value;
            return Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
        }

        /// <summary>Formats a number the way the menu entries show it.</summary>
        internal static string Format(double value, string format)
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }
    }
}
