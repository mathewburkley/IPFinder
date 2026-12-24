// IP Finder — shared window, appearance and device scan controls.
// DeviceGrid.cs and DeviceDetails.cs display the scanner's results.
// SwitchView.cs holds the switch tracing controls and their operation.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace IPFinder
{
    static class Theme
    {
        public static bool Dark { get; private set; } = true;
        static Color PickColor(int light, int dark) { return Color.FromArgb(255, Color.FromArgb(Dark ? dark : light)); }
        public static Color Bg => PickColor(0xf6f8f9, 0x12181a);
        public static Color Card => PickColor(0xffffff, 0x1a2124);
        public static Color Subtle => PickColor(0xeef3f5, 0x202a2e);
        public static Color Border => PickColor(0xd2dfe2, 0x344247);
        public static Color ScrollThumb => PickColor(0x83999f, 0x5b6f76);
        public static Color Ink => PickColor(0x16262c, 0xedf3f4);
        public static Color Muted => PickColor(0x49616a, 0xa9bcc1);
        public static Color Accent => PickColor(0x00685d, 0x7de1cd);
        public static Color Primary => PickColor(0x00776a, 0x80dfca);
        public static Color OnPrimary => PickColor(0xffffff, 0x082c28);
        public static Color Selection => PickColor(0xd5f1eb, 0x203a37);
        public static Color Live => PickColor(0x10734c, 0x80d9a8);
        public static Color Warning => PickColor(0x905500, 0xffc480);
        public static Color Error => PickColor(0xa32319, 0xff998f);
        public static readonly Font Icon = new Font("Segoe MDL2 Assets", 10f);
        public static readonly Font TabIcon = new Font(Icon.FontFamily, 12f);

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public static void ApplyTitleBar(Form window)
        {
            if (!window.IsHandleCreated) return;
            int dark = Dark ? 1 : 0;
            try { DwmSetWindowAttribute(window.Handle, 20, ref dark, sizeof(int)); } catch { }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string style, string parts);

        // Vertical scrollbars are covered by our own ScrollStrip. Ask Windows for File Explorer's dark or
        // light set as well, for the sideways scrollbar and the moment before a strip appears.
        public static void ApplyScrollBar(Control c)
        {
            if (!c.IsHandleCreated) return;
            try { SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null); } catch { }
        }

        // Windows only creates a scrollbar when it's first needed, which can be long after the theme was applied.
        public static void ThemeScrollBarWhenCreated(Control c) { c.HandleCreated += (s, e) => ApplyScrollBar(c); }

        static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                               "IPFinder", "appearance.txt");

        public static void Load()
        {
            try { Dark = !File.Exists(FileName) || File.ReadAllText(FileName).Trim() != "Light"; }
            catch (Exception ex) { Log.Write("Read appearance: " + ex.Message); }
        }

        public static bool Save(bool dark)
        {
            Dark = dark;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FileName));
                File.WriteAllText(FileName, Dark ? "Dark" : "Light");
                return true;
            }
            catch (Exception ex) { Log.Write("Save appearance: " + ex.Message); return false; }
        }

        // DPI scaling: S(10) = 10 px on a normal screen, 15 px at 150% scaling, etc.
        public static float Scale = 1f;
        public static int S(float v) { return (int)Math.Round(v * Scale); }

        public enum W { Regular, Semibold, Bold }
        static readonly Dictionary<string, Font> cache = new Dictionary<string, Font>();
        static string sans, semi, mono;

        static string Pick(params string[] names)
        {
            var have = new HashSet<string>(FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var n in names) if (have.Contains(n)) return n;
            return FontFamily.GenericSansSerif.Name;
        }

        // Font sizes are in points (pt). 1 pt = 1.333 px at 96 DPI.
        public static Font F(float pt, W weight = W.Regular, bool monospace = false)
        {
            if (sans == null) { sans = Pick("Segoe UI", "DejaVu Sans"); semi = Pick("Segoe UI Semibold", "Segoe UI", "DejaVu Sans"); mono = Pick("Cascadia Mono", "Consolas", "DejaVu Sans Mono"); }
            string fam = monospace ? mono : (weight == W.Semibold ? semi : sans);
            var style = (weight == W.Bold || (weight == W.Semibold && fam == sans)) ? FontStyle.Bold : FontStyle.Regular;
            if (monospace) style = FontStyle.Regular;
            var key = fam + pt + style;
            Font f;
            if (!cache.TryGetValue(key, out f)) { f = new Font(fam, pt, style, GraphicsUnit.Point); cache[key] = f; }
            return f;
        }

    }

    // ------------------------------------------------------------------ drawing helpers
    static class Gfx
    {
        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Hq(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        const TextFormatFlags Base = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        public static void Text(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags fl = TextFormatFlags.Left | TextFormatFlags.Top)
        { TextRenderer.DrawText(g, s, f, r, c, fl | Base); }

        public static void TextCenter(Graphics g, string s, Font f, Color c, Rectangle r)
        { TextRenderer.DrawText(g, s, f, r, c, Base | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis); }

        // Draws wrapped text and returns the height it used.
        public static int Wrap(Graphics g, string s, Font f, Color c, int x, int y, int w)
        {
            var fl = TextFormatFlags.WordBreak | Base;
            var sz = TextRenderer.MeasureText(g, s, f, new Size(w, 10000), fl);
            TextRenderer.DrawText(g, s, f, new Rectangle(x, y, w, sz.Height + 2), c, fl);
            return sz.Height;
        }
        public static int WrapHeight(string s, Font f, int w)
        { return TextRenderer.MeasureText(s, f, new Size(w, 10000), TextFormatFlags.WordBreak | Base).Height; }

        public static Size Measure(string s, Font f) { return TextRenderer.MeasureText(s ?? "", f, new Size(int.MaxValue, int.MaxValue), Base); }

        public static void FillRound(Graphics g, Color c, RectangleF r, float rad) { using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p); }
        public static void StrokeRound(Graphics g, Color c, RectangleF r, float rad, float w = 1) { using (var p = Round(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p); }
        public static void Dot(Graphics g, Color c, float cx, float cy, float d) { using (var b = new SolidBrush(c)) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d); }

        // Lucide Network (https://lucide.dev/icons/network), see Lucide-LICENSE.txt. Shrinking the
        // 24 x 24 original to 16 pixels puts its lines between pixels, which looks blurry. So draw
        // the same shape from whole pixels: three boxes on a 3 x 3 layout, joined by a branch.
        public static void NetworkIcon(Graphics g, Color color, Rectangle bounds)
        {
            int line = Theme.S(1), box = Theme.S(5.33f);
            if ((box - line) % 2 != 0) box--;   // so a line can sit exactly in the middle of a box
            int left = bounds.X + (bounds.Width - 3 * box) / 2, top = bounds.Y + (bounds.Height - 3 * box) / 2;
            float half = line / 2f;             // a pen draws half its width on each side of its path
            foreach (var corner in new[] { new Point(left + box, top), new Point(left, top + 2 * box), new Point(left + 2 * box, top + 2 * box) })
                StrokeRound(g, color, new RectangleF(corner.X + half, corner.Y + half, box - line, box - line), Theme.S(1), line);

            int middle = (box - line) / 2;      // from a box's edge to the line through its middle
            using (var brush = new SolidBrush(color))
            {
                int branch = top + box + middle;
                g.FillRectangle(brush, left + middle, branch, 2 * box + line, line);                            // across
                g.FillRectangle(brush, left + box + middle, top + box, line, middle);                           // up to the top box
                g.FillRectangle(brush, left + middle, branch, line, top + 2 * box - branch);                    // down to the left box
                g.FillRectangle(brush, left + 2 * box + middle, branch, line, top + 2 * box - branch);          // down to the right box
            }
        }

    }

    // Use the Windows button's keyboard, focus and click behaviour with our own colours.
    class FlatButton : Button
    {
        public enum Kind { Primary, Secondary, Subtle, Tab, ActiveTab }
        Kind style;
        public Kind Style { get => style; set { if (style != value) { style = value; Invalidate(); } } }
        public float FontPt = 9.5f;
        public string Symbol;
        public Action<Graphics, Color, Rectangle> DrawIcon;
        public bool Chevron;

        public FlatButton(string text, Kind kind, string symbol = null)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            UseMnemonic = false;
            Text = text;
            Style = kind;
            Symbol = symbol;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Gfx.Hq(g);
            g.Clear(Parent.BackColor);
            bool hover = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            bool tab = Style == Kind.Tab || Style == Kind.ActiveTab;
            bool primary = Style == Kind.Primary && Enabled;
            Color fg = primary ? Theme.OnPrimary : !Enabled || Style == Kind.Tab ? Theme.Muted :
                       Style == Kind.ActiveTab ? Theme.Accent : Theme.Ink;
            var r = new RectangleF(1, 1, Width - 2, Height - 2);
            if (Style == Kind.Primary || Style == Kind.Secondary || hover)
            {
                var bg = primary ? (hover ? Theme.Accent : Theme.Primary) : hover || !Enabled ? Theme.Subtle : Theme.Card;
                Gfx.FillRound(g, bg, r, Theme.S(6));
                if (!primary && !tab) Gfx.StrokeRound(g, hover ? Theme.Muted : Theme.Border, r, Theme.S(6));
            }
            if (Style == Kind.ActiveTab)
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, 0, Height - Theme.S(2), Width, Theme.S(2));
            var f = Theme.F(FontPt, Theme.W.Semibold);
            int gap = Theme.S(22), lead = Symbol != null || DrawIcon != null ? gap : 0, tail = Chevron ? gap : 0;
            int w = Math.Min(Width - Theme.S(12), Gfx.Measure(Text, f).Width + lead + tail);
            int x = (Width - w) / 2;
            var icon = new Rectangle(x, 0, lead, Height);
            if (DrawIcon != null) DrawIcon(g, fg, icon);
            else if (Symbol != null) Gfx.TextCenter(g, Symbol, tab ? Theme.TabIcon : Theme.Icon, fg, icon);
            if (Chevron) Gfx.TextCenter(g, "\uE70D", Theme.Icon, fg, new Rectangle(x + w - tail, 0, tail, Height));
            Gfx.TextCenter(g, Text, f, fg, new Rectangle(x + lead, 0, Math.Max(1, w - lead - tail), Height));
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), fg, Parent.BackColor);
        }
    }

    class Surface : Panel
    {
        public Surface() { DoubleBuffered = ResizeRedraw = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Gfx.Hq(g);
            g.Clear(Theme.Bg);
            var box = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Gfx.FillRound(g, Theme.Card, box, Theme.S(8));
            Gfx.StrokeRound(g, Theme.Border, box, Theme.S(8));
            base.OnPaint(e);
        }
    }

    // Windows draws scrollbars in its own greys, which don't match our colours. This sits on top of a
    // Windows scrollbar and draws it our way. The real one stays underneath: it still works out how far
    // the content can scroll, and we copy its position.
    class ScrollStrip : Control
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ScrollInfo { public int Size, Mask, Min, Max, Page, Pos, TrackPos; }
        [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr h, int bar, ref ScrollInfo info);

        readonly Control target;         // a scrollbar, or a control with one along its right edge
        readonly Action<int> scrollTo;   // moves the content to a position
        ScrollInfo now;
        int grab = -1;                   // while dragging: how far down the thumb the mouse took hold
        int dragStart, startPosition;
        public int HeaderHeight;         // leaves room beside a table's heading row
        public Action<MouseEventArgs> Wheel;

        // Add target to its parent first, so the strip can go on top of it.
        public ScrollStrip(Control target, Action<int> scrollTo)
        {
            this.target = target;
            this.scrollTo = scrollTo;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Visible = false;
            target.Parent.Controls.Add(this);
            BringToFront();
            Application.Idle += FollowTarget;   // runs whenever the window has finished handling input
        }

        protected override void Dispose(bool disposing)
        {
            Application.Idle -= FollowTarget;
            base.Dispose(disposing);
        }

        void FollowTarget(object sender, EventArgs e)
        {
            if (!target.IsHandleCreated) return;
            var panel = target as Panel;
            Visible = panel != null ? panel.VerticalScroll.Visible : target.Visible;
            if (!Visible) return;
            bool isBar = target is ScrollBar;
            int width = isBar ? target.Width : SystemInformation.VerticalScrollBarWidth;
            SetBounds(target.Right - width, target.Top, width, target.Height);
            var info = new ScrollInfo { Size = Marshal.SizeOf(typeof(ScrollInfo)), Mask = 7 };   // 7 = range, page and position
            GetScrollInfo(target.Handle, isBar ? 2 : 1, ref info);
            if (info.Equals(now)) return;
            now = info;
            Invalidate();
        }

        int Track => Height - HeaderHeight;
        int Range => now.Max - now.Min + 1 - now.Page;   // how far the content can move

        // The part you drag. Empty when everything already fits.
        Rectangle Thumb()
        {
            if (now.Page <= 0 || Range <= 0) return Rectangle.Empty;
            int h = Math.Max(Theme.S(28), Track * now.Page / (Range + now.Page));
            if (h >= Track) return Rectangle.Empty;
            return new Rectangle(0, HeaderHeight + (int)((long)(Track - h) * (now.Pos - now.Min) / Range), Width, h);
        }

        void ScrollBy(int distance)
        {
            scrollTo(Math.Max(now.Min, Math.Min(now.Min + Range, now.Pos + distance)));
            FollowTarget(null, null);
        }

        void DragTo(int y)
        {
            var thumb = Thumb();
            if (thumb.IsEmpty) return;
            // Measure from the start of the drag. The grid rounds to whole rows, so
            // measuring from the last rounded position would accumulate an error.
            int travel = Track - thumb.Height, top = y - grab - HeaderHeight;
            int position = top <= 0 ? now.Min : top >= travel ? now.Min + Range :
                startPosition + (int)Math.Round((double)(y - dragStart) * Range / travel);
            ScrollBy(position - now.Pos);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            var thumb = Thumb();
            if (e.Button != MouseButtons.Left || thumb.IsEmpty) return;
            bool onThumb = e.Y >= thumb.Top && e.Y < thumb.Bottom;
            grab = onThumb ? e.Y - thumb.Top : thumb.Height / 2;
            dragStart = thumb.Top + grab;
            startPosition = now.Pos;
            if (!onThumb) DragTo(e.Y);   // a click on the track jumps there
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e) { if (grab >= 0) DragTo(e.Y); }
        protected override void OnMouseCaptureChanged(EventArgs e) { grab = -1; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Wheel != null) { Wheel(e); FollowTarget(null, null); }
            else if (Range > 0) ScrollBy(-Math.Sign(e.Delta) * Math.Max(1, now.Page / 3));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
            using (var b = new SolidBrush(Theme.Subtle)) g.FillRectangle(b, 0, 0, Width, HeaderHeight);
            var thumb = Thumb();
            if (thumb.IsEmpty) return;
            Gfx.Hq(g);
            bool active = grab >= 0 || ClientRectangle.Contains(PointToClient(MousePosition));
            thumb.Inflate(-(Width - Theme.S(6)) / 2, -Theme.S(3));
            Gfx.FillRound(g, active ? Theme.Muted : Theme.ScrollThumb, thumb, Theme.S(3));
        }
    }

    class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { }

        public static ContextMenuStrip CreateMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new MenuRenderer(), ShowImageMargin = false, Font = Theme.F(10) };
            // WinForms still needs the menu after Closed to finish the click.
            // Queue cleanup for the next pass through the UI message loop.
            menu.Closed += (s, e) => menu.BeginInvoke(new Action(menu.Dispose));
            return menu;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? Theme.Ink : Theme.Muted; base.OnRenderItemText(e); }
        class MenuColors : ProfessionalColorTable
        {
            public override Color MenuItemSelected { get { return Theme.Subtle; } }
            public override Color MenuItemBorder { get { return Theme.Subtle; } }
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
            public override Color SeparatorDark { get { return Theme.Border; } }
            public override Color SeparatorLight { get { return Theme.Card; } }
        }
    }

    partial class MainForm : Form
    {
        enum ScanState { Idle, Scanning, Stopping, Done }

        readonly bool demo;
        readonly DeviceTable table = new DeviceTable();
        readonly IScanner scanner;
        ScanState state = ScanState.Idle;
        List<AdapterInfo> adapters = new List<AdapterInfo>();
        readonly List<AdapterInfo> activeAdapters = new List<AdapterInfo>();
        string selectedAdapterId, scanAdapterId, connectedKey;
        AdapterInfo scannedWifi;
        bool wifiChanged;
        List<Device> snapshot = new List<Device>();
        double scanStart, lastSlow, lastAdapter, toastUntil;
        int lastVersion = -1;
        bool closing, busyConnecting;
        volatile bool closeRequested;   // Connect and Blink finish their network work before the window closes
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 33 };

        readonly FlatButton appearance = new FlatButton("", FlatButton.Kind.Subtle);
        readonly FlatButton moreBtn = new FlatButton("•••", FlatButton.Kind.Subtle) { AccessibleName = "More options" };
        readonly FlatButton update = new FlatButton("", FlatButton.Kind.Secondary, "\uE896") { Visible = false };
        readonly Label title = Caption(18, Theme.W.Bold), subtitle = Caption();
        readonly FlatButton adapter = new FlatButton("", FlatButton.Kind.Secondary, "\uE7F4") { Chevron = true, AccessibleName = "Network adapter" };
        const string DiscoverLabel = "Discover Devices";
        readonly FlatButton scan = new FlatButton(DiscoverLabel, FlatButton.Kind.Primary, "\uE72C");
        readonly Surface searchBox = new Surface(), results = new Surface(), inspector = new Surface();
        readonly TextBox filter = new TextBox { BorderStyle = BorderStyle.None, Font = Theme.F(10), AccessibleName = "Search devices" };
        readonly Label searchHint = Caption();
        readonly Label magnifier = new Label { Font = Theme.Icon, Text = "\uE721", TextAlign = ContentAlignment.MiddleCenter };
        readonly Label scanStatus = Caption(), count = Caption(), emptyTitle = Caption(13, Theme.W.Semibold), emptyHelp = Caption(10);
        readonly DeviceGrid grid = new DeviceGrid();
        readonly FlatButton export = new FlatButton("Export", FlatButton.Kind.Secondary);
        readonly Panel detailsHost = new Panel { AutoScroll = true };
        readonly DeviceDetails info = new DeviceDetails();
        const string ConnectLabel = "Connect & open web interface";
        const string ConnectNote = "Connecting to a device may temporarily change your local IP address. " +
                                   "Select Restore or close IP Finder to revert your network settings.";
        readonly FlatButton connect = new FlatButton(ConnectLabel, FlatButton.Kind.Primary, "\uE8A7");
        readonly FlatButton copyIp = new FlatButton("Copy IP address", FlatButton.Kind.Secondary, "\uE8C8");
        readonly Label connectHint = Caption(9);
        readonly Panel footer = new Panel();
        readonly Label link = Caption(9), laptop = Caption(9), network = Caption(9);
        readonly FlatButton restore = new FlatButton("Restore", FlatButton.Kind.Secondary, "\uE7A7");
        readonly Label toast = Caption(10, Theme.W.Semibold);
        readonly ToolTip tips = new ToolTip();

        static Label Caption(float size = 9.5f, Theme.W weight = Theme.W.Regular)
        {
            return new Label { Font = Theme.F(size, weight), TextAlign = ContentAlignment.MiddleLeft,
                               AutoEllipsis = true, UseMnemonic = false };
        }

        static MainForm()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = Math.Max(1f, g.DpiX / 96f);
            Theme.Load();
        }

        public MainForm(bool demoMode)
        {
            demo = demoMode;
            scanner = demo ? (IScanner)new DemoScanner(table) : new Scanner(table);
            Text = demo ? "IP Finder   ·   Demo" : "IP Finder";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = ResizeRedraw = true;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            MinimumSize = new Size(Math.Min(area.Width, Theme.S(764)), Math.Min(area.Height, Theme.S(493)));
            Size = new Size(Math.Min(area.Width - Theme.S(24), Theme.S(1240)), Math.Min(area.Height - Theme.S(24), Theme.S(774)));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            SetupSwitch();
            Controls.AddRange(new Control[] { update, appearance, moreBtn, title, subtitle, adapter, scan,
                searchBox, export, scanStatus, results, inspector, footer, toast });
            searchBox.Controls.AddRange(new Control[] { searchHint, filter, magnifier });
            results.Controls.AddRange(new Control[] { emptyTitle, emptyHelp, grid, count });
            inspector.Controls.AddRange(new Control[] { detailsHost, copyIp, connect, connectHint });
            detailsHost.Controls.Add(info);
            Theme.ThemeScrollBarWhenCreated(detailsHost);
            new ScrollStrip(detailsHost, y => detailsHost.AutoScrollPosition = new Point(0, y));
            footer.Controls.AddRange(new Control[] { link, laptop, network, restore });
            scanStatus.TextAlign = network.TextAlign = ContentAlignment.MiddleRight;
            emptyTitle.TextAlign = emptyHelp.TextAlign = toast.TextAlign = ContentAlignment.MiddleCenter;
            emptyHelp.TextChanged += (s, e) => PlaceEmptyMessage();
            toast.Visible = false;
            tips.SetToolTip(moreBtn, "More options");
            tips.SetToolTip(update, "Download the newest IP Finder from GitHub");
            update.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + Program.DownloadPage + "\""); } catch { } };
            appearance.Click += (s, e) => {
                bool saved = Theme.Save(!Theme.Dark);
                ApplyTheme();
                if (!saved) ShowToast("Couldn't save this appearance for next time.", true);
            };
            moreBtn.Click += (s, e) => ShowMoreMenu();
            adapter.Click += (s, e) => ShowAdapterMenu();
            scan.Click += (s, e) => { if (state == ScanState.Scanning) StopScan(); else StartScan(); };
            searchHint.Click += (s, e) => filter.Focus();
            searchHint.Cursor = Cursors.IBeam;
            filter.GotFocus += (s, e) => searchHint.Hide();
            filter.LostFocus += (s, e) => searchHint.Visible = filter.Text.Length == 0;
            filter.TextChanged += (s, e) => {
                searchHint.Visible = !filter.Focused && filter.Text.Length == 0;
                grid.RefreshRows(snapshot, filter.Text);
            };
            magnifier.Click += (s, e) => filter.Focus();
            grid.DeviceChanged += ShowSelection;
            copyIp.Click += (s, e) => CopyText(grid.Selected?.PrimaryIp, "IP address");
            grid.CopyRequested += CopyText;
            grid.TicksChanged += UpdateResults;
            export.Click += (s, e) => ShowExportMenu();
            tips.SetToolTip(export, "Tick devices to export only those. With nothing ticked, every device is exported.");
            info.CopyRequested += CopyText;
            connect.Click += (s, e) => OnConnect(grid.Selected);
            restore.Click += (s, e) => RestoreNetwork();
            Resize += (s, e) => DoLayout();
            FormClosing += OnClosingForm;
            Shown += (s, e) => { ApplyTheme(); DoLayout(); StartupRestore(); CheckForUpdate(); };
            FormClosed += (s, e) => { anim.Dispose(); tips.Dispose(); };

            RefreshAdapters();
            ApplyTheme();
            DoLayout();
            ShowSelection();
            UpdateAll();
            anim.Tick += (s, e) => Tick();
            anim.Start();
        }

        void ApplyTheme()
        {
            Theme.ApplyTitleBar(this);
            BackColor = Theme.Bg;
            appearance.Text = Theme.Dark ? "Dark" : "Light";
            appearance.Symbol = Theme.Dark ? "\uE708" : "\uE706";
            appearance.AccessibleDescription = Theme.Dark ? "Switch to light mode" : "Switch to dark mode";
            tips.SetToolTip(appearance, appearance.AccessibleDescription);
            title.ForeColor = filter.ForeColor = emptyTitle.ForeColor = Theme.Ink;
            subtitle.ForeColor = searchHint.ForeColor = magnifier.ForeColor = emptyHelp.ForeColor = count.ForeColor = connectHint.ForeColor = Theme.Muted;
            inspector.BackColor = detailsHost.BackColor = info.BackColor = results.BackColor = searchBox.BackColor = filter.BackColor = Theme.Card;
            Theme.ApplyScrollBar(detailsHost);
            grid.ApplyTheme();
            ApplySwitchTheme();
            UpdateAll();
            Invalidate(true);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (!switchMode && keys == (Keys.Control | Keys.F)) { filter.Focus(); filter.SelectAll(); return true; }
            if (filter.Focused && keys == Keys.Escape) { filter.Clear(); return true; }
            return base.ProcessCmdKey(ref msg, keys);
        }

        void FitDetails()
        {
            if (detailsHost.Width <= 0) return;
            detailsHost.SuspendLayout();
            info.Width = detailsHost.Width;
            info.FitContent();
            if (info.Height > detailsHost.Height)
            {
                info.Width -= SystemInformation.VerticalScrollBarWidth + Theme.S(6);
                info.FitContent();
            }
            detailsHost.ResumeLayout(true);
        }

        void PlaceEmptyMessage()
        {
            int w = Math.Min(Theme.S(600), grid.Width - Theme.S(24));
            int top = grid.Top + grid.ColumnHeadersHeight;
            int room = grid.Bottom - top;
            if (w <= 0 || room <= 0) return;
            if (grid.Controls.OfType<HScrollBar>().Any(bar => bar.Visible)) room -= SystemInformation.HorizontalScrollBarHeight;
            emptyHelp.Font = Theme.F(room < Theme.S(170) ? 9 : 10);
            int textH = emptyHelp.GetPreferredSize(new Size(w, 0)).Height + Theme.S(3);
            int titleH = Theme.S(32);
            emptyTitle.SetBounds((results.Width - w) / 2, top + Math.Max(0, (room - titleH - textH) / 2), w, titleH);
            emptyHelp.SetBounds(emptyTitle.Left, emptyTitle.Bottom, w, textH);
        }

        void DoLayout()
        {
            if (WindowState == FormWindowState.Minimized || closing) return;
            int w = ClientSize.Width, h = ClientSize.Height;
            bool compact = w < Theme.S(1020) || h < Theme.S(620);
            int pad = Theme.S(compact ? 12 : 20), gap = Theme.S(compact ? 10 : 16);
            int nav = Theme.S(compact ? 42 : 48);
            deviceTab.SetBounds(pad, 0, Theme.S(154), nav);
            switchTab.SetBounds(deviceTab.Right + gap, 0, Theme.S(148), nav);
            moreBtn.SetBounds(w - pad - Theme.S(40), Theme.S(4), Theme.S(40), nav - Theme.S(8));
            appearance.SetBounds(moreBtn.Left - Theme.S(88), moreBtn.Top, Theme.S(84), moreBtn.Height);
            int updateWidth = Gfx.Measure(update.Text, Theme.F(update.FontPt, Theme.W.Semibold)).Width + Theme.S(48);
            update.SetBounds(appearance.Left - Theme.S(8) - updateWidth, moreBtn.Top, updateWidth, moreBtn.Height);

            int barH = Theme.S(44);
            footer.SetBounds(0, h - barH, w, barH);
            link.SetBounds(pad, 0, Theme.S(180), barH);
            laptop.SetBounds(link.Right, 0, Theme.S(194), barH);
            restore.SetBounds(w - pad - Theme.S(106), Theme.S(5), Theme.S(106), barH - Theme.S(10));
            int end = restore.Visible ? restore.Left - gap : w - pad;
            network.SetBounds(laptop.Right, 0, Math.Max(0, end - laptop.Right), barH);

            int top = nav + pad, bottom = footer.Top - pad;
            int side = Math.Max(Theme.S(286), Math.Min(Theme.S(370), w * 28 / 100));
            int right = switchMode ? w - pad : w - pad - side - gap;
            var command = switchMode ? find : scan;
            int commandWidth = Theme.S(switchMode ? 126 : 164);
            command.SetBounds(right - commandWidth, top, commandWidth, Theme.S(38));
            int aw = Math.Min(Theme.S(compact ? 325 : 238), command.Left - pad - Theme.S(8));
            adapter.SetBounds(command.Left - Theme.S(8) - aw, top, aw, command.Height);
            title.Text = switchMode ? "Switch Port Locator" : deviceTab.Text;
            subtitle.Text = switchMode ? "Identify the network switch and physical port connected to your Ethernet cable." :
                "Discover cameras, access controllers, and other network devices.";
            title.Visible = subtitle.Visible = !compact;
            title.SetBounds(pad, top - Theme.S(4), Math.Max(1, adapter.Left - pad - gap), Theme.S(35));
            int subH = compact ? 0 : subtitle.GetPreferredSize(new Size(title.Width, 0)).Height;
            subtitle.SetBounds(pad, title.Bottom, title.Width, Math.Max(Theme.S(23), subH));
            int bodyTop = compact ? command.Bottom + gap : subtitle.Bottom + Theme.S(15);

            if (switchMode)
            {
                card.SetBounds(pad, bodyTop, w - 2 * pad, bottom - bodyTop);
                PlaceSwitchControls();
            }
            else
            {
                int leftWidth = right - pad;
                int exportWidth = Math.Max(Theme.S(80), Gfx.Measure(export.Text, Theme.F(export.FontPt, Theme.W.Semibold)).Width + Theme.S(24));
                int searchWidth = Math.Min(Theme.S(312), leftWidth - exportWidth - Theme.S(128));
                searchBox.SetBounds(pad, bodyTop, searchWidth, Theme.S(36));
                magnifier.SetBounds(Theme.S(4), Theme.S(2), Theme.S(30), searchBox.Height - Theme.S(4));
                filter.SetBounds(magnifier.Right, (searchBox.Height - filter.Height) / 2, searchWidth - Theme.S(44), filter.Height);
                searchHint.Bounds = filter.Bounds;
                searchHint.Text = filter.Width > Theme.S(248) ? "Search IP, manufacturer, model or MAC" :
                    filter.Width >= Theme.S(100) ? "Search devices" : "Search";
                export.SetBounds(searchBox.Right + Theme.S(8), bodyTop, exportWidth, searchBox.Height);
                scanStatus.SetBounds(export.Right + Theme.S(6), bodyTop, right - export.Right - Theme.S(6), searchBox.Height);
                int tableTop = searchBox.Bottom + Theme.S(10);
                results.SetBounds(pad, tableTop, leftWidth, bottom - tableTop);
                int inset = Theme.S(3);
                count.SetBounds(Theme.S(12), results.Height - Theme.S(36), leftWidth - Theme.S(24), Theme.S(34));
                grid.SetBounds(inset, inset, leftWidth - 2 * inset, count.Top - inset);
                PlaceEmptyMessage();

                inspector.SetBounds(right + gap, top, side, bottom - top);
                int x = Theme.S(compact ? 12 : 16), col = side - 2 * x;
                int noteH = Gfx.WrapHeight(ConnectNote, connectHint.Font, col - Theme.S(10)) + Theme.S(10);
                connectHint.SetBounds(x, inspector.Height - x - noteH, col, noteH);
                connect.SetBounds(x, connectHint.Top - Theme.S(43), col, Theme.S(39));
                copyIp.SetBounds(x, connect.Top - Theme.S(42), col, Theme.S(36));
                detailsHost.SetBounds(x, x, col, copyIp.Top - x - Theme.S(8));
                FitDetails();
            }
            if (toast.Visible)
            {
                int width = Math.Min(w - 2 * pad, Gfx.Measure(toast.Text, toast.Font).Width + Theme.S(32));
                int height = Gfx.WrapHeight(toast.Text, toast.Font, width - Theme.S(20)) + Theme.S(20);
                toast.SetBounds((w - width) / 2, bottom - height, width, height);
                toast.BringToFront();
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border))
            {
                e.Graphics.DrawLine(pen, 0, deviceTab.Bottom, ClientSize.Width, deviceTab.Bottom);
                e.Graphics.DrawLine(pen, 0, footer.Top - 1, ClientSize.Width, footer.Top - 1);
            }
        }

        // Techs often run an old copy off a USB stick. Ask GitHub in the background and show a
        // download button at the top when a newer version exists. Nothing appears when offline.
        void CheckForUpdate()
        {
            new Thread(() =>
            {
                var newer = Program.NewerVersion();
                if (newer == null) return;
                try
                {
                    BeginInvoke(new Action(() => {
                        if (closing) return;
                        update.Text = "Version " + newer + " available";
                        update.Visible = true;
                        DoLayout();
                    }));
                }
                catch (InvalidOperationException) { }   // the window closed before GitHub answered
            }) { IsBackground = true }.Start();
        }

        // ---------------------------------------------------------- adapters
        AdapterInfo Current { get { return adapters.FirstOrDefault(a => a.Id == selectedAdapterId); } }

        void RefreshAdapters()
        {
            activeAdapters.Clear();
            adapters = demo ? DemoScanner.FakeAdapters() : AdapterInfo.ListAdapters(activeAdapters);
            if (demo) activeAdapters.AddRange(adapters);
            // Pick Ethernet only at startup (or when the first USB adapter arrives).
            // Keep a missing adapter's ID so a refresh can never silently switch ports.
            if (!blinking && selectedAdapterId == null)
                selectedAdapterId = adapters.FirstOrDefault(a => !a.Wifi)?.Id;
            lastAdapter = U.NowSec();
            CheckWifi();
        }

        void CheckWifi()
        {
            if (scannedWifi == null) return;
            var current = adapters.FirstOrDefault(a => a.Id == scannedWifi.Id);
            if (scannedWifi.SameWifi(current) && current.WifiCardId == scannedWifi.WifiCardId) return;

            // Discard the list even after Stop. A different site's camera could have the same IP.
            scannedWifi = null;
            wifiChanged = true;
            scanAdapterId = connectedKey = null;
            StopScan();
            Identify.Reset();
            table.Clear();
            snapshot.Clear();
            grid.RefreshRows(snapshot, "");
            filter.Clear();
            ShowToast("Wi-Fi changed. Check the connection and scan again.", true);
        }

        void ShowAdapterMenu()
        {
            RefreshAdapters();
            if (adapters.Count == 0) return;
            var menu = MenuRenderer.CreateMenu();
            foreach (var a in adapters)
            {
                var item = new ToolStripMenuItem((a.Id == selectedAdapterId ? "✓  " : "     ") + a.Name + "  —  " + (a.Up ? "connected" : a.Wifi ? "not connected" : "no cable") + "   (" + a.Description + ")");
                var id = a.Id;
                item.Click += (s, e) =>
                {
                    if (search != null || scanner.Running || blinking || busyConnecting || state == ScanState.Scanning) { ShowToast("Stop the scan before switching ports.", true); return; }
                    selectedAdapterId = id; RefreshAdapters(); UpdateAll();
                };
                menu.Items.Add(item);
            }
            menu.Show(adapter, new Point(0, adapter.Height));
        }

        void ShowMoreMenu()
        {
            var menu = MenuRenderer.CreateMenu();
            var restore = new ToolStripMenuItem("Restore my network settings") { Enabled = NetConfig.Pending && !busyConnecting && !blinking };
            restore.Click += (s, e) => RestoreNetwork();
            var credsItem = new ToolStripMenuItem("Default logins (view / edit list)…");
            credsItem.Click += (s, e) => Creds.OpenFile();
            var logs = new ToolStripMenuItem("Open log folder");
            logs.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + Log.Dir + "\""); } catch { } };
            var about = new ToolStripMenuItem("About IP Finder");
            about.Click += (s, e) => BeginInvoke(new Action(ShowAbout));
            menu.Items.Add(restore); menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(credsItem); menu.Items.Add(logs); menu.Items.Add(new ToolStripSeparator()); menu.Items.Add(about);
            menu.Show(moreBtn, new Point(moreBtn.Width - Theme.S(230), moreBtn.Height + Theme.S(2)));
        }

        // ---------------------------------------------------------- export
        static string DeviceCount(int n) { return n + (n == 1 ? " device" : " devices"); }

        bool CheckTicks()
        {
            if (scannedWifi != null) RefreshAdapters();   // the network can change while Save is open
            if (wifiChanged) return false;
            if (!grid.NeedsRetick) return true;
            ShowToast("A ticked IP no longer identifies one device. Tick the devices you want to export again.", true);
            return false;
        }

        void ShowExportMenu()
        {
            if (!CheckTicks()) return;
            // Discovery continues while the menu or Save dialog is open. Recheck before writing.
            var menu = MenuRenderer.CreateMenu();
            menu.Items.Add("Copy to clipboard", null, (s, e) => {
                if (!CheckTicks()) return;
                var list = grid.ExportDevices();
                if (list.Count > 0) CopyText(Delimited(ExportRows(list), '\t'), DeviceCount(list.Count));
            });
            menu.Items.Add("Save as CSV file (Excel)…", null, (s, e) => BeginInvoke(new Action(() => SaveDeviceList(true))));
            menu.Items.Add("Save as text file (Notepad)…", null, (s, e) => BeginInvoke(new Action(() => SaveDeviceList(false))));
            menu.Show(export, new Point(0, export.Height), ToolStripDropDownDirection.BelowRight);
        }

        // A heading row, then one row per device in IP order, for as-builts and service tickets.
        static List<string[]> ExportRows(List<Device> list)
        {
            var rows = new List<string[]> {
                new[] { "IP address", "MAC address", "Manufacturer", "Model", "Subnet mask", "Gateway", "Other IPs", "Status" }
            };
            var sorted = list.OrderBy(d => d.PrimaryIp == null).ThenBy(d => d.PrimaryIp == null ? 0 : U.IpToUint(d.PrimaryIp));
            foreach (var d in sorted)
            {
                // A device can include tabs or line breaks in its name. Keep each
                // field on one line before formatting it for Excel or Notepad.
                rows.Add(new[] { d.PrimaryIp ?? "", d.Mac ?? "", DeviceGrid.MakerOf(d), DeviceGrid.ModelOf(d),
                                 d.Mask ?? "", d.Gateway ?? "", string.Join(" ", d.OtherIps), DeviceGrid.StatusOf(d) }
                    .Select(v => v.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim()).ToArray());
            }
            return rows;
        }

        // Tabs (sep '\t') paste straight into Excel or a Word table. Commas (sep ',') make a CSV file.
        static string Delimited(List<string[]> rows, char sep)
        {
            return string.Join("\r\n", rows.Select(r => ListRow(sep, r))) + "\r\n";
        }

        // For Notepad: pad each column with spaces so they line up. An empty value shows as "-".
        static string TextTable(List<string[]> rows)
        {
            int columns = rows[0].Length;
            var widths = Enumerable.Range(0, columns).Select(c => rows.Max(r => Math.Max(1, r[c].Length))).ToArray();
            var lines = rows.Select(r => string.Join("   ",
                r.Select((v, c) => (v.Length == 0 ? "-" : v).PadRight(widths[c]))).TrimEnd());
            return string.Join("\r\n", lines) + "\r\n";
        }

        static string ListRow(char sep, string[] values)
        {
            return string.Join(sep.ToString(), values.Select(v =>
            {
                // Model names come from the devices themselves. A name starting with = + - or @
                // would run as a formula in Excel, so a leading ' keeps it plain text.
                if (v.Length > 0 && "=+-@".IndexOf(v[0]) >= 0) v = "'" + v;
                // In a CSV file a value containing a comma or quote must be wrapped in quotes.
                if (sep == ',' && (v.Contains(",") || v.Contains("\""))) v = "\"" + v.Replace("\"", "\"\"") + "\"";
                return v;
            }));
        }

        void SaveDeviceList(bool csv)
        {
            string extension = csv ? "csv" : "txt";
            using (var dialog = new SaveFileDialog {
                Title = "Save device list", DefaultExt = extension,
                Filter = csv ? "CSV file (*.csv)|*.csv" : "Text file (*.txt)|*.txt",
                FileName = "IP Finder devices " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + "." + extension
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || !CheckTicks()) return;
                var list = grid.ExportDevices();
                if (list.Count == 0) return;
                try
                {
                    var rows = ExportRows(list);
                    // UTF-8 with a byte order mark so Excel and Notepad show names with accents correctly.
                    File.WriteAllText(dialog.FileName, csv ? Delimited(rows, ',') : TextTable(rows), new System.Text.UTF8Encoding(true));
                    ShowToast(DeviceCount(list.Count) + " saved", false);
                }
                catch (Exception ex) { ShowToast("Couldn't save the list: " + ex.Message, true); }
            }
        }

        void ShowAbout()
        {
            using (var logo = Icon.ToBitmap())
            using (var dialog = new Form {
                Text = "About IP Finder", Icon = Icon, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.None,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, KeyPreview = true,
                BackColor = Theme.Card, ForeColor = Theme.Ink
            })
            {
                dialog.HandleCreated += (s, e) => Theme.ApplyTitleBar(dialog);
                var area = Screen.FromControl(this).WorkingArea;
                int pad = Theme.S(22), width = Math.Min(Theme.S(500), area.Width - 2 * pad);
                int iconSize = Theme.S(32);
                var mark = new PictureBox { Image = logo, SizeMode = PictureBoxSizeMode.Zoom };
                mark.SetBounds(pad, pad, iconSize, iconSize);
                var name = Caption(16, Theme.W.Bold);
                name.Text = "IP Finder";
                name.SetBounds(mark.Right + Theme.S(12), pad, Theme.S(130), iconSize);
                var version = Caption(10, Theme.W.Semibold);
                version.Text = "Version " + Program.Version;
                version.ForeColor = Theme.Muted;
                version.TextAlign = ContentAlignment.MiddleRight;
                version.SetBounds(name.Right, pad, width - name.Right - pad, iconSize);

                // Keep OK visible even if a future release has a long list of changes.
                var body = new Panel { AutoScroll = true, Left = pad, Top = mark.Bottom + Theme.S(16), Width = width - pad };
                Theme.ThemeScrollBarWhenCreated(body);
                int y = 0;
                void AddText(string text, Font font, Color color)
                {
                    var label = new Label {
                        Text = text, Font = font, ForeColor = color, UseMnemonic = false, AutoSize = true,
                        MaximumSize = new Size(width - 2 * pad, 0), Top = y
                    };
                    body.Controls.Add(label);
                    y = label.Bottom;
                }

                const string description =
                    "Find a camera, panel or controller by cable or over Wi-Fi, or trace a cable to its switch port. " +
                    "Discovery leaves your laptop's IP settings alone.\n\n" +
                    "IP Finder uses the Windows packet monitor to listen for ARP, DHCP, ONVIF, mDNS, UPnP and LLDP " +
                    "announcements. It also checks common factory-default addresses.";
                AddText(description, Theme.F(10), Theme.Ink);
                string news = Program.WhatsNew();
                if (news.Length > 0)
                {
                    y += Theme.S(18);
                    AddText("What's new", Theme.F(11, Theme.W.Semibold), Theme.Accent);
                    y += Theme.S(5);
                    AddText(news, Theme.F(10), Theme.Ink);
                }

                var footer = new Panel { BackColor = Theme.Bg, Height = Theme.S(62), Width = width };
                body.Height = Math.Min(y, area.Height - Theme.S(80) - body.Top - pad - footer.Height);
                footer.Top = body.Bottom + pad;
                var ok = new FlatButton("OK", FlatButton.Kind.Primary) { DialogResult = DialogResult.OK };
                ok.SetBounds(width - pad - Theme.S(88), Theme.S(14), Theme.S(88), Theme.S(34));
                footer.Controls.Add(ok);
                dialog.ClientSize = new Size(width, footer.Bottom);
                dialog.Controls.AddRange(new Control[] { mark, name, version, body, footer });
                new ScrollStrip(body, pos => body.AutoScrollPosition = new Point(0, pos));
                dialog.AcceptButton = dialog.CancelButton = ok;
                // Keep the standard Windows message box's Ctrl+C shortcut.
                dialog.KeyDown += (s, e) => {
                    if (e.KeyData == (Keys.Control | Keys.C))
                    {
                        CopyText("IP Finder " + Program.Version + "\n\n" + description + "\n\n" + news, "About IP Finder");
                        e.SuppressKeyPress = true;
                    }
                };
                dialog.ShowDialog(this);
            }
        }

        // ---------------------------------------------------------- scanning
        void StartScan()
        {
            if (busyConnecting || switchMode || state == ScanState.Scanning || state == ScanState.Stopping) return;
            RefreshAdapters();
            var a = Current;
            if (a == null)
            {
                UpdateAll();
                ShowToast(selectedAdapterId == null ? "Choose an adapter or plug in a USB Ethernet adapter." :
                    "The selected adapter is missing. Reconnect it or choose an adapter before scanning.", true);
                return;
            }
            if (a.Wifi && !a.Up) { ShowToast("Join the site's Wi-Fi network in Windows first, then scan.", true); return; }
            if (a.Wifi && a.Ipv4 == null) { ShowToast("Wait for Windows to get a Wi-Fi IPv4 address, then scan again.", true); return; }
            if (!demo && a.Wifi && !WifiCards.Watch(a.WifiCardId))
            {
                WifiCards.Changed = true;
                CheckWifi();
                ShowToast("Windows couldn't monitor Wi-Fi changes. Reconnect and try again.", true);
                return;
            }
            if (!a.Wifi) WifiCards.StopWatching();
            scannedWifi = a.Wifi ? a : null;
            wifiChanged = false;
            if (demo) table.SetOwn(new[] { a.Mac }, new string[0]); else RefreshOwnAddresses();
            Identify.Reset();
            table.Clear();

            scanAdapterId = a.Id;
            connectedKey = null;
            snapshot = new List<Device>();
            filter.Clear();
            grid.RefreshRows(snapshot, "");
            table.Listening = true;
            scanner.Start(a);
            scanStart = U.NowSec();
            state = ScanState.Scanning;
            UpdateAll();
        }

        // The laptop's own MACs and IPs, so it never lists itself and can spot a device using the same IP.
        // Checked again every two seconds, so turning Wi-Fi off clears a conflict.
        void RefreshOwnAddresses()
        {
            List<string> macs, ips;
            AdapterInfo.AllOwn(out macs, out ips);
            if (macs.Count > 0) table.SetOwn(macs, ips);
        }

        void StopScan()
        {
            if (state != ScanState.Scanning) return;
            scanner.Stop();
            Identify.Reset();
            table.Listening = false;
            state = ScanState.Stopping;
            UpdateAll();
        }


        void Tick()
        {
            if (closing) return;
            double now = U.NowSec();
            if (state == ScanState.Stopping && !scanner.Running) { state = ScanState.Done; UpdateAll(); }
            if (state == ScanState.Scanning && now - scanStart >= 180) StopScan();
            if (toast.Visible && now > toastUntil) toast.Visible = false;
            if (now - lastSlow < 0.3) return;
            lastSlow = now;
            if (WifiCards.Changed) CheckWifi();
            bool refresh = now - lastAdapter > 2;
            if (refresh)
            {
                RefreshAdapters();
                if (!demo && !blinking && scanAdapterId != null) RefreshOwnAddresses();
            }
            // A capture or ARP lookup already in progress can finish after a network change.
            var changes = wifiChanged ? null : table.SnapshotIfChanged(ref lastVersion);
            if (changes != null) snapshot = changes;
            // A competing adapter can go away without any new packets from the camera.
            if ((changes != null || refresh) && !demo && state == ScanState.Scanning && scanAdapterId == selectedAdapterId)
                foreach (var d in snapshot) Identify.Start(d, ReachableIp(d), table, Current);
            if (changes != null) grid.RefreshRows(snapshot, filter.Text);
            UpdateAll();
        }

        // The device's current main IP, if the laptop can talk to it directly on the same subnet.
        string ReachableIp(Device d)
        {
            var a = Current;
            if (a == null || d.PrimaryIp == null || d.UsesLaptopIp) return null;
            if (a.Wifi) return WifiProblem(a, d) == null ? d.PrimaryIp : null;
            return a.Up && a.OnLink(U.IpToUint(d.PrimaryIp)) ? d.PrimaryIp : null;
        }


        void ShowSelection()
        {
            var d = grid.Selected;
            if (d?.Key != info.DeviceKey) detailsHost.AutoScrollPosition = Point.Empty;
            info.SetDevice(d);
            FitDetails();
            UpdateActions();
            UpdateResults();
        }

        // Connect never changes the Wi-Fi settings: that would cut the laptop off from the Wi-Fi network.
        const string WifiConnectNote = "This device is on a different range from your Wi-Fi. Plug into it with a cable to connect.";
        const string RouteWarning = "Another adapter may reach this IP. Disconnect the other network and scan again.";

        string WifiProblem(AdapterInfo a, Device d)
        {
            if (!a.Up || !NetConfig.AlreadyReachable(d.PrimaryIp, d.Mask, a)) return WifiConnectNote;
            uint target = U.IpToUint(d.PrimaryIp);
            if (activeAdapters.Any(other => other.Up && other.Id != a.Id && other.OnLink(target))) return RouteWarning;
            return null;
        }

        void UpdateActions()
        {
            var d = grid.Selected;
            bool hasIp = d?.PrimaryIp != null;
            bool wrongPort = scanAdapterId != null && selectedAdapterId != scanAdapterId;
            string wifiProblem = hasIp && Current != null && Current.Wifi ? WifiProblem(Current, d) : null;
            copyIp.Enabled = hasIp;
            connect.Enabled = hasIp && !d.UsesLaptopIp && !busyConnecting && Current != null && !wrongPort && wifiProblem == null;
            connect.Text = busyConnecting ? "Setting up laptop…" :
                d != null && d.Key == connectedKey ? "Open web interface again" : ConnectLabel;
            connectHint.Text = wrongPort ? "Scan again on this adapter before connecting." :
                hasIp && d.UsesLaptopIp ? "Your laptop already uses this IP, often on Wi-Fi. Turn Wi-Fi off or change the laptop’s IP first." :
                wifiProblem != null ? wifiProblem :
                hasIp && d.SameIpAs.Count > 0 ? "Another device uses this IP too. Unplug one first, or Connect may reach the wrong device." :
                d != null && !hasIp && d.Dhcp ? "Waiting for DHCP. Connect the device to a DHCP network or use its maker’s tool to set an IP." :
                Current != null && Current.Wifi ? "Connecting opens the device’s web page. Your Wi-Fi settings stay the same." :
                ConnectNote;
        }

        void UpdateResults()
        {
            bool running = state == ScanState.Scanning || state == ScanState.Stopping;
            var elapsed = TimeSpan.FromSeconds(Math.Max(0, U.NowSec() - scanStart));
            scan.Text = running ? "Stop" : state == ScanState.Idle ? DiscoverLabel : "Scan again";
            scan.Symbol = running ? "\uE71A" : "\uE72C";
            scan.Style = running ? FlatButton.Kind.Secondary : FlatButton.Kind.Primary;
            scan.Enabled = !busyConnecting && state != ScanState.Stopping;
            scanStatus.ForeColor = running ? Theme.Accent : Theme.Muted;
            scanStatus.Text = state == ScanState.Idle ? "Ready" : state == ScanState.Stopping ? "Stopping…" :
                running ? "Scanning   " + elapsed.ToString(@"m\:ss") : "●   Scan finished";
            int ticks = grid.TickCount;
            string caption = grid.NeedsRetick ? "Review ticks" : ticks == 0 ? "Export" : "Export " + DeviceCount(ticks);
            if (export.Text != caption) { export.Text = caption; DoLayout(); }
            export.Enabled = snapshot.Count > 0;
            string total = DeviceCount(snapshot.Count);
            count.Text = filter.Text.Trim().Length == 0 ? total + " found" : grid.Rows.Count + " of " + total + " shown";
            bool empty = grid.Rows.Count == 0, wifi = Current != null && Current.Wifi;
            emptyTitle.Visible = emptyHelp.Visible = empty;
            if (!empty) return;
            emptyHelp.ForeColor = Theme.Muted;
            if (wifiChanged)
            {
                emptyTitle.Text = "Wi-Fi changed";
                emptyHelp.Text = "Check the selected adapter and scan again for devices on this network.";
            }
            else if (filter.Text.Trim().Length > 0)
            {
                emptyTitle.Text = "No matching devices";
                emptyHelp.Text = "Try another IP, manufacturer, model or MAC address.";
            }
            else if (running)
            {
                emptyTitle.Text = "Listening for devices…";
                string warning = Current != null && !Current.Up ? wifi ? "Wi-Fi disconnected. Join the network again in Windows." : "No cable detected. Plug into the device’s network port." : scanner.Warning;
                emptyHelp.ForeColor = warning == null ? Theme.Muted : Theme.Error;
                emptyHelp.Text = warning ?? (elapsed.TotalSeconds > 25 ?
                    wifi ? "Still quiet. Some Wi-Fi networks, especially guest ones, stop devices from seeing each other." :
                    "Still quiet. Power-cycle the device or reconnect its cable so it announces its address." :
                    scanner.Sweeping ? wifi ? "Checking the addresses on this Wi-Fi network…" : "Also checking common factory-default addresses…" : "Most devices show up within a few seconds.");
            }
            else if (state == ScanState.Done)
            {
                emptyTitle.Text = "No devices found";
                emptyHelp.Text = wifi ? "This Wi-Fi network may stop devices from seeing each other. Try another network or plug in with a cable." :
                    "Check the cable and PoE power. Then scan again and power-cycle the device while IP Finder is listening.";
            }
            else
            {
                emptyTitle.Text = deviceTab.Text;
                emptyHelp.Text = "1. Connect your laptop to the device via Ethernet. Provide PoE power if required. " +
                                 "To search a Wi-Fi network instead, join it in Windows first.\n\n" +
                                 "2. Select your network adapter and click " + DiscoverLabel + ".\n\n" +
                                 "3. If no device is detected, verify power and network connectivity.";
            }
        }

        void UpdateAll()
        {
            var cur = Current;
            string port = cur != null ? cur.Name + " · " + cur.Description : blinking ? adapter.Text :
                          adapters.Count > 0 ? "Choose an adapter" : "No network adapter";
            if (adapter.Text != port) { adapter.Text = port; tips.SetToolTip(adapter, port); }
            adapter.Enabled = adapters.Count > 0 && !busyConnecting && !blinking && search == null &&
                              !scanner.Running && state != ScanState.Scanning && state != ScanState.Stopping;
            if (switchMode) { UpdateSwitch(cur); cur = Current; }
            else { UpdateActions(); UpdateResults(); info.Invalidate(); }
            bool up = cur != null && cur.Up;
            link.Text = "●   " + (cur != null && cur.Wifi ? "Wi-Fi" : "Ethernet") + (up ? " connected" : " disconnected");
            link.ForeColor = up ? Theme.Live : Theme.Error;
            laptop.Text = "Local IP: " + (cur?.Ipv4 ?? "—");
            laptop.ForeColor = Theme.Muted;
            // Blink creates a safety backup but doesn't assign a temporary IP.
            bool pending = NetConfig.Pending && !blinking;
            footer.BackColor = Theme.Bg;
            network.ForeColor = pending ? Theme.Warning : Theme.Muted;
            network.Text = pending ? "Network settings modified" : "Network settings unchanged";
            restore.Enabled = !busyConnecting;
            if (restore.Visible != pending) { restore.Visible = pending; DoLayout(); }
        }

        void ShowToast(string message, bool error)
        {
            toast.Text = message;
            toast.BackColor = Theme.Subtle;
            toast.ForeColor = error ? Theme.Error : Theme.Ink;
            toastUntil = U.NowSec() + (error ? 6 : 3);
            toast.Visible = true;
            DoLayout();
        }

        void CopyText(string value, string label)
        {
            if (string.IsNullOrEmpty(value)) return;
            try { Clipboard.SetText(value); ShowToast(label + " copied", false); }
            catch { ShowToast("Couldn't access the clipboard.", true); }
        }

        // Connect: give the laptop a free address next to the device, then open its web page.
        void OnConnect(Device dev)
        {
            if (scannedWifi != null) RefreshAdapters();
            var ip = dev == null ? null : dev.PrimaryIp;
            var a = Current;
            if (ip == null || dev.UsesLaptopIp || a == null || a.Id != scanAdapterId || busyConnecting) return;
            if (a.Wifi && WifiProblem(a, dev) != null) return;
            var key = dev.Key;
            const string changed = "The device or its network settings changed. Check the selected device before connecting.";
            if (!table.StillAt(key, ip, a)) { ShowToast(changed, true); return; }
            busyConnecting = true;
            UpdateAll();
            var avoid = table.AllKnownIps();   // includes gateways reported by any device on the switch
            var deviceMask = dev.Mask;   // only known when the device reported its own settings
            new Thread(() =>
            {
                string msg; bool err = false;
                NetConfig.AddressChange change = null;
                try
                {
                    if (demo)
                    {
                        if (!a.Wifi)
                        {
                            Thread.Sleep(1200);
                            NetConfig.AppliedIp = DemoScanner.FakeConnect(ip);
                            NetConfig.AppliedFor = ip;
                        }
                        msg = "Demo connected to " + ip + ".";
                    }
                    else
                    {
                        var cur = AdapterInfo.Refresh(a.Id);
                        if (cur == null || !cur.Up) throw new Exception("The adapter disconnected. Reconnect and scan again.");
                        // Include hidden virtual and VPN adapters here, and recheck after the browser port tests.
                        void CheckRoute()
                        {
                            if (a.Wifi && !a.SameWifi(AdapterInfo.Refresh(a.Id)))
                                throw new Exception("Wi-Fi changed. Scan again before connecting.");
                            if (!table.StillAt(key, ip, a)) throw new Exception(changed);
                            if (!Routes.UsesAdapter(ip, cur.Index) ||
                                (a.Wifi && NetConfig.OverlapsOtherSubnet(ip, "255.255.255.255", cur.Id, out _)))
                                throw new Exception(RouteWarning);
                        }
                        // Only Ethernet may need a temporary address. On Wi-Fi both ends must already agree.
                        var mask = a.Wifi ? deviceMask : NetConfig.LaptopMask(ip, deviceMask, cur.Id);
                        bool overlapsOther = false;
                        if (!NetConfig.AlreadyReachable(ip, deviceMask == null ? null : mask, cur))
                        {
                            if (a.Wifi) throw new Exception(WifiConnectNote);
                            HashSet<string> otherGw;
                            overlapsOther = NetConfig.OverlapsOtherSubnet(ip, mask, cur.Id, out otherGw);
                            avoid.AddRange(otherGw);
                            // Let the address check remove its temporary routes before the laptop's IP changes.
                            if (!scanner.PauseSweep(15000)) throw new Exception("Still checking default addresses. Try again in a few seconds.");
                            var mine = NetConfig.PickIp(ip, mask, cur, avoid);
                            if (mine == null) throw new Exception("Couldn't find a free address next to " + ip);
                            if (!table.StillAt(key, ip, a)) throw new Exception(changed);
                            var e2 = NetConfig.Apply(cur, mine, mask, out change);
                            if (e2 != null) throw new Exception(e2);
                            table.AddOwnIp(mine);
                            NetConfig.AppliedFor = ip;
                            if (!NetConfig.WaitForAddress(a.Id, mine, 10000))
                                throw new Exception("The temporary IP didn't appear.");
                        }
                        if (closeRequested) msg = "";
                        else
                        {
                            CheckRoute();
                            bool up = NetConfig.Ping(ip);
                            CheckRoute();
                            string url = NetConfig.WebAddress(ip);
                            CheckRoute();
                            // Skip the browser if the user closed the app meanwhile: the settings are about to be restored.
                            if (!closeRequested) Process.Start("explorer.exe", "\"" + url + "\"");   // explorer opens the browser without admin rights
                            msg = up ? "Connected. Opening " + url + " in your browser." : ip + " isn't answering ping yet. Opening the browser anyway.";
                            if (overlapsOther) msg += " This range overlaps another adapter (like Wi-Fi) — if it won't open, pause Wi-Fi briefly.";
                        }
                    }
                }
                catch (Exception ex)
                {
                    msg = ex.Message;
                    err = true;
                    Log.Write("connect failed: " + ex);
                    if (change != null)
                    {
                        var problem = change.Undo();
                        msg += problem == null ? " Previous Ethernet settings restored." :
                            " " + problem + " The backup was kept. Press Restore to try again.";
                        Log.Write(msg);
                    }
                }
                finally { scanner.ResumeSweep(); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busyConnecting = false;
                        if (closeRequested) { Close(); return; }
                        RefreshAdapters();
                        if (change != null) RefreshOwnAddresses();
                        if (wifiChanged) { UpdateAll(); return; }
                        if (!err) connectedKey = key;
                        // Now the laptop is on the device's range, so it can ask the device what model it is.
                        if (!err && !demo) Identify.Start(dev, ReachableIp(dev), table, Current, afterConnect: true);
                        ShowToast(msg, err);
                        UpdateAll();
                    }));
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        void RestoreNetwork()
        {
            if (busyConnecting || blinking || !NetConfig.Pending) return;
            if (!scanner.PauseSweep(15000)) { scanner.ResumeSweep(); ShowToast("Still checking default addresses. Try again in a few seconds.", true); return; }
            string err = demo ? DemoScanner.FakeRestore() : NetConfig.Restore();
            scanner.ResumeSweep();
            connectedKey = null;
            RefreshAdapters();
            ShowToast(err == null ? "Network settings restored." : "Restore failed: " + err, err != null);
            UpdateAll();
        }

        void StartupRestore()
        {
            if (!demo && NetConfig.Pending && NetConfig.AppliedIp == null)
            {
                var err = NetConfig.Restore();
                ShowToast(err == null ? "Restored network settings left over from last time." : "Couldn't restore earlier network settings: " + err, err != null);
            }
        }

        // When the window closes: stop scanning, put network settings back, stop pktmon.
        // Settings come first because Windows only waits a few seconds for an app during a shutdown.
        void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            if (closing) return;
            // The Blink task restores its own backup. Even a slow restart must finish before
            // the normal exit check can use that file. UpdateSwitch closes us when it's done.
            if (busyConnecting || (blinking && !blinkTask.IsCompleted))
            {
                closeRequested = true;
                e.Cancel = true;
                if (blinking) StopBlink();
                else Hide();
                return;
            }
            closing = true;
            anim.Stop();
            Hide();
            scanner.Stop();
            Identify.Reset();
            WifiCards.StopWatching();
            cancel?.Cancel();
            // Let the address check remove its temporary routes first. A shutdown clears those anyway.
            if (e.CloseReason != CloseReason.WindowsShutDown) scanner.PauseSweep(10000);
            if (NetConfig.Pending) { var err = demo ? DemoScanner.FakeRestore() : NetConfig.Restore(); if (err != null) Log.Write("restore on exit failed: " + err); }
            if (search != null)
            {
                try { search.Wait(8000); } catch (AggregateException ex) { Log.Write(ex.Message); }
            }
            var stopTimer = Stopwatch.StartNew();
            while (scanner.Running && stopTimer.ElapsedMilliseconds < 15000) Thread.Sleep(100);
            if (!demo && Pktmon.Available) { string o; Proc.Run(Pktmon.Exe, "stop", 10000, out o); }
            Log.Write("exit");
        }
    }

    // ------------------------------------------------------------------ demo mode (for previews / training)
    class DemoScanner : IScanner
    {
        readonly DeviceTable t; volatile bool run; Thread th;
        public DemoScanner(DeviceTable table) { t = table; }
        public bool Running { get { return th != null && th.IsAlive; } }
        public string Warning { get { return null; } }
        public bool Sweeping { get { return false; } }
        public void Start(AdapterInfo a)
        {
            run = true;
            th = new Thread(() =>
            {
                var script = new Action[] {
                    () => { t.Observe("C0:56:E3:4A:19:B2", "192.168.1.64", "announce"); t.LookingFor("C0:56:E3:4A:19:B2", "192.168.1.1"); },
                    () => { t.Observe("C0:56:E3:4A:19:B2", "192.168.1.64", "onvif"); t.Name("C0:56:E3:4A:19:B2", "DS-2CD2143G2-I"); },
                    () => { t.Dhcp("AC:CC:8E:21:7F:03", "AXIS M3106-L"); },
                    () => { t.Observe("00:40:8C:10:22:9C", "10.20.30.45", "arp"); t.LookingFor("00:40:8C:10:22:9C", "10.20.30.1"); t.Name("00:40:8C:10:22:9C", "P3265-LVE"); },
                    () => { t.Observe("00:0F:E5:7A:11:04", "192.168.0.251", "arp"); t.Name("00:0F:E5:7A:11:04", "LP1502"); },
                    () => { t.NetInfo("74:C9:29:76:AA:09", "192.168.1.108", "255.255.255.0", "192.168.1.1"); t.Name("74:C9:29:76:AA:09", "IPC-HDW5442T"); },
                    () => { t.Observe("E4:30:22:8A:01:29", "192.168.40.23", "onvif"); t.Name("E4:30:22:8A:01:29", "QND-7022R"); },
                    () => t.Observe("02:46:38:25:EB:04", "169.254.22.7", "mdns"),
                    // A second new Dahua camera on the same factory default address: shows the duplicate IP warning.
                    () => { t.NetInfo("74:C9:29:81:3C:5E", "192.168.1.108", "255.255.255.0", "192.168.1.1"); t.Name("74:C9:29:81:3C:5E", "IPC-HFW2431S"); }
                };
                int[] delays = { 1600, 900, 1900, 1000, 800, 800, 800, 800, 900 };
                for (int i = 0; i < script.Length && run; i++)
                {
                    var step = Stopwatch.StartNew();
                    while (run && step.ElapsedMilliseconds < delays[i]) Thread.Sleep(50);
                    if (run) script[i]();
                }
                while (run) Thread.Sleep(50);
                Thread.Sleep(600);
            }) { IsBackground = true };
            th.Start();
        }
        public void Stop() { run = false; }
        public bool PauseSweep(int ms) { return true; }
        public void ResumeSweep() { }
        public static List<AdapterInfo> FakeAdapters()
        {
            var wifi = new AdapterInfo { Id = "demo-wifi", Name = "Wi-Fi", Description = "Intel Wi-Fi 6E AX211", Mac = "00:E0:4C:68:01:03", Up = true, Wifi = true,
                Addrs = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("192.168.1.50", "255.255.255.0") } };
            return new List<AdapterInfo> { new AdapterInfo { Id = "demo", Name = "Ethernet", Description = "Realtek USB GbE", Mac = "00:E0:4C:68:01:02", Up = true, Speed = 1000000000,
                Addrs = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(NetConfig.AppliedIp ?? "169.254.83.17", "255.255.0.0") } }, wifi };
        }
        static bool pending;
        public static string FakeConnect(string ip) { pending = true; var p = ip.Split('.'); return p[0] + "." + p[1] + "." + p[2] + "." + (int.Parse(p[3]) + 1); }
        public static string FakeRestore() { pending = false; NetConfig.AppliedIp = null; return null; }
        public static bool FakePending { get { return pending; } }
    }
}
