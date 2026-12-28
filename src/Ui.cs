using System;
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
    public static class Icons
    {
        public const string Gear = "\uE713";
        public const string Close = "\uE8BB";
        public const string Film = "\uE8B2";
        public const string Video = "\uE714";
        public const string History = "\uE81C";
        public const string Photo = "\uEB9F";
        public const string Camera = "\uE722";
        public const string Mic = "\uE720";
        public const string Play = "\uF5B0";
        public const string Pause = "\uE769";
        public const string Stop = "\uE73B";
        public const string Left = "\uE76B";
        public const string Right = "\uE76C";
        public const string Folder = "\uEC50";
        public const string Copy = "\uE8C8";
        public const string Upload = "\uE898";
        public const string Link = "\uE71B";
        public const string Retry = "\uE72C";
        public const string Delete = "\uE74D";
        public const string Save = "\uE74E";
        public const string Check = "\uE73E";
        public const string Cancel = "\uE711";
        public const string Volume = "\uE767";
        public const string Levels = "\uE9E9";
        public const string Keyboard = "\uE765";
        public const string Power = "\uE7E8";
        public const string Overlay = "\uE8A0";
        public const string Setup = "\uE90F";
        public const string Bolt = "\uE945";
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
    public static class Radius
    {
        public const int SM = 6;
        public const int MD = 8;
        public const int LG = 10;
    }

    // the overlay is laid out in 96 dpi pixels and scaled to whichever monitor it opens on
    public static class Ui
    {
        private const string TextFace = "Segoe UI";
        private const string StrongFace = "Segoe UI Semibold";
        // windows 11's icon font is crisper and has the same glyph codes, windows 10 only has the older one
        private static readonly string IconFace = HasFont("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

        private static bool HasFont(string name)
        {
            using (var fonts = new System.Drawing.Text.InstalledFontCollection())
            {
                return fonts.Families.Any(family => family.Name == name);
            }
        }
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
            form.Font = Resized(form.Font, factor);
            foreach (Control control in form.Controls)
            {
                control.Scale(new SizeF(factor, factor));
                control.Font = Resized(control.Font, factor);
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

        private static Font Get(string face, float px, FontStyle style)
        {
            float size = px * Scale;
            string key = face + "|" + size + "|" + style;
            if (!Fonts.TryGetValue(key, out Font font))
            {
                font = new Font(face, size, style, GraphicsUnit.Pixel);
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
