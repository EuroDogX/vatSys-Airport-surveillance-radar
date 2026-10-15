// ValuePrompt.cs — the number and colour parsing behind the menu's in-place entries, and the one small
// dialog the plug-in still needs: the remark editor behind a left click on the label's remark row.
//
// The right-click menu edits values where they sit (see RunwayWindow.BeginEdit), so there is no dialog
// there; what is left is the parsing, which the self test can exercise on its own.

using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using vatsys;

namespace Asr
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

    /// <summary>
    /// The one small dialog in the plug-in: it edits a flight's remark (the label operator data), the
    /// way the ASD''s OPDATA popup does — a small box that appears next to the label. Enter accepts,
    /// Escape cancels.
    /// </summary>
    /// <summary>
    /// The remark box: the label operator data, edited the way the ASD's OPDATA popup does it — a small
    /// flat box with a coloured border that appears next to the label, with no buttons. Enter keeps the
    /// text, Escape drops it, and clicking elsewhere closes it.
    /// </summary>
    internal sealed class RemarkPrompt : Form
    {
        private readonly TextBox input;
        private readonly Color borderColour;
        private readonly Color boxBack;
        private readonly Color boxFore;
        private readonly Action<string> committed;
        private readonly Action closed;
        private bool accepted;
        private DateTime shownAt = DateTime.MinValue;

        /// <summary>No sideways offset: the box lines up with the left edge of the row it belongs to.</summary>
        internal const int PopupOffsetX = 0;

        /// <summary>The box sits this far below the top of the remark row (i.e. under the altitude row).</summary>
        internal const int PopupOffsetY = 2;

        /// <summary>
        /// The input field itself: 16 pixels tall (the border is not counted), three pixels longer at
        /// each end than the original 58.
        /// </summary>
        internal static Size InputSize()
        {
            return new Size(64, 16);
        }

        /// <summary>Border thickness: two pixels left and right, one above and below.</summary>
        internal const int BorderX = 2;
        internal const int BorderY = 1;

        /// <summary>The border colour asked for: pure cyan.</summary>
        internal static readonly Color BorderColour = Color.FromArgb(0, 255, 255);

        /// <summary>The popup window: the input plus its border.</summary>
        internal static Size PopupSize()
        {
            Size input = InputSize();
            return new Size(input.Width + 2 * BorderX, input.Height + 2 * BorderY);
        }

        /// <summary>A middle click cancels the edit, the way it does everywhere else in vatSys.</summary>
        internal static bool Cancels(MouseButtons button)
        {
            return button == MouseButtons.Middle;
        }

        /// <summary>
        /// Where a popup of this size goes when it is opened at <paramref name="at"/>: just below and to
        /// the right of the click, pulled back inside the screen it is on.
        /// </summary>
        internal static Point PlaceNear(Point at, Size size)
        {
            Rectangle screen = Screen.FromPoint(at).WorkingArea;

            int x = at.X + PopupOffsetX;
            int y = at.Y + PopupOffsetY;

            if (x + size.Width > screen.Right) x = Math.Max(screen.Left, at.X - size.Width - PopupOffsetX);
            if (y + size.Height > screen.Bottom) y = Math.Max(screen.Top, at.Y - size.Height - PopupOffsetY);

            return new Point(x, y);
        }

        /// <summary>
        /// Opens the box the way vatSys opens its own input popups: a small non-modal box next to the label
        /// that keeps the chart usable. Enter hands the text to <paramref name="committed"/>; a middle
        /// click, Escape or clicking away closes it without committing. <paramref name="closed"/> runs when
        /// it goes away either way.
        /// </summary>
        internal static RemarkPrompt Open(IWin32Window owner, string callsign, string current, Point at,
            Color back, Color border, Color fore, Action<string> committed, Action closed)
        {
            var prompt = new RemarkPrompt(callsign, current, at, back, border, fore, committed, closed);

            var ownerForm = owner as Form;
            if (ownerForm != null) prompt.Owner = ownerForm;     // it floats with the chart window

            prompt.Show();
            prompt.Activate();
            return prompt;
        }

        internal RemarkPrompt(string callsign, string current, Point at, Color back, Color border, Color fore,
            Action<string> committed, Action closed)
        {
            borderColour = border;
            this.committed = committed;
            this.closed = closed;

            // No caption and no buttons: just the box, the way the ASD does it.
            FormBorderStyle = FormBorderStyle.None;

            // The size below is in pixels and has to stay that size: the default scaling follows the font,
            // and vatSys' fonts are large enough to blow a 58x12 box up to about 136x39.
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            BackColor = back;
            ForeColor = fore;
            Size size = PopupSize();
            ClientSize = size;

            StartPosition = FormStartPosition.Manual;
            Location = PlaceNear(at, size);

            input = new TextBox();
            input.BorderStyle = BorderStyle.None;
            // Multiline so the 12 pixel height is honoured (a single line box takes its height from the
            // font); Enter and Escape are handled below, so the extra line never shows.
            input.Multiline = true;
            input.WordWrap = false;
            input.ScrollBars = ScrollBars.None;
            input.BackColor = back;
            input.ForeColor = fore;
            input.Location = new Point(BorderX, BorderY);
            input.Size = InputSize();
            input.Text = current ?? string.Empty;
            input.Font = SmallFont();

            // Taken from vatSys' palette ("Window Backgrounds" in colours.xml) and kept for the whole life
            // of the box: the colours are applied again once it is on screen, because a text box can come
            // back with the system's own colours the first time it is painted.
            boxBack = back;
            boxFore = fore;
            input.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { accepted = true; e.SuppressKeyPress = true; Close(); }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(); }
            };
            input.MouseDown += delegate(object sender, MouseEventArgs e) { CancelOnMiddle(e); };
            MouseDown += delegate(object sender, MouseEventArgs e) { CancelOnMiddle(e); };

            Controls.Add(input);
            ActiveControl = input;
            Text = callsign ?? string.Empty;
        }

        /// <summary>Middle click drops the edit without keeping the text.</summary>
        private void CancelOnMiddle(MouseEventArgs e)
        {
            if (!Cancels(e.Button)) return;

            Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try
            {
                Cursor.Clip = Rectangle.Empty;          // always give the pointer back
            }
            catch
            {
            }

            base.OnFormClosed(e);

            if (accepted && committed != null) committed(input.Text);
            if (closed != null) closed();
        }

        /// <summary>The same small font the chart labels use for everything but the callsign.</summary>
        private static Font SmallFont()
        {
            try
            {
                return MMI.eurofont_xsml ?? MMI.eurofont_sml ?? SystemFonts.DefaultFont;
            }
            catch
            {
                return SystemFonts.DefaultFont;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            // Ask for the exact size again now that the window exists: whatever scaling happened on the
            // way here is undone, and the sizes are written to the log so they can be checked.
            ClientSize = PopupSize();
            input.Size = InputSize();
            input.Location = new Point(BorderX, BorderY);

            // vatSys' palette again, now that the box exists: a text box can come up with the system's
            // own colours the first time it is painted.
            BackColor = boxBack;
            ForeColor = boxFore;
            input.BackColor = boxBack;
            input.ForeColor = boxFore;

            try
            {
                AsrPlugin.Log("remark box: window " + Size.Width + "x" + Size.Height
                    + ", input " + input.Width + "x" + input.Height
                    + " at " + input.Left + "," + input.Top
                    + ", back " + boxBack.ToString() + ", fore " + boxFore.ToString());
            }
            catch
            {
            }

            // The pointer stays inside the box until the edit ends: Enter keeps the text, a middle click
            // drops it. Nothing else is reachable while the box is open.
            try
            {
                Cursor.Clip = RectangleToScreen(ClientRectangle);
            }
            catch (Exception ex)
            {
                AsrPlugin.Log("could not clip the pointer: " + AsrPlugin.Describe(ex));
            }

            shownAt = DateTime.UtcNow;
            input.Focus();
            input.SelectAll();
        }

        // Clicking away cannot end the edit: the pointer is clipped to the box. Enter keeps the text and a
        // middle click drops it; Escape is still there as the keyboard way out.

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            // The border is the strip around the input: two pixels each side, one top and bottom, in the
            // colour asked for.
            using (var brush = new SolidBrush(BorderColour))
            {
                e.Graphics.FillRectangle(brush, 0, 0, Width, BorderY);
                e.Graphics.FillRectangle(brush, 0, Height - BorderY, Width, BorderY);
                e.Graphics.FillRectangle(brush, 0, 0, BorderX, Height);
                e.Graphics.FillRectangle(brush, Width - BorderX, 0, BorderX, Height);
            }
        }

        /// <summary>True when the user accepted the text.</summary>
        internal bool Accepted
        {
            get { return accepted; }
        }
    }
}