using System;
using System.Collections.Generic;
using System.Linq;

namespace OBShadow
{
    public sealed class TuningResult
    {
        public string Hardware { get; set; }
        public string Picked { get; set; }
    }

    // picks recording settings from what the pc has, so games stay smooth and clips still look good.
    // it only touches recording settings, never which cpu cores or priority obs runs at (that's the user's, e.g. process lasso)
    public static class Tuning
    {
        private const int HighQuality = 20;
        private const int MediumQuality = 24;

        public static TuningResult Apply(Settings settings, State state)
        {
            string gpu = SystemInfo.MainGpuName() ?? "your graphics card";
            string cpu = SystemInfo.CpuName() ?? Environment.ProcessorCount + " threads";
            int memoryGb = SystemInfo.TotalMemoryGb();
            DisplayInfo main = SystemInfo.AllDisplays().FirstOrDefault(d => d.IsPrimary);
            int mainHeight = main?.Height ?? 1080;
            bool cpuEncoder = state.EncoderBrand == Encoders.BrandCpu || string.IsNullOrEmpty(state.EncoderBrand);
            bool strongGpu = !cpuEncoder && IsStrong(gpu);

            // the encoder: the graphics card's own video chip when there is one, it barely touches game fps
            settings.Codec = cpuEncoder ? Encoders.CodecCpu : Encoders.CodecH264;

            // resolution: 1440p is sharp for clips; past that only file size and gpu time grow.
            // older cards stay at 1080p, and the processor encoder at 720p so it doesn't fight the game for cpu
            int target = cpuEncoder ? 720 : strongGpu ? 1440 : 1080;
            settings.OutputHeight = target >= mainHeight ? 0 : target;

            // 60 fps is smooth to watch and half the work of 120. the processor encoder drops to 30
            settings.Fps = cpuEncoder ? 30 : 60;

            // quality only changes file size on a graphics card, so it stays high there
            settings.Quality = cpuEncoder ? MediumQuality : HighQuality;

            // the replay sits in memory the whole time, so less memory means a shorter replay
            settings.ClipSeconds = memoryGb > 0 && memoryGb <= 12 ? 60 : 120;

            // rnnoise costs a few percent of a core all the time, too much on a small cpu
            if (settings.NoiseSuppression == Settings.NoiseRnnoise && Environment.ProcessorCount <= 4)
            {
                settings.NoiseSuppression = Settings.NoiseSpeex;
            }

            var hardware = new List<string> { gpu, cpu };
            if (memoryGb > 0)
            {
                hardware.Add(memoryGb + " GB memory");
            }
            if (main != null)
            {
                hardware.Add($"{main.Width}x{main.Height}" + (main.RefreshHz > 1 ? $" at {main.RefreshHz} Hz" : ""));
            }

            string resolution = settings.OutputHeight == 0 ? mainHeight + "p (same as monitor)" : settings.OutputHeight + "p";
            string encoder = cpuEncoder ? "processor encoder" : BrandName(state.EncoderBrand) + " encoder, H.264 so clips play everywhere";
            string length = settings.ClipSeconds >= 60 ? settings.ClipSeconds / 60 + " minute" + (settings.ClipSeconds >= 120 ? "s" : "") : settings.ClipSeconds + " seconds";
            return new TuningResult
            {
                Hardware = string.Join(", ", hardware),
                Picked = $"{encoder}, {resolution}, {settings.Fps} fps, {(settings.Quality <= HighQuality ? "high" : "medium")} quality, {length} of replay",
            };
        }

        // cards whose video chip handles 1440p60 easily
        private static bool IsStrong(string gpu)
        {
            string name = gpu.ToUpperInvariant();
            return name.Contains("RTX")
                || name.Contains("RX 6") || name.Contains("RX 7") || name.Contains("RX 9")
                || name.Contains("ARC");
        }

        private static string BrandName(string brand)
        {
            switch (brand)
            {
                case Encoders.BrandNvidia: return "NVIDIA";
                case Encoders.BrandAmd: return "AMD";
                case Encoders.BrandIntel: return "Intel";
                default: return "graphics card";
            }
        }
    }
}
