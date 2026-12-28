using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBShadow
{
    // stays in the tray, listens for the overlay hotkey and watches obs
    public sealed class Companion : ApplicationContext
    {
        private const string MutexName = @"Local\OBShadow.Companion";
        private const string QuitEventName = @"Local\OBShadow.Quit";
        private const int OverlayHotkeyId = 1;
        private const int TestHotkeyId = 2;
        private const int RecordHotkeyId = 3;
        private const int ScreenshotHotkeyId = 4;
        private const int ReplayHotkeyId = 5;
        private const int MicHotkeyId = 6;
        private const int WmHotkey = 0x0312;
        private const int QuitWaitMs = 5000;
        private const int SaveDelayMs = 300;
        private const int FirstUpdateCheckSeconds = 60;
        private static readonly TimeSpan UpdateCheckEvery = TimeSpan.FromHours(24);

        private readonly Context ctx;
        private readonly NotifyIcon tray;
        private readonly HotkeyWindow window;
        private readonly System.Windows.Forms.Timer timer;
        private readonly EventWaitHandle quitEvent;
        private readonly Icon iconOn = MakeIcon(Color.FromArgb(235, 64, 64));
        private readonly Icon iconOff = MakeIcon(Color.FromArgb(120, 120, 128));

        private readonly HashSet<string> takenHotkeys = new HashSet<string>();

        private OverlayForm overlay;
        private Settings draft;
        private int checkedReplayObsId;
        private int checkedMicObsId;
        private DateTime nextUpdateCheck = DateTime.UtcNow.AddSeconds(FirstUpdateCheckSeconds);
        private bool checkingUpdate;
        private ToolStripMenuItem updateItem;

        // set once a check finds a newer release, the settings page and tray menu both read it
        public UpdateInfo AvailableUpdate { get; private set; }
        public event Action UpdateFound;

        public Uploader Uploads { get; }

        public Companion(Context ctx)
        {
            this.ctx = ctx;
            quitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, QuitEventName);

            window = new HotkeyWindow(OnHotkey);
            tray = new NotifyIcon { Icon = iconOff, Text = Context.AppName, Visible = true };
            tray.ContextMenuStrip = BuildMenu();
            tray.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ToggleOverlay();
                }
            };

            RegisterHotkeys();

            // the menu above is the first real control, so the ui context exists from here on
            Uploads = new Uploader(ctx);
            Uploads.Changed += OnUploadChanged;

            Updater.CleanUp(ctx);

            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (_, __) => Tick();
            timer.Start();
        }

        public static int Run(Context ctx, bool atLogin)
        {
            using (var mutex = new Mutex(true, MutexName, out bool first))
            {
                if (!first)
                {
                    return 0;
                }
                using (var companion = new Companion(ctx))
                {
                    if (atLogin)
                    {
                        companion.StartObsAtLogin();
                    }
                    Application.Run(companion);
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        // left off stays off across a reboot, so obs only starts if recording is meant to be on
        public void StartObsAtLogin()
        {
            Task.Run(() =>
            {
                try
                {
                    if (Settings.Load(ctx).ReplayEnabled && !Obs.IsRunning(ctx))
                    {
                        Setup.StartObs(ctx, Obs.FindRoot(ctx));
                    }
                }
                catch (Exception e)
                {
                    ctx.Log(e.ToString());
                    tray.ShowBalloonTip(5000, Context.AppName, "OBS didn't start, so nothing is recording. Press the overlay hotkey to try again.", ToolTipIcon.Warning);
                }
            });
        }

        public static bool IsRunning()
        {
            return Mutex.TryOpenExisting(MutexName, out Mutex mutex) && Dispose(mutex);
        }

        public static void EnsureRunning(Context ctx)
        {
            if (!IsRunning() && File.Exists(ctx.InstalledExe))
            {
                // run from my own folder or the helper locks whatever folder setup ran from
                Process.Start(new ProcessStartInfo(ctx.InstalledExe, "--tray")
                {
                    UseShellExecute = true,
                    WorkingDirectory = ctx.AppDir,
                })?.Dispose();
            }
        }

        // setup has to overwrite my exe, so it asks the running one to get out of the way
        public static void RequestQuit()
        {
            if (!EventWaitHandle.TryOpenExisting(QuitEventName, out EventWaitHandle quit))
            {
                return;
            }
            using (quit)
            {
                quit.Set();
            }
            Stopwatch wait = Stopwatch.StartNew();
            while (IsRunning() && wait.ElapsedMilliseconds < QuitWaitMs)
            {
                Thread.Sleep(100);
            }
        }

        public void ToggleOverlay()
        {
            if (overlay != null)
            {
                overlay.CloseIfIdle();
                return;
            }
            draft = draft ?? Settings.Load(ctx);
            overlay = new OverlayForm(ctx, draft, this);
            // closing the form skips the box's leave event, so the hotkey comes back here too
            overlay.FormClosed += (_, __) =>
            {
                overlay = null;
                RegisterHotkeys();
            };
            overlay.Show();
        }

        // windows swallows a registered combo, so a hotkey box couldn't see it otherwise
        public void PauseHotkeys(bool paused)
        {
            if (paused)
            {
                UnregisterHotkeys();
            }
            else
            {
                RegisterHotkeys();
            }
        }

        public bool HotkeyIsTaken(string hotkey)
        {
            return takenHotkeys.Contains(hotkey);
        }

        // tells the overlay if another app already owns the combo
        public bool IsHotkeyFree(Hotkey hotkey)
        {
            if (!RegisterHotKey(window.Handle, TestHotkeyId, hotkey.Modifiers, hotkey.VirtualKey))
            {
                return false;
            }
            UnregisterHotKey(window.Handle, TestHotkeyId);
            return true;
        }

        public void OnApplied(Settings saved)
        {
            draft = null;
            RegisterHotkeys();
        }

        public void SaveClip()
        {
            overlay?.CloseIfIdle();
            Task.Run(async () =>
            {
                // the game needs focus back first so the clip gets sorted under it
                await Task.Delay(SaveDelayMs);
                if (!ObsControl.Send(ctx, ObsControl.Save))
                {
                    tray.ShowBalloonTip(3000, Context.AppName, "Couldn't save a clip because OBS isn't recording on the OBShadow profile.", ToolTipIcon.Warning);
                }
            });
        }

        public void ToggleRecording()
        {
            bool starting = !ObsControl.ReadStatus(ctx).Recording;
            if (starting)
            {
                overlay?.CloseIfIdle();
            }
            RunAfterFocus(starting ? SaveDelayMs : 0, () => ObsControl.ToggleRecording(ctx));
        }

        public void TakeScreenshot()
        {
            overlay?.CloseIfIdle();
            RunAfterFocus(SaveDelayMs, () => ObsControl.TakeScreenshot(ctx));
        }

        public void OpenClips()
        {
            overlay?.CloseIfIdle();
            string folder = Settings.Load(ctx).ClipsDir;
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)
            {
                tray.ShowBalloonTip(5000, Context.AppName, $"Couldn't open {folder}. Is the drive plugged in?", ToolTipIcon.Warning);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                tray.Visible = false;
                tray.Dispose();
                UnregisterHotkeys();
                window.DestroyHandle();
                quitEvent.Dispose();
                iconOn.Dispose();
                iconOff.Dispose();
            }
            base.Dispose(disposing);
        }

        private static bool Dispose(IDisposable item)
        {
            item.Dispose();
            return true;
        }

        private ContextMenuStrip BuildMenu()
        {
            // same glyphs as the overlay, so each action looks the same wherever it shows up
            var menu = new ContextMenuStrip();
            int size = (int)Math.Round(16 * menu.DeviceDpi / 96F);
            menu.ImageScalingSize = new Size(size, size);
            Color ink = SystemColors.MenuText;
            menu.Items.Add("Open overlay", Ui.IconImage(Icons.Overlay, size, ink), (_, __) => ToggleOverlay());
            menu.Items.Add("Save clip", Ui.IconImage(Icons.Save, size, ink), (_, __) => SaveClip());
            menu.Items.Add("Open clips", Ui.IconImage(Icons.Folder, size, ink), (_, __) => OpenClips());
            menu.Items.Add(new ToolStripSeparator());
            updateItem = new ToolStripMenuItem("Update", Ui.IconImage(Icons.Upload, size, ink), (_, __) => InstallUpdateFromMenu()) { Visible = false };
            menu.Items.Add(updateItem);
            menu.Items.Add("Set up or remove...", Ui.IconImage(Icons.Setup, size, ink), (_, __) => OpenSetupWindow());
            menu.Items.Add("Quit", Ui.IconImage(Icons.Power, size, ink), (_, __) => QuitAll());
            return menu;
        }

        // null when it's already the newest, otherwise a message safe to show
        public Task<string> CheckForUpdate()
        {
            // a check already on its way answers this one too, so "Check now" never reports early
            if (updateCheck == null || updateCheck.IsCompleted)
            {
                updateCheck = RunUpdateCheck();
            }
            return updateCheck;
        }

        private Task<string> updateCheck;

        private async Task<string> RunUpdateCheck()
        {
            checkingUpdate = true;
            UpdateInfo found = null;
            string failure = await Ui.RunSafely(ctx, () => found = Updater.Check());
            checkingUpdate = false;
            // offline at login shouldn't mean waiting a whole day for the next look
            nextUpdateCheck = DateTime.UtcNow + (failure == null ? UpdateCheckEvery : TimeSpan.FromHours(1));
            if (failure == null && found != null)
            {
                bool isNew = AvailableUpdate == null || AvailableUpdate.Version != found.Version;
                AvailableUpdate = found;
                updateItem.Text = "Update to " + found.Version.ToString(3);
                updateItem.Visible = true;
                UpdateFound?.Invoke();
                if (isNew && overlay == null)
                {
                    tray.ShowBalloonTip(5000, Context.AppName, $"Version {found.Version.ToString(3)} is out. Right-click this icon and pick Update, or update from Settings.", ToolTipIcon.Info);
                }
            }
            return failure;
        }

        // the new version's setup window takes over from here, so this tray app gets out of its way
        public async Task<string> InstallUpdate(Action<string> progress)
        {
            UpdateInfo update = AvailableUpdate;
            if (update == null)
            {
                return "There's no update to install.";
            }
            if (ObsControl.ReadStatus(ctx).Recording)
            {
                return "Stop recording first, updating restarts OBS.";
            }
            SynchronizationContext ui = SynchronizationContext.Current;
            string failure = await Ui.RunSafely(ctx, () => Updater.Install(ctx, update, line => ui.Post(_ => progress(line), null)));
            if (failure == null)
            {
                overlay?.Close();
                ExitThread();
            }
            return failure;
        }

        private async void InstallUpdateFromMenu()
        {
            string failure = await InstallUpdate(_ => { });
            if (failure != null)
            {
                tray.ShowBalloonTip(5000, Context.AppName, failure, ToolTipIcon.Warning);
            }
        }

        private void OpenSetupWindow()
        {
            if (File.Exists(ctx.InstalledExe))
            {
                Process.Start(new ProcessStartInfo(ctx.InstalledExe) { UseShellExecute = true })?.Dispose();
            }
        }

        private void QuitAll()
        {
            if (Obs.IsRunning(ctx))
            {
                ObsControl.Send(ctx, ObsControl.Quit);
            }
            overlay?.Close();
            ExitThread();
        }

        private void RegisterHotkeys()
        {
            UnregisterHotkeys();
            takenHotkeys.Clear();
            Settings settings = Settings.Load(ctx);

            Hotkey overlayKey = Hotkey.Parse(settings.OverlayHotkey);
            if (overlayKey == null || !RegisterHotKey(window.Handle, OverlayHotkeyId, overlayKey.Modifiers, overlayKey.VirtualKey))
            {
                tray.ShowBalloonTip(5000, Context.AppName, "The overlay hotkey is taken by another app. Open the overlay from this tray icon to change it.", ToolTipIcon.Warning);
            }
            RegisterOptional(RecordHotkeyId, settings.RecordHotkey);
            RegisterOptional(ScreenshotHotkeyId, settings.ScreenshotHotkey);
            RegisterOptional(ReplayHotkeyId, settings.ReplayHotkey);
            RegisterOptional(MicHotkeyId, settings.MicHotkey);
        }

        // these stay quiet at login, the overlay shows which ones another app got first
        private void RegisterOptional(int id, string combo)
        {
            Hotkey hotkey = Hotkey.Parse(combo);
            if (hotkey != null && !RegisterHotKey(window.Handle, id, hotkey.Modifiers, hotkey.VirtualKey))
            {
                takenHotkeys.Add(combo);
            }
        }

        // windows keeps the old combo if the same id registers twice, so these always clear first
        private void UnregisterHotkeys()
        {
            foreach (int id in new[] { OverlayHotkeyId, RecordHotkeyId, ScreenshotHotkeyId, ReplayHotkeyId, MicHotkeyId })
            {
                UnregisterHotKey(window.Handle, id);
            }
        }

        private void OnHotkey(int id)
        {
            switch (id)
            {
                case OverlayHotkeyId:
                    ToggleOverlay();
                    break;
                case RecordHotkeyId:
                    ToggleRecording();
                    break;
                case ScreenshotHotkeyId:
                    TakeScreenshot();
                    break;
                case ReplayHotkeyId:
                    ToggleReplayFromHotkey();
                    break;
                case MicHotkeyId:
                    ToggleMicFromHotkey();
                    break;
            }
        }

        private void ToggleReplayFromHotkey()
        {
            bool on = !Settings.Load(ctx).ReplayEnabled;
            RunAfterFocus(0, () =>
            {
                ObsControl.SetReplay(ctx, on);
                PlayToggleSound();
            });
        }

        private void ToggleMicFromHotkey()
        {
            bool on = !Settings.Load(ctx).RecordMic;
            RunAfterFocus(0, () =>
            {
                ObsControl.SetMic(ctx, on);
                PlayToggleSound();
            });
        }

        // there's nothing on screen in game, so a sound is the only way to know it worked
        private void PlayToggleSound()
        {
            if (Settings.Load(ctx).SaveSound && File.Exists(ctx.SoundPath))
            {
                using (var player = new SoundPlayer(ctx.SoundPath))
                {
                    player.Play();
                }
            }
        }

        private void RunAfterFocus(int delayMs, Action work)
        {
            Task.Run(async () =>
            {
                // the game needs focus back first so it gets sorted under the right name
                await Task.Delay(delayMs);
                try
                {
                    work();
                }
                catch (SetupException e)
                {
                    ctx.Log(e.Message);
                    tray.ShowBalloonTip(5000, Context.AppName, e.Message, ToolTipIcon.Warning);
                }
                catch (Exception e)
                {
                    ctx.Log(e.ToString());
                    tray.ShowBalloonTip(5000, Context.AppName, "Something went wrong: " + e.Message, ToolTipIcon.Warning);
                }
            });
        }

        private void OnUploadChanged(UploadJob job)
        {
            if (job.State == UploadState.Done && overlay == null)
            {
                tray.ShowBalloonTip(5000, Context.AppName, "Your upload is ready. Open the overlay to copy the link.", ToolTipIcon.Info);
            }
        }

        private void Tick()
        {
            if (quitEvent.WaitOne(0))
            {
                overlay?.Close();
                ExitThread();
                return;
            }

            ObsStatus status = ObsControl.ReadStatus(ctx);
            tray.Icon = status.Replay || status.Recording ? iconOn : iconOff;
            string text = status.Recording ? "Recording" : status.Replay ? "Instant Replay on" : status.ObsRunning ? "Instant Replay off" : "OBS isn't running";
            tray.Text = Truncate(Context.AppName + ": " + text);

            EnforceReplayOff(status);
            EnforceMic(status);
            WarnIfDiskLow();

            if (DateTime.UtcNow >= nextUpdateCheck && !checkingUpdate)
            {
                nextUpdateCheck = DateTime.UtcNow + UpdateCheckEvery;
                if (Settings.Load(ctx).CheckUpdates)
                {
                    _ = CheckForUpdate();
                }
            }
        }

        // a full drive makes saving fail with no sign in game, so a warning comes first. checked once a minute
        private void WarnIfDiskLow()
        {
            if (DateTime.UtcNow < nextDiskCheck)
            {
                return;
            }
            nextDiskCheck = DateTime.UtcNow.AddMinutes(1);
            try
            {
                string folder = Settings.Load(ctx).ClipsDir;
                string root = Path.GetPathRoot(folder);
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\") || !Directory.Exists(root))
                {
                    return;
                }
                long freeGb = new DriveInfo(root).AvailableFreeSpace / 1073741824L;
                if (freeGb >= LowDiskGb)
                {
                    diskWarned = false;
                    return;
                }
                if (!diskWarned)
                {
                    diskWarned = true;
                    tray.ShowBalloonTip(8000, Context.AppName, $"Only {freeGb} GB left on {root.TrimEnd('\\')}. Clips may stop saving. Free up space or pick another folder in Settings.", ToolTipIcon.Warning);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
            }
        }

        private const int LowDiskGb = 5;
        private DateTime nextDiskCheck;
        private bool diskWarned;

        // obs always starts its buffer at login, so i turn it back off if the user left it off
        private void EnforceReplayOff(ObsStatus status)
        {
            if (!status.ScriptRunning || !status.Replay)
            {
                return;
            }
            int id = Obs.ProcessId(ctx);
            if (id == checkedReplayObsId)
            {
                return;
            }
            checkedReplayObsId = id;
            if (!Settings.Load(ctx).ReplayEnabled)
            {
                Task.Run(() => ObsControl.Send(ctx, ObsControl.Stop));
            }
        }

        // the mic can be flipped while obs is closed, and obs reopens the way it last saved it
        private void EnforceMic(ObsStatus status)
        {
            if (!status.ScriptRunning || status.Mic == null)
            {
                return;
            }
            int id = Obs.ProcessId(ctx);
            if (id == checkedMicObsId)
            {
                return;
            }
            checkedMicObsId = id;
            bool on = Settings.Load(ctx).RecordMic;
            if (status.Mic != on)
            {
                Task.Run(() => ObsControl.Send(ctx, on ? ObsControl.MicOn : ObsControl.MicOff));
            }
        }

        private static string Truncate(string text)
        {
            return text.Length <= 63 ? text : text.Substring(0, 63);
        }

        private static Icon MakeIcon(Color dot)
        {
            using (var bitmap = new Bitmap(32, 32))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var ring = new SolidBrush(Color.FromArgb(39, 39, 42)))
            using (var fill = new SolidBrush(dot))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillEllipse(ring, 1, 1, 30, 30);
                graphics.FillEllipse(fill, 8, 8, 16, 16);
                return Icon.FromHandle(bitmap.GetHicon());
            }
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        private sealed class HotkeyWindow : NativeWindow
        {
            private readonly Action<int> pressed;

            public HotkeyWindow(Action<int> pressed)
            {
                this.pressed = pressed;
                CreateHandle(new CreateParams());
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == WmHotkey)
                {
                    pressed(message.WParam.ToInt32());
                }
                base.WndProc(ref message);
            }
        }
    }
}
