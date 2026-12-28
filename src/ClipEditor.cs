using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace OBShadow
{
    // trims a clip with windows' own transcoder, on the graphics card's video chip where there is one.
    // it keeps the clip's codec, size, frame rate and bitrate, so the trimmed part looks the same
    public static class ClipEditor
    {
        public static async Task<string> TrimAsync(string source, TimeSpan start, TimeSpan end, string target, IProgress<double> progress, CancellationToken cancel)
        {
            StorageFile input = await StorageFile.GetFileFromPathAsync(source).AsTask(cancel);
            StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(target)).AsTask(cancel);
            StorageFile output = await folder.CreateFileAsync(Path.GetFileName(target), CreationCollisionOption.GenerateUniqueName).AsTask(cancel);

            MediaEncodingProfile profile = await MediaEncodingProfile.CreateFromFileAsync(input).AsTask(cancel);
            // mkv and the like come out as mp4, which windows and every app can play
            profile.Container = new ContainerEncodingProperties { Subtype = MediaEncodingSubtypes.Mpeg4 };
            var transcoder = new MediaTranscoder
            {
                HardwareAccelerationEnabled = true,
                TrimStartTime = start,
                TrimStopTime = end,
            };
            PrepareTranscodeResult prepared = await transcoder.PrepareFileTranscodeAsync(input, output, profile).AsTask(cancel);
            if (!prepared.CanTranscode)
            {
                await output.DeleteAsync().AsTask();
                throw new SetupException("Windows can't edit this clip (" + prepared.FailureReason + ").");
            }
            try
            {
                await prepared.TranscodeAsync().AsTask(cancel, new Progress<double>(p => progress?.Report(p / 100.0)));
            }
            catch
            {
                await output.DeleteAsync().AsTask();
                throw;
            }
            return output.Path;
        }
    }
}
