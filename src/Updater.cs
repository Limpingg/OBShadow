using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace OBShadow
{
    public sealed class UpdateInfo
    {
        public Version Version { get; set; }
        public string Tag { get; set; }
        public string ExeUrl { get; set; }
        public string HashUrl { get; set; }
        public string PageUrl { get; set; }
    }

    // asks github for the newest release of this repo and nothing else. it sends no settings, files or ids,
    // just a plain request with the app name and version as the user agent, which github requires
    public static class Updater
    {
        public const string Repo = "Limpingg/OBShadow";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
        private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
        private const string ExeAsset = "OBShadow.exe";
        private const string HashAsset = "OBShadow.exe.sha256";
        private const string TrustedDownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
        private const int TimeoutMs = 15000;

        public static Version CurrentVersion
        {
            get
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        // null when this is already the newest
        public static UpdateInfo Check()
        {
            string json = Get(LatestApi);
            var release = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            string tag = release.TryGetValue("tag_name", out object t) ? t as string : null;
            if (string.IsNullOrEmpty(tag) || !Version.TryParse(tag.TrimStart('v', 'V'), out Version latest))
            {
                throw new SetupException("Couldn't read the latest version from GitHub.");
            }
            latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
            if (latest <= CurrentVersion)
            {
                return null;
            }

            var info = new UpdateInfo
            {
                Version = latest,
                Tag = tag,
                PageUrl = release.TryGetValue("html_url", out object page) ? page as string : ReleasesPage,
            };
            // the serializer hands arrays back as an ArrayList or an object[] depending on the target type
            if (release.TryGetValue("assets", out object list) && list is System.Collections.IEnumerable assets && !(list is string))
            {
                foreach (object item in assets)
                {
                    if (item is Dictionary<string, object> asset && asset.TryGetValue("browser_download_url", out object url))
                    {
                        string name = asset.TryGetValue("name", out object n) ? n as string : "";
                        if (name == ExeAsset)
                        {
                            info.ExeUrl = url as string;
                        }
                        else if (name == HashAsset)
                        {
                            info.HashUrl = url as string;
                        }
                    }
                }
            }
            if (info.ExeUrl == null || !info.ExeUrl.StartsWith(TrustedDownloadPrefix, StringComparison.Ordinal))
            {
                throw new SetupException($"Version {latest} is out, but it has no app file to download. Get it from the releases page.");
            }
            return info;
        }

        // downloads next to the app, checks it, then starts it as "set up again" so obs and the script match the new version
        public static void Install(Context ctx, UpdateInfo info, Action<string> progress)
        {
            string folder = Path.Combine(ctx.AppDir, "update");
            Directory.CreateDirectory(folder);
            string exe = Path.Combine(folder, ExeAsset);

            progress("Downloading " + info.Version.ToString(3) + "...");
            using (WebClient web = NewClient())
            {
                web.DownloadFile(info.ExeUrl, exe);
            }

            if (info.HashUrl != null && info.HashUrl.StartsWith(TrustedDownloadPrefix, StringComparison.Ordinal))
            {
                progress("Checking the download...");
                string expected = Get(info.HashUrl).Trim().Split(' ', '\t')[0].ToLowerInvariant();
                string actual = Sha256(exe);
                if (expected != actual)
                {
                    File.Delete(exe);
                    throw new SetupException("The download didn't match its checksum, so it wasn't installed. Try again later.");
                }
            }

            Version downloaded = new Version(FileVersionInfo.GetVersionInfo(exe).FileVersion ?? "0.0.0");
            if (downloaded.Major != info.Version.Major || downloaded.Minor != info.Version.Minor || downloaded.Build != info.Version.Build)
            {
                File.Delete(exe);
                throw new SetupException("The download wasn't the version GitHub listed, so it wasn't installed.");
            }

            progress("Installing...");
            // no window: the new version copies itself over the installed one, re-applies the obs profile, restarts
            // the tray and leaves a note so the tray can say it's done
            Process.Start(new ProcessStartInfo(exe, "--setup --quiet --updated") { UseShellExecute = true, WorkingDirectory = folder })?.Dispose();
        }

        public static string ResultPath(Context ctx) => Path.Combine(ctx.AppDir, "update-result.txt");

        // first line ok, failed or cancelled, then the version, then what went wrong
        public static void WriteResult(Context ctx, string outcome, string message)
        {
            try
            {
                Directory.CreateDirectory(ctx.AppDir);
                File.WriteAllText(ResultPath(ctx), outcome + "\n" + CurrentVersion.ToString(3) + "\n" + (message ?? ""));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        // left behind by the last update, once the new version is installed it isn't needed
        public static void CleanUp(Context ctx)
        {
            try
            {
                string folder = Path.Combine(ctx.AppDir, "update");
                string running = Assembly.GetEntryAssembly().Location;
                if (Directory.Exists(folder) && !running.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Delete(folder, true);
                }
            }
            catch (Exception)
            {
                // still in use or already gone, the next start tries again
            }
        }

        private static string Get(string url)
        {
            using (WebClient web = NewClient())
            {
                return web.DownloadString(url);
            }
        }

        private static WebClient NewClient()
        {
            // adding to what windows allows: forcing tls 1.3 fails on windows 10, which doesn't have it
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var web = new TimedWebClient();
            web.Headers[HttpRequestHeader.UserAgent] = Context.AppName + "/" + CurrentVersion.ToString(3);
            web.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            return web;
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
        }

        private sealed class TimedWebClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                WebRequest request = base.GetWebRequest(address);
                request.Timeout = TimeoutMs;
                return request;
            }
        }
    }
}
