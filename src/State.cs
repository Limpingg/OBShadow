using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace OBShadow
{
    // what setup changed so remove can put it all back
    public sealed class State
    {
        public bool ProfileWritten { get; set; }
        public string ObsExe { get; set; }
        public string BackupDir { get; set; }
        public string EncoderBrand { get; set; }
        public bool SupportsHevc { get; set; }
        public bool SupportsAv1 { get; set; }
        // whether the obs profile was written with goxlr channels, null before this was tracked
        public bool? ProfileGoXlr { get; set; }

        // goxlr tracks are on but the goxlr was plugged in or out since the profile was written
        public bool GoXlrChanged(Settings settings)
        {
            return settings.GoXlrTracks && ProfileGoXlr != null && ProfileGoXlr.Value != (GoXlr.Find() != null);
        }
        public Dictionary<string, string> UserIni { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Registry { get; set; } = new Dictionary<string, string>();

        public static State Load(Context ctx)
        {
            if (!File.Exists(ctx.StatePath))
            {
                return new State();
            }
            try
            {
                return new JavaScriptSerializer().Deserialize<State>(File.ReadAllText(ctx.StatePath)) ?? new State();
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is IOException || e is UnauthorizedAccessException)
            {
                // kept aside, it holds the backups remove needs to put things back
                ctx.Log("state.json couldn't be read: " + e.Message);
                try
                {
                    File.Copy(ctx.StatePath, ctx.StatePath + ".bad", true);
                }
                catch (Exception copy) when (copy is IOException || copy is UnauthorizedAccessException)
                {
                }
                return new State();
            }
        }

        // written beside it and swapped in, so a crash mid-save leaves the old file
        public void Save(Context ctx)
        {
            Directory.CreateDirectory(ctx.AppDir);
            string temp = ctx.StatePath + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this));
            if (File.Exists(ctx.StatePath))
            {
                File.Replace(temp, ctx.StatePath, null);
            }
            else
            {
                File.Move(temp, ctx.StatePath);
            }
        }
    }
}
