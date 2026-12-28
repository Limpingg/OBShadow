using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace OBShadow
{
    public sealed class Settings
    {
        public const string CaptureGame = "game";
        public const string CaptureDesktop = "desktop";
        public const string DeviceDefault = "default";
        public const string DeviceOff = "off";
        public const string NoiseOff = "off";
        public const string NoiseRnnoise = "rnnoise";
        public const string NoiseSpeex = "speex";

        public int ClipSeconds { get; set; } = 120;
        public string SaveHotkey { get; set; } = "Alt+F10";
        public string OverlayHotkey { get; set; } = "Alt+X";
        public string RecordHotkey { get; set; } = "Alt+F9";
        public string ScreenshotHotkey { get; set; } = "Alt+F1";
        public string ReplayHotkey { get; set; } = "Alt+Shift+F10";
        public string MicHotkey { get; set; } = "Ctrl+Alt+M";
        public string ClipsDir { get; set; }
        public string RecordingsDir { get; set; }
        public bool SaveSound { get; set; } = true;
        public string SaveSoundName { get; set; } = Sounds.Classic;
        public int SaveSoundVolume { get; set; } = 70;
        public string CustomSoundPath { get; set; } = "";

        public const string NotifyAll = "all";
        public const string NotifyProblems = "problems";
        public const string NotifyOff = "off";
        public string Notifications { get; set; } = NotifyAll;
        public bool SortByGame { get; set; } = true;

        public string Capture { get; set; } = CaptureGame;
        public string MonitorId { get; set; } = "";
        public int Quality { get; set; } = 20;
        public int Fps { get; set; } = 60;
        public int OutputHeight { get; set; } = 0;
        public string Codec { get; set; } = "h264";

        // for stretched resolutions like 1280x960 on a 16:9 monitor, so clips look like the game did
        // 4:3, 5:4 and 16:10 games fill the frame, widescreen ones never stretch. a new name so everyone starts on:
        // the old all-or-nothing StretchGame defaulted off because it distorted widescreen games
        public bool StretchNarrowGames { get; set; } = true;

        public bool RecordMic { get; set; } = true;
        public string MicDevice { get; set; } = DeviceDefault;
        public string NoiseSuppression { get; set; } = NoiseOff;
        public string DesktopDevice { get; set; } = DeviceDefault;
        public bool SeparateTracks { get; set; }

        // records every goxlr channel instead of one default output, plus a track each when SeparateTracks is on
        public bool GoXlrTracks { get; set; }

        // without a goxlr: record only the apps picked here, each with its own level, in place of all desktop audio.
        // windows 10 2004 and later. desktop audio would hear the same apps again, so it's left out while this is on
        public bool AppLevels { get; set; }
        public List<LevelApp> LevelApps { get; set; } = new List<LevelApp>();

        public bool UsesAppLevels(GoXlrDevices goxlr)
        {
            return goxlr == null && AppLevels && LevelApps != null && LevelApps.Count > 0 && SystemInfo.HasAppAudioCapture();
        }

        // db up or down per channel, keyed like AudioLevels.Mic or "game"; missing means 0
        public Dictionary<string, int> Levels { get; set; } = new Dictionary<string, int>();

        public bool StartAtLogin { get; set; } = true;
        // off by default: an admin obs loads its script and config from folders the user can write to,
        // so anything running as the user could use them to get admin without a uac prompt
        public bool RunAsAdmin { get; set; } = false;
        public bool GameBarOff { get; set; } = true;

        // once a day the tray asks github whether a newer release is out. it never installs on its own
        public bool CheckUpdates { get; set; } = true;

        public bool ReplayEnabled { get; set; } = true;
        public bool KappaNoticeSeen { get; set; }

        public static Settings Load(Context ctx)
        {
            Settings settings = null;
            bool busy = false;
            for (int attempt = 0; attempt < 10 && settings == null; attempt++)
            {
                try
                {
                    settings = File.Exists(ctx.SettingsPath)
                        ? new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(ctx.SettingsPath)) ?? new Settings()
                        : new Settings();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // another part of the app, or a virus scanner, has it open right now
                    busy = true;
                    System.Threading.Thread.Sleep(50);
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                {
                    // damaged, say by a power cut mid-save. defaults beat never opening again
                    ctx.Log("settings.json couldn't be read, using defaults: " + e.Message);
                    settings = new Settings();
                }
            }
            if (settings == null)
            {
                // the real file is still there, so these stand-in defaults must never be saved over it
                ctx.Log("settings.json stayed locked, using defaults for now" + (busy ? "" : "."));
                settings = new Settings { readFailed = true };
            }
            if (string.IsNullOrEmpty(settings.ClipsDir))
            {
                settings.ClipsDir = ctx.ClipsDir;
            }
            if (string.IsNullOrEmpty(settings.RecordingsDir))
            {
                settings.RecordingsDir = ctx.RecordingsDir;
            }
            return settings;
        }

        private bool readFailed;

        // a stand-in from a locked file, which has to be loaded again before anything is saved
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool ReadFailed => readFailed;

        public void Save(Context ctx)
        {
            if (readFailed)
            {
                throw new IOException("Your settings file couldn't be read just now, so it wasn't overwritten. Try again in a moment.");
            }
            Directory.CreateDirectory(ctx.AppDir);
            // written beside it and swapped in, so a crash mid-save leaves the old file, not half a new one
            string temp = ctx.SettingsPath + ".tmp";
            File.WriteAllText(temp, ToJson());
            if (File.Exists(ctx.SettingsPath))
            {
                File.Replace(temp, ctx.SettingsPath, null);
            }
            else
            {
                File.Move(temp, ctx.SettingsPath);
            }
        }

        public Settings Clone()
        {
            return new JavaScriptSerializer().Deserialize<Settings>(ToJson());
        }

        public string ToJson()
        {
            return new JavaScriptSerializer().Serialize(this);
        }

        public int LevelOf(string key)
        {
            return Levels != null && Levels.TryGetValue(key, out int db) ? AudioLevels.Clamp(db) : 0;
        }

        public void SetLevel(string key, int db)
        {
            if (Levels == null)
            {
                Levels = new Dictionary<string, int>();
            }
            Levels[key] = AudioLevels.Clamp(db);
        }

        // these save the moment they change, so they never count as unapplied
        public void CopyLiveValues(Settings from)
        {
            ReplayEnabled = from.ReplayEnabled;
            RecordMic = from.RecordMic;
            KappaNoticeSeen = from.KappaNoticeSeen;
            Levels = new Dictionary<string, int>(from.Levels ?? new Dictionary<string, int>());
        }

        public bool SameAs(Settings other)
        {
            Settings a = Clone();
            a.CopyLiveValues(other);
            return a.ToJson() == other.ToJson();
        }

        // anything obs only reads at launch, the helper owns the other hotkeys so those don't need a restart
        public bool NeedsObsRestart(Settings other)
        {
            Settings a = Clone();
            Settings b = other.Clone();
            a.CopyLiveValues(b);
            a.StartAtLogin = b.StartAtLogin;
            a.GameBarOff = b.GameBarOff;
            a.CheckUpdates = b.CheckUpdates;
            a.Notifications = b.Notifications;
            a.SaveSound = b.SaveSound;
            a.SaveSoundName = b.SaveSoundName;
            a.SaveSoundVolume = b.SaveSoundVolume;
            a.CustomSoundPath = b.CustomSoundPath;
            a.OverlayHotkey = b.OverlayHotkey;
            a.RecordHotkey = b.RecordHotkey;
            a.ScreenshotHotkey = b.ScreenshotHotkey;
            a.ReplayHotkey = b.ReplayHotkey;
            a.MicHotkey = b.MicHotkey;
            // picking apps or flipping the switch with none picked changes nothing obs records
            if (!a.UsesAppLevels(null) && !b.UsesAppLevels(null))
            {
                a.AppLevels = b.AppLevels;
                a.LevelApps = b.LevelApps;
            }
            return a.ToJson() != b.ToJson();
        }
    }

    // one app with its own slider: the exe obs listens to, and the name shown for it
    public sealed class LevelApp
    {
        public string Exe { get; set; }
        public string Name { get; set; }
    }
}
