using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace OBShadow
{
    public static class Setup
    {
        private const string ReplayStartedLine = "==== Replay Buffer Start";
        private const int ObsCloseTimeoutMs = 20000;
        private const int ReplayWaitMs = 45000;

        private static readonly string[][] UserIniKeys =
        {
            new[] { "General", "FirstRun" },
            new[] { "General", "ConfirmOnExit" },
            new[] { "BasicWindow", "SysTrayEnabled" },
            new[] { "Basic", "Profile" },
            new[] { "Basic", "ProfileDir" },
            new[] { "Basic", "SceneCollection" },
            new[] { "Basic", "SceneCollectionFile" },
        };

        public static string Install(Context ctx, Func<string, bool> confirm)
        {
            bool obsWasRunning = Obs.IsRunning(ctx);
            try
            {
                return InstallCore(ctx, confirm);
            }
            finally
            {
                // setup quits the tray first. whether this worked, failed or was cancelled, the hotkeys come back
                if (!ctx.IsSandbox && IsInstalled(ctx))
                {
                    Companion.EnsureRunning(ctx);
                }
                // a failed update shouldn't leave nothing recording: obs comes back on whatever profile is on disk
                if (!ctx.IsSandbox && obsWasRunning && !Obs.IsRunning(ctx))
                {
                    try
                    {
                        string root = Obs.FindRoot(ctx);
                        if (root != null)
                        {
                            StartObs(ctx, root);
                        }
                    }
                    catch (Exception e)
                    {
                        ctx.Log("Restarting OBS after a failed setup failed: " + e);
                    }
                }
            }
        }

        private static string InstallCore(Context ctx, Func<string, bool> confirm)
        {
            Directory.CreateDirectory(ctx.AppDir);
            State state = State.Load(ctx);
            bool firstSetup = !File.Exists(ctx.SettingsPath);
            Settings settings = Settings.Load(ctx);

            // a goxlr splits sound across several windows outputs, so every channel gets recorded from the start
            if (firstSetup && GoXlr.Find() != null)
            {
                settings.GoXlrTracks = true;
                ctx.Report("Found a GoXLR, so Game, Chat, Music, System and your mic all get recorded");
            }

            // opening a bluetooth headset's mic flips it into call mode, and then the game sounds like a phone call
            if (firstSetup && UsesHandsFreeMic())
            {
                settings.RecordMic = false;
                ctx.Report("Your mic is a Bluetooth headset, so mic recording starts off. Turning it on makes Bluetooth headsets switch to lower-quality call audio. Turn it on from the overlay if you want it.");
            }


            ctx.Report("Checking OBS");
            bool closeObs = AskToCloseObs(ctx, confirm);

            if (ctx.IsSandbox)
            {
                if (closeObs && !Obs.Close(ctx, ObsCloseTimeoutMs))
                {
                    throw new SetupException("OBS didn't close.");
                }
            }
            else
            {
                Companion.RequestQuit();
                // admin is only for installing obs and its startup task. an update or a second run usually needs neither
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                string installed = Obs.FindInstalledRoot();
                bool needsAdmin = settings.RunAsAdmin || !ObsInstaller.IsReady()
                    || !StartupTask.Matches(sid, installed, settings.RunAsAdmin);
                if (needsAdmin)
                {
                    ctx.Report("Waiting for admin approval (installing OBS can take a minute)");
                    Elevated.Request(ctx, Elevated.ModeSetup, closeObs, settings);
                }
                else if (closeObs && !Obs.Close(ctx, ObsCloseTimeoutMs))
                {
                    throw new SetupException("OBS didn't close. Close it yourself and run this again.");
                }
            }

            string root = Obs.FindRoot(ctx);
            if (root == null)
            {
                throw new SetupException("Couldn't find OBS after installing it.");
            }
            state.ObsExe = Obs.ExePath(root);
            state.Save(ctx);

            ctx.Report("Backing up your OBS settings");
            BackUpConfig(ctx, state);

            ctx.Report("Checking your graphics card");
            DetectEncoder(ctx, state, root);
            // first time only: pick recording settings that suit this pc. later runs keep what the user chose
            if (firstSetup)
            {
                TuningResult tuned = Tuning.Apply(settings, state);
                ctx.Report("Found " + tuned.Hardware);
                ctx.Report("Picked " + tuned.Picked + ". Change any of it in Settings.");
            }

            ctx.Report("Creating the OBS profile");
            // a folder on an unplugged drive would stop setup with a confusing error. this run records to
            // Videos instead, and the saved choice stays so it's used again once the drive is back
            Settings recording = settings.Clone();
            recording.ClipsDir = UsableFolder(ctx, settings.ClipsDir, ctx.ClipsDir, "clips");
            recording.RecordingsDir = UsableFolder(ctx, settings.RecordingsDir, ctx.RecordingsDir, "recordings");
            WriteObsConfig(ctx, recording, state, root);
            state.ProfileWritten = true;
            UpdateUserIni(ctx, state);
            settings.Save(ctx);
            state.Save(ctx);

            if (!ctx.IsSandbox)
            {
                ctx.Report("Applying Windows settings");
                if (settings.GameBarOff)
                {
                    WindowsTweaks.TurnOffGameBar(state);
                }
                WindowsTweaks.SetGpuPreference(state, state.ObsExe);
                state.Save(ctx);
                InstallApp(ctx, settings);
            }

            ctx.Report("Starting OBS");
            DateTime startedUtc = DateTime.UtcNow;
            StartObs(ctx, root);
            WaitForReplayBuffer(ctx, startedUtc);

            if (!ctx.IsSandbox)
            {
                Companion.EnsureRunning(ctx);
            }

            string message = $"Done. Press {settings.SaveHotkey} to save a clip and {settings.OverlayHotkey} for settings. Clips go to {recording.ClipsDir}. OBS runs hidden by the clock, you don't need to open it.";
            if (state.EncoderBrand == Encoders.BrandNvidia)
            {
                // both would record the same game, costing fps twice and fighting over the same hotkeys
                message += " If NVIDIA's own Instant Replay is on, turn it off in the NVIDIA app so two recorders aren't running.";
            }
            ctx.Report(message);
            return message;
        }

        // finishWithoutAdmin: the uninstaller deletes the app either way, so a declined prompt still cleans up what it can
        public static string Remove(Context ctx, Func<string, bool> confirm, bool finishWithoutAdmin = false)
        {
            State state = State.Load(ctx);
            Settings settings = Settings.Load(ctx);
            bool closeObs = AskToCloseObs(ctx, confirm);

            if (ctx.IsSandbox)
            {
                if (closeObs && !Obs.Close(ctx, ObsCloseTimeoutMs))
                {
                    throw new SetupException("OBS didn't close.");
                }
            }
            else
            {
                ctx.Report("Waiting for admin approval");
                try
                {
                    Elevated.Request(ctx, Elevated.ModeRemove, closeObs, settings);
                }
                catch (SetupException e) when (finishWithoutAdmin)
                {
                    ctx.Log("Removing without admin: " + e.Message);
                    // obs would write its files back as it exits and undo the restore, so it has to close first
                    if (closeObs && !Obs.Close(ctx, ObsCloseTimeoutMs))
                    {
                        throw new SetupException("OBS didn't close. Close it yourself and run remove again.");
                    }
                }
                Companion.RequestQuit();
                WindowsTweaks.RestoreGameBar(state);
                WindowsTweaks.RestoreGpuPreference(state);
                WindowsTweaks.SetTrayAtLogin(ctx.InstalledExe, false);
                WindowsTweaks.DeleteStartMenuShortcut();
            }

            ctx.Report("Removing the OBS profile");
            RestoreUserIni(ctx, state);
            if (state.ProfileWritten)
            {
                DeleteProfile(ctx);
            }
            // settings.json stays, so a reinstall keeps your folders, hotkeys and choices
            foreach (string file in new[] { ctx.ScriptPath, ctx.SoundPath, ctx.StatePath, ctx.StatusPath, ctx.CommandPath })
            {
                DeleteFile(file);
            }
            if (!ctx.IsSandbox)
            {
                DeleteInstalledExe(ctx);
            }

            string message = "Removed. Your clips, OBS itself and your other profiles were left alone.";
            ctx.Report(message);
            return message;
        }

        public static bool IsInstalled(Context ctx)
        {
            return File.Exists(ctx.StatePath);
        }

        public static void WriteObsConfig(Context ctx, Settings settings, State state, string root)
        {
            if (string.IsNullOrEmpty(state.EncoderBrand))
            {
                DetectEncoder(ctx, state, root);
            }
            EncoderChoice encoder = Encoders.Build(state.EncoderBrand, state.SupportsHevc, state.SupportsAv1, settings.Codec, settings.Quality);
            ctx.Log("Encoder " + encoder.Id);
            DisplayInfo canvas = SystemInfo.CanvasFor(settings);
            GoXlrDevices goxlr = settings.GoXlrTracks ? GoXlr.Find() : null;
            state.ProfileGoXlr = goxlr != null;
            if (settings.GoXlrTracks)
            {
                // unplugged or renamed channels shouldn't leave clips silent, so this falls back to normal desktop audio
                ctx.Log(goxlr != null ? "GoXLR tracks on" : "GoXLR tracks are on but no GoXLR was found, using normal desktop audio");
            }
            ProfileWriter.WriteAssets(ctx, settings);
            ProfileWriter.WriteProfile(ctx, settings, encoder, canvas, goxlr);
            ProfileWriter.WriteCollection(ctx, settings, canvas, goxlr);
            AudioLevels.WriteFile(ctx, settings);
        }

        // nobody's there to answer obs's safe mode question at login, so a leftover marker would stop recording
        public static void ClearCrashMarker(Context ctx)
        {
            string folder = Path.Combine(ctx.ConfigDir, ".sentinel");
            if (Obs.IsRunning(ctx) || !Directory.Exists(folder))
            {
                return;
            }
            foreach (string file in Directory.GetFiles(folder, "run_*"))
            {
                try
                {
                    File.Delete(file);
                    ctx.Log("OBS didn't shut down cleanly last time, skipping its safe mode question");
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    ctx.Log("Couldn't clear the crash marker: " + e.Message);
                }
            }
        }

        public static void StartObs(Context ctx, string root)
        {
            ClearCrashMarker(ctx);
            if (ctx.IsSandbox)
            {
                string exe = Obs.ExePath(root);
                Process.Start(new ProcessStartInfo(exe, "--portable --disable-updater --multi " + Obs.LaunchArgs)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exe),
                })?.Dispose();
                return;
            }
            if (!StartupTask.Start())
            {
                throw new SetupException("OBS didn't start. It will start next time you log in.");
            }
            Obs.ForgetProcess();
        }

        // i only call it done once obs itself logs that the buffer is running
        public static void WaitForReplayBuffer(Context ctx, DateTime startedUtc)
        {
            string logs = Path.Combine(ctx.ConfigDir, "logs");
            Stopwatch timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < ReplayWaitMs)
            {
                Thread.Sleep(1000);
                if (!Directory.Exists(logs))
                {
                    continue;
                }
                // only a log this obs created: the one that just quit already says the buffer started
                FileInfo latest = new DirectoryInfo(logs).GetFiles("*.txt")
                    .Where(f => f.CreationTimeUtc >= startedUtc.AddSeconds(-1))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (latest != null && ReadShared(latest.FullName).Contains(ReplayStartedLine))
                {
                    return;
                }
            }
            throw new SetupException($"OBS opened but the replay buffer didn't start. The log is in {logs}.");
        }

        private static void DetectEncoder(Context ctx, State state, string root)
        {
            EncoderSupport support = Encoders.Detect(root, ctx);
            state.EncoderBrand = support.Brand;
            state.SupportsHevc = support.Hevc;
            state.SupportsAv1 = support.Av1;
            state.Save(ctx);
            ctx.Report(support.Brand == Encoders.BrandCpu
                ? "Your graphics card can't record video (or its driver is too old), so recording uses the processor. That can lower game fps. Updating your graphics driver and clicking Set up again may fix it."
                : "Recording with your " + BrandName(support.Brand) + " graphics card");
        }

        private static string BrandName(string brand)
        {
            switch (brand)
            {
                case "nvidia": return "NVIDIA";
                case "amd": return "AMD";
                case "intel": return "Intel";
                default: return brand;
            }
        }

        private static bool UsesHandsFreeMic()
        {
            string id = AudioDevices.DefaultId(false);
            AudioDevice mic = AudioDevices.Microphones().FirstOrDefault(d => d.Id == id);
            return mic?.Name != null && mic.Name.IndexOf("Hands-Free", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // the drive or network share the folder lives on is there
        public static bool FolderAvailable(string folder)
        {
            string root = string.IsNullOrEmpty(folder) ? null : Path.GetPathRoot(folder);
            if (root == null)
            {
                return false;
            }
            if (!root.StartsWith(@"\\"))
            {
                return Directory.Exists(root);
            }
            // a sleeping nas can take its whole network timeout to answer, so it gets a few seconds
            var probe = System.Threading.Tasks.Task.Run(() => Directory.Exists(root));
            return probe.Wait(3000) && probe.Result;
        }

        private static string UsableFolder(Context ctx, string folder, string fallback, string what)
        {
            if (FolderAvailable(folder))
            {
                return folder;
            }
            ctx.Report($"{folder} isn't available (was a drive unplugged?), so {what} go to {fallback} for now. Change this in Settings > Clips.");
            return fallback;
        }

        // the one-liner runs from a temp folder that gets deleted, so i keep my own copy
        private static void InstallApp(Context ctx, Settings settings)
        {
            string current = Assembly.GetEntryAssembly().Location;
            if (!string.Equals(current, ctx.InstalledExe, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(current, ctx.InstalledExe, true);
            }
            WindowsTweaks.SetTrayAtLogin(ctx.InstalledExe, settings.StartAtLogin);
            WindowsTweaks.CreateStartMenuShortcut(ctx.InstalledExe);
            Installer.UpdateListedVersion();
        }

        // a running exe can't delete itself so cmd does it a moment after i exit
        private static void DeleteInstalledExe(Context ctx)
        {
            string current = Assembly.GetEntryAssembly().Location;
            if (!string.Equals(current, ctx.InstalledExe, StringComparison.OrdinalIgnoreCase))
            {
                DeleteFile(ctx.InstalledExe);
                return;
            }
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 4 127.0.0.1 >nul & del \"{ctx.InstalledExe}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
        }

        private static bool AskToCloseObs(Context ctx, Func<string, bool> confirm)
        {
            if (!Obs.IsRunning(ctx))
            {
                return false;
            }
            if (!confirm("OBS is open and has to close for this. Close it now?"))
            {
                throw new SetupException("Close OBS and run this again. Nothing was changed.", cancelled: true);
            }
            return true;
        }

        private static void BackUpConfig(Context ctx, State state)
        {
            if (!string.IsNullOrEmpty(state.BackupDir) || !Directory.Exists(ctx.ConfigDir))
            {
                return;
            }

            string target = Path.Combine(ctx.AppDir, "backup", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(target);
            CopyFolder(Path.Combine(ctx.ConfigDir, "basic"), Path.Combine(target, "basic"));
            foreach (string file in new[] { "user.ini", "global.ini" })
            {
                string source = Path.Combine(ctx.ConfigDir, file);
                if (File.Exists(source))
                {
                    File.Copy(source, Path.Combine(target, file));
                }
            }
            state.BackupDir = target;
            state.Save(ctx);
        }

        private static void CopyFolder(string source, string target)
        {
            if (!Directory.Exists(source))
            {
                return;
            }
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
            foreach (string folder in Directory.GetDirectories(source))
            {
                CopyFolder(folder, Path.Combine(target, Path.GetFileName(folder)));
            }
        }

        private static void UpdateUserIni(Context ctx, State state)
        {
            var ini = new IniFile(ctx.UserIniPath);
            foreach (string[] key in UserIniKeys)
            {
                string stateKey = key[0] + "|" + key[1];
                if (!state.UserIni.ContainsKey(stateKey))
                {
                    state.UserIni[stateKey] = ini.Get(key[0], key[1]);
                }
            }

            ini.Set("General", "FirstRun", "true");
            ini.Set("General", "ConfirmOnExit", "false");
            ini.Set("BasicWindow", "SysTrayEnabled", "true");
            ini.Set("Basic", "Profile", Context.AppName);
            ini.Set("Basic", "ProfileDir", Context.AppName);
            ini.Set("Basic", "SceneCollection", Context.AppName);
            ini.Set("Basic", "SceneCollectionFile", Context.AppName);
            ini.Save();
        }

        private static void RestoreUserIni(Context ctx, State state)
        {
            if (state.UserIni.Count == 0 || !File.Exists(ctx.UserIniPath))
            {
                return;
            }
            var ini = new IniFile(ctx.UserIniPath);
            foreach (var entry in state.UserIni)
            {
                string[] parts = entry.Key.Split('|');
                if (entry.Value == null)
                {
                    ini.Remove(parts[0], parts[1]);
                }
                else
                {
                    ini.Set(parts[0], parts[1], entry.Value);
                }
            }
            ini.Save();
        }

        private static void DeleteProfile(Context ctx)
        {
            if (Directory.Exists(ctx.ProfileDir))
            {
                Directory.Delete(ctx.ProfileDir, true);
            }
            DeleteFile(ctx.CollectionPath);
            DeleteFile(ctx.CollectionPath + ".bak");
        }

        private static void DeleteFile(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static string ReadShared(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (IOException)
            {
                return "";
            }
        }
    }
}
