using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
        private volatile int checkedReplayObsId;
        private volatile int checkedMicObsId;
        private volatile bool stoppingReplay;
        private volatile bool settingMic;
        private bool installing;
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
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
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
                    Notify("OBS didn't start, so nothing is recording. Press the overlay hotkey to try again.", ToolTipIcon.Warning, Notice.Problem);
                }
            });
        }

        public static bool IsRunning()
        {
            try
            {
                return Mutex.TryOpenExisting(MutexName, out Mutex mutex) && Dispose(mutex);
            }
            catch (UnauthorizedAccessException)
            {
                // a tray started elevated locks its mutex to admins, but it's still running
                return true;
            }
        }

        private static bool IsElevated()
        {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
            {
                return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
        }

        public static void EnsureRunning(Context ctx)
        {
            if (!IsRunning() && File.Exists(ctx.InstalledExe))
            {
                // an elevated setup would hand its admin rights to the tray, which then locks a normal one out,
                // so it starts through the login task, which runs as the plain user
                if (IsElevated() && StartupTask.StartTray())
                {
                    return;
                }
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
            EventWaitHandle quit;
            try
            {
                if (!EventWaitHandle.TryOpenExisting(QuitEventName, out quit))
                {
                    return;
                }
            }
            catch (UnauthorizedAccessException)
            {
                throw new SetupException("OBShadow is running as administrator, so this can't close it. Quit it from its tray icon, or sign out and back in, then try again.");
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
                if (overlay.HiddenForGame)
                {
                    overlay.ShowAgain();
                }
                else if (!overlay.InFront)
                {
                    overlay.BringBack();
                }
                else
                {
                    overlay.CloseIfIdle();
                }
                return;
            }
            if (draft == null || draft.ReadFailed)
            {
                draft = Settings.Load(ctx);
            }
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

        // the open settings keep editing the same draft, which matches what was just saved, so it stays
        public void OnApplied(Settings saved)
        {
            RegisterHotkeys();
        }

        public void SaveClip()
        {
            overlay?.CloseIfIdle();
            Task.Run(async () =>
            {
                // the game needs focus back first so the clip gets sorted under it
                await Task.Delay(SaveDelayMs);
                try
                {
                    if (!ObsControl.Send(ctx, ObsControl.Save))
                    {
                        Notify("Couldn't save a clip because OBS isn't recording on the OBShadow profile.", ToolTipIcon.Warning, Notice.Problem);
                    }
                }
                catch (Exception e)
                {
                    ctx.Log(e.ToString());
                    Notify("Couldn't save a clip: " + e.Message, ToolTipIcon.Warning, Notice.Problem);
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
                Notify($"Couldn't open {folder}. Is the drive plugged in?", ToolTipIcon.Warning, Notice.Direct);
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
                    Notify($"Version {found.Version.ToString(3)} is out. Right-click this icon and pick Update, or update from Settings.", ToolTipIcon.Info, Notice.Info);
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
            // the tray menu and the settings button share this, and two downloads would fight over one file
            if (installing)
            {
                return "The update is already installing.";
            }
            installing = true;
            SynchronizationContext ui = SynchronizationContext.Current;
            string failure = await Ui.RunSafely(ctx, () => Updater.Install(ctx, update, line => ui.Post(_ => progress(line), null)));
            installing = false;
            if (failure == null)
            {
                overlay?.Close();
                ExitThread();
            }
            return failure;
        }

        private async void InstallUpdateFromMenu()
        {
            if (installing)
            {
                return;
            }
            updateItem.Enabled = false;
            string label = updateItem.Text;
            updateItem.Text = "Updating...";
            string failure = await InstallUpdate(_ => { });
            if (failure != null)
            {
                updateItem.Text = label;
                updateItem.Enabled = true;
                Notify(failure, ToolTipIcon.Warning, Notice.Direct);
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
            string overlayProblem = null;
            if (overlayKey == null)
            {
                overlayProblem = "The overlay hotkey isn't valid. Open the overlay from this tray icon to set a new one.";
            }
            else if (!RegisterHotKey(window.Handle, OverlayHotkeyId, overlayKey.Modifiers, overlayKey.VirtualKey))
            {
                takenHotkeys.Add(settings.OverlayHotkey);
                overlayProblem = "The overlay hotkey is taken by another app. Open the overlay from this tray icon to change it.";
            }
            // said once per combo, not on every overlay close or apply
            if (overlayProblem != null && warnedOverlayCombo != settings.OverlayHotkey)
            {
                Notify(overlayProblem, ToolTipIcon.Warning, Notice.Problem);
            }
            warnedOverlayCombo = overlayProblem != null ? settings.OverlayHotkey : null;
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

        private string warnedOverlayCombo;

        // flips what obs is really doing, which can differ from what was saved if obs stopped the buffer itself
        private void ToggleReplayFromHotkey()
        {
            ObsStatus status = ObsControl.ReadStatus(ctx);
            bool on = status.ObsRunning && status.ScriptRunning ? !status.Replay : !Settings.Load(ctx).ReplayEnabled;
            RunAfterFocus(0, () =>
            {
                ObsControl.SetReplay(ctx, on);
                PlayToggleSound(on);
            });
        }

        private void ToggleMicFromHotkey()
        {
            ObsStatus status = ObsControl.ReadStatus(ctx);
            bool on = status.ScriptRunning && status.Mic != null ? !status.Mic.Value : !Settings.Load(ctx).RecordMic;
            RunAfterFocus(0, () =>
            {
                ObsControl.SetMic(ctx, on);
                PlayToggleSound(on);
            });
        }

        // there's nothing on screen in game, so a sound is the only way to know it worked
        // rising for on, falling for off, read into memory so it plays at once
        private void PlayToggleSound(bool on)
        {
            string path = on ? Sounds.MicOnPath(ctx) : Sounds.MicOffPath(ctx);
            try
            {
                if (!File.Exists(path))
                {
                    return;
                }
                toggleSound?.Stop();
                toggleSound = new SoundPlayer(new MemoryStream(File.ReadAllBytes(path)));
                toggleSound.Play();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
            {
            }
        }

        private SoundPlayer toggleSound;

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
                    Notify(e.Message, ToolTipIcon.Warning, Notice.Problem);
                }
                catch (Exception e)
                {
                    ctx.Log(e.ToString());
                    Notify("Something went wrong: " + e.Message, ToolTipIcon.Warning, Notice.Problem);
                }
            });
        }

        private void OnUploadChanged(UploadJob job)
        {
            if (job.State == UploadState.Done && overlay == null)
            {
                Notify("Your upload is ready. Open the overlay to copy the link.", ToolTipIcon.Info, Notice.Info);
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
            WarnIfGameNotCaptured(status);
            ReportUpdateResult();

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
                // a network drive can hang for its whole timeout when the nas sleeps, which would freeze the tray
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\") || new DriveInfo(root).DriveType == DriveType.Network || !Directory.Exists(root))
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
                    Notify($"Only {freeGb} GB left on {root.TrimEnd('\\')}. Clips may stop saving. Free up space or pick another folder in Settings.", ToolTipIcon.Warning, Notice.Problem);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
            }
        }

        private enum Notice
        {
            // news, like an update or a finished upload
            Info,
            // something that stops clips from working
            Problem,
            // the answer to something the user just clicked, so it always shows
            Direct,
        }

        // every tray message goes through here, so the Notifications setting covers all of them.
        // it can be called from any thread
        private void Notify(string text, ToolTipIcon icon, Notice kind)
        {
            string level = Settings.Load(ctx).Notifications;
            if (kind != Notice.Direct && (level == Settings.NotifyOff || (level == Settings.NotifyProblems && kind == Notice.Info)))
            {
                ctx.Log("Notification not shown: " + text);
                return;
            }
            if (ui != null && SynchronizationContext.Current != ui)
            {
                ui.Post(_ => tray.ShowBalloonTip(6000, Context.AppName, text, icon), null);
            }
            else
            {
                tray.ShowBalloonTip(6000, Context.AppName, text, icon);
            }
        }

        private SynchronizationContext ui;

        // a quiet update leaves a note. the new tray is started before that note is written, so it looks for a
        // couple of minutes after starting: one file check a second, nothing more
        private void ReportUpdateResult()
        {
            if (updateResultChecked || DateTime.UtcNow - startedUtc > TimeSpan.FromMinutes(2))
            {
                return;
            }
            string path = Updater.ResultPath(ctx);
            if (!File.Exists(path))
            {
                return;
            }
            updateResultChecked = true;
            string[] lines;
            try
            {
                lines = File.ReadAllText(path).Split('\n');
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return;
            }
            string version = lines.Length > 1 ? lines[1] : "";
            string detail = lines.Length > 2 ? lines[2].Trim() : "";
            switch (lines[0].Trim())
            {
                case "ok":
                    Notify($"Updated to {version}. See what's new in Settings > General.", ToolTipIcon.Info, Notice.Info);
                    break;
                case "cancelled":
                    Notify("The update was cancelled, so you're still on the version you had.", ToolTipIcon.Info, Notice.Problem);
                    break;
                default:
                    Notify($"The update to {version} didn't finish: {detail} Your current version still works.", ToolTipIcon.Warning, Notice.Problem);
                    break;
            }
        }

        private readonly DateTime startedUtc = DateTime.UtcNow;
        private bool updateResultChecked;

        // game capture shows the desktop when it can't hook a game, which looks like it's working until a clip is
        // opened. a game folder app filling the screen for 20 seconds with nothing hooked means it couldn't
        private void WarnIfGameNotCaptured(ObsStatus status)
        {
            if (DateTime.UtcNow < nextCaptureCheck)
            {
                return;
            }
            nextCaptureCheck = DateTime.UtcNow.AddSeconds(5);
            int pid = 0;
            if (status.ScriptRunning && status.Replay && string.IsNullOrEmpty(status.Game)
                && Settings.Load(ctx).Capture == Settings.CaptureGame)
            {
                pid = SystemInfo.FullscreenForegroundProcess();
            }
            string path = pid != 0 ? AudioApps.ImagePath(pid) : null;
            if (path == null || !LooksLikeGame(path))
            {
                unhookedPid = 0;
                return;
            }
            if (pid != unhookedPid)
            {
                unhookedPid = pid;
                unhookedSinceUtc = DateTime.UtcNow;
                return;
            }
            if (DateTime.UtcNow - unhookedSinceUtc < TimeSpan.FromSeconds(20) || !warnedGames.Add(Path.GetFileName(path).ToLowerInvariant()))
            {
                return;
            }
            string name = AudioApps.NameOf(pid) ?? Path.GetFileNameWithoutExtension(path);
            Notify($"Game capture couldn't hook {name}, so clips show your desktop instead. If this keeps happening, switch to Desktop capture in Settings > Video.", ToolTipIcon.Warning, Notice.Problem);
        }

        private static readonly string[] GameFolders =
        {
            @"\steamapps\common\", @"\epic games\", @"\riot games\", @"\xboxgames\", @"\ea games\",
            @"\ubisoft game launcher\games\", @"\gog galaxy\games\", @"\battle.net\", @"\respawn\",
        };

        // launchers sit in the same folders but game capture never hooks them, so they'd warn for nothing
        private static readonly HashSet<string> Launchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "battle.net.exe", "epicgameslauncher.exe", "riotclientservices.exe", "riotclientux.exe", "riotclientuxrender.exe",
            "eadesktop.exe", "upc.exe", "galaxyclient.exe", "steamwebhelper.exe",
        };

        private static bool LooksLikeGame(string path)
        {
            if (Launchers.Contains(Path.GetFileName(path)))
            {
                return false;
            }
            string lower = path.ToLowerInvariant();
            return GameFolders.Any(folder => lower.Contains(folder));
        }

        private DateTime nextCaptureCheck;
        private int unhookedPid;
        private DateTime unhookedSinceUtc;
        private readonly HashSet<string> warnedGames = new HashSet<string>();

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
            if (Settings.Load(ctx).ReplayEnabled)
            {
                checkedReplayObsId = id;
                return;
            }
            // only marked done once the stop went through, so a failed send is tried again next second
            if (stoppingReplay)
            {
                return;
            }
            stoppingReplay = true;
            Task.Run(() =>
            {
                try
                {
                    if (ObsControl.Send(ctx, ObsControl.Stop))
                    {
                        checkedReplayObsId = id;
                    }
                }
                catch (Exception e)
                {
                    ctx.Log("Stopping the replay buffer failed: " + e.Message);
                }
                finally
                {
                    stoppingReplay = false;
                }
            });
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
            bool on = Settings.Load(ctx).RecordMic;
            if (status.Mic == on)
            {
                checkedMicObsId = id;
                return;
            }
            if (settingMic)
            {
                return;
            }
            settingMic = true;
            Task.Run(() =>
            {
                try
                {
                    if (ObsControl.Send(ctx, on ? ObsControl.MicOn : ObsControl.MicOff))
                    {
                        checkedMicObsId = id;
                    }
                }
                catch (Exception e)
                {
                    ctx.Log("Setting the mic failed: " + e.Message);
                }
                finally
                {
                    settingMic = false;
                }
            });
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
