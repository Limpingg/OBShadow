using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace OBShadow
{
    // one slider on the levels page: a channel, the obs source it turns up or down, and the windows device it listens to
    public sealed class LevelChannel
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Source { get; set; }
        public string DeviceId { get; set; }
        // set for an app's own slider, which is metered from that app's windows audio session instead of a device
        public string AppExe { get; set; }
    }

    // each audio source in obs gets a gain filter, which the lua script can change while obs keeps recording
    public static class AudioLevels
    {
        // obs' gain filter goes to +30, but past +20 everything clips anyway
        public const int MinDb = -30;
        public const int MaxDb = 20;
        public const string FilterName = "Level";
        public const string Mic = "mic";
        public const string Desktop = "desktop";

        public static readonly string[] GoXlrChannels = { "Game", "Chat", "Music", "System", "Sample" };

        public static int Clamp(int db)
        {
            return Math.Max(MinDb, Math.Min(MaxDb, db));
        }

        public static string AppKey(string exe)
        {
            return "app:" + exe.ToLowerInvariant();
        }

        public static string GoXlrKey(string channel)
        {
            return channel.ToLowerInvariant();
        }

        public static float Gain(int db)
        {
            return (float)Math.Pow(10, db / 20.0);
        }

        // only what these settings actually record, so every slider does something
        public static List<LevelChannel> Channels(Settings settings, GoXlrDevices goxlr)
        {
            var channels = new List<LevelChannel>();
            if (goxlr != null)
            {
                foreach (string channel in GoXlrChannels)
                {
                    string id = GoXlr.Id(goxlr, channel);
                    if (id != null)
                    {
                        channels.Add(new LevelChannel { Key = GoXlrKey(channel), Label = channel, Source = ProfileWriter.GoXlrSource(channel), DeviceId = id });
                    }
                }
            }
            else if (settings.UsesAppLevels(goxlr))
            {
                foreach (LevelApp app in settings.LevelApps)
                {
                    channels.Add(new LevelChannel { Key = AppKey(app.Exe), Label = app.Name, Source = ProfileWriter.AppSource(app.Exe), AppExe = app.Exe });
                }
            }
            else if (settings.DesktopDevice != Settings.DeviceOff)
            {
                channels.Add(new LevelChannel { Key = Desktop, Label = "Desktop audio", Source = ProfileWriter.DesktopAudioSource, DeviceId = Resolve(settings.DesktopDevice, true) });
            }
            channels.Add(new LevelChannel { Key = Mic, Label = "Microphone", Source = ProfileWriter.MicSource, DeviceId = Resolve(ProfileWriter.MicDevice(settings, goxlr), false) });
            return channels;
        }

        // obs keeps its own copy of each level and loads it at launch, so a change made while obs
        // was closed would be lost. the script reads this file once obs has loaded, and on every levels command.
        // every source obs might have is listed, the script skips the ones it doesn't have
        public static void WriteFile(Context ctx, Settings settings)
        {
            var lines = new List<string>();
            foreach (string channel in GoXlrChannels)
            {
                lines.Add(settings.LevelOf(GoXlrKey(channel)) + "|" + ProfileWriter.GoXlrSource(channel));
            }
            lines.Add(settings.LevelOf(Desktop) + "|" + ProfileWriter.DesktopAudioSource);
            foreach (LevelApp app in settings.LevelApps ?? new List<LevelApp>())
            {
                lines.Add(settings.LevelOf(AppKey(app.Exe)) + "|" + ProfileWriter.AppSource(app.Exe));
            }
            lines.Add(settings.LevelOf(Mic) + "|" + ProfileWriter.MicSource);

            Directory.CreateDirectory(ctx.AppDir);
            string temp = ctx.LevelsPath + ".tmp";
            File.WriteAllText(temp, string.Join("\n", lines) + "\n");
            if (File.Exists(ctx.LevelsPath))
            {
                File.Delete(ctx.LevelsPath);
            }
            File.Move(temp, ctx.LevelsPath);
        }

        private static string Resolve(string id, bool output)
        {
            return id == Settings.DeviceDefault ? AudioDevices.DefaultId(output) : id;
        }
    }

    // how loud a device is right now, read from windows' own peak meter, nothing gets recorded
    public sealed class LevelMeter : IDisposable
    {
        private const int AllContexts = 23;

        private AudioDevices.IDevice device;
        private IMeter meter;

        public LevelMeter(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId))
            {
                return;
            }
            try
            {
                device = AudioDevices.Open(deviceId);
                Guid iid = typeof(IMeter).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, AllContexts, IntPtr.Zero, out object instance));
                meter = (IMeter)instance;
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException || e is ArgumentException)
            {
                meter = null;
            }
        }

        // 0 to 1, where 1 is full scale. an unplugged device just reads 0
        public float Peak()
        {
            try
            {
                return meter != null && meter.GetPeakValue(out float value) == 0 ? value : 0;
            }
            catch (COMException)
            {
                return 0;
            }
        }

        public void Dispose()
        {
            if (meter != null)
            {
                Marshal.ReleaseComObject(meter);
                meter = null;
            }
            if (device != null)
            {
                Marshal.ReleaseComObject(device);
                device = null;
            }
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMeter
        {
            [PreserveSig]
            int GetPeakValue(out float peak);
        }
    }
}
