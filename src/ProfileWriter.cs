using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OBShadow
{
    public static class ProfileWriter
    {
        private const string SceneName = "Clips";
        private const string GameSource = "Game";
        private const string DesktopSource = "Desktop";
        public const string DesktopAudioSource = "Desktop Audio";
        public const string MicSource = "Mic/Aux";
        private const string FallbackSaveHotkey = "Alt+F10";

        // with separate tracks, 1 is the mix, 2 is desktop, 3 is mic
        private const int SplitDesktopMixers = 3;
        private const int SplitMicMixers = 5;
        private const int SplitRecordTracks = 7;
        private const int SingleTrack = 1;
        private const int WindowPriorityExe = 2;

        // with a goxlr and separate tracks, 1 is the mix, then game, chat, music, system and mic, which is all six tracks obs has
        private const int MixTrack = 1;
        private const int GoXlrRecordTracks = 63;
        private static readonly string[] GoXlrTrackNames = { "Mix", "Game", "Chat", "Music", "System", "Mic" };
        private static readonly string[] SplitTrackNames = { "Mix", "Desktop", "Mic" };

        // obs bounds types: stretch fills the canvas, fit keeps the shape and adds black bars
        private const int BoundsFit = 2;

        public static void WriteProfile(Context ctx, Settings settings, EncoderChoice encoder, DisplayInfo canvas, GoXlrDevices goxlr)
        {
            Directory.CreateDirectory(ctx.ProfileDir);
            Directory.CreateDirectory(settings.ClipsDir);
            Directory.CreateDirectory(settings.RecordingsDir);
            string clips = settings.ClipsDir.Replace('\\', '/');
            // one track unless asked: windows players and the preview pick the first track they list, and with several
            // that came out as the mic alone on a real goxlr clip, even though the mix was flagged as the default
            int tracks = !settings.SeparateTracks ? SingleTrack : goxlr != null ? GoXlrRecordTracks : SplitRecordTracks;
            string[] names = goxlr != null && settings.SeparateTracks ? GoXlrTrackNames : SplitTrackNames;
            string trackLines = string.Join("\n", names.Select((name, i) => $"Track{i + 1}Bitrate=160\nTrack{i + 1}Name={name}"));
            int memoryMb = SystemInfo.ReplayMemoryMb(settings.ClipSeconds);
            Hotkey hotkey = Hotkey.Parse(settings.SaveHotkey) ?? Hotkey.Parse(FallbackSaveHotkey);
            OutputSize(canvas, settings.OutputHeight, MaxEncodeWidth(encoder), out int outputWidth, out int outputHeight);
            // hybrid survives a crash, but it flags every track as default so players pick the wrong one
            string format = settings.SeparateTracks ? "mp4" : "hybrid_mp4";

            string ini = $@"[General]
Name={Context.AppName}

[Output]
Mode=Advanced
FilenameFormatting=%CCYY-%MM-%DD %hh-%mm-%ss

[SimpleOutput]
FilePath={clips}
RecRBPrefix=Replay

[AdvOut]
Encoder={encoder.Id}
RecType=Standard
RecFilePath={clips}
RecFormat2={format}
RecUseRescale=false
RecTracks={tracks}
RecEncoder={encoder.Id}
RecAudioEncoder=ffmpeg_aac
RecRB=true
RecRBTime={settings.ClipSeconds}
RecRBSize={memoryMb}
{trackLines}

[Video]
BaseCX={canvas.Width}
BaseCY={canvas.Height}
OutputCX={outputWidth}
OutputCY={outputHeight}
FPSType=1
FPSInt={settings.Fps}
ScaleType=bicubic
ColorFormat=NV12
ColorSpace=709
ColorRange=Partial

[Audio]
SampleRate=48000
ChannelSetup=Stereo

[Hotkeys]
ReplayBuffer={hotkey.ToObsJson()}
".Replace("\r\n", "\n");

            File.WriteAllText(Path.Combine(ctx.ProfileDir, "basic.ini"), ini, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(ctx.ProfileDir, "recordEncoder.json"), new JavaScriptSerializer().Serialize(encoder.Settings));
        }

        public static void WriteCollection(Context ctx, Settings settings, DisplayInfo canvas, GoXlrDevices goxlr)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ctx.CollectionPath));

            bool captureGame = settings.Capture != Settings.CaptureDesktop;
            string desktopMonitor = captureGame ? SystemInfo.PrimaryDisplay().MonitorId : canvas.MonitorId;

            string desktopUuid = NewUuid();
            var sources = new List<object>();
            var items = new List<object> { SceneItem(1, DesktopSource, desktopUuid, canvas) };

            sources.Add(Source("monitor_capture", DesktopSource, desktopUuid, new Dictionary<string, object>
            {
                { "monitor_id", desktopMonitor },
                { "capture_cursor", true },
            }, 0));

            // desktop mode leaves the game source out completely so nothing can ever hook a game
            if (captureGame)
            {
                string gameUuid = NewUuid();
                sources.Add(Source("game_capture", GameSource, gameUuid, new Dictionary<string, object>
                {
                    { "capture_mode", "any_fullscreen" },
                    { "capture_cursor", true },
                    { "capture_overlays", false },
                    { "anti_cheat_hook", true },
                    { "allow_transparency", false },
                    // copy at most the recording's frame rate, not every frame a 300 fps game draws
                    { "limit_framerate", true },
                    { "capture_audio", false },
                }, 0));
                // starts as fit; the script switches 4:3 and 5:4 games to stretch once it sees the game's size
                items.Add(SceneItem(2, GameSource, gameUuid, canvas, BoundsFit));
            }

            // each goxlr channel is its own windows output, so each gets a capture, and all of them feed the mix;
            // their own tracks are only for editing, windows players and the preview can play the wrong one
            // the names stay clear of "Game" and "Desktop", the lua script finds those video sources by name
            if (goxlr != null)
            {
                bool split = settings.SeparateTracks;
                AddChannel(sources, items, canvas, settings, goxlr, "Game", MixTrack | (split ? Track(2) : 0));
                AddChannel(sources, items, canvas, settings, goxlr, "Chat", MixTrack | (split ? Track(3) : 0));
                AddChannel(sources, items, canvas, settings, goxlr, "Music", MixTrack | (split ? Track(4) : 0));
                AddChannel(sources, items, canvas, settings, goxlr, "System", MixTrack | (split ? Track(5) : 0));
                // obs has no seventh track, so the sampler is only in the mix
                AddChannel(sources, items, canvas, settings, goxlr, "Sample", MixTrack);
            }

            // one application capture per picked app, in place of desktop audio, on the tracks desktop audio would use
            if (settings.UsesAppLevels(goxlr))
            {
                foreach (LevelApp app in settings.LevelApps)
                {
                    string name = AppSource(app.Exe);
                    string uuid = NewUuid();
                    var source = Source("wasapi_process_output_capture", name, uuid, new Dictionary<string, object>
                    {
                        // obs' "title:class:exe" with only the exe, matched by exe, so it finds the app whatever its window says
                        { "window", "::" + app.Exe.Replace("#", "#22").Replace(":", "#3A") },
                        { "priority", WindowPriorityExe },
                    }, settings.SeparateTracks ? SplitDesktopMixers : SingleTrack);
                    source["filters"] = new object[] { LevelFilter(settings.LevelOf(AudioLevels.AppKey(app.Exe))) };
                    sources.Add(source);
                    items.Add(SceneItem(items.Count + 1, name, uuid, canvas));
                }
            }

            // the first item draws at the bottom so the game sits over the desktop
            sources.Insert(0, Source("scene", SceneName, NewUuid(), new Dictionary<string, object>
            {
                { "id_counter", items.Count },
                { "custom_size", false },
                { "items", items },
            }, 0));

            var collection = new Dictionary<string, object>
            {
                { "name", Context.AppName },
                { "sources", sources },
                { "groups", new object[0] },
                { "scene_order", new object[] { new Dictionary<string, object> { { "name", SceneName } } } },
                { "current_scene", SceneName },
                { "current_program_scene", SceneName },
                { "current_transition", "Fade" },
                { "transition_duration", 300 },
                { "transitions", new object[0] },
                { "quick_transitions", new object[0] },
                { "saved_projectors", new object[0] },
                { "preview_locked", false },
                { "scaling_enabled", false },
                { "scaling_level", 0 },
                { "scaling_off_x", 0.0 },
                { "scaling_off_y", 0.0 },
                { "modules", new Dictionary<string, object>
                    {
                        { "scripts-tool", new object[]
                            {
                                new Dictionary<string, object>
                                {
                                    { "path", ctx.ScriptPath.Replace('\\', '/') },
                                    { "settings", new Dictionary<string, object>
                                        {
                                            { "capture_game", captureGame },
                                            { "sort_by_game", settings.SortByGame },
                                            { "save_sound_hotkey", (Hotkey.Parse(settings.SaveHotkey) ?? Hotkey.Parse(FallbackSaveHotkey)).ToObsBindings() },
                                            { "recordings_dir", settings.RecordingsDir.Replace('\\', '/') },
                                            { "stretch_narrow", settings.StretchNarrowGames },
                                        }
                                    },
                                },
                            }
                        },
                    }
                },
                { "resolution", new Dictionary<string, object> { { "x", canvas.Width }, { "y", canvas.Height } } },
                { "version", 2 },
            };

            // with a goxlr the channel captures above already hear everything this would, twice over for system
            if (goxlr == null && !settings.UsesAppLevels(goxlr) && settings.DesktopDevice != Settings.DeviceOff)
            {
                var desktop = Source("wasapi_output_capture", DesktopAudioSource, NewUuid(), Device(settings.DesktopDevice), settings.SeparateTracks ? SplitDesktopMixers : SingleTrack);
                desktop["filters"] = new object[] { LevelFilter(settings.LevelOf(AudioLevels.Desktop)) };
                collection["DesktopAudioDevice1"] = desktop;
            }

            // always there and just muted, so the overlay can flip it without restarting obs
            // the lua script mutes output channel 3, which is this slot, so the mic toggle covers the mix track too
            var mic = Source("wasapi_input_capture", MicSource, NewUuid(), Device(MicDevice(settings, goxlr)), MicMixers(settings, goxlr));
            mic["muted"] = !settings.RecordMic;
            var micFilters = new List<object>();
            if (settings.NoiseSuppression != Settings.NoiseOff)
            {
                micFilters.Add(NoiseFilter(settings.NoiseSuppression));
            }
            // after noise suppression, so a boost doesn't hand it louder noise to clean up
            micFilters.Add(LevelFilter(settings.LevelOf(AudioLevels.Mic)));
            mic["filters"] = micFilters;
            collection["AuxAudioDevice1"] = mic;

            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            File.WriteAllText(ctx.CollectionPath, serializer.Serialize(collection));
        }

        public static void WriteAssets(Context ctx, Settings settings)
        {
            Directory.CreateDirectory(ctx.AppDir);
            CopyResource("obshadow.lua", ctx.ScriptPath);
            Sounds.Write(ctx, settings);
        }

        // hardware h.264 on nvidia, amd and intel stops at 4096 wide, so a 5120x1440 monitor would never start recording
        public static int MaxEncodeWidth(EncoderChoice encoder)
        {
            string id = encoder?.Id ?? "";
            bool hardwareH264 = id == "obs_nvenc_h264_tex" || id == "h264_texture_amf" || id == "obs_qsv11_v2";
            return hardwareH264 ? 4096 : 8192;
        }

        public static void OutputSize(DisplayInfo canvas, int height, int maxWidth, out int outputWidth, out int outputHeight)
        {
            if (height <= 0 || height >= canvas.Height)
            {
                outputWidth = canvas.Width;
                outputHeight = canvas.Height;
            }
            else
            {
                outputHeight = height;
                outputWidth = (int)Math.Round(canvas.Width * (double)height / canvas.Height);
            }
            if (outputWidth > maxWidth)
            {
                outputHeight = (int)Math.Round(outputHeight * (double)maxWidth / outputWidth);
                outputWidth = maxWidth;
            }
            outputWidth -= outputWidth % 2;
            outputHeight -= outputHeight % 2;
        }

        private static void CopyResource(string name, string target)
        {
            using (Stream input = typeof(ProfileWriter).Assembly.GetManifestResourceStream(name))
            using (Stream output = File.Create(target))
            {
                input.CopyTo(output);
            }
        }

        private static int Track(int number)
        {
            return 1 << (number - 1);
        }

        // "App cs2.exe". never just "Game" or "Desktop", the script finds those video sources by exact name
        public static string AppSource(string exe)
        {
            return "App " + exe;
        }

        public static string GoXlrSource(string channel)
        {
            return "GoXLR " + channel;
        }

        private static void AddChannel(List<object> sources, List<object> items, DisplayInfo canvas, Settings settings, GoXlrDevices goxlr, string channel, int mixers)
        {
            string deviceId = GoXlr.Id(goxlr, channel);
            if (string.IsNullOrEmpty(deviceId))
            {
                return;
            }
            string name = GoXlrSource(channel);
            string uuid = NewUuid();
            var source = Source("wasapi_output_capture", name, uuid, Device(deviceId), mixers);
            source["filters"] = new object[] { LevelFilter(settings.LevelOf(AudioLevels.GoXlrKey(channel))) };
            sources.Add(source);
            items.Add(SceneItem(items.Count + 1, name, uuid, canvas));
        }

        // every audio source gets one, even at 0 db, so the lua script can change it while obs runs
        private static Dictionary<string, object> LevelFilter(int db)
        {
            var settings = new Dictionary<string, object> { { "db", (double)db } };
            return Source("gain_filter", AudioLevels.FilterName, NewUuid(), settings, 0);
        }

        // windows' default mic on a goxlr is often the stream mix, which has everything in it, so default means chat mic there
        public static string MicDevice(Settings settings, GoXlrDevices goxlr)
        {
            bool useChatMic = goxlr != null && goxlr.ChatMicId != null && settings.MicDevice == Settings.DeviceDefault;
            return useChatMic ? goxlr.ChatMicId : settings.MicDevice;
        }

        private static int MicMixers(Settings settings, GoXlrDevices goxlr)
        {
            if (!settings.SeparateTracks)
            {
                return SingleTrack;
            }
            return goxlr != null ? MixTrack | Track(6) : SplitMicMixers;
        }

        private static string NewUuid()
        {
            return Guid.NewGuid().ToString();
        }

        private static Dictionary<string, object> Device(string id)
        {
            return new Dictionary<string, object> { { "device_id", id } };
        }

        private static Dictionary<string, object> Source(string id, string name, string uuid, Dictionary<string, object> settings, int mixers)
        {
            return new Dictionary<string, object>
            {
                { "name", name },
                { "uuid", uuid },
                { "id", id },
                { "versioned_id", id },
                { "settings", settings },
                { "mixers", mixers },
                { "sync", 0 },
                { "flags", 0 },
                { "volume", 1.0 },
                { "balance", 0.5 },
                { "enabled", true },
                { "muted", false },
                { "hotkeys", new Dictionary<string, object>() },
                { "monitoring_type", 0 },
                { "private_settings", new Dictionary<string, object>() },
            };
        }

        private static Dictionary<string, object> NoiseFilter(string method)
        {
            var settings = new Dictionary<string, object> { { "method", method } };
            Dictionary<string, object> filter = Source("noise_suppress_filter", "Noise Suppression", NewUuid(), settings, 0);
            filter["versioned_id"] = "noise_suppress_filter_v2";
            return filter;
        }

        // a game below the canvas size, like 1280x960 on a 1080p canvas, gets scaled up, and with no filter that comes out blurry
        private static Dictionary<string, object> SceneItem(int id, string name, string uuid, DisplayInfo canvas, int boundsType = BoundsFit)
        {
            return new Dictionary<string, object>
            {
                { "name", name },
                { "source_uuid", uuid },
                { "visible", true },
                { "locked", false },
                { "rot", 0.0 },
                { "align", 5 },
                { "bounds_type", boundsType },
                { "bounds_align", 0 },
                { "bounds_crop", false },
                { "crop_left", 0 },
                { "crop_top", 0 },
                { "crop_right", 0 },
                { "crop_bottom", 0 },
                { "id", id },
                { "group_item_backup", false },
                { "pos", Vector(0, 0) },
                { "scale", Vector(1, 1) },
                { "bounds", Vector(canvas.Width, canvas.Height) },
                // bicubic is obs' default: near lanczos for game footage, for less gpu time each frame
                { "scale_filter", "bicubic" },
                { "blend_method", "default" },
                { "blend_type", "normal" },
                { "private_settings", new Dictionary<string, object>() },
            };
        }

        private static Dictionary<string, object> Vector(double x, double y)
        {
            return new Dictionary<string, object> { { "x", x }, { "y", y } };
        }
    }
}
