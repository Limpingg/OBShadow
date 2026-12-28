using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OBShadow
{
    // surfaces go Background, Bar, Panel, Hover from darkest up. hovering lifts a thing one step,
    // and every 1px line, outline and divider is Border
    public static class Theme
    {
        // spindle's dark greys with obshadow's purple. surfaces step up one shade per layer, and hover is one more
        public static readonly Color Background = Color.FromArgb(0x0f, 0x11, 0x14);
        public static readonly Color Bar = Color.FromArgb(0x15, 0x18, 0x1c);
        public static readonly Color Panel = Color.FromArgb(0x1d, 0x21, 0x27);
        public static readonly Color Hover = Color.FromArgb(0x26, 0x2b, 0x33);
        public static readonly Color Active = Color.FromArgb(0x2f, 0x35, 0x3f);
        // a quiet hairline that separates or bounds something to read. never means "press me"
        public static readonly Color Border = Color.FromArgb(0x2a, 0x2f, 0x37);
        // the edge on something to use: a button, a chip, a field
        public static readonly Color Outline = Color.FromArgb(0x4a, 0x51, 0x5b);
        public static readonly Color Slash = Color.FromArgb(0x84, 0x8d, 0x99);
        public static readonly Color Text = Color.FromArgb(0xf2, 0xf4, 0xf6);
        public static readonly Color Muted = Color.FromArgb(0xa9, 0xb1, 0xbc);
        public static readonly Color Accent = Color.FromArgb(109, 94, 245);
        public static readonly Color AccentHover = Color.FromArgb(124, 110, 247);
        public static readonly Color Knob = Color.FromArgb(250, 250, 250);
        public static readonly Color Danger = Color.FromArgb(0xf5, 0x71, 0x7f);
        public static readonly Color ErrorText = Color.FromArgb(0xf8, 0xa3, 0xab);
        public static readonly Color FolderBack = Color.FromArgb(79, 63, 208);
        public static readonly Color FolderEdge = Color.FromArgb(141, 130, 248);
    }

    public sealed class Choice
    {
        public string Label { get; }
        public object Value { get; }

        public Choice(string label, object value)
        {
            Label = label;
            Value = value;
        }

        public override string ToString()
        {
            return Label;
        }
    }

    // everything i draw myself starts here, solid background and hover tracking
    public abstract class PaintedControl : Control
    {
        protected bool Hovered { get; private set; }
        protected bool Pressed { get; private set; }

        protected PaintedControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.Background;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Hovered = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Pressed = true;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Pressed = false;
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected void Change<T>(ref T field, T value)
        {
            if (!EqualityComparer<T>.Default.Equals(field, value))
            {
                field = value;
                Invalidate();
            }
        }
    }

    public sealed class ToggleSwitch : PaintedControl
    {
        private bool isOn;

        public event EventHandler Toggled;

        public bool Checked
        {
            get => isOn;
            set => Change(ref isOn, value);
        }

        public ToggleSwitch()
        {
            Size = new Size(Ui.S(44), Ui.S(24));
            Cursor = Cursors.Hand;
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (Enabled)
            {
                Checked = !Checked;
                Toggled?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(BackColor);

            int height = Height - 1;
            int width = Width - 1;
            using (var path = new GraphicsPath())
            {
                path.AddArc(0, 0, height, height, 90, 180);
                path.AddArc(width - height, 0, height, height, 270, 180);
                path.CloseFigure();
                Color track = isOn ? Theme.Accent : Theme.Active;
                if (!Enabled)
                {
                    track = Color.FromArgb(120, track);
                }
                using (var brush = new SolidBrush(track))
                {
                    graphics.FillPath(brush, path);
                }
            }

            int gap = Math.Max(3, height / 8);
            int knob = height - gap * 2;
            int x = isOn ? width - knob - gap : gap;
            using (var brush = new SolidBrush(Theme.Knob))
            {
                graphics.FillEllipse(brush, x, gap, knob, knob);
            }
        }
    }

    // a level slider with a live meter above it. the fill runs from the 0 db mark to the knob, so boost and cut read at a glance
    public sealed class LevelSlider : PaintedControl
    {
        private const float FloorDb = -60;
        private const float WarnDb = -20;
        private const float HotDb = -9;
        private const float FallDbPerTick = 1.5f;

        private static readonly Color Good = Color.FromArgb(34, 197, 94);
        private static readonly Color Warn = Color.FromArgb(234, 179, 8);

        private readonly int min;
        private readonly int max;
        private int value;

        // what a double-click returns it to: 0 db for levels, the default for the clip sound's volume
        public int ResetValue { get; set; }
        private float meterDb = FloorDb;

        // a plain slider (like volume) has no level meter and its own readout
        public bool ShowsMeter { get; set; } = true;
        public Func<int, string> Format { get; set; } = v => v > 0 ? "+" + v + " dB" : v + " dB";
        public int Origin { get; set; }
        private bool dragging;

        // while dragging, then once more when the change is done
        public event EventHandler ValueChanged;
        public event EventHandler ValueCommitted;

        public LevelSlider(int min, int max)
        {
            this.min = min;
            this.max = max;
            Size = new Size(Ui.S(308), Ui.S(28));
            Cursor = Cursors.Hand;
        }

        public int Value
        {
            get => value;
            set => Change(ref this.value, Math.Max(min, Math.Min(max, value)));
        }

        // 0 to 1 and above, after the level is applied. it falls back slowly so short peaks stay readable
        public void ShowPeak(float peak)
        {
            float db = peak > 0 ? (float)(20 * Math.Log10(peak)) : FloorDb;
            db = Math.Max(FloorDb, Math.Min(0, db));
            float next = Math.Max(db, meterDb - FallDbPerTick);
            if (Math.Abs(next - meterDb) > 0.05f)
            {
                meterDb = next;
                Invalidate();
            }
        }

        private int TextWidth => Ui.S(64);
        private int KnobSize => Ui.S(14);
        private int Left0 => KnobSize / 2;
        private int Right0 => Width - TextWidth - KnobSize / 2;
        private int TrackY => Ui.S(20);

        private int XFor(int db)
        {
            return Left0 + (int)Math.Round((Right0 - Left0) * (db - min) / (double)(max - min));
        }

        private int XForMeter(float db)
        {
            return Left0 + (int)Math.Round((Right0 - Left0) * (db - FloorDb) / -FloorDb);
        }

        private void SetFromX(int x)
        {
            double t = (x - Left0) / (double)Math.Max(1, Right0 - Left0);
            int next = (int)Math.Round(min + t * (max - min));
            if (next != Value)
            {
                Value = next;
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void Commit()
        {
            ValueChanged?.Invoke(this, EventArgs.Empty);
            ValueCommitted?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled && e.Button == MouseButtons.Left)
            {
                dragging = true;
                SetFromX(e.X);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                SetFromX(e.X);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging)
            {
                dragging = false;
                Commit();
            }
        }

        // double click puts it back to 0 db, the mouse up that follows sends it
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (Enabled && e.Button == MouseButtons.Left)
            {
                Value = ResetValue;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Enabled && !dragging)
            {
                int before = Value;
                Value += e.Delta > 0 ? 1 : -1;
                if (Value != before)
                {
                    Commit();
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            int alpha = Enabled ? 255 : 120;

            // meter: dim zones for the whole range, lit up to the current level
            int meterTop = Ui.S(2);
            int meterHeight = Ui.S(5);
            float[] edges = { FloorDb, WarnDb, HotDb, 0 };
            Color[] colors = { Good, Warn, Theme.Danger };
            for (int i = 0; ShowsMeter && i < colors.Length; i++)
            {
                int from = XForMeter(edges[i]);
                int to = XForMeter(edges[i + 1]);
                using (var dim = new SolidBrush(Color.FromArgb(45, colors[i])))
                {
                    graphics.FillRectangle(dim, from, meterTop, to - from, meterHeight);
                }
                int lit = Math.Min(to, XForMeter(meterDb));
                if (lit > from)
                {
                    using (var bright = new SolidBrush(Color.FromArgb(alpha, colors[i])))
                    {
                        graphics.FillRectangle(bright, from, meterTop, lit - from, meterHeight);
                    }
                }
            }

            // track, with the part between 0 db and the knob filled in
            int trackHeight = Ui.S(4);
            int trackTop = TrackY - trackHeight / 2;
            using (var track = new SolidBrush(Theme.Active))
            {
                graphics.FillRectangle(track, Left0, trackTop, Right0 - Left0, trackHeight);
            }
            int zero = XFor(Origin);
            int knobX = XFor(value);
            using (var fill = new SolidBrush(Color.FromArgb(alpha, Theme.Accent)))
            {
                graphics.FillRectangle(fill, Math.Min(zero, knobX), trackTop, Math.Abs(knobX - zero), trackHeight);
            }
            if (ShowsMeter)
            {
                using (var tick = new Pen(Theme.Slash, Math.Max(1, Ui.S(2))))
                {
                    graphics.DrawLine(tick, zero, TrackY - Ui.S(7), zero, TrackY + Ui.S(7));
                }
            }

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var knobBounds = new Rectangle(knobX - KnobSize / 2, TrackY - KnobSize / 2, KnobSize, KnobSize);
            using (var knob = new SolidBrush(Color.FromArgb(alpha, Theme.Knob)))
            {
                graphics.FillEllipse(knob, knobBounds);
            }
            if (Enabled && (Hovered || dragging))
            {
                using (var ring = new Pen(Theme.AccentHover, Math.Max(1, Ui.S(2))))
                {
                    graphics.DrawEllipse(ring, knobBounds);
                }
            }
            graphics.SmoothingMode = SmoothingMode.None;

            string text = Format(value);
            var textBox = new Rectangle(Width - TextWidth, 0, TextWidth, Height);
            TextRenderer.DrawText(graphics, text, Ui.Text(TypeSize.Caption), textBox, value == Origin && ShowsMeter ? Theme.Muted : Theme.Text,
                TextFormatFlags.Right | TextFormatFlags.Bottom | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    public sealed class FlatCombo : ComboBox
    {
        private const int WmPaint = 0x000F;

        public FlatCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = Ui.Text(TypeSize.Body);
            ItemHeight = Ui.S(22);
        }

        // windows draws a white border and arrow on flat combos, so i paint over them
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg != WmPaint)
            {
                return;
            }
            using (Graphics graphics = Graphics.FromHwnd(Handle))
            using (var inner = new Pen(Theme.Panel))
            using (var fill = new SolidBrush(Theme.Panel))
            using (var arrow = new Pen(Enabled ? Theme.Text : Theme.Muted, 1.5F * Ui.Scale))
            {
                int width = SystemInformation.VerticalScrollBarWidth + 2;
                Rectangle box = ClientRectangle;
                graphics.FillRectangle(fill, box.Right - width - 1, box.Top + 1, width, box.Height - 2);
                // a disabled combo gets a white edge just inside the border
                graphics.DrawRectangle(inner, box.Left + 1, box.Top + 1, box.Width - 3, box.Height - 3);
                // windows draws a square box, so the corners outside the rounding get the color behind it
                var edge = new Rectangle(box.Left, box.Top, box.Width - 1, box.Height - 1);
                using (GraphicsPath rounded = Ui.Round(edge, Ui.S(Radius.MD)))
                using (var outside = new Region(box))
                using (var behind = new SolidBrush(Parent?.BackColor ?? Theme.Background))
                {
                    outside.Exclude(rounded);
                    graphics.FillRegion(behind, outside);
                }
                Ui.DrawRound(graphics, Theme.Outline, edge, Ui.S(Radius.MD));
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int centerX = box.Right - width / 2 - 1;
                int centerY = box.Height / 2;
                graphics.DrawLines(arrow, new[]
                {
                    new Point(centerX - Ui.S(4), centerY - Ui.S(2)),
                    new Point(centerX, centerY + Ui.S(2)),
                    new Point(centerX + Ui.S(4), centerY - Ui.S(2)),
                });
            }
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0)
            {
                return;
            }
            bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (var brush = new SolidBrush(selected ? Theme.Accent : Theme.Panel))
            {
                e.Graphics.FillRectangle(brush, e.Bounds);
            }
            TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, e.Bounds, Enabled ? Theme.Text : Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    // click it and press the combo you want
    // a windows text box is shorter than a dropdown and can't be made taller with its text centered, so it sits
    // borderless inside a frame that is exactly a dropdown's height and draws the same border
    public sealed class FieldFrame : Panel
    {
        private static int fieldHeight;
        private static float fieldHeightScale;

        public FieldFrame(TextBox inner)
        {
            Inner = inner;
            inner.BorderStyle = BorderStyle.None;
            inner.BackColor = Theme.Panel;
            BackColor = Theme.Panel;
            Cursor = inner.Cursor;
            Height = FieldHeight;
            DoubleBuffered = true;
            Controls.Add(inner);
            Click += (_, __) => inner.Focus();
        }

        public TextBox Inner { get; }

        public static int FieldHeight
        {
            get
            {
                // the overlay moves between monitors with different scaling, so it's measured again per scale
                if (fieldHeight == 0 || Math.Abs(fieldHeightScale - Ui.Scale) > 0.01F)
                {
                    using (var combo = new FlatCombo())
                    {
                        combo.CreateControl();
                        fieldHeight = combo.Height;
                        fieldHeightScale = Ui.Scale;
                    }
                }
                return fieldHeight;
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int pad = Ui.S(Space.SM);
            Inner.SetBounds(pad, (Height - Inner.Height) / 2, Math.Max(1, Width - pad * 2), Inner.Height);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // the corners outside the rounding show what's behind the field
            e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            Ui.FillRound(e.Graphics, Theme.Panel, box, Ui.S(Radius.MD));
            Ui.DrawRound(e.Graphics, Theme.Outline, box, Ui.S(Radius.MD));
        }
    }

    public sealed class HotkeyBox : TextBox
    {
        public const string NoneText = "None";

        private const string Prompt = "Press keys...";
        private const string ClearablePrompt = "Press keys, or Delete for none";

        private readonly bool clearable;
        private string saved;

        public event Action<Hotkey> Captured;
        public event Action<bool> CaptureChanged;

        public HotkeyBox(bool clearable)
        {
            this.clearable = clearable;
            ReadOnly = true;
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = Ui.Text(TypeSize.Body);
            Cursor = Cursors.Hand;
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            saved = Text;
            Text = clearable ? ClearablePrompt : Prompt;
            CaptureChanged?.Invoke(true);
        }

        protected override void OnLeave(EventArgs e)
        {
            base.OnLeave(e);
            if (Text == Prompt || Text == ClearablePrompt)
            {
                Text = saved;
            }
            CaptureChanged?.Invoke(false);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Escape)
            {
                Parent?.Focus();
                return true;
            }
            if (code == Keys.Tab)
            {
                return base.ProcessCmdKey(ref message, keyData);
            }
            if (clearable && keyData == Keys.Delete)
            {
                Text = NoneText;
                saved = Text;
                Captured?.Invoke(null);
                Parent?.Focus();
                return true;
            }

            Hotkey hotkey = Hotkey.FromKeyData(keyData);
            if (hotkey != null)
            {
                Text = hotkey.ToString();
                saved = Text;
                Captured?.Invoke(hotkey);
                Parent?.Focus();
            }
            return true;
        }
    }

    public sealed class IconButton : PaintedControl
    {
        private string icon;

        public string Icon
        {
            get => icon;
            set => Change(ref icon, value);
        }

        public float IconSize { get; set; } = 14;
        public Color IconColor { get; set; } = Theme.Text;
        public Color HoverColor { get; set; } = Theme.Hover;
        public bool Boxed { get; set; }

        public IconButton(string icon)
        {
            this.icon = icon;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            if (Boxed)
            {
                // paired with a field, so it takes the field's corners and edge
                Ui.FillRound(graphics, Hovered ? Theme.Hover : Theme.Panel, box, Ui.S(Radius.MD));
                Ui.DrawRound(graphics, Theme.Outline, box, Ui.S(Radius.MD));
            }
            else if (Hovered && Enabled)
            {
                Ui.FillRound(graphics, HoverColor, box, Radius.Pill(box));
            }
            Ui.DrawIcon(graphics, icon, ClientRectangle, Enabled ? IconColor : Theme.Slash, IconSize);
        }
    }

    public sealed class ActionButton : PaintedControl
    {
        private string label;
        private string hint;
        private string icon;

        public bool Primary { get; set; }

        public string Label
        {
            get => label;
            set => Change(ref label, value);
        }

        public string Hint
        {
            get => hint;
            set => Change(ref hint, value);
        }

        public void SetIcon(string value)
        {
            Change(ref icon, value);
        }

        public ActionButton(string label, string icon = null, bool primary = false, string hint = null)
        {
            this.label = label;
            this.icon = icon;
            this.hint = hint;
            Primary = primary;
            // apply has to pull focus off a hotkey box so its capture ends first
            SetStyle(ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            Font font = Ui.Strong(TypeSize.Heading);
            Font small = Ui.Text(TypeSize.Caption);
            Color textColor = Enabled ? (Primary ? Color.White : Theme.Text) : Theme.Muted;

            if (Primary && Enabled)
            {
                Ui.FillRound(graphics, Hovered ? Theme.AccentHover : Theme.Accent, box, Radius.Pill(box));
            }
            else
            {
                Ui.FillRound(graphics, Hovered && Enabled ? Theme.Hover : Theme.Panel, box, Radius.Pill(box));
                Ui.DrawRound(graphics, Theme.Outline, box, Radius.Pill(box));
            }

            int iconWidth = icon == null ? 0 : Ui.S(18 + Space.SM);
            int textWidth = Ui.Measure(label, font);

            if (Primary)
            {
                int hintWidth = string.IsNullOrEmpty(hint) ? 0 : Ui.S(Space.SM) + Ui.Measure(hint, small);
                int x = (Width - iconWidth - textWidth - hintWidth) / 2;
                if (icon != null)
                {
                    Ui.DrawIcon(graphics, icon, new Rectangle(x, 0, Ui.S(18), Height), textColor, 14);
                    x += iconWidth;
                }
                Ui.DrawLine(graphics, label, font, new Rectangle(x, 0, textWidth + 2, Height), textColor);
                if (hintWidth > 0)
                {
                    Ui.DrawLine(graphics, hint, small, new Rectangle(x + textWidth + Ui.S(Space.SM), 0, hintWidth, Height), textColor);
                }
                return;
            }

            if (icon == null && string.IsNullOrEmpty(hint))
            {
                Ui.DrawLine(graphics, label, font, ClientRectangle, textColor, TextFormatFlags.HorizontalCenter);
                return;
            }

            int left = Ui.S(Space.LG);
            if (icon != null)
            {
                Ui.DrawIcon(graphics, icon, new Rectangle(left, 0, Ui.S(18), Height), textColor, 14);
                left += iconWidth;
            }
            Ui.DrawLine(graphics, label, font, new Rectangle(left, 0, textWidth + 2, Height), textColor);
            if (!string.IsNullOrEmpty(hint))
            {
                Ui.DrawLine(graphics, hint, small, new Rectangle(0, 0, Width - Ui.S(Space.LG), Height), Theme.Muted, TextFormatFlags.Right);
            }
        }
    }

    public sealed class LibraryTab : PaintedControl
    {
        private readonly string label;
        private readonly string icon;
        private bool selected;

        public bool Selected
        {
            get => selected;
            set => Change(ref selected, value);
        }

        public LibraryTab(string label, string icon = null)
        {
            this.label = label;
            this.icon = icon;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            Color color = selected || Hovered ? Theme.Text : Theme.Muted;
            // one of a few, so it reads like spindle's segmented control: the chosen one sits in a pill
            var pill = new Rectangle(Ui.S(2), Ui.S(2), Width - Ui.S(4) - 1, Height - Ui.S(4) - 1);
            if (selected || Hovered)
            {
                Ui.FillRound(graphics, selected ? Theme.Active : Theme.Hover, pill, Radius.Pill(pill));
            }
            // six tabs share the width, and Inter runs a little wide, so tabs use the body size
            Font font = Ui.Strong(TypeSize.Body);
            int textWidth = Ui.Measure(label, font);
            int iconWidth = icon == null ? 0 : Ui.S(18 + Space.SM);
            int x = (Width - iconWidth - textWidth) / 2;
            if (icon != null)
            {
                Ui.DrawIcon(graphics, icon, new Rectangle(x, 0, Ui.S(18), Height), color, 15);
            }
            Ui.DrawLine(graphics, label, font, new Rectangle(x + iconWidth, 0, textWidth + 2, Height), color);
        }
    }

    // one flat line in the sidebar, icon then title and hotkey, with something on the right
    public sealed class SidebarRow : PaintedControl
    {
        // 16 edge, 24 icon, 14 gap. anything that lines up with row titles uses this
        public const int TextLeft = 54;

        private string title;
        private string subtitle;
        private string trail;
        private Color trailColor = Theme.Text;

        public string Icon { get; set; }
        public Action<Graphics, Rectangle> IconPainter { get; set; }
        public bool Clickable { get; set; }

        public string Subtitle
        {
            get => subtitle;
            set => Change(ref subtitle, value);
        }

        public string Trail
        {
            get => trail;
            set => Change(ref trail, value);
        }

        public Color TrailColor
        {
            get => trailColor;
            set => Change(ref trailColor, value);
        }

        public SidebarRow(string title)
        {
            this.title = title;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            if (Clickable && Hovered)
            {
                var fill = new Rectangle(Ui.S(Space.SM), Ui.S(2), Width - Ui.S(Space.SM) * 2, Height - Ui.S(4));
                Ui.FillRound(graphics, Theme.Panel, fill, Ui.S(Radius.SM));
            }
            var iconBox = new Rectangle(Ui.S(Space.Edge), 0, Ui.S(24), Height);
            if (IconPainter != null)
            {
                IconPainter(graphics, iconBox);
            }
            else if (Icon != null)
            {
                Ui.DrawIcon(graphics, Icon, iconBox, Theme.Text, 18);
            }

            int left = Ui.S(TextLeft);
            int width = Width - left - Ui.S(60);
            int middle = Height / 2;
            Ui.DrawLine(graphics, title, Ui.Strong(TypeSize.Heading), new Rectangle(left, middle - Ui.S(22), width, Ui.S(23)), Theme.Text);
            Ui.DrawLine(graphics, subtitle ?? "", Ui.Text(TypeSize.Body), new Rectangle(left, middle + Ui.S(1), Width - left - Ui.S(Space.Edge), Ui.S(19)), Theme.Muted);

            if (trail != null)
            {
                Ui.DrawIcon(graphics, trail, new Rectangle(Width - Ui.S(Space.Edge + 22), 0, Ui.S(22), Height), trailColor, 15);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            if (Clickable)
            {
                base.OnClick(e);
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            Cursor = Clickable ? Cursors.Hand : Cursors.Default;
            base.OnMouseEnter(e);
        }
    }

    public sealed class SegmentToggle : PaintedControl
    {
        private readonly string[] options;
        private int selected;
        private int hover = -1;

        public event Action Changed;

        public int Selected
        {
            get => selected;
            set => Change(ref selected, value);
        }

        public SegmentToggle(params string[] options)
        {
            this.options = options;
            Cursor = Cursors.Hand;
            // the same 4px inset on every side and between segments
            int width = Ui.S(Inset);
            foreach (string option in options)
            {
                width += SegmentWidth(option) + Ui.S(Inset);
            }
            Size = new Size(width, Ui.S(Space.Control));
        }

        private const int Inset = Space.XS;

        private static int SegmentWidth(string option)
        {
            return Ui.Measure(option, Ui.Text(TypeSize.Body)) + Ui.S(Space.XL);
        }

        private Rectangle Segment(int index)
        {
            int x = Ui.S(Inset);
            for (int i = 0; i < index; i++)
            {
                x += SegmentWidth(options[i]) + Ui.S(Inset);
            }
            return new Rectangle(x, Ui.S(Inset), SegmentWidth(options[index]), Height - Ui.S(Inset) * 2 - 1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            // outer corner is the inner one plus the inset, so the gap reads even
            Ui.FillRound(graphics, Theme.Background, box, Radius.Pill(box));
            Ui.DrawRound(graphics, Theme.Outline, box, Radius.Pill(box));
            for (int i = 0; i < options.Length; i++)
            {
                Rectangle segment = Segment(i);
                if (i == selected)
                {
                    Ui.FillRound(graphics, Theme.Active, segment, Radius.Pill(segment));
                }
                Color color = i == selected || i == hover ? Theme.Text : Theme.Muted;
                Ui.DrawLine(graphics, options[i], Ui.Text(TypeSize.Body), segment, color, TextFormatFlags.HorizontalCenter);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int found = -1;
            for (int i = 0; i < options.Length; i++)
            {
                if (Segment(i).Contains(e.Location))
                {
                    found = i;
                }
            }
            Change(ref hover, found);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            for (int i = 0; i < options.Length; i++)
            {
                if (Segment(i).Contains(e.Location) && i != selected)
                {
                    Selected = i;
                    Changed?.Invoke();
                }
            }
        }
    }

    // shows how far along something is, and seeks when it's interactive
    // a progress or scrub bar. with Trim on, it also shows the part being kept, with a handle at each end
    public sealed class ProgressLine : PaintedControl
    {
        private const int HandleGrab = 10;

        private double value;
        private bool dragging;
        private int draggingHandle = -1;
        private bool trimVisible;
        private double trimStart;
        private double trimEnd = 1;

        public event Action<double> Seeking;
        // while a handle moves; start and end are 0 to 1
        public event Action<double, double> TrimChanged;

        public bool Interactive { get; set; }
        public bool Dragging => dragging;

        public double Value
        {
            get => value;
            set => Change(ref this.value, Math.Max(0, Math.Min(1, value)));
        }

        public bool TrimVisible
        {
            get => trimVisible;
            set => Change(ref trimVisible, value);
        }

        public double TrimStart => trimStart;
        public double TrimEnd => trimEnd;

        public void SetTrim(double start, double end)
        {
            trimStart = Math.Max(0, Math.Min(start, end));
            trimEnd = Math.Min(1, Math.Max(start, end));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            int thickness = Ui.S(6);
            var track = new Rectangle(0, (Height - thickness) / 2, Width - 1, thickness);
            Ui.FillRound(graphics, trimVisible ? Theme.Border : Theme.Active, track, thickness / 2);
            if (trimVisible)
            {
                // the part that's kept is lighter, what's cut off stays dark
                int from = X(trimStart);
                int to = X(trimEnd);
                Ui.FillRound(graphics, Theme.Slash, new Rectangle(from, track.Y, Math.Max(to - from, thickness), thickness), thickness / 2);
            }
            int filled = (int)Math.Round(track.Width * value);
            if (filled > 0)
            {
                Ui.FillRound(graphics, Theme.Accent, new Rectangle(track.X, track.Y, Math.Max(filled, thickness), thickness), thickness / 2);
            }
            if (trimVisible)
            {
                int handleWidth = Ui.S(6);
                int handleHeight = Math.Min(Height - Ui.S(4), Ui.S(26));
                foreach (double at in new[] { trimStart, trimEnd })
                {
                    var handle = new Rectangle(X(at) - handleWidth / 2, (Height - handleHeight) / 2, handleWidth, handleHeight);
                    Ui.FillRound(graphics, Theme.Text, handle, handleWidth / 2);
                }
            }
        }

        private int X(double at)
        {
            return (int)Math.Round((Width - 1) * at);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Interactive)
            {
                return;
            }
            dragging = true;
            draggingHandle = -1;
            if (trimVisible)
            {
                int toStart = Math.Abs(e.X - X(trimStart));
                int toEnd = Math.Abs(e.X - X(trimEnd));
                if (Math.Min(toStart, toEnd) <= Ui.S(HandleGrab))
                {
                    draggingHandle = toStart <= toEnd ? 0 : 1;
                }
            }
            Seek(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                Seek(e.X);
            }
            else if (Interactive)
            {
                bool nearHandle = trimVisible && Math.Min(Math.Abs(e.X - X(trimStart)), Math.Abs(e.X - X(trimEnd))) <= Ui.S(HandleGrab);
                Cursor = nearHandle ? Cursors.SizeWE : Cursors.Hand;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            draggingHandle = -1;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            Cursor = Interactive ? Cursors.Hand : Cursors.Default;
            base.OnMouseEnter(e);
        }

        private void Seek(int x)
        {
            double at = Math.Max(0, Math.Min(1, (double)x / Math.Max(1, Width - 1)));
            if (draggingHandle == 0)
            {
                trimStart = Math.Min(at, trimEnd);
                TrimChanged?.Invoke(trimStart, trimEnd);
                at = trimStart;
            }
            else if (draggingHandle == 1)
            {
                trimEnd = Math.Max(at, trimStart);
                TrimChanged?.Invoke(trimStart, trimEnd);
                at = trimEnd;
            }
            // the video follows the handle, so the cut point is what's on screen
            Value = at;
            Seeking?.Invoke(value);
        }
    }

    public sealed class Breadcrumb : PaintedControl
    {
        private readonly List<KeyValuePair<string, Action>> parts = new List<KeyValuePair<string, Action>>();
        private readonly List<Rectangle> boxes = new List<Rectangle>();
        private string count;
        private int hover = -1;

        public void Set(string count, params KeyValuePair<string, Action>[] parts)
        {
            this.count = count;
            this.parts.Clear();
            this.parts.AddRange(parts);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            boxes.Clear();
            Font font = Ui.Strong(TypeSize.Heading);
            int x = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                bool last = i == parts.Count - 1;
                int width = Math.Min(Ui.Measure(parts[i].Key, font) + 2, Math.Max(0, Width - x));
                var box = new Rectangle(x, 0, width, Height);
                boxes.Add(box);
                Ui.DrawLine(graphics, parts[i].Key, font, box, last || i == hover ? Theme.Text : Theme.Muted);
                x += width;
                if (!last)
                {
                    Ui.DrawLine(graphics, "/", font, new Rectangle(x + Ui.S(8), 0, Ui.S(12), Height), Theme.Slash);
                    x += Ui.S(24);
                }
            }
            if (!string.IsNullOrEmpty(count) && x < Width)
            {
                Ui.DrawLine(graphics, count, Ui.Text(TypeSize.Body), new Rectangle(x + Ui.S(14), 0, Width - x - Ui.S(14), Height), Theme.Muted);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int found = -1;
            for (int i = 0; i < boxes.Count - 1; i++)
            {
                if (boxes[i].Contains(e.Location))
                {
                    found = i;
                }
            }
            Change(ref hover, found);
            Cursor = found >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            for (int i = 0; i < boxes.Count - 1; i++)
            {
                if (boxes[i].Contains(e.Location))
                {
                    parts[i].Value?.Invoke();
                    return;
                }
            }
        }
    }
}
