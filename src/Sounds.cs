using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Text;

namespace OBShadow
{
    // the sounds are made here at the chosen volume and saved as small wav files. obs loads them into memory
    // once, so playing one never touches the disk or waits on anything, even while a clip is being written
    public static class Sounds
    {
        public const string Classic = "classic";
        public const string Chime = "chime";
        public const string Click = "click";
        public const string Pop = "pop";
        public const string Soft = "soft";
        public const string Custom = "custom";

        private const int Rate = 44100;
        private const double Peak = 0.6;
        private const double MaxCustomSeconds = 4;

        public static string MicOnPath(Context ctx) => Path.Combine(ctx.AppDir, "mic-on.wav");
        public static string MicOffPath(Context ctx) => Path.Combine(ctx.AppDir, "mic-off.wav");
        public static string FailedPath(Context ctx) => Path.Combine(ctx.AppDir, "failed.wav");

        // off removes them, and the script and tray then stay quiet
        public static void Write(Context ctx, Settings settings)
        {
            Directory.CreateDirectory(ctx.AppDir);
            var files = new Dictionary<string, byte[]>
            {
                { ctx.SoundPath, settings.SaveSound ? Render(settings.SaveSoundName, settings.SaveSoundVolume, settings.CustomSoundPath) : null },
                { MicOnPath(ctx), settings.SaveSound ? Encode(Mono(Blip(660, 0.06, 0).Concat(990, 0.07, 0.07)), settings.SaveSoundVolume) : null },
                { MicOffPath(ctx), settings.SaveSound ? Encode(Mono(Blip(990, 0.06, 0).Concat(660, 0.07, 0.07)), settings.SaveSoundVolume) : null },
                { FailedPath(ctx), settings.SaveSound ? Encode(Mono(Buzz()), settings.SaveSoundVolume) : null },
            };
            foreach (KeyValuePair<string, byte[]> file in files)
            {
                if (file.Value == null)
                {
                    TryDelete(file.Key);
                    continue;
                }
                string temp = file.Key + ".tmp";
                File.WriteAllBytes(temp, file.Value);
                if (File.Exists(file.Key))
                {
                    File.Replace(temp, file.Key, null);
                }
                else
                {
                    File.Move(temp, file.Key);
                }
            }
        }

        // a custom file that can't be read falls back to the classic sound, so saving is never silent by surprise
        public static byte[] Render(string name, int volume, string customPath)
        {
            Clip clip;
            switch (name)
            {
                case Chime: clip = Mono(Blip(1046.5, 0.09, 0).Concat(1568, 0.22, 0.07)); break;
                case Click: clip = Mono(Tick()); break;
                case Pop: clip = Mono(Sweep(380, 950, 0.07)); break;
                case Soft: clip = Mono(Gentle()); break;
                case Custom: clip = ReadWav(TryRead(customPath)) ?? ClassicClip(); break;
                default: clip = ClassicClip(); break;
            }
            return Encode(clip, volume);
        }

        private static SoundPlayer previewPlayer;

        // for the settings preview, played in this process so it's heard straight away
        public static void Preview(string name, int volume, string customPath)
        {
            previewPlayer?.Stop();
            previewPlayer = new SoundPlayer(new MemoryStream(Render(name, volume, customPath)));
            previewPlayer.Play();
        }

        public static bool IsReadableWav(string path)
        {
            return ReadWav(TryRead(path)) != null;
        }

        private sealed class Clip
        {
            public int Rate;
            public int Channels;
            public float[] Samples;
        }

        private sealed class Tone
        {
            private readonly List<float> samples = new List<float>();

            public Tone Concat(double hz, double seconds, double startSeconds)
            {
                Tone next = Blip(hz, seconds, startSeconds);
                for (int i = 0; i < next.samples.Count; i++)
                {
                    int at = (int)(startSeconds * Rate) + i;
                    while (samples.Count <= at)
                    {
                        samples.Add(0);
                    }
                    samples[at] += next.samples[i];
                }
                return this;
            }

            public void Add(float sample) => samples.Add(sample);

            public float[] ToArray() => samples.ToArray();
        }

        // a sine note with a quick attack and a smooth decay, so it never clicks
        private static Tone Blip(double hz, double seconds, double startSeconds)
        {
            var tone = new Tone();
            int count = (int)(seconds * Rate);
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)Rate;
                double attack = Math.Min(1, t / 0.004);
                double decay = Math.Exp(-t / (seconds * 0.35));
                tone.Add((float)(Math.Sin(2 * Math.PI * hz * t) * attack * decay * Peak));
            }
            return tone;
        }

        private static Tone Tick()
        {
            var tone = new Tone();
            var random = new Random(7);
            int count = (int)(0.03 * Rate);
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)Rate;
                double decay = Math.Exp(-t / 0.004);
                double body = Math.Sin(2 * Math.PI * 2400 * t) * 0.8 + (random.NextDouble() * 2 - 1) * 0.2;
                tone.Add((float)(body * decay * Peak));
            }
            return tone;
        }

        private static Tone Sweep(double fromHz, double toHz, double seconds)
        {
            var tone = new Tone();
            int count = (int)(seconds * Rate);
            double phase = 0;
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)Rate;
                double hz = fromHz + (toHz - fromHz) * (t / seconds);
                phase += 2 * Math.PI * hz / Rate;
                double attack = Math.Min(1, t / 0.003);
                double decay = Math.Exp(-t / (seconds * 0.45));
                tone.Add((float)(Math.Sin(phase) * attack * decay * Peak));
            }
            return tone;
        }

        private static Tone Gentle()
        {
            var tone = new Tone();
            const double seconds = 0.18;
            int count = (int)(seconds * Rate);
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)Rate;
                double envelope = Math.Sin(Math.PI * t / seconds);
                double body = Math.Sin(2 * Math.PI * 660 * t) + 0.3 * Math.Sin(2 * Math.PI * 990 * t);
                tone.Add((float)(body / 1.3 * envelope * envelope * Peak * 0.8));
            }
            return tone;
        }

        // two low pulses for "that didn't work", like when instant replay is off
        private static Tone Buzz()
        {
            var tone = new Tone();
            for (int pulse = 0; pulse < 2; pulse++)
            {
                int count = (int)(0.09 * Rate);
                for (int i = 0; i < count; i++)
                {
                    double t = i / (double)Rate;
                    double envelope = Math.Sin(Math.PI * t / 0.09);
                    double body = Math.Sin(2 * Math.PI * 220 * t) + 0.25 * Math.Sin(2 * Math.PI * 440 * t);
                    tone.Add((float)(body / 1.25 * envelope * Peak));
                }
                for (int i = 0; i < (int)(0.05 * Rate); i++)
                {
                    tone.Add(0);
                }
            }
            return tone;
        }

        private static Clip Mono(Tone tone)
        {
            return new Clip { Rate = Rate, Channels = 1, Samples = tone.ToArray() };
        }

        private static Clip ClassicClip()
        {
            using (Stream input = typeof(Sounds).Assembly.GetManifestResourceStream("saved.wav"))
            using (var memory = new MemoryStream())
            {
                input.CopyTo(memory);
                return ReadWav(memory.ToArray());
            }
        }

        private static byte[] TryRead(string path)
        {
            try
            {
                return !string.IsNullOrEmpty(path) && File.Exists(path) && new FileInfo(path).Length < 32 * 1024 * 1024
                    ? File.ReadAllBytes(path)
                    : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                return null;
            }
        }

        // pcm 8, 16, 24 and 32 bit and 32 bit float, any rate and channel count. anything else gives null
        private static Clip ReadWav(byte[] data)
        {
            if (data == null || data.Length < 44 || Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "WAVE")
            {
                return null;
            }
            int format = 0, channels = 0, rate = 0, bits = 0;
            int offset = 12;
            while (offset + 8 <= data.Length)
            {
                string id = Encoding.ASCII.GetString(data, offset, 4);
                int size = BitConverter.ToInt32(data, offset + 4);
                int body = offset + 8;
                if (size < 0 || body + size > data.Length)
                {
                    size = data.Length - body;
                }
                if (id == "fmt " && size >= 16)
                {
                    format = BitConverter.ToInt16(data, body);
                    channels = BitConverter.ToInt16(data, body + 2);
                    rate = BitConverter.ToInt32(data, body + 4);
                    bits = BitConverter.ToInt16(data, body + 14);
                    if (format == unchecked((short)0xFFFE) && size >= 26)
                    {
                        format = BitConverter.ToInt16(data, body + 24);
                    }
                }
                else if (id == "data" && channels > 0 && rate > 0)
                {
                    return Decode(data, body, size, format, channels, rate, bits);
                }
                offset = body + size + (size & 1);
            }
            return null;
        }

        private static Clip Decode(byte[] data, int start, int size, int format, int channels, int rate, int bits)
        {
            int bytes = bits / 8;
            bool pcm = format == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32);
            bool floats = format == 3 && bits == 32;
            if ((!pcm && !floats) || channels > 8 || rate < 8000 || rate > 192000)
            {
                return null;
            }
            int frames = Math.Min(size / (bytes * channels), (int)(rate * MaxCustomSeconds));
            var samples = new float[frames * channels];
            for (int i = 0; i < samples.Length; i++)
            {
                int at = start + i * bytes;
                switch (bits)
                {
                    case 8: samples[i] = (data[at] - 128) / 128f; break;
                    case 16: samples[i] = BitConverter.ToInt16(data, at) / 32768f; break;
                    case 24: samples[i] = ((data[at] | data[at + 1] << 8 | (sbyte)data[at + 2] << 16)) / 8388608f; break;
                    default: samples[i] = floats ? BitConverter.ToSingle(data, at) : BitConverter.ToInt32(data, at) / 2147483648f; break;
                }
            }
            return frames == 0 ? null : new Clip { Rate = rate, Channels = channels, Samples = samples };
        }

        // volume is 0 to 100 and follows the ear: 50 sounds about half as loud
        private static byte[] Encode(Clip clip, int volume)
        {
            double gain = Math.Pow(Math.Max(0, Math.Min(100, volume)) / 100.0, 2);
            int dataSize = clip.Samples.Length * 2;
            using (var memory = new MemoryStream(44 + dataSize))
            using (var writer = new BinaryWriter(memory))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataSize);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)clip.Channels);
                writer.Write(clip.Rate);
                writer.Write(clip.Rate * clip.Channels * 2);
                writer.Write((short)(clip.Channels * 2));
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(dataSize);
                foreach (float sample in clip.Samples)
                {
                    double scaled = Math.Max(-1, Math.Min(1, sample * gain));
                    writer.Write((short)Math.Round(scaled * 32767));
                }
                writer.Flush();
                return memory.ToArray();
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }
    }
}
