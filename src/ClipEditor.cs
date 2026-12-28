using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace OBShadow
{
    // trims a clip with windows' own transcoder, on the graphics card's video chip where there is one.
    // it keeps the clip's codec, size, frame rate and bitrate, so the trimmed part looks the same
    public static class ClipEditor
    {
        // the file being written has a name the library ignores, so a half-written clip never shows up
        public const string PartSuffix = ".obshadow-part";

        public static async Task<string> TrimAsync(string source, TimeSpan start, TimeSpan end, string target, IProgress<double> progress, CancellationToken cancel)
        {
            string temp = target + PartSuffix;
            DeleteQuietly(temp);
            StorageFile input = await StorageFile.GetFileFromPathAsync(source).AsTask(cancel);
            StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(target)).AsTask(cancel);
            StorageFile output = await folder.CreateFileAsync(Path.GetFileName(temp), CreationCollisionOption.ReplaceExisting).AsTask(cancel);
            try
            {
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
                    throw new SetupException("Windows can't edit this clip (" + prepared.FailureReason + ").");
                }
                await prepared.TranscodeAsync().AsTask(cancel, new Progress<double>(p => progress?.Report(p / 100.0)));
            }
            catch
            {
                await DeleteSoonAsync(temp);
                throw;
            }
            string final = UniquePath(target);
            File.Move(temp, final);
            return final;
        }

        // windows' transcoder writes one audio track, so a clip with separate tracks would lose the others
        public static async Task<int> AudioTrackCountAsync(string path)
        {
            try
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(path);
                MediaClip clip = await MediaClip.CreateFromFileAsync(file);
                return clip.EmbeddedAudioTracks.Count;
            }
            catch (Exception e) when (e is COMException || e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                return 1;
            }
        }

        // "Match (trimmed).mp4", or "Match (trimmed) (2).mp4" when that's taken
        public static string UniquePath(string path)
        {
            if (!File.Exists(path))
            {
                return path;
            }
            string folder = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string next = Path.Combine(folder, name + " (" + i + ")" + extension);
                if (!File.Exists(next))
                {
                    return next;
                }
            }
        }

        // right after a cancel the transcoder can still hold the file for a moment
        private static async Task DeleteSoonAsync(string path)
        {
            for (int i = 0; i < 10 && File.Exists(path); i++)
            {
                if (DeleteQuietly(path))
                {
                    return;
                }
                await Task.Delay(300);
            }
        }

        private static bool DeleteQuietly(string path)
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    // sends files to the recycle bin. if a drive has no recycle bin, windows asks before deleting for good,
    // and saying no counts as cancelled
    public static class RecycleBin
    {
        private const uint Delete = 3;
        private const ushort Silent = 0x4;
        private const ushort NoConfirmation = 0x10;
        private const ushort AllowUndo = 0x40;
        private const ushort NoErrorUi = 0x400;
        private const ushort WantNukeWarning = 0x4000;

        public static void Send(string path, IntPtr owner)
        {
            if (!File.Exists(path))
            {
                return;
            }
            int result;
            bool aborted;
            ushort flags = Silent | NoConfirmation | AllowUndo | NoErrorUi | WantNukeWarning;
            string from = Path.GetFullPath(path) + "\0\0";
            if (IntPtr.Size == 8)
            {
                var op = new Op64 { Window = owner, Function = Delete, From = from, Flags = flags };
                result = SHFileOperation64(ref op);
                aborted = op.Aborted;
            }
            else
            {
                var op = new Op32 { Window = owner, Function = Delete, From = from, Flags = flags };
                result = SHFileOperation32(ref op);
                aborted = op.Aborted;
            }
            if (aborted)
            {
                throw new OperationCanceledException();
            }
            if (result != 0 || File.Exists(path))
            {
                throw new IOException("Windows couldn't move it to the Recycle Bin (it may still be open somewhere).");
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Op64
        {
            public IntPtr Window;
            public uint Function;
            public string From;
            public string To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
            public IntPtr Mappings;
            public string Title;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct Op32
        {
            public IntPtr Window;
            public uint Function;
            public string From;
            public string To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
            public IntPtr Mappings;
            public string Title;
        }

        [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation64(ref Op64 op);

        [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation32(ref Op32 op);
    }
}
