using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace OBShadow
{
    // the setup wizard (installer/OBShadow.iss) puts the app in the same folder setup uses and adds an Apps & features entry
    public static class Installer
    {
        // must match AppId in installer/OBShadow.iss
        public const string AppId = "{8F3B6A52-3C1E-4C8B-9E0A-5D2F7B41C6A9}";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId + "_is1";
        private const string Uninstaller = "unins000.exe";

        public static string UninstallerPath(Context ctx) => Path.Combine(ctx.AppDir, Uninstaller);

        public static bool HasUninstaller(Context ctx)
        {
            return !ctx.IsSandbox && File.Exists(UninstallerPath(ctx));
        }

        // the uninstaller runs --remove --quiet itself, then deletes the files and the Apps & features entry
        public static void RunUninstaller(Context ctx)
        {
            Process.Start(new ProcessStartInfo(UninstallerPath(ctx)) { UseShellExecute = true })?.Dispose();
        }

        // an in-app update replaces the exe without the wizard, so Apps & features would show the old number
        public static void UpdateListedVersion()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
                {
                    key?.SetValue("DisplayVersion", Updater.CurrentVersion.ToString(3));
                }
            }
            catch (Exception)
            {
                // only the label in Apps & features, not worth failing setup over
            }
        }
    }
}
