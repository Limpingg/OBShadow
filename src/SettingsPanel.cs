using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace OBShadow
{
    // the settings tabs, opened from the gear
    public sealed class SettingsPanel : Panel
    {
        // wide enough that six tabs fit an icon and a word each
        public const int PageWidth = 588;
        public const int PageHeight = 524;

        private const int Inset = Space.PageEdge;
        private const int TabTop = Space.MD;
        private const int TabHeight = 36;
        private const int PanelTop = 64;
        private const int PanelHeight = 376;
        private const int FooterGap = Space.LG;
        private const int LabelWidth = 170;
        private const int ControlLeft = 180;
        private const int ControlWidth = PageWidth - Inset * 2 - ControlLeft;
        private const int RowHeight = 36;
        private const int HelpGap = Space.MD;
        private const int TabCount = 6;
        private const int MeterMs = 33;

        private readonly Context ctx;
        private readonly Settings draft;
        private readonly Companion owner;
        private readonly Action<bool> busyChanged;
        private readonly Action<bool> dialogChanged;
        private readonly Action<Settings> applied;
        private readonly Label messageLabel;
        private readonly ActionButton applyButton;
        private readonly List<LibraryTab> tabs = new List<LibraryTab>();
        private readonly List<Panel> pages = new List<Panel>();

        private Settings saved;
        private bool busy;
        private Label captureHelp;
        private FlatCombo monitorCombo;
        private FlatCombo desktopCombo;
        private FlatCombo clipCombo;
        private FlatCombo qualityCombo;
        private FlatCombo fpsCombo;
        private FlatCombo resolutionCombo;
        private FlatCombo codecCombo;
        private FlatCombo noiseCombo;
        private bool goxlrPresent;
        private bool goxlrChanged;
        private bool appLevelsShown;
        private Panel appsBox;
        private Label appsLabel;
        private ActionButton addAppButton;
        private ActionButton removeAppButton;
        private readonly AppMeters appMeters = new AppMeters();

        // levels apply the moment a slider lets go, so they live outside the draft and skip the apply button
        private readonly Panel levelsPage;
        private readonly List<LevelRow> levelRows = new List<LevelRow>();
        private readonly Timer meterTimer;
        private Dictionary<string, int> levels;
        private bool levelsSending;
        private bool levelsQueued;
        private bool levelsFailed;

        private sealed class LevelRow
        {
            public LevelSlider Slider { get; set; }
            public LevelMeter Meter { get; set; }
            public Label Name { get; set; }
            public string Key { get; set; }
            public string Title { get; set; }
            public string DeviceId { get; set; }
            public bool ShowsApps { get; set; }
            public string AppExe { get; set; }
        }

        // apps are looked up about once a second, the meters run 30 times faster
        private const int AppsEveryTicks = 30;
        private const int LevelsExtra = 60;
        private int appsTick;
        private Dictionary<string, List<string>> channelApps;
        private readonly ToolTip nameTip = new ToolTip();

        public SettingsPanel(Context ctx, Settings draft, Companion owner, Action<bool> busyChanged, Action<bool> dialogChanged, Action<Settings> applied)
        {
            this.ctx = ctx;
            this.draft = draft;
            this.owner = owner;
            this.busyChanged = busyChanged;
            this.dialogChanged = dialogChanged;
            this.applied = applied;
            saved = Settings.Load(ctx);
            BackColor = Theme.Background;
            Font = Ui.Text(TypeSize.Body);

            AddTab("Clips", Icons.Film, BuildClipsTab());
            AddTab("Video", Icons.Video, BuildVideoTab());
            AddTab("Audio", Icons.Volume, BuildAudioTab());
            levelsPage = NewPage();
            levels = new Dictionary<string, int>(saved.Levels ?? new Dictionary<string, int>());
            BuildLevelsTab();
            AddTab("Levels", Icons.Levels, levelsPage);
            AddTab("Hotkeys", Icons.Keyboard, BuildHotkeysTab());
            AddTab("General", Icons.Gear, BuildGeneralTab());
            SelectTab(0);

            // the message and apply share one footer line, the message never runs under the button
            const int applyWidth = 120;
            int footerTop = PanelTop + PanelHeight + FooterGap;
            messageLabel = NewLabel("", new Point(Ui.S(Inset), Ui.S(footerTop)), new Size(Ui.S(PageWidth - Inset * 2 - applyWidth - Space.LG), Ui.S(Space.Control)), Theme.Muted, TypeSize.Caption);
            messageLabel.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(messageLabel);

            applyButton = new ActionButton("Apply", Icons.Check, true)
            {
                Location = new Point(Ui.S(PageWidth - Inset - applyWidth), Ui.S(footerTop)),
                Size = new Size(Ui.S(applyWidth), Ui.S(Space.Control)),
            };
            applyButton.Click += (_, __) => ApplyChanges();
            Controls.Add(applyButton);
            goxlrChanged = State.Load(ctx).GoXlrChanged(saved);
            if (goxlrChanged)
            {
                ShowMessage("Your GoXLR was plugged in or out since OBS was set up. Click Apply to record the right channels.");
            }
            UpdateDirty();

            // meters only run while someone can see them
            meterTimer = new Timer { Interval = MeterMs };
            meterTimer.Tick += (_, __) => UpdateMeters();
            levelsPage.VisibleChanged += (_, __) => meterTimer.Enabled = levelsPage.Visible;
        }

        private void BuildLevelsTab()
        {
            ClearLevelRows();
            channelApps = channelApps ?? AudioApps.LoadRemembered(ctx);
            appsTick = 0;
            // sliders for what obs records now: a goxlr plugged in after setup has no channels in obs until apply
            State profileState = State.Load(ctx);
            GoXlrDevices goxlr = saved.GoXlrTracks && profileState.ProfileGoXlr != false ? GoXlr.Find() : null;
            int y = 0;
            foreach (LevelChannel channel in AudioLevels.Channels(saved, goxlr))
            {
                string key = channel.Key;
                levels.TryGetValue(key, out int db);
                var slider = new LevelSlider(AudioLevels.MinDb, AudioLevels.MaxDb) { Value = db };
                slider.ValueCommitted += (_, __) =>
                {
                    levels[key] = slider.Value;
                    SendLevels();
                };
                // wider names here, so "System (Counter-Strike 2)" fits without cutting off
                Label name = AddRow(levelsPage, ref y, channel.Label, slider, ControlWidth - LevelsExtra, ControlLeft + LevelsExtra);
                name.AutoEllipsis = true;
                levelRows.Add(new LevelRow
                {
                    Slider = slider,
                    Meter = channel.AppExe == null ? new LevelMeter(channel.DeviceId) : null,
                    AppExe = channel.AppExe,
                    Name = name,
                    Key = key,
                    Title = channel.Label,
                    DeviceId = channel.DeviceId,
                    // outputs only, a mic has no apps playing on it
                    ShowsApps = key != AudioLevels.Mic && channel.AppExe == null,
                });
            }
            RefreshAppMeters();

            y += Ui.S(Space.SM);
            AddNote(levelsPage, y, levelRows.Any(row => row.AppExe != null)
                ? "Turns each app up or down in clips and recordings, right away, even mid-recording. A meter only moves while that app plays sound. Pick the apps in Audio. Double-click a slider to reset it."
                : "Turns each channel up or down in clips and recordings, right away, even mid-recording. The apps in brackets are what plays on that channel, from your Windows sound settings. Double-click a slider to reset it.");
        }

        private void RefreshAppMeters()
        {
            appMeters.Refresh(levelRows.Where(row => row.AppExe != null).Select(row => row.AppExe));
        }

        private void ClearLevelRows()
        {
            foreach (LevelRow row in levelRows)
            {
                row.Meter?.Dispose();
            }
            levelRows.Clear();
            while (levelsPage.Controls.Count > 0)
            {
                levelsPage.Controls[0].Dispose();
            }
        }

        private void UpdateMeters()
        {
            foreach (LevelRow row in levelRows)
            {
                float peak = row.AppExe != null ? appMeters.Peak(row.AppExe) : row.Meter.Peak();
                row.Slider.ShowPeak(peak * AudioLevels.Gain(row.Slider.Value));
            }
            if (appsTick-- <= 0)
            {
                appsTick = AppsEveryTicks;
                UpdateChannelNames();
                // an app that just started playing gets its meter here
                RefreshAppMeters();
            }
        }

        // "System (Counter-Strike 2)": what's playing there now, or what was last time, so routing never has to be remembered
        private void UpdateChannelNames()
        {
            bool changed = false;
            AudioApps.ForgetNames();
            foreach (LevelRow row in levelRows.Where(r => r.ShowsApps))
            {
                changed |= AudioApps.Remember(channelApps, row.Key, AudioApps.Playing(row.DeviceId));
                channelApps.TryGetValue(row.Key, out List<string> apps);
                string text = apps == null || apps.Count == 0 ? row.Title : row.Title + " (" + string.Join(", ", apps) + ")";
                if (row.Name.Text != text)
                {
                    row.Name.Text = text;
                    nameTip.SetToolTip(row.Name, text);
                }
            }
            if (changed)
            {
                AudioApps.SaveRemembered(ctx, channelApps);
            }
        }

        // one change at a time, a slider moved while one is on its way goes out right after with the latest values
        private async void SendLevels()
        {
            if (levelsSending)
            {
                levelsQueued = true;
                return;
            }
            levelsSending = true;
            do
            {
                levelsQueued = false;
                var next = new Dictionary<string, int>(levels);
                string failure = await Ui.RunSafely(ctx, () => ObsControl.SetLevels(ctx, next));
                if (IsDisposed)
                {
                    return;
                }
                if (failure != null)
                {
                    ShowMessage(failure);
                    levelsFailed = true;
                }
                else if (levelsFailed)
                {
                    ShowMessage("");
                    levelsFailed = false;
                }
            }
            while (levelsQueued);
            levelsSending = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                meterTimer?.Dispose();
                nameTip.Dispose();
                owner.UpdateFound -= ShowUpdateButton;
                foreach (LevelRow row in levelRows)
                {
                    row.Meter?.Dispose();
                }
                levelRows.Clear();
                appMeters.Dispose();
            }
            base.Dispose(disposing);
        }

        // the buffer lives in ram and is capped to a share of it, so on smaller pcs a long clip of a busy
        // game (about 48 mbps) can hold less than it says
        private static string ClipLabel(string text, int seconds)
        {
            const double busyMegabytesPerSecond = 6;
            return SystemInfo.ReplayMemoryMb(seconds) / busyMegabytesPerSecond < seconds * 0.95
                ? text + " (can be shorter, limited by RAM)"
                : text;
        }

        private Panel BuildClipsTab()
        {
            Panel panel = NewPage();
            int y = 0;

            AddRow(panel, ref y, "Clip length", clipCombo = NewCombo(new[]
            {
                new Choice(ClipLabel("30 seconds", 30), 30),
                new Choice(ClipLabel("1 minute", 60), 60),
                new Choice(ClipLabel("2 minutes", 120), 120),
                new Choice(ClipLabel("3 minutes", 180), 180),
                new Choice(ClipLabel("5 minutes", 300), 300),
                new Choice(ClipLabel("10 minutes", 600), 600),
            }, draft.ClipSeconds, value => draft.ClipSeconds = (int)value));

            AddFolderRow(panel, ref y, "Save clips to", "Where should clips be saved?", draft.ClipsDir, value => draft.ClipsDir = value);
            AddFolderRow(panel, ref y, "Save recordings to", "Where should recordings be saved?", draft.RecordingsDir, value => draft.RecordingsDir = value);
            AddSoundRows(panel, ref y);
            AddToggleRow(panel, ref y, "Sort by game", draft.SortByGame, value => draft.SortByGame = value);
            return panel;
        }

        private Panel BuildVideoTab()
        {
            Panel panel = NewPage();
            int y = 0;

            // one click for settings that suit this pc. it fills in the choices below; nothing changes until Apply
            panel.Controls.Add(NewLabel("Not sure?", new Point(0, y + Ui.S(10)), new Size(Ui.S(LabelWidth), Ui.S(24)), Theme.Text, TypeSize.Body));
            var best = new ActionButton("Best for my PC", Icons.Bolt)
            {
                Location = new Point(Ui.S(ControlLeft), y),
                Size = new Size(Ui.S(ControlWidth), Ui.S(Space.Control)),
            };
            best.Click += (_, __) => PickBestSettings();
            panel.Controls.Add(best);
            y += Ui.S(Space.Control + Space.SM);

            AddRow(panel, ref y, "Capture", NewCombo(new[]
            {
                new Choice("Game capture", Settings.CaptureGame),
                new Choice("Desktop capture", Settings.CaptureDesktop),
            }, draft.Capture, value =>
            {
                draft.Capture = (string)value;
                UpdateCaptureHelp();
            }));

            captureHelp = AddHelp(panel, ref y, GameHelp, DesktopHelp);

            List<DisplayInfo> displays = SystemInfo.AllDisplays();
            DisplayInfo primary = displays.FirstOrDefault(d => d.IsPrimary);
            Choice[] monitors = displays
                .Select(d => new Choice($"Display {d.Number} ({d.Width}x{d.Height}){(d.IsPrimary ? ", main" : "")}", d.MonitorId))
                .ToArray();
            string currentMonitor = string.IsNullOrEmpty(draft.MonitorId) ? primary?.MonitorId : draft.MonitorId;
            monitorCombo = NewCombo(monitors, currentMonitor, value => draft.MonitorId = (string)value);
            AddRow(panel, ref y, "Monitor to record", monitorCombo);

            AddRow(panel, ref y, "Quality", qualityCombo = NewCombo(new[]
            {
                new Choice("Highest (big files)", 16),
                new Choice("High", 20),
                new Choice("Medium", 24),
                new Choice("Low (small files)", 28),
            }, draft.Quality, value => draft.Quality = (int)value));

            AddRow(panel, ref y, "Frame rate", fpsCombo = NewCombo(new[]
            {
                new Choice("30 fps", 30),
                new Choice("60 fps", 60),
                new Choice("120 fps", 120),
                new Choice("144 fps", 144),
            }, draft.Fps, value => draft.Fps = (int)value));

            var resolutions = new List<Choice> { new Choice("Same as monitor", 0) };
            foreach (int height in new[] { 1440, 1080, 720 })
            {
                if (primary == null || height < primary.Height)
                {
                    resolutions.Add(new Choice(height + "p", height));
                }
            }
            AddRow(panel, ref y, "Resolution", resolutionCombo = NewCombo(resolutions.ToArray(), draft.OutputHeight, value => draft.OutputHeight = (int)value));

            State state = State.Load(ctx);
            var codecs = new List<Choice>();
            if (state.EncoderBrand != Encoders.BrandCpu)
            {
                codecs.Add(new Choice("H.264 (plays everywhere)", Encoders.CodecH264));
                if (state.SupportsHevc)
                {
                    codecs.Add(new Choice("HEVC (smaller files)", Encoders.CodecHevc));
                }
                if (state.SupportsAv1)
                {
                    codecs.Add(new Choice("AV1 (smallest, less compatible)", Encoders.CodecAv1));
                }
            }
            codecs.Add(new Choice("CPU x264 (heavy, can lower game fps)", Encoders.CodecCpu));
            AddRow(panel, ref y, "Encoder", codecCombo = NewCombo(codecs.ToArray(), draft.Codec, value => draft.Codec = (string)value));

            AddToggleRow(panel, ref y, "Stretch 4:3 games", draft.StretchNarrowGames, value => draft.StretchNarrowGames = value);
            AddHelp(panel, ref y, "4:3 and 5:4 games fill the whole frame, like stretched res. Widescreen games are never stretched.");

            UpdateCaptureHelp();
            return panel;
        }

        private Panel BuildAudioTab()
        {
            Panel panel = NewPage();
            int y = 0;

            var mics = new List<Choice> { new Choice("Windows default", Settings.DeviceDefault) };
            mics.AddRange(AudioDevices.Microphones().Select(d => new Choice(d.Name, d.Id)));
            AddRow(panel, ref y, "Microphone", NewCombo(mics.ToArray(), draft.MicDevice, value => draft.MicDevice = (string)value, "Not connected right now"));

            AddRow(panel, ref y, "Mic noise suppression", noiseCombo = NewCombo(new[]
            {
                new Choice("Off", Settings.NoiseOff),
                new Choice("RNNoise (better quality, more CPU)", Settings.NoiseRnnoise),
                new Choice("Speex (lower quality, less CPU)", Settings.NoiseSpeex),
            }, draft.NoiseSuppression, value => draft.NoiseSuppression = (string)value));

            var outputs = new List<Choice> { new Choice("Windows default", Settings.DeviceDefault) };
            outputs.AddRange(AudioDevices.Outputs().Select(d => new Choice(d.Name, d.Id)));
            outputs.Add(new Choice("Off", Settings.DeviceOff));
            desktopCombo = NewCombo(outputs.ToArray(), draft.DesktopDevice, value => draft.DesktopDevice = (string)value, "Not connected right now");
            AddRow(panel, ref y, "Game and desktop audio", desktopCombo);

            // a goxlr already splits audio into channels, so the per-app option only shows without one
            goxlrPresent = GoXlr.Find() != null;
            // shown whenever it could apply: no goxlr in use, or already on so it can be turned off
            appLevelsShown = SystemInfo.HasAppAudioCapture() && (!(goxlrPresent && draft.GoXlrTracks) || draft.AppLevels);
            if (appLevelsShown)
            {
                AddToggleRow(panel, ref y, "Levels for each app", draft.AppLevels, value =>
                {
                    draft.AppLevels = value;
                    UpdateAppLevels();
                });
                appsBox = new Panel { BackColor = Theme.Background, Height = Ui.S(Space.Control) };
                const int buttonWidth = 84;
                appsLabel = new Label
                {
                    Font = Ui.Text(TypeSize.Body),
                    ForeColor = Theme.Text,
                    BackColor = Theme.Background,
                    AutoEllipsis = true,
                    UseMnemonic = false,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Bounds = new Rectangle(0, 0, Ui.S(ControlWidth - buttonWidth * 2 - Space.SM * 2), Ui.S(Space.Control)),
                };
                addAppButton = new ActionButton("Add")
                {
                    Bounds = new Rectangle(Ui.S(ControlWidth - buttonWidth * 2 - Space.SM), 0, Ui.S(buttonWidth), Ui.S(Space.Control)),
                };
                removeAppButton = new ActionButton("Remove")
                {
                    Bounds = new Rectangle(Ui.S(ControlWidth - buttonWidth), 0, Ui.S(buttonWidth), Ui.S(Space.Control)),
                };
                addAppButton.Click += (_, __) => ShowAddAppMenu();
                removeAppButton.Click += (_, __) => ShowRemoveAppMenu();
                appsBox.Controls.AddRange(new Control[] { appsLabel, addAppButton, removeAppButton });
                AddRow(panel, ref y, "Apps", appsBox);
                AddHelp(panel, ref y, "Records only the apps you add, each with its own slider in Levels, in place of all desktop audio. An app needs a window open, minimized is fine.");
            }

            AddToggleRow(panel, ref y, "Separate audio tracks", draft.SeparateTracks, value => draft.SeparateTracks = value);
            AddHelp(panel, ref y, "Keeps a mix plus separate tracks for editing. Windows players and the preview may play only the mic track, so leave this off unless you edit.");

            // only shown when a goxlr is plugged in. unplugged, recording falls back to normal desktop audio,
            // and the choice is kept for when it's back
            if (goxlrPresent)
            {
                AddToggleRow(panel, ref y, "GoXLR tracks", draft.GoXlrTracks, value =>
                {
                    draft.GoXlrTracks = value;
                    UpdateGoXlr();
                });
                AddHelp(panel, ref y, "Records every GoXLR channel and your mic (Chat Mic on Windows default), not just the default output.");
            }
            UpdateGoXlr();
            UpdateAppLevels();
            return panel;
        }

        private void UpdateGoXlr()
        {
            bool goxlrInUse = goxlrPresent && draft.GoXlrTracks;
            desktopCombo.Enabled = !goxlrInUse && !draft.UsesAppLevels(null);
        }

        private void UpdateAppLevels()
        {
            if (!appLevelsShown)
            {
                return;
            }
            List<LevelApp> apps = draft.LevelApps ?? new List<LevelApp>();
            appsLabel.Text = apps.Count == 0 ? "None yet" : string.Join(", ", apps.Select(app => app.Name));
            appsLabel.ForeColor = draft.AppLevels && apps.Count > 0 ? Theme.Text : Theme.Muted;
            addAppButton.Enabled = draft.AppLevels;
            removeAppButton.Enabled = draft.AppLevels && apps.Count > 0;
            UpdateGoXlr();
            UpdateDirty();
        }

        // what's making sound right now is what someone wants a slider for, anything else is a browse away
        private void ShowAddAppMenu()
        {
            var menu = new ContextMenuStrip();
            List<LevelApp> current = draft.LevelApps ?? new List<LevelApp>();
            AudioApps.ForgetNames();
            List<LevelApp> playing = AudioApps.PlayingAnywhere()
                .Where(app => !current.Any(have => string.Equals(have.Exe, app.Exe, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (playing.Count == 0)
            {
                menu.Items.Add(new ToolStripMenuItem("Nothing else is playing sound right now") { Enabled = false });
            }
            foreach (LevelApp app in playing)
            {
                LevelApp pick = app;
                menu.Items.Add(app.Name + "  (" + app.Exe + ")", null, (_, __) => AddApp(pick));
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Browse for an app...", null, (_, __) => BrowseForApp());
            menu.Closed += (_, __) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(addAppButton, new Point(0, addAppButton.Height));
        }

        private void ShowRemoveAppMenu()
        {
            var menu = new ContextMenuStrip();
            foreach (LevelApp app in draft.LevelApps ?? new List<LevelApp>())
            {
                LevelApp pick = app;
                menu.Items.Add(app.Name, null, (_, __) =>
                {
                    draft.LevelApps = draft.LevelApps.Where(have => have != pick).ToList();
                    UpdateAppLevels();
                });
            }
            menu.Closed += (_, __) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(removeAppButton, new Point(0, removeAppButton.Height));
        }

        private void BrowseForApp()
        {
            using (var dialog = new OpenFileDialog { Title = "Pick an app to give its own level", Filter = "Apps (*.exe)|*.exe" })
            {
                if (!ShowFileDialog(dialog))
                {
                    return;
                }
                string name = null;
                try
                {
                    name = System.Diagnostics.FileVersionInfo.GetVersionInfo(dialog.FileName).FileDescription?.Trim();
                }
                catch (FileNotFoundException)
                {
                }
                if (string.IsNullOrEmpty(name) || name.Length > 40)
                {
                    name = Path.GetFileNameWithoutExtension(dialog.FileName);
                }
                AddApp(new LevelApp { Exe = Path.GetFileName(dialog.FileName), Name = name });
            }
        }

        // eight is plenty, and each one is a capture obs runs the whole time
        private const int MostApps = 8;

        private void AddApp(LevelApp app)
        {
            List<LevelApp> apps = draft.LevelApps ?? new List<LevelApp>();
            if (apps.Any(have => string.Equals(have.Exe, app.Exe, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            if (apps.Count >= MostApps)
            {
                ShowMessage("That's the most apps there's room for. Remove one first.");
                return;
            }
            draft.LevelApps = apps.Concat(new[] { app }).ToList();
            ShowMessage("Click Apply to start recording " + app.Name + " on its own.");
            UpdateAppLevels();
        }

        private Panel BuildHotkeysTab()
        {
            Panel panel = NewPage();
            int y = 0;

            AddHotkeyRow(panel, ref y, "Save clip", draft.SaveHotkey, false, false, value => draft.SaveHotkey = value);
            AddHotkeyRow(panel, ref y, "Open overlay", draft.OverlayHotkey, false, true, value => draft.OverlayHotkey = value);
            AddHotkeyRow(panel, ref y, "Record", draft.RecordHotkey, true, true, value => draft.RecordHotkey = value);
            AddHotkeyRow(panel, ref y, "Screenshot", draft.ScreenshotHotkey, true, true, value => draft.ScreenshotHotkey = value);
            AddHotkeyRow(panel, ref y, "Instant Replay on/off", draft.ReplayHotkey, true, true, value => draft.ReplayHotkey = value);
            AddHotkeyRow(panel, ref y, "Microphone on/off", draft.MicHotkey, true, true, value => draft.MicHotkey = value);
            AddNote(panel, y + Ui.S(Space.SM), "While OBShadow runs, these combos belong to it, so a game that also uses one won't see the key. Press Delete in a box to turn one off.");
            return panel;
        }

        private Panel BuildGeneralTab()
        {
            Panel panel = NewPage();
            int y = 0;

            AddToggleRow(panel, ref y, "Start at login", draft.StartAtLogin, value => draft.StartAtLogin = value);
            AddToggleRow(panel, ref y, "Run OBS as admin", draft.RunAsAdmin, value => draft.RunAsAdmin = value);
            AddHelp(panel, ref y, "Lets OBS capture games running as admin and gives it more GPU priority. Changing this asks for admin approval.");
            AddToggleRow(panel, ref y, "Turn off Game Bar capture", draft.GameBarOff, value => draft.GameBarOff = value);
            AddRow(panel, ref y, "Notifications", NewCombo(new[]
            {
                new Choice("All", Settings.NotifyAll),
                new Choice("Only problems", Settings.NotifyProblems),
                new Choice("Off", Settings.NotifyOff),
            }, draft.Notifications, value => draft.Notifications = (string)value));
            AddHelp(panel, ref y, "Problems are things that stop clips from saving. Answers to something you just clicked always show.");
            AddToggleRow(panel, ref y, "Check for updates", draft.CheckUpdates, value => draft.CheckUpdates = value);
            AddHelp(panel, ref y, "Once a day, asks GitHub if there's a newer version. Nothing installs until you click Update.");

            panel.Controls.Add(NewLabel("Version " + Updater.CurrentVersion.ToString(3), new Point(0, y + Ui.S(10)), new Size(Ui.S(LabelWidth), Ui.S(24)), Theme.Text, TypeSize.Body));
            int half = (ControlWidth - Space.SM) / 2;
            updateButton = new ActionButton("Check now", Icons.Retry)
            {
                Location = new Point(Ui.S(ControlLeft), y),
                Size = new Size(Ui.S(half), Ui.S(Space.Control)),
            };
            updateButton.Click += (_, __) => OnUpdateClick();
            panel.Controls.Add(updateButton);
            var notesButton = new ActionButton("What's new", Icons.History)
            {
                Location = new Point(Ui.S(ControlLeft + half + Space.SM), y),
                Size = new Size(Ui.S(ControlWidth - half - Space.SM), Ui.S(Space.Control)),
            };
            notesButton.Click += (_, __) => ShowPatchNotes();
            panel.Controls.Add(notesButton);
            owner.UpdateFound += ShowUpdateButton;
            ShowUpdateButton();
            return panel;
        }

        private ActionButton updateButton;

        private void ShowPatchNotes()
        {
            Form parent = FindForm();
            var notes = new PatchNotesForm();
            if (parent != null)
            {
                Rectangle area = Screen.FromControl(parent).WorkingArea;
                Rectangle around = parent.Bounds;
                int x = Math.Max(area.Left, Math.Min(area.Right - notes.Width, around.Left + (around.Width - notes.Width) / 2));
                int y = Math.Max(area.Top, Math.Min(area.Bottom - notes.Height, around.Top + (around.Height - notes.Height) / 2));
                notes.Location = new Point(x, y);
            }
            // like the folder picker: the overlay stays open while this is up
            dialogChanged(true);
            notes.ShowDialog(parent);
            notes.Dispose();
            dialogChanged(false);
        }
        private bool updating;

        // one button that says what happens next: check, or install what the check found
        private void ShowUpdateButton()
        {
            if (IsDisposed || updateButton == null || updating)
            {
                return;
            }
            UpdateInfo update = owner.AvailableUpdate;
            updateButton.Label = update == null ? "Check now" : "Update to " + update.Version.ToString(3);
            updateButton.SetIcon(update == null ? Icons.Retry : Icons.Upload);
            updateButton.Primary = update != null;
            updateButton.Invalidate();
        }

        private async void OnUpdateClick()
        {
            if (updating || busy)
            {
                return;
            }
            updating = true;
            updateButton.Enabled = false;
            string failure;
            if (owner.AvailableUpdate == null)
            {
                ShowMessage("Checking GitHub...");
                failure = await owner.CheckForUpdate();
                if (!IsDisposed && failure == null)
                {
                    ShowMessage(owner.AvailableUpdate == null
                        ? "You're on the newest version."
                        : "Version " + owner.AvailableUpdate.Version.ToString(3) + " is out. Click Update to install it.");
                }
            }
            else
            {
                ShowMessage("Updating. Recording restarts for a minute...");
                failure = await owner.InstallUpdate(line =>
                {
                    if (!IsDisposed)
                    {
                        ShowMessage(line);
                    }
                });
            }
            if (IsDisposed)
            {
                return;
            }
            if (failure != null)
            {
                ShowMessage(failure);
            }
            updating = false;
            updateButton.Enabled = true;
            ShowUpdateButton();
        }

        // off, a built-in sound or the user's own file, with a play button to hear it before applying
        private void AddSoundRows(Panel panel, ref int y)
        {
            const string ownFile = "own";
            var choices = new[]
            {
                new Choice("Off", ""),
                new Choice("Classic", Sounds.Classic),
                new Choice("Chime", Sounds.Chime),
                new Choice("Click", Sounds.Click),
                new Choice("Pop", Sounds.Pop),
                new Choice("Soft", Sounds.Soft),
                new Choice(string.IsNullOrEmpty(draft.CustomSoundPath) ? "Your own sound..." : "Your own: " + Path.GetFileName(draft.CustomSoundPath), ownFile),
            };
            string current = !draft.SaveSound ? "" : draft.SaveSoundName == Sounds.Custom ? ownFile : draft.SaveSoundName;
            const int playWidth = 40;
            int top = y;
            FlatCombo sound = null;
            object previous = current;
            sound = NewCombo(choices, current, value =>
            {
                string picked = (string)value;
                if (picked == ownFile && !PickOwnSound(sound))
                {
                    SelectValue(sound, previous);
                    return;
                }
                previous = picked;
                draft.SaveSound = picked != "";
                if (picked != "")
                {
                    draft.SaveSoundName = picked == ownFile ? Sounds.Custom : picked;
                }
            });
            AddRow(panel, ref y, "Save sound", sound, ControlWidth - playWidth - Space.SM);
            var play = new IconButton(Icons.Play)
            {
                Boxed = true,
                Bounds = new Rectangle(Ui.S(ControlLeft + ControlWidth - playWidth), top + Ui.S(4), Ui.S(playWidth), sound.Height),
            };
            play.Click += (_, __) =>
            {
                if (draft.SaveSound)
                {
                    Sounds.Preview(draft.SaveSoundName, draft.SaveSoundVolume, draft.CustomSoundPath);
                }
            };
            panel.Controls.Add(play);
            nameTip.SetToolTip(play, "Play");

            var volume = new LevelSlider(0, 100)
            {
                Value = draft.SaveSoundVolume,
                ResetValue = 70,
                ShowsMeter = false,
                Format = v => v + "%",
            };
            volume.ValueCommitted += (_, __) =>
            {
                draft.SaveSoundVolume = volume.Value;
                UpdateDirty();
                if (draft.SaveSound)
                {
                    Sounds.Preview(draft.SaveSoundName, draft.SaveSoundVolume, draft.CustomSoundPath);
                }
            };
            AddRow(panel, ref y, "Sound volume", volume);
            AddHelp(panel, ref y, "Plays the moment you save. When clips record your speakers, a later clip can include it.");
        }

        private bool PickOwnSound(FlatCombo sound)
        {
            using (var dialog = new OpenFileDialog { Title = "Pick a sound for saved clips", Filter = "WAV sound (*.wav)|*.wav" })
            {
                if (!ShowFileDialog(dialog))
                {
                    return false;
                }
                if (!Sounds.IsReadableWav(dialog.FileName))
                {
                    ShowMessage("That file couldn't be played. Pick a normal WAV file.");
                    return false;
                }
                draft.CustomSoundPath = dialog.FileName;
                ShowMessage("Using " + Path.GetFileName(dialog.FileName) + ". Click Apply to keep it.");
                Sounds.Preview(Sounds.Custom, draft.SaveSoundVolume, draft.CustomSoundPath);
                return true;
            }
        }

        private void PickBestSettings()
        {
            Settings picked = draft.Clone();
            TuningResult result = Tuning.Apply(picked, State.Load(ctx));
            SelectValue(codecCombo, picked.Codec);
            SelectValue(resolutionCombo, picked.OutputHeight);
            SelectValue(fpsCombo, picked.Fps);
            SelectValue(qualityCombo, picked.Quality);
            SelectValue(clipCombo, picked.ClipSeconds);
            SelectValue(noiseCombo, picked.NoiseSuppression);
            ShowMessage(draft.SameAs(saved)
                ? "These are already the best settings for " + result.Hardware + "."
                : "Picked for " + result.Hardware + ". Click Apply to use them.");
        }

        // moving a combo runs its own handler, so the draft and the apply button follow
        private static void SelectValue(FlatCombo combo, object value)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (Equals(((Choice)combo.Items[i]).Value, value))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }

        private void UpdateCaptureHelp()
        {
            bool desktop = draft.Capture == Settings.CaptureDesktop;
            captureHelp.Text = desktop ? DesktopHelp : GameHelp;
            monitorCombo.Enabled = desktop;
        }

        private const string GameHelp = "Clean footage of just the game. It hooks into fullscreen games, so some anti-cheats may block it or object.";
        private const string DesktopHelp = "Records the whole monitor without touching the game. Notifications and other windows show up in clips.";

        // grey text under a row, sized to its words so the next row always starts the same distance below
        private Label AddHelp(Panel panel, ref int y, params string[] texts)
        {
            Font font = Ui.Text(HelpSize);
            int width = Ui.S(ControlWidth);
            int height = texts.Max(text => TextRenderer.MeasureText(text, font, new Size(width, 0), TextFormatFlags.WordBreak).Height) + 2;
            Label label = NewLabel(texts[0], new Point(Ui.S(ControlLeft), y), new Size(width, height), Theme.Muted, HelpSize);
            panel.Controls.Add(label);
            y += height + Ui.S(HelpGap);
            return label;
        }

        // grey text for the whole page, full width under the last row
        private void AddNote(Panel panel, int y, string text)
        {
            Font font = Ui.Text(HelpSize);
            int width = panel.Width;
            int height = TextRenderer.MeasureText(text, font, new Size(width, 0), TextFormatFlags.WordBreak).Height + 2;
            panel.Controls.Add(NewLabel(text, new Point(0, y), new Size(width, height), Theme.Muted, HelpSize));
        }

        private const float HelpSize = TypeSize.Caption;

        private void AddTab(string title, string icon, Panel page)
        {
            int index = tabs.Count;
            int width = Ui.S(PageWidth - Inset * 2) / TabCount;
            var tab = new LibraryTab(title, icon)
            {
                Location = new Point(Ui.S(Inset) + index * width, Ui.S(TabTop)),
                Size = new Size(width, Ui.S(TabHeight)),
            };
            tab.Click += (_, __) => SelectTab(index);
            tabs.Add(tab);
            pages.Add(page);
            Controls.Add(tab);
            Controls.Add(page);
        }

        private void SelectTab(int index)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = i == index;
                tabs[i].Selected = i == index;
            }
        }

        private Panel NewPage()
        {
            return new Panel
            {
                Location = new Point(Ui.S(Inset), Ui.S(PanelTop)),
                Size = new Size(Ui.S(PageWidth - Inset * 2), Ui.S(PanelHeight)),
                BackColor = Theme.Background,
            };
        }

        private Label AddRow(Panel panel, ref int y, string label, Control control, int width = ControlWidth, int left = ControlLeft)
        {
            Label name = NewLabel(label, new Point(0, y + Ui.S(6)), new Size(Ui.S(left - (ControlLeft - LabelWidth)), Ui.S(24)), Theme.Text, TypeSize.Body);
            panel.Controls.Add(name);
            control.Location = new Point(Ui.S(left), y + Ui.S(4));
            control.Width = Ui.S(width);
            panel.Controls.Add(control);
            y += Ui.S(RowHeight);
            return name;
        }

        private ToggleSwitch AddToggleRow(Panel panel, ref int y, string label, bool value, Action<bool> changed)
        {
            panel.Controls.Add(NewLabel(label, new Point(0, y + Ui.S(6)), new Size(Ui.S(LabelWidth), Ui.S(24)), Theme.Text, TypeSize.Body));
            var toggle = new ToggleSwitch { Location = new Point(Ui.S(ControlLeft), y + Ui.S(6)), Checked = value };
            toggle.Toggled += (_, __) =>
            {
                changed(toggle.Checked);
                UpdateDirty();
            };
            panel.Controls.Add(toggle);
            y += Ui.S(RowHeight);
            return toggle;
        }

        private void AddFolderRow(Panel panel, ref int y, string label, string question, string current, Action<string> changed)
        {
            var folder = new TextBox
            {
                ReadOnly = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.Panel,
                ForeColor = Theme.Text,
                Font = Ui.Text(TypeSize.Body),
                Text = current,
            };
            const int browseWidth = 40;
            int top = y;
            var frame = new FieldFrame(folder);
            AddRow(panel, ref y, label, frame, ControlWidth - browseWidth - Space.SM);
            // the same height as the box beside it, so the pair reads as one control
            var browse = new IconButton(Icons.Folder)
            {
                Boxed = true,
                Bounds = new Rectangle(Ui.S(ControlLeft + ControlWidth - browseWidth), top + Ui.S(4), Ui.S(browseWidth), frame.Height),
            };
            browse.Click += (_, __) => PickFolder(folder, question, changed);
            panel.Controls.Add(browse);
        }

        private void AddHotkeyRow(Panel panel, ref int y, string label, string current, bool clearable, bool mustBeFree, Action<string> changed)
        {
            string value = current;
            var box = new HotkeyBox(clearable) { Text = string.IsNullOrEmpty(current) ? HotkeyBox.NoneText : current };
            box.CaptureChanged += capturing => owner.PauseHotkeys(capturing);
            box.Captured += hotkey =>
            {
                ShowMessage("");
                string usedBy = hotkey == null ? null : HotkeyUsedBy(hotkey.ToString(), label);
                if (usedBy != null)
                {
                    ShowMessage("That combo is already set for " + usedBy + ", so pick a different one.");
                    box.Text = string.IsNullOrEmpty(value) ? HotkeyBox.NoneText : value;
                    return;
                }
                if (hotkey != null && !owner.IsHotkeyFree(hotkey))
                {
                    if (mustBeFree)
                    {
                        ShowMessage("Another app already uses that combo, so pick a different one.");
                        box.Text = string.IsNullOrEmpty(value) ? HotkeyBox.NoneText : value;
                        return;
                    }
                    ShowMessage($"Another app also uses {hotkey}. It should still work, but that app may react to it too.");
                }
                value = hotkey?.ToString() ?? "";
                changed(value);
                UpdateDirty();
            };
            AddRow(panel, ref y, label, new FieldFrame(box));
        }

        // checked against the other rows, which the windows check can't see while the boxes have the keys paused
        private string HotkeyUsedBy(string combo, string except)
        {
            var rows = new[]
            {
                ("Save clip", draft.SaveHotkey), ("Open overlay", draft.OverlayHotkey), ("Record", draft.RecordHotkey),
                ("Screenshot", draft.ScreenshotHotkey), ("Instant Replay on/off", draft.ReplayHotkey), ("Microphone on/off", draft.MicHotkey),
            };
            foreach ((string name, string hotkey) in rows)
            {
                if (name != except && !string.IsNullOrEmpty(hotkey) && string.Equals(hotkey, combo, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }
            return null;
        }

        // missing: what to call a saved value that isn't in the list any more (an unplugged mic). without one, the first choice shows
        private FlatCombo NewCombo(Choice[] choices, object current, Action<object> changed, string missing = null)
        {
            var combo = new FlatCombo();
            int index = Array.FindIndex(choices, choice => Equals(choice.Value, current));
            if (index < 0 && missing != null && current != null)
            {
                // shows what's really in effect, and picking any real device then counts as a change
                choices = new[] { new Choice(missing, current) }.Concat(choices).ToArray();
                index = 0;
            }
            combo.Items.AddRange(choices.Cast<object>().ToArray());
            combo.SelectedIndex = index >= 0 ? index : 0;
            combo.SelectedIndexChanged += (_, __) =>
            {
                changed(((Choice)combo.SelectedItem).Value);
                UpdateDirty();
            };
            return combo;
        }

        private static Label NewLabel(string text, Point location, Size size, Color color, float fontSize)
        {
            return new Label
            {
                Text = text,
                Location = location,
                Size = size,
                ForeColor = color,
                Font = Ui.Text(fontSize),
                BackColor = Color.Transparent,
            };
        }

        // the overlay closes when focus leaves it, and a windows file dialog isn't one of its forms, so it's told first
        private bool ShowFileDialog(CommonDialog dialog)
        {
            dialogChanged(true);
            try
            {
                return dialog.ShowDialog(FindForm()) == DialogResult.OK;
            }
            finally
            {
                dialogChanged(false);
                FindForm()?.Activate();
            }
        }

        private void PickFolder(TextBox folder, string question, Action<string> changed)
        {
            dialogChanged(true);
            using (var dialog = new FolderBrowserDialog { SelectedPath = folder.Text, Description = question })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    changed(dialog.SelectedPath);
                    folder.Text = dialog.SelectedPath;
                    UpdateDirty();
                }
            }
            dialogChanged(false);
            FindForm()?.Activate();
        }

        private string RepeatedHotkey()
        {
            string[] hotkeys = { draft.SaveHotkey, draft.OverlayHotkey, draft.RecordHotkey, draft.ScreenshotHotkey, draft.ReplayHotkey, draft.MicHotkey };
            return hotkeys
                .Where(hotkey => !string.IsNullOrEmpty(hotkey))
                .GroupBy(hotkey => hotkey)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .FirstOrDefault();
        }

        private async void ApplyChanges()
        {
            if (!applyButton.Enabled)
            {
                return;
            }
            string repeated = RepeatedHotkey();
            if (repeated != null)
            {
                ShowMessage($"{repeated} is set for two things. Pick a different combo for one of them.");
                return;
            }

            SetBusy(true);
            ShowMessage(saved.NeedsObsRestart(draft) ? "Applying. Recording restarts for a few seconds..." : "Applying...");

            Settings next = draft.Clone();
            string failure = await Ui.RunSafely(ctx, () => ObsControl.Apply(ctx, next));

            SetBusy(false);
            if (IsDisposed)
            {
                return;
            }
            if (failure == null)
            {
                saved = Settings.Load(ctx);
                goxlrChanged = false;
                applied(saved);
                // a goxlr or device change can change which channels there are
                BuildLevelsTab();
                ShowMessage("Saved.");
            }
            else
            {
                // part of it may have been saved before the failure, so apply compares against what's on disk
                saved = Settings.Load(ctx);
                ShowMessage(failure);
            }
            UpdateDirty();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            busyChanged(value);
            UpdateDirty();
        }

        private void UpdateDirty()
        {
            if (applyButton == null)
            {
                return;
            }
            bool dirty = !draft.SameAs(saved) || goxlrChanged;
            applyButton.Enabled = dirty && !busy;
        }

        private void ShowMessage(string text)
        {
            messageLabel.Text = text;
        }
    }
}
