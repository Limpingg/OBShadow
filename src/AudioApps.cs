using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace OBShadow
{
    // which apps are playing on an output right now, so a goxlr channel can say "System (Counter-Strike 2)"
    // instead of leaving you to remember how you routed things. it only reads names, it never touches the audio
    public static class AudioApps
    {
        private const int AllContexts = 23;
        private const int StateActive = 1;
        private const int QueryLimited = 0x1000;
        private const int KeepPerChannel = 2;
        private static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "obs64", "obs32", "OBShadow", "audiodg" };
        private static readonly Dictionary<int, string> Names = new Dictionary<int, string>();

        // process ids get reused once an app closes, so names are only trusted for one round of lookups
        public static void ForgetNames()
        {
            Names.Clear();
        }

        // friendly names of apps with a stream running on this output, empty if none or on any error
        public static List<string> Playing(string deviceId)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(deviceId))
            {
                return found;
            }
            AudioDevices.IDevice device = null;
            object managerObject = null;
            ISessionEnumerator sessions = null;
            try
            {
                device = AudioDevices.Open(deviceId);
                Guid iid = typeof(ISessionManager2).GUID;
                if (device.Activate(ref iid, AllContexts, IntPtr.Zero, out managerObject) != 0)
                {
                    return found;
                }
                var manager = (ISessionManager2)managerObject;
                if (manager.GetSessionEnumerator(out sessions) != 0 || sessions.GetCount(out int count) != 0)
                {
                    return found;
                }
                for (int i = 0; i < count; i++)
                {
                    if (sessions.GetSession(i, out ISessionControl2 session) != 0 || session == null)
                    {
                        continue;
                    }
                    try
                    {
                        // system sounds is the windows dings, it's on every output and would crowd out the real apps
                        if (session.GetState(out int state) != 0 || state != StateActive || session.IsSystemSoundsSession() == 0)
                        {
                            continue;
                        }
                        if (session.GetProcessId(out uint pid) == 0 && pid != 0)
                        {
                            string name = NameOf((int)pid);
                            if (name != null && !found.Contains(name))
                            {
                                found.Add(name);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(session);
                    }
                }
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException || e is ArgumentException)
            {
            }
            finally
            {
                Release(sessions);
                Release(managerObject);
                Release(device);
            }
            return found;
        }

        // every app with sound playing on any output right now, for picking which ones get their own slider
        public static List<LevelApp> PlayingAnywhere()
        {
            var found = new List<LevelApp>();
            ProcessTree tree = ProcessTree.Take();
            foreach (AudioDevice output in AudioDevices.Outputs())
            {
                EachActiveSession(output.Id, (session, sessionPid) =>
                {
                    // obs finds an app by its window, so a sound from a windowless helper counts as its parent app
                    int pid = tree.WindowOwner(sessionPid);
                    if (pid == 0)
                    {
                        return false;
                    }
                    string exe = ExeOf(pid);
                    if (exe != null && !found.Any(app => string.Equals(app.Exe, exe, StringComparison.OrdinalIgnoreCase)))
                    {
                        found.Add(new LevelApp { Exe = exe, Name = NameOf(pid) ?? Path.GetFileNameWithoutExtension(exe) });
                    }
                    return false;
                });
            }
            return found;
        }

        // "cs2.exe", or null for windows' own processes and the ones that are never worth a slider
        internal static string ExeOf(int pid)
        {
            string path = ImagePath(pid);
            if (path == null)
            {
                return null;
            }
            string exe = Path.GetFileName(path);
            return Ignored.Contains(Path.GetFileNameWithoutExtension(exe)) ? null : exe;
        }

        // calls back for every playing session but windows' system sounds. return true to keep the session object,
        // which then belongs to the caller to release
        internal static void EachActiveSession(string deviceId, Func<ISessionControl2, int, bool> visit)
        {
            if (string.IsNullOrEmpty(deviceId))
            {
                return;
            }
            AudioDevices.IDevice device = null;
            object managerObject = null;
            ISessionEnumerator sessions = null;
            try
            {
                device = AudioDevices.Open(deviceId);
                Guid iid = typeof(ISessionManager2).GUID;
                if (device.Activate(ref iid, AllContexts, IntPtr.Zero, out managerObject) != 0)
                {
                    return;
                }
                var manager = (ISessionManager2)managerObject;
                if (manager.GetSessionEnumerator(out sessions) != 0 || sessions.GetCount(out int count) != 0)
                {
                    return;
                }
                for (int i = 0; i < count; i++)
                {
                    if (sessions.GetSession(i, out ISessionControl2 session) != 0 || session == null)
                    {
                        continue;
                    }
                    bool keep = false;
                    try
                    {
                        if (session.GetState(out int state) == 0 && state == StateActive && session.IsSystemSoundsSession() != 0
                            && session.GetProcessId(out uint pid) == 0 && pid != 0)
                        {
                            keep = visit(session, (int)pid);
                        }
                    }
                    finally
                    {
                        if (!keep)
                        {
                            Marshal.ReleaseComObject(session);
                        }
                    }
                }
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException || e is ArgumentException)
            {
            }
            finally
            {
                Release(sessions);
                Release(managerObject);
                Release(device);
            }
        }

        // the last apps seen on each channel, so the name stays after the game closes. "key|name,name" per line
        public static Dictionary<string, List<string>> LoadRemembered(Context ctx)
        {
            var remembered = new Dictionary<string, List<string>>();
            try
            {
                if (File.Exists(RememberPath(ctx)))
                {
                    foreach (string line in File.ReadAllLines(RememberPath(ctx)))
                    {
                        int bar = line.IndexOf('|');
                        if (bar > 0)
                        {
                            remembered[line.Substring(0, bar)] = line.Substring(bar + 1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                        }
                    }
                }
            }
            catch (IOException)
            {
            }
            return remembered;
        }

        // newest first, a couple per channel. true when something changed and the labels need redrawing
        public static bool Remember(Dictionary<string, List<string>> remembered, string key, List<string> playing)
        {
            if (playing.Count == 0)
            {
                return false;
            }
            remembered.TryGetValue(key, out List<string> before);
            List<string> next = playing.Concat(before ?? new List<string>()).Distinct().Take(KeepPerChannel).ToList();
            if (before != null && before.SequenceEqual(next))
            {
                return false;
            }
            remembered[key] = next;
            return true;
        }

        public static void SaveRemembered(Context ctx, Dictionary<string, List<string>> remembered)
        {
            try
            {
                Directory.CreateDirectory(ctx.AppDir);
                File.WriteAllLines(RememberPath(ctx), remembered.Select(pair => pair.Key + "|" + string.Join(",", pair.Value)));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static string RememberPath(Context ctx) => Path.Combine(ctx.AppDir, "channel-apps.txt");

        // "Counter-Strike 2" reads better than cs2, so it's the exe's description when it has one
        internal static string NameOf(int pid)
        {
            if (Names.TryGetValue(pid, out string cached))
            {
                return cached;
            }
            string name = null;
            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    name = Ignored.Contains(process.ProcessName) ? null : process.ProcessName;
                }
                string path = name == null ? null : ImagePath(pid);
                if (path != null)
                {
                    string description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                    if (!string.IsNullOrEmpty(description) && description.Length <= 40)
                    {
                        name = description;
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception || e is FileNotFoundException)
            {
            }
            if (name != null)
            {
                // commas separate names in the file
                name = name.Replace(",", "").Replace("|", "");
            }
            Names[pid] = name;
            return name;
        }

        internal static string ImagePath(int pid)
        {
            IntPtr handle = OpenProcess(QueryLimited, false, pid);
            if (handle == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var buffer = new StringBuilder(1024);
                int size = buffer.Capacity;
                return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        internal static void Release(object item)
        {
            if (item != null && Marshal.IsComObject(item))
            {
                Marshal.ReleaseComObject(item);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        // windows core audio, listed in vtable order. methods i don't call still need their slot
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
            [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out ISessionControl2 session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr name);
            [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
            [PreserveSig] int GetIconPath(out IntPtr path);
            [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
            [PreserveSig] int GetGroupingParam(out Guid group);
            [PreserveSig] int SetGroupingParam(IntPtr group, IntPtr context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
            [PreserveSig] int GetSessionIdentifier(out IntPtr id);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
            [PreserveSig] int GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference(bool optOut, IntPtr context);
        }
    }

    // how loud each picked app is, from its own windows audio sessions on any output. the sessions are looked up
    // again on Refresh (about once a second), reading them in between is cheap
    public sealed class AppMeters : IDisposable
    {
        private readonly Dictionary<string, List<LevelMeter.IMeter>> meters = new Dictionary<string, List<LevelMeter.IMeter>>(StringComparer.OrdinalIgnoreCase);

        public void Refresh(IEnumerable<string> exes)
        {
            Clear();
            var wanted = new HashSet<string>(exes, StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0)
            {
                return;
            }
            ProcessTree tree = ProcessTree.Take();
            foreach (AudioDevice output in AudioDevices.Outputs())
            {
                AudioApps.EachActiveSession(output.Id, (session, sessionPid) =>
                {
                    int pid = tree.WindowOwner(sessionPid);
                    string exe = pid == 0 ? null : AudioApps.ExeOf(pid);
                    if (exe == null || !wanted.Contains(exe) || !(session is LevelMeter.IMeter meter))
                    {
                        return false;
                    }
                    if (!meters.TryGetValue(exe, out List<LevelMeter.IMeter> list))
                    {
                        meters[exe] = list = new List<LevelMeter.IMeter>();
                    }
                    list.Add(meter);
                    return true;
                });
            }
        }

        public float Peak(string exe)
        {
            float peak = 0;
            if (meters.TryGetValue(exe, out List<LevelMeter.IMeter> list))
            {
                foreach (LevelMeter.IMeter meter in list)
                {
                    try
                    {
                        if (meter.GetPeakValue(out float value) == 0 && value > peak)
                        {
                            peak = value;
                        }
                    }
                    catch (COMException)
                    {
                    }
                }
            }
            return peak;
        }

        public void Dispose()
        {
            Clear();
        }

        private void Clear()
        {
            foreach (List<LevelMeter.IMeter> list in meters.Values)
            {
                foreach (LevelMeter.IMeter meter in list)
                {
                    AudioApps.Release(meter);
                }
            }
            meters.Clear();
        }
    }

    // who started whom, and which processes have a window, read once per lookup
    internal sealed class ProcessTree
    {
        private const uint SnapProcess = 0x2;
        private const int MaxDepth = 6;

        private readonly Dictionary<int, int> parents = new Dictionary<int, int>();
        private readonly HashSet<int> windowed = new HashSet<int>();
        private readonly Dictionary<int, string> names = new Dictionary<int, string>();

        // launchers and the shell start everything, so a sound is never handed up to them
        private static readonly HashSet<string> StopAt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer.exe", "svchost.exe", "services.exe", "sihost.exe", "steam.exe", "epicgameslauncher.exe",
            "battle.net.exe", "eadesktop.exe", "riotclientservices.exe", "upc.exe", "galaxyclient.exe",
        };

        public static ProcessTree Take()
        {
            var tree = new ProcessTree();
            IntPtr snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
            if (snapshot != new IntPtr(-1))
            {
                try
                {
                    var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                    for (bool more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                    {
                        tree.parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
                        tree.names[(int)entry.ProcessId] = entry.ExeFile;
                    }
                }
                finally
                {
                    CloseHandle(snapshot);
                }
            }
            EnumWindows((window, _) =>
            {
                if (IsWindowVisible(window) && GetWindow(window, OwnerWindow) == IntPtr.Zero)
                {
                    GetWindowThreadProcessId(window, out uint pid);
                    tree.windowed.Add((int)pid);
                }
                return true;
            }, IntPtr.Zero);
            return tree;
        }

        // the process itself if it has a window, else the nearest parent that does, or 0
        public int WindowOwner(int pid)
        {
            int current = pid;
            var seen = new HashSet<int>();
            for (int depth = 0; depth < MaxDepth && current > 4 && seen.Add(current); depth++)
            {
                if (depth > 0 && names.TryGetValue(current, out string name) && StopAt.Contains(name))
                {
                    break;
                }
                if (windowed.Contains(current))
                {
                    return current;
                }
                if (!parents.TryGetValue(current, out int parent))
                {
                    break;
                }
                current = parent;
            }
            // no windowed parent found: offered as itself, which still works once it opens a window
            return pid;
        }

        private const uint OwnerWindow = 4;

        private delegate bool WindowVisitor(IntPtr window, IntPtr data);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int BasePriority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
        private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
        private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(WindowVisitor visit, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    }
}
