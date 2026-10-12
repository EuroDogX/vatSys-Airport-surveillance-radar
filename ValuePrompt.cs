// ValuePrompt.cs — the small input dialog the chart's right-click menu uses.
//
// It is a vatSys BaseForm, so it gets the profile's title bar and border like every other window,
// and it uses vatSys' own GenericButton. Enter accepts, Escape cancels, and anything that is not a
// valid entry keeps the dialog open instead of silently doing nothing.
//
// It handles two kinds of input: a number (with a range and an optional step, for the leader line,
// the extension, the rings and the rotation) and a line of text (for the airport search).
//
// TryParse is separate and static so the self test can check the accepted formats and the clamping
// without opening a window.

using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using vatsys;

namespace AirportRunwaysPlugin
{
    internal sealed class ValuePrompt : BaseForm
    {
        private readonly TextBox input;
        private readonly Label hint;

        private readonly bool textMode;
        private readonly double minimum;
        private readonly double maximum;
        private readonly double step;

        private double value;
        private string textValue;

        internal ValuePrompt(string title, string prompt, double current, double minimum, double maximum)
            : this(title, prompt, current, minimum, maximum, 0)
        {
        }

        internal ValuePrompt(string title, string prompt, double current, double minimum, double maximum, double step)
        {
            this.minimum = minimum;
            this.maximum = maximum;
            this.step = step;
            value = current;

            input = new TextBox();
            hint = new Label();

            Build(title, prompt, current.ToString("0.##", CultureInfo.InvariantCulture));
        }

        /// <summary>A text box instead of a number field; used for the airport search.</summary>
        internal ValuePrompt(string title, string prompt, string current)
        {
            textMode = true;
            textValue = current ?? string.Empty;

            input = new TextBox();
            hint = new Label();

            Build(title, prompt, current ?? string.Empty);
        }

        /// <summary>The value the user accepted.</summary>
        internal double Value
        {
            get { return value; }
        }

        /// <summary>The text the user accepted.</summary>
        internal string TextValue
        {
            get { return textValue; }
        }

        /// <summary>The text box, so the self test can look at the pre-filled value.</summary>
        internal TextBox Input
        {
            get { return input; }
        }

        private void Build(string title, string prompt, string initialText)
        {
            Text = title;
            ClientSize = new Size(320, 116);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            KeyPreview = true;

            Font body = BodyFont();
            Color text = ThemeColour(Colours.Identities.InteractiveText, SystemColors.ControlText);
            Color dim = ThemeColour(Colours.Identities.NonInteractiveText, SystemColors.GrayText);
            BackColor = ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control);

            var caption = new Label();
            caption.Text = prompt;
            caption.Location = new Point(10, 8);
            caption.Size = new Size(ClientSize.Width - 20, 18);
            caption.Font = body;
            caption.ForeColor = text;
            caption.BackColor = Color.Transparent;

            input.Location = new Point(10, 30);
            input.Size = new Size(ClientSize.Width - 20, 24);
            input.Font = body;
            input.Text = initialText;
            input.BackColor = ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control);
            input.ForeColor = text;
            input.BorderStyle = BorderStyle.FixedSingle;

            hint.Location = new Point(10, 56);
            hint.Size = new Size(ClientSize.Width - 20, 18);
            hint.Font = body;
            hint.ForeColor = dim;
            hint.BackColor = Color.Transparent;
            hint.Text = "Enter to accept, Escape to cancel";

            var ok = new GenericButton();
            ok.Text = "OK";
            ok.Font = body;
            ok.AutoSize = false;
            ok.Size = new Size(80, 24);
            ok.Location = new Point(ClientSize.Width - 174, 82);
            ok.BackColor = ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control);
            ok.ForeColor = text;
            ok.DisabledForeColor = dim;
            ok.Click += delegate { Accept(); };

            var cancel = new GenericButton();
            cancel.Text = "Cancel";
            cancel.Font = body;
            cancel.AutoSize = false;
            cancel.Size = new Size(80, 24);
            cancel.Location = new Point(ClientSize.Width - 88, 82);
            cancel.BackColor = ThemeColour(Colours.Identities.WindowBackground, SystemColors.Control);
            cancel.ForeColor = text;
            cancel.DisabledForeColor = dim;
            cancel.DialogResult = DialogResult.Cancel;

            Controls.Add(caption);
            Controls.Add(input);
            Controls.Add(hint);
            Controls.Add(ok);
            Controls.Add(cancel);

            AcceptButton = null;             // handled here so an invalid entry keeps the dialog open
            CancelButton = cancel;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    Accept();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };

            Shown += delegate { input.SelectAll(); input.Focus(); };
        }

        private void Accept()
        {
            if (textMode)
            {
                string trimmed = input.Text == null ? string.Empty : input.Text.Trim();
                if (trimmed.Length == 0)
                {
                    hint.Text = "Type an ICAO code or part of an airport name";
                    input.Focus();
                    return;
                }

                textValue = trimmed;
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            double parsed;
            if (!TryParse(input.Text, minimum, maximum, step, out parsed))
            {
                hint.Text = "Enter a number between "
                    + minimum.ToString("0.##", CultureInfo.InvariantCulture) + " and "
                    + maximum.ToString("0.##", CultureInfo.InvariantCulture)
                    + (step > 0 ? ", in steps of " + step.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
                input.Focus();
                input.SelectAll();
                return;
            }

            value = parsed;
            DialogResult = DialogResult.OK;
            Close();
        }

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

        /// <summary>Asks for a number, returning false when the user cancels.</summary>
        internal static bool TryAsk(IWin32Window owner, string title, string prompt,
            double current, double minimum, double maximum, out double result)
        {
            return TryAsk(owner, title, prompt, current, minimum, maximum, 0, out result);
        }

        /// <summary>As above, snapping the entry to <paramref name="step"/>.</summary>
        internal static bool TryAsk(IWin32Window owner, string title, string prompt,
            double current, double minimum, double maximum, double step, out double result)
        {
            result = current;

            using (var dialog = new ValuePrompt(title, prompt, current, minimum, maximum, step))
            {
                DialogResult answer = owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
                if (answer != DialogResult.OK) return false;

                result = dialog.Value;
                return true;
            }
        }

        /// <summary>Asks for a line of text; null when the user cancels.</summary>
        internal static string AskText(IWin32Window owner, string title, string prompt, string current)
        {
            using (var dialog = new ValuePrompt(title, prompt, current))
            {
                DialogResult answer = owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
                return answer == DialogResult.OK ? dialog.TextValue : null;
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
    }
}
