using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBShadow
{
    public sealed class MainForm : Form
    {
        private const int FormWidth = 480;
        private const int Edge = Space.PageEdge;
        private const int ButtonGap = Space.MD;
        // room for the intro's three short paragraphs without a scrollbar
        private const int LogHeight = 176;

        private readonly Context ctx;
        private readonly string autoRun;
        private readonly TextBox log;
        private readonly ActionButton setup;
        private readonly ActionButton remove;
        private readonly ActionButton clips;

        public MainForm(Context ctx, string autoRun)
        {
            this.ctx = ctx;
            this.autoRun = autoRun;
            Settings settings = Settings.Load(ctx);

            // laid out like the overlay, in 96 dpi pixels scaled by hand, so both share one set of sizes
            Ui.UsePrimaryMonitor();
            Text = Context.AppName;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            // laid out at the main monitor's scale, so it opens there; dragging it elsewhere rescales it
            StartPosition = FormStartPosition.Manual;
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Load += (_, __) => Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Ui.Text(TypeSize.Body);

            int inner = FormWidth - Edge * 2;
            int y = 20;
            Controls.Add(new Label
            {
                Text = Context.AppName,
                Font = Ui.Strong(TypeSize.Display),
                Location = new Point(Ui.S(Edge - 2), Ui.S(y)),
                AutoSize = true,
            });
            y += 44;
            Controls.Add(new Label
            {
                Text = $"Records in the background with OBS, like ShadowPlay.\nPress {settings.SaveHotkey} to save a clip and {settings.OverlayHotkey} for settings.",
                ForeColor = Theme.Muted,
                Location = new Point(Ui.S(Edge), Ui.S(y)),
                Size = new Size(Ui.S(inner), Ui.S(44)),
            });
            y += 44 + Space.SM;

            log = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Panel,
                ForeColor = Theme.Muted,
                Location = new Point(Ui.S(Edge), Ui.S(y)),
                Size = new Size(Ui.S(inner), Ui.S(LogHeight)),
                TabStop = false,
                Text = "OBShadow sets up OBS (and installs it if needed) to quietly keep the last few minutes of gameplay. OBS starts hidden when you sign in, and Xbox Game Bar recording is turned off so two recorders don't run at once. Your mic is recorded in clips." + Environment.NewLine + Environment.NewLine + "Already use OBS? Your own profiles and scenes are kept, but OBS opens on OBShadow's. To stream with your setup, quit OBShadow from the tray icon first." + Environment.NewLine + Environment.NewLine + "Game capture uses OBS's own capture, which VAC, FACEIT, Easy Anti-Cheat and Vanguard allow. If a game's clips come out black, switch to desktop capture in settings.",
            };
            Controls.Add(log);
            y += LogHeight + Space.LG;

            // three equal buttons across the full width, the main one first
            int width = (inner - ButtonGap * 2) / 3;
            setup = NewButton(Setup.IsInstalled(ctx) ? "Set up again" : "Set up", Icons.Setup, true, Edge, y, width);
            setup.Click += (_, __) => RunSetup();

            clips = NewButton("Open clips", Icons.Folder, false, Edge + width + ButtonGap, y, width);
            clips.Visible = Setup.IsInstalled(ctx);
            clips.Click += (_, __) => OpenClips();

            remove = NewButton("Remove", Icons.Delete, false, Edge + (width + ButtonGap) * 2, y, width);
            remove.Visible = Setup.IsInstalled(ctx);
            remove.Click += (_, __) => RunRemove();

            Controls.AddRange(new Control[] { setup, clips, remove });
            ClientSize = new Size(Ui.S(FormWidth), Ui.S(y + Space.Control + Edge));

            ctx.Progress = Append;
            Shown += (_, __) =>
            {
                if (autoRun == "setup")
                {
                    RunSetup();
                }
                else if (autoRun == "remove")
                {
                    RunRemove();
                }
            };
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            Ui.Rescale(this, e);
        }

        private static ActionButton NewButton(string text, string icon, bool primary, int x, int y, int width)
        {
            return new ActionButton(text, icon, primary)
            {
                Location = new Point(Ui.S(x), Ui.S(y)),
                Size = new Size(Ui.S(width), Ui.S(Space.Control)),
            };
        }

        private void RunSetup()
        {
            Execute(() => Setup.Install(ctx, Confirm));
        }

        private void RunRemove()
        {
            if (Installer.HasUninstaller(ctx) && autoRun != "remove")
            {
                Installer.RunUninstaller(ctx);
                Close();
                return;
            }
            if (MessageBox.Show(this, "Remove the OBS profile, the startup task and the Windows changes?\nYour clips and other OBS profiles stay.", Context.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }
            Execute(() => Setup.Remove(ctx, Confirm));
        }

        private async void Execute(Func<string> work)
        {
            setup.Enabled = remove.Enabled = clips.Enabled = false;
            log.Clear();

            string failure = null;
            try
            {
                await Task.Run(work);
            }
            catch (SetupException e)
            {
                failure = e.Message;
            }
            catch (Exception e)
            {
                ctx.Log(e.ToString());
                failure = "Something went wrong: " + e.Message;
            }

            if (failure != null)
            {
                ctx.Log(failure);
                Append(failure);
            }

            bool installed = Setup.IsInstalled(ctx);
            setup.Label = installed ? "Set up again" : "Set up";
            clips.Visible = remove.Visible = installed;
            setup.Enabled = remove.Enabled = clips.Enabled = true;
        }

        private bool Confirm(string question)
        {
            return (bool)Invoke(new Func<bool>(() =>
                MessageBox.Show(this, question, Context.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));
        }

        private void Append(string line)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(Append), line);
                return;
            }
            log.ForeColor = Theme.Text;
            log.AppendText((log.TextLength > 0 ? Environment.NewLine : "") + line);
        }

        private void OpenClips()
        {
            string folder = Settings.Load(ctx).ClipsDir;
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(this, $"Couldn't open {folder}. Is the drive plugged in?", Context.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
