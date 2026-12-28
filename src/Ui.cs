using System;
using System.IO;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBShadow
{
    // lucide icons, the same set spindle uses, bundled as a small icon font
    public static class Icons
    {
        public const string Gear = "\uE154";
        public const string Close = "\uE1B2";
        public const string Film = "\uE0D0";
        public const string Video = "\uE1A5";
        public const string History = "\uE1F5";
        public const string Photo = "\uE0F6";
        public const string Camera = "\uE064";
        public const string Mic = "\uE118";
        public const string MicOff = "\uE119";
        public const string Play = "\uE13C";
        public const string Pause = "\uE12E";
        public const string Stop = "\uE167";
        public const string Left = "\uE06E";
        public const string Right = "\uE06F";
        public const string Down = "\uE06D";
        public const string Folder = "\uE0D7";
        public const string Copy = "\uE09E";
        public const string Upload = "\uE19E";
        public const string Link = "\uE102";
        public const string Retry = "\uE145";
        public const string Delete = "\uE18E";
        public const string Save = "\uE14D";
        public const string Check = "\uE06C";
        public const string Cancel = "\uE1B2";
        public const string Volume = "\uE1AB";
        public const string Levels = "\uE29A";
        public const string Keyboard = "\uE284";
        public const string Power = "\uE140";
        public const string Overlay = "\uE431";
        public const string Setup = "\uE1B1";
        public const string Bolt = "\uE1B4";
        public const string Notes = "\uE412";
        public const string Trim = "\uE14E";
        public const string Undo = "\uE2A1";
        public const string SkipBack = "\uE15F";
        public const string SkipForward = "\uE160";
        public const string Export = "\uE0B2";
        public const string Info = "\uE0F9";
        public const string Warning = "\uE193";
    }

    // one spacing scale for the whole app, everything sits on a 4px grid
    // five text sizes for the whole app, in 96 dpi pixels. titles and headings are semibold, never bold
    public static class TypeSize
    {
        public const float Caption = 12F;
        public const float Body = 13F;
        public const float Heading = 15F;
        public const float Title = 18F;
        public const float Display = 26.67F;
    }

    public static class Space
    {
        public const int XS = 4;
        public const int SM = 8;
        public const int MD = 12;
        public const int LG = 16;
        public const int XL = 24;
        public const int XXL = 32;

        // how far content sits in from the edge of a window or panel
        public const int Edge = 16;
        public const int PageEdge = 24;

        // one height for every clickable button and icon square, big enough to hit without aiming
        public const int Control = 44;
    }

    // corners get rounder as things get bigger, and a box inside a box keeps the same gap all the way round
    // what holds is rounder than what it holds. buttons, chips, tabs and toggle groups are pills (height / 2)
    public static class Radius
    {
        // thumbnails
        public const int Cover = 4;
        // rows and tiles
        public const int SM = 6;
        // fields, cards, menus
        public const int MD = 8;
        // panels and dialogs
        public const int LG = 12;
        // a sheet over a whole window
        public const int Sheet = 16;

        public static int Pill(Rectangle box) => box.Height / 2;
    }

    // the overlay is laid out in 96 dpi pixels and scaled to whichever monitor it opens on
    public static class Ui
    {
        // inter for text, like spindle and airband, and lucide for icons. both ship inside the exe. each is added
        // twice: to gdi+ for drawn text and icons, and to gdi so labels and text boxes find it by name too.
        // if either fails, windows' own fonts stand in
        private static readonly PrivateFontCollection Bundled = new PrivateFontCollection();
        private static readonly FontFamily TextFace = LoadFamily("Inter-Regular.ttf", "Inter") ?? new FontFamily("Segoe UI");
        private static readonly FontFamily StrongFace = LoadFamily("Inter-SemiBold.ttf", "Inter SemiBold") ?? new FontFamily("Segoe UI Semibold");
        private static readonly FontFamily IconFace = LoadFamily("lucide.ttf", "lucide") ?? new FontFamily("Segoe MDL2 Assets");

        private static FontFamily LoadFamily(string file, string family)
        {
            try
            {
                using (Stream stream = typeof(Ui).Assembly.GetManifestResourceStream("fonts." + file))
                {
                    if (stream == null)
                    {
                        return null;
                    }
                    var data = new byte[stream.Length];
                    stream.Read(data, 0, data.Length);
                    // gdi+ reads the font from this memory for as long as the app runs, so it's never freed
                    IntPtr memory = Marshal.AllocCoTaskMem(data.Length);
                    Marshal.Copy(data, 0, memory, data.Length);
                    lock (Bundled)
                    {
                        Bundled.AddMemoryFont(memory, data.Length);
                    }
                    uint added = 0;
                    AddFontMemResourceEx(memory, (uint)data.Length, IntPtr.Zero, ref added);
                    return Bundled.Families.FirstOrDefault(f => f.Name == family);
                }
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is ExternalException || e is OutOfMemoryException)
            {
                return null;
            }
        }

        [DllImport("gdi32.dll")]
        private static extern IntPtr AddFontMemResourceEx(IntPtr font, uint length, IntPtr reserved, ref uint fonts);
        private const int MonitorPrimary = 1;
        private const int MonitorNearest = 2;
        private const int EffectiveDpi = 0;
        private const float BaseDpi = 96F;

        private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();
        private static readonly Graphics Measuring = Graphics.FromImage(new Bitmap(1, 1));
        private static readonly StringFormat Centered = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        };

        public static float Scale { get; private set; } = 1F;

        public static void UseMonitorOf(IntPtr window)
        {
            IntPtr monitor = MonitorFromWindow(window, MonitorNearest);
            Scale = GetDpiForMonitor(monitor, EffectiveDpi, out uint dpiX, out uint _) == 0 ? dpiX / BaseDpi : 1F;
        }

        // windows 11 rounds a borderless dialog's corners when asked; windows 10 ignores it
        public static void RoundWindow(IntPtr window)
        {
            int round = 2;
            try
            {
                DwmSetWindowAttribute(window, 33, ref round, sizeof(int));
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void UseDpi(int dpi)
        {
            Scale = dpi > 0 ? dpi / BaseDpi : 1F;
        }

        // a window dragged to a monitor with different scaling grows or shrinks to match, fonts included
        public static void Rescale(Form form, DpiChangedEventArgs e)
        {
            float factor = e.DeviceDpiNew / (float)e.DeviceDpiOld;
            if (Math.Abs(factor - 1F) < 0.01F)
            {
                return;
            }
            UseDpi(e.DeviceDpiNew);
            Size client = new Size((int)Math.Round(form.ClientSize.Width * factor), (int)Math.Round(form.ClientSize.Height * factor));
            form.SuspendLayout();
            // a control without its own font follows the form's, so it must not be scaled a second time
            Font formFont = form.Font;
            var own = new System.Collections.Generic.Dictionary<Control, Font>();
            foreach (Control control in form.Controls)
            {
                if (!ReferenceEquals(control.Font, formFont))
                {
                    own[control] = control.Font;
                }
            }
            form.Font = Resized(formFont, factor);
            foreach (Control control in form.Controls)
            {
                control.Scale(new SizeF(factor, factor));
                if (own.TryGetValue(control, out Font font))
                {
                    control.Font = Resized(font, factor);
                }
            }
            form.Location = e.SuggestedRectangle.Location;
            form.ClientSize = client;
            form.ResumeLayout();
            form.Invalidate(true);
        }

        private static Font Resized(Font font, float factor)
        {
            return new Font(font.FontFamily, font.Size * factor, font.Style, font.Unit);
        }

        // the setup window opens in the middle of the main monitor
        public static void UsePrimaryMonitor()
        {
            IntPtr monitor = MonitorFromPoint(new Point(0, 0), MonitorPrimary);
            Scale = GetDpiForMonitor(monitor, EffectiveDpi, out uint dpiX, out uint _) == 0 ? dpiX / BaseDpi : 1F;
        }

        // the tray menu wants pictures, so this draws a glyph into one
        public static Bitmap IconImage(string icon, int px, Color color)
        {
            var image = new Bitmap(px, px);
            using (Graphics graphics = Graphics.FromImage(image))
            using (var font = new Font(IconFace, px * 0.8F, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            {
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.DrawString(icon, font, brush, new RectangleF(0, 0, px, px), Centered);
            }
            return image;
        }

        public static int S(int value)
        {
            return (int)Math.Round(value * Scale);
        }

        public static Font Text(float px, FontStyle style = FontStyle.Regular)
        {
            return Get(TextFace, px, style);
        }

        public static Font Strong(float px)
        {
            return Get(StrongFace, px, FontStyle.Regular);
        }

        public static Font Icon(float px)
        {
            return Get(IconFace, px, FontStyle.Regular);
        }

        public static GraphicsPath Round(Rectangle box, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
            var path = new GraphicsPath();
            path.AddArc(box.X, box.Y, d, d, 180, 90);
            path.AddArc(box.Right - d, box.Y, d, d, 270, 90);
            path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
            path.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics graphics, Color color, Rectangle box, int radius)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Round(box, radius))
            using (var brush = new SolidBrush(color))
            {
                graphics.FillPath(brush, path);
            }
        }

        public static void DrawRound(Graphics graphics, Color color, Rectangle box, int radius, float width = 1F)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Round(box, radius))
            using (var pen = new Pen(color, width))
            {
                graphics.DrawPath(pen, path);
            }
        }

        // cleartype gives icons coloured edges, so these go through plain antialiasing
        public static void DrawIcon(Graphics graphics, string icon, Rectangle box, Color color, float px)
        {
            TextRenderingHint hint = graphics.TextRenderingHint;
            graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
            using (var brush = new SolidBrush(color))
            {
                graphics.DrawString(icon, Icon(px), brush, box, Centered);
            }
            graphics.TextRenderingHint = hint;
        }

        public static void DrawLine(Graphics graphics, string text, Font font, Rectangle box, Color color, TextFormatFlags extra = TextFormatFlags.Left)
        {
            TextRenderer.DrawText(graphics, text, font, box, color,
                extra | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // measuring without a device context comes back about 10px too wide
        public static int Measure(string text, Font font)
        {
            return TextRenderer.MeasureText(Measuring, text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        }

        // null means it worked, otherwise it's a message that's safe to show
        public static async Task<string> RunSafely(Context ctx, Action work)
        {
            try
            {
                await Task.Run(work);
                return null;
            }
            catch (SetupException e)
            {
                ctx.Log(e.Message);
                return e.Message;
            }
            catch (Exception e)
            {
                ctx.Log(e.ToString());
                return "Something went wrong: " + e.Message;
            }
        }

        private static Font Get(FontFamily face, float px, FontStyle style)
        {
            float size = px * Scale;
            string key = face.Name + "|" + size + "|" + style;
            if (!Fonts.TryGetValue(key, out Font font))
            {
                // a bundled family only has the one style it was made with
                FontStyle usable = face.IsStyleAvailable(style) ? style : FontStyle.Regular;
                font = new Font(face, size, usable, GraphicsUnit.Pixel);
                Fonts[key] = font;
            }
            return font;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point point, int flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    }
}
