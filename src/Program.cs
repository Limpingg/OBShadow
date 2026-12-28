using System;
using System.Linq;
using System.Windows.Forms;

namespace OBShadow
{
    public static class Program
    {
        private const int Failed = 1;
        private const int Cancelled = 2;

        [STAThread]
        public static int Main(string[] args)
        {
            if (Elevated.IsRequest(args))
            {
                return Elevated.Run(args);
            }

            Context ctx = Context.ForThisUser();
            string action = args.Contains("--remove") ? "remove" : args.Contains("--setup") ? "setup" : null;

            if (args.Contains("--quiet"))
            {
                int code = RunQuiet(ctx, action ?? "setup", out string message);
                if (args.Contains("--updated"))
                {
                    Updater.WriteResult(ctx, code == 0 ? "ok" : code == Cancelled ? "cancelled" : "failed", message);
                }
                return code;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // anything missed elsewhere goes to the log with a plain message, instead of .NET's crash dialog
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) =>
            {
                ctx.Log(e.Exception.ToString());
                MessageBox.Show("Something went wrong: " + e.Exception.Message + Environment.NewLine + Environment.NewLine + "Details are in " + ctx.LogPath,
                    Context.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };

            if (args.Contains("--tray"))
            {
                return Companion.Run(ctx, args.Contains("--login"));
            }

            // setup and remove replace or delete the installed exe, a tray started from it would hold it open
            if (Setup.IsInstalled(ctx) && action == null)
            {
                Companion.EnsureRunning(ctx);
            }
            Application.Run(new MainForm(ctx, action));
            return 0;
        }

        // no window, so an open obs just stops it instead of asking
        private static int RunQuiet(Context ctx, string action, out string message)
        {
            message = null;
            try
            {
                if (action == "remove")
                {
                    Setup.Remove(ctx, _ => true, finishWithoutAdmin: true);
                }
                else
                {
                    Setup.Install(ctx, _ => true);
                }
                return 0;
            }
            catch (SetupException e)
            {
                ctx.Log(e.Message);
                message = e.Message;
                return e.Cancelled ? Cancelled : Failed;
            }
            catch (Exception e)
            {
                ctx.Log(e.ToString());
                message = e.Message;
                return Failed;
            }
        }
    }
}
