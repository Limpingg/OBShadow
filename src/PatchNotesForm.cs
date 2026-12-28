using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace OBShadow
{
    // the notes ship inside the exe, so this never goes online and costs nothing until it's opened
    public sealed class PatchNotesForm : Form
    {
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.RoundWindow(Handle);
        }

        private const int NotesWidth = 520;
        private const int NotesHeight = 420;

        public PatchNotesForm()
        {
            Text = Context.AppName + " - What's new";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Theme.Background;

            int edge = Space.PageEdge;
            Controls.Add(new Label
            {
                Text = "What's new",
                Font = Ui.Strong(TypeSize.Title),
                ForeColor = Theme.Text,
                Location = new Point(Ui.S(edge), Ui.S(edge)),
                AutoSize = true,
            });

            int top = edge + 40;
            int bottom = NotesHeight - edge - Space.Control - Space.LG;
            var notes = new RichTextBox
            {
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Background,
                ForeColor = Theme.Text,
                Font = Ui.Text(TypeSize.Body),
                Location = new Point(Ui.S(edge), Ui.S(top)),
                Size = new Size(Ui.S(NotesWidth - edge * 2), Ui.S(bottom - top)),
                ScrollBars = RichTextBoxScrollBars.Vertical,
                DetectUrls = false,
                TabStop = false,
            };
            Controls.Add(notes);
            Fill(notes);

            const int buttonWidth = 120;
            var close = new ActionButton("Close", Icons.Check, true)
            {
                Location = new Point(Ui.S(NotesWidth - edge - buttonWidth), Ui.S(NotesHeight - edge - Space.Control)),
                Size = new Size(Ui.S(buttonWidth), Ui.S(Space.Control)),
            };
            close.Click += (_, __) => Close();
            Controls.Add(close);
            ClientSize = new Size(Ui.S(NotesWidth), Ui.S(NotesHeight));

            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    Close();
                }
            };
            Deactivate += (_, __) => Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border))
            {
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }

        // newest first: a heading per version, "## " lines as small headings, "- " lines as bullets, ** dropped
        private static void Fill(RichTextBox box)
        {
            Font heading = Ui.Strong(TypeSize.Heading);
            Font body = Ui.Text(TypeSize.Body);
            bool first = true;
            foreach (KeyValuePair<Version, string> release in LoadNotes())
            {
                if (!first)
                {
                    Append(box, "\n", body, Theme.Text);
                }
                first = false;
                Append(box, "Version " + release.Key.ToString(3) + (release.Key == Updater.CurrentVersion ? " (yours)" : "") + "\n", heading, Theme.Text);
                foreach (string raw in release.Value.Replace("\r", "").Split('\n'))
                {
                    string line = raw.Replace("**", "").TrimEnd();
                    if (line.Length == 0)
                    {
                        continue;
                    }
                    if (line.StartsWith("## "))
                    {
                        Append(box, line.Substring(3) + "\n", body, Theme.Muted);
                    }
                    else if (line.StartsWith("- "))
                    {
                        Append(box, "\u2022  " + line.Substring(2) + "\n", body, Theme.Text);
                    }
                    else
                    {
                        Append(box, line + "\n", body, Theme.Text);
                    }
                }
            }
            if (first)
            {
                Append(box, "No notes for this version.", body, Theme.Muted);
            }
            box.SelectionStart = 0;
        }

        private static void Append(RichTextBox box, string text, Font font, Color color)
        {
            box.SelectionStart = box.TextLength;
            box.SelectionFont = font;
            box.SelectionColor = color;
            box.AppendText(text);
        }

        private static IEnumerable<KeyValuePair<Version, string>> LoadNotes()
        {
            var releases = new List<KeyValuePair<Version, string>>();
            var assembly = typeof(PatchNotesForm).Assembly;
            foreach (string name in assembly.GetManifestResourceNames())
            {
                Match match = Regex.Match(name, @"^notes\.(\d+\.\d+(?:\.\d+)?)\.md$");
                if (!match.Success || !Version.TryParse(match.Groups[1].Value, out Version version))
                {
                    continue;
                }
                using (Stream stream = assembly.GetManifestResourceStream(name))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    releases.Add(new KeyValuePair<Version, string>(version, reader.ReadToEnd()));
                }
            }
            return releases.OrderByDescending(r => r.Key);
        }
    }
}
