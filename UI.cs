// =====================================================================================
//  IP Finder - user interface ("Field" design: light, high-contrast, big touch targets)
//
//  How this file is organised:
//    Theme        - every colour and font in one place. Change the look here first.
//    Gfx          - small drawing helpers (rounded rectangles, text).
//    Smooth       - base class for all custom controls (flicker-free, hover/press state).
//    FlatButton   - the rounded buttons (Primary = black, Secondary = outlined, ...).
//    HeroCard     - the big white card: idle steps / listening animation / found device.
//    DeviceRow    - one line in the "Also found" list.
//    RowList      - scrollable list of DeviceRows.
//    BottomBar    - status bar at the bottom (scan timer, Ethernet status, Stop button).
//    Banner       - black strip shown while the laptop's IP is temporarily changed.
//    Toast        - short pop-up message ("Copied", "Restored", errors).
//    MainForm     - the window itself: puts everything together and reacts to clicks.
//    DemoScanner  - fake devices for demos/training (run IPFinder.exe --demo).
//
//  Everything is drawn by hand in OnPaint() methods using GDI+ (System.Drawing).
//  Sizes are written for a 96-DPI screen and multiplied by Theme.S() so the window
//  looks right on high-resolution laptops.
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace IPFinder
{
    // ------------------------------------------------------------------ colours & fonts
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(243, 242, 239);       // warm light grey page
        public static readonly Color Card = Color.White;                       // cards and bars
        public static readonly Color Subtle = Color.FromArgb(236, 235, 231);   // chips, grey buttons
        public static readonly Color Border = Color.FromArgb(217, 215, 210);   // hairlines
        public static readonly Color Ink = Color.FromArgb(17, 17, 17);         // main text, primary buttons
        public static readonly Color Muted = Color.FromArgb(94, 92, 87);       // secondary text (passes contrast on white)
        public static readonly Color Live = Color.FromArgb(31, 157, 85);       // "device is talking right now" dot
        public static readonly Color Error = Color.FromArgb(180, 35, 24);      // problems
        public static readonly Color OnInkMuted = Color.FromArgb(184, 184, 190); // grey text on black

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

        public static Color A(Color c, int alpha) { return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c); }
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

        // The little "spinner": a grey ring with a black arc that rotates with `phase`.
        public static void Spinner(Graphics g, float cx, float cy, float r, float phase, float width)
        {
            using (var p = new Pen(Theme.Border, width)) g.DrawEllipse(p, cx - r, cy - r, r * 2, r * 2);
            using (var p = new Pen(Theme.Ink, width * 1.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(p, cx - r, cy - r, r * 2, r * 2, (phase * 300f) % 360f - 90, 90);
        }
    }

    // ------------------------------------------------------------------ base control
    class Smooth : Control
    {
        protected bool hover, pressed;
        public Smooth()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Bg;
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    }

    // ------------------------------------------------------------------ buttons
    class FlatButton : Smooth
    {
        public enum Kind { Primary, Secondary, Subtle, Inverse }
        public Kind Style;
        public string Arrow;          // optional trailing glyph, e.g. "→"
        public float FontPt = 11f;

        public FlatButton(string text, Kind style) { Text = text; Style = style; Cursor = Cursors.Hand; }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(BackColor);
            var r = new RectangleF(1, 1, Width - 2, Height - 2);
            float rad = Theme.S(11);
            Color bg, fg;
            switch (Style)
            {
                case Kind.Primary:
                    bg = !Enabled ? Color.FromArgb(90, 90, 90) : pressed ? Color.Black : hover ? Color.FromArgb(48, 48, 48) : Theme.Ink;
                    fg = Color.White;
                    Gfx.FillRound(g, bg, r, rad);
                    break;
                case Kind.Secondary:
                    bg = pressed ? Theme.Subtle : hover ? Color.FromArgb(248, 247, 244) : Color.White;
                    fg = Enabled ? Theme.Ink : Theme.Muted;
                    Gfx.FillRound(g, bg, r, rad);
                    Gfx.StrokeRound(g, Theme.Ink, new RectangleF(1.5f, 1.5f, Width - 3, Height - 3), rad, Math.Max(1.5f, Theme.Scale * 1.5f));
                    break;
                case Kind.Inverse:
                    bg = hover ? Color.FromArgb(40, 40, 40) : Theme.Ink;
                    fg = Color.White;
                    Gfx.FillRound(g, bg, r, rad);
                    Gfx.StrokeRound(g, Color.FromArgb(120, 120, 120), r, rad);
                    break;
                default: // Subtle
                    bg = pressed ? Color.FromArgb(222, 221, 216) : hover ? Color.FromArgb(229, 228, 224) : Theme.Subtle;
                    fg = Theme.Ink;
                    Gfx.FillRound(g, bg, r, rad);
                    break;
            }
            var f = Theme.F(FontPt, Theme.W.Semibold);
            if (string.IsNullOrEmpty(Arrow)) { Gfx.TextCenter(g, Text, f, fg, ClientRectangle); return; }
            // text + arrow, centred together
            var ts = Gfx.Measure(Text, f); var asz = Gfx.Measure(Arrow, f);
            int gap = Theme.S(10), total = ts.Width + gap + asz.Width, x = (Width - total) / 2;
            Gfx.Text(g, Text, f, fg, new Rectangle(x, 0, ts.Width + 1, Height), TextFormatFlags.VerticalCenter);
            Gfx.Text(g, Arrow, f, Theme.OnInkMuted, new Rectangle(x + ts.Width + gap, 0, asz.Width + 1, Height), TextFormatFlags.VerticalCenter);
        }
    }

    class IconButton : Smooth
    {
        public enum Kind { Close, Min, More }
        readonly Kind kind;
        public IconButton(Kind k) { kind = k; Cursor = Cursors.Hand; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(BackColor);
            if (hover) Gfx.FillRound(g, kind == Kind.Close ? Color.FromArgb(196, 43, 28) : Theme.Subtle, new RectangleF(0, 0, Width, Height), Theme.S(8));
            var c = hover && kind == Kind.Close ? Color.White : Theme.Muted;
            float cx = Width / 2f, cy = Height / 2f, s = Theme.S(5);
            using (var p = new Pen(c, Math.Max(1.3f, Theme.Scale * 1.4f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (kind == Kind.Close) { g.DrawLine(p, cx - s, cy - s, cx + s, cy + s); g.DrawLine(p, cx + s, cy - s, cx - s, cy + s); }
                else if (kind == Kind.Min) g.DrawLine(p, cx - s, cy, cx + s, cy);
                else for (int i = -1; i <= 1; i++) Gfx.Dot(g, c, cx + i * Theme.S(5), cy, Theme.S(3.2f));
            }
        }
    }

    // ------------------------------------------------------------------ chip helper
    class Chip
    {
        public string Text; public Color Bg = Theme.Subtle, Fg = Theme.Ink; public Rectangle R;
        public static int Layout(List<Chip> chips, int x0, int y0, int maxW, Font f)
        {
            int x = x0, y = y0, h = Theme.S(28), gap = Theme.S(6);
            foreach (var c in chips)
            {
                int w = Math.Min(Gfx.Measure(c.Text, f).Width + Theme.S(22), maxW);
                if (x + w > x0 + maxW && x > x0) { x = x0; y += h + gap; }
                c.R = new Rectangle(x, y, w, h);
                x += w + gap;
            }
            return chips.Count == 0 ? 0 : y + h - y0;
        }
        public static void Paint(Graphics g, List<Chip> chips, Font f)
        {
            foreach (var c in chips) { Gfx.FillRound(g, c.Bg, c.R, c.R.Height / 2f); Gfx.TextCenter(g, c.Text, f, c.Fg, c.R); }
        }
    }

    // ------------------------------------------------------------------ the big card
    class HeroCard : Smooth
    {
        public enum Mode { Idle, Listening, Device, NoResults }
        public Mode State = Mode.Idle;
        public Device Dev;                   // the device shown in Device mode
        public float Phase;                  // animation clock (seconds)
        public string Elapsed = "0:00";
        public string Tip = "", Warning;
        public bool ConnectedToThis;

        public readonly FlatButton MainBtn = new FlatButton("Find device", FlatButton.Kind.Primary) { FontPt = 12f };
        public readonly FlatButton SecondBtn = new FlatButton("Copy IP address", FlatButton.Kind.Secondary);

        List<Chip> chips = new List<Chip>();
        int pad;

        // Default-login panel state (computed in Measure, drawn in OnPaint).
        public Cred Cred;
        public event Action<string, string> CopyRequested;    // (text, label) -> MainForm copies it + shows a toast
        readonly FlatButton credUserBtn = new FlatButton("Copy", FlatButton.Kind.Secondary) { FontPt = 8.5f };
        readonly FlatButton credPassBtn = new FlatButton("Copy", FlatButton.Kind.Secondary) { FontPt = 8.5f };
        Rectangle credRect;
        int credInnerPad, credLabelY, credUserRowY, credPassRowY, credNoteY = -1, dhcpHelpY = -1;
        bool credAnyRow, credHasUser, credHasPass;
        string credUserText, credPassText;

        public HeroCard()
        {
            Controls.Add(MainBtn); Controls.Add(SecondBtn);
            Controls.Add(credUserBtn); Controls.Add(credPassBtn);
            MainBtn.BackColor = SecondBtn.BackColor = Theme.Card;
            credUserBtn.BackColor = credPassBtn.BackColor = Theme.Subtle;    // match the grey panel they sit on
            credUserBtn.Click += (s, e) => { if (Cred != null && CopyRequested != null) CopyRequested(Cred.User, "Username"); };
            credPassBtn.Click += (s, e) => { if (Cred != null && CopyRequested != null) CopyRequested(Cred.Pass, "Password"); };
        }

        static readonly string[] IdleSteps = {
            "Plug your laptop straight into the camera, panel or controller. PoE devices need an injector.",
            "Press Find device. You don't need to change any network settings.",
            "Nothing after 20 seconds? Power-cycle the device or replug its cable."
        };

        // Works out where everything goes for this width and returns the card's height.
        public int Measure(int width)
        {
            pad = Theme.S(20);
            int inner = width - pad * 2;
            int y = pad;
            MainBtn.Arrow = null;
            SecondBtn.Visible = false; MainBtn.Visible = true;
            credUserBtn.Visible = credPassBtn.Visible = false;
            credRect = Rectangle.Empty; dhcpHelpY = -1;

            if (State == Mode.Idle)
            {
                y += Gfx.Measure("A", Theme.F(15f, Theme.W.Bold)).Height + Theme.S(14);
                foreach (var s in IdleSteps) y += Math.Max(Theme.S(24), Gfx.WrapHeight(s, Theme.F(10f), inner - Theme.S(36))) + Theme.S(12);
                y += Theme.S(6);
                MainBtn.Text = "Find device";
                MainBtn.Bounds = new Rectangle(pad, y, inner, Theme.S(56));
                return y + Theme.S(56) + pad;
            }
            if (State == Mode.Listening)
            {
                MainBtn.Visible = false;
                y += Theme.S(150);
                y += Gfx.Measure("A", Theme.F(14f, Theme.W.Bold)).Height + Theme.S(8);
                y += Gfx.WrapHeight(Warning ?? Tip, Theme.F(10f), inner) + pad + Theme.S(4);
                return y;
            }
            if (State == Mode.NoResults)
            {
                y += Gfx.Measure("A", Theme.F(15f, Theme.W.Bold)).Height + Theme.S(10);
                y += Gfx.WrapHeight(NoResultsText, Theme.F(10f), inner) + Theme.S(18);
                MainBtn.Text = "Scan again";
                MainBtn.Bounds = new Rectangle(pad, y, inner, Theme.S(56));
                return y + Theme.S(56) + pad;
            }

            // ---- Device mode
            var d = Dev; var ip = d.PrimaryIp;
            y += Theme.S(18);                                                   // "DEVICE FOUND" label
            y += Theme.S(8) + Gfx.Measure("0", ip != null ? Theme.F(34f, Theme.W.Bold) : Theme.F(24f, Theme.W.Bold)).Height;
            y += Theme.S(8) + Gfx.Measure("A", Theme.F(11f, Theme.W.Semibold)).Height;
            if (d.Mac != null) y += Theme.S(2) + Gfx.Measure("A", Theme.F(9f, Theme.W.Regular, true)).Height;

            chips.Clear();
            if (d.Dhcp) chips.Add(new Chip { Text = ip == null ? "Set to DHCP · waiting for an address" : "Set to DHCP" });
            // Mask and gateway only when the device reported its own settings, never guessed.
            if (d.Mask != null) chips.Add(new Chip { Text = "Mask " + d.Mask });
            if (d.Gateway != null) chips.Add(new Chip { Text = "Gateway " + d.Gateway });
            // Addresses the device asked for on the wire. Often its gateway, but not always, so say only what we saw.
            foreach (var lk in d.Looking.OrderByDescending(k => k.Value).Select(k => k.Key).Where(k => k != d.Gateway).Take(2))
                chips.Add(new Chip { Text = "Looking for " + lk });
            if (ip != null && U.IsLinkLocal(ip)) chips.Add(new Chip { Text = "Auto (link-local) address" });
            else if (ip != null && !d.Dhcp && (d.Methods.Contains("announce") || d.Methods.Contains("arp"))) chips.Add(new Chip { Text = "Likely static IP" });
            foreach (var o in d.OtherIps.Take(2)) chips.Add(new Chip { Text = "Also " + o, Fg = Theme.Muted });
            if (chips.Count > 0) y += Theme.S(14);
            y += Chip.Layout(chips, pad, y, inner, Theme.F(9f));

            // default-login panel for the detected manufacturer
            var cr = Cred;
            if (cr != null)
            {
                y += Theme.S(14);
                credInnerPad = Theme.S(14);
                credHasUser = !Creds.None(cr.User);
                credHasPass = !Creds.None(cr.Pass) && !cr.Pass.StartsWith("(");
                credAnyRow = credHasUser || credHasPass;
                credUserText = credHasUser ? cr.User : null;
                credPassText = credHasPass ? cr.Pass : (cr.Pass != null && cr.Pass.StartsWith("(") ? cr.Pass.Trim('(', ')') : null);
                int top = y, cy = y + Theme.S(12);
                credLabelY = cy;
                cy += Gfx.Measure("A", Theme.F(8.5f, Theme.W.Regular, true)).Height + Theme.S(8);
                if (credAnyRow)
                {
                    credUserRowY = cy; cy += Theme.S(28) + Theme.S(6);
                    credPassRowY = cy; cy += Theme.S(28) + Theme.S(2);
                }
                credNoteY = -1;
                if (!string.IsNullOrEmpty(cr.Note)) { cy += Theme.S(6); credNoteY = cy; cy += Gfx.WrapHeight(cr.Note, Theme.F(8.5f), inner - credInnerPad * 2); }
                cy += Theme.S(12);
                credRect = new Rectangle(pad, top, inner, cy - top);
                int cbw = Theme.S(62), cbh = Theme.S(28), cbx = credRect.Right - credInnerPad - cbw;
                if (credHasUser) { credUserBtn.Visible = true; credUserBtn.Bounds = new Rectangle(cbx, credUserRowY, cbw, cbh); }
                if (credHasPass) { credPassBtn.Visible = true; credPassBtn.Bounds = new Rectangle(cbx, credPassRowY, cbw, cbh); }
                y = credRect.Bottom;
            }

            if (ip != null)
            {
                y += Theme.S(18);
                MainBtn.Text = ConnectedToThis ? "Open web page again" : "Connect & open web page";
                if (MainBtn.Enabled) MainBtn.Arrow = "→";
                MainBtn.Bounds = new Rectangle(pad, y, inner, Theme.S(56));
                y += Theme.S(56) + Theme.S(8);
                SecondBtn.Visible = true;
                SecondBtn.Bounds = new Rectangle(pad, y, inner, Theme.S(48));
                y += Theme.S(48);
            }
            else
            {
                MainBtn.Visible = false;
                dhcpHelpY = y + Theme.S(14);
                y = dhcpHelpY + Gfx.WrapHeight(DhcpHelp, Theme.F(9.5f), inner);
            }
            return y + pad;
        }

        const string NoResultsText = "Check the cable and PoE power. Then scan again and power-cycle the device while it's scanning. Most devices announce their address when they start up.";
        const string DhcpHelp = "This device is waiting for a DHCP server to give it an address. Connect it to a network with DHCP, or use the manufacturer's tool to give it a static IP.";

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(BackColor);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Gfx.FillRound(g, Theme.Card, r, Theme.S(16));
            Gfx.StrokeRound(g, Theme.Border, r, Theme.S(16));
            int inner = Width - pad * 2, y = pad;

            if (State == Mode.Idle)
            {
                var tf = Theme.F(15f, Theme.W.Bold);
                Gfx.Text(g, "Plug into the device", tf, Theme.Ink, new Rectangle(pad, y, inner, Theme.S(30)));
                y += Gfx.Measure("A", tf).Height + Theme.S(14);
                for (int i = 0; i < IdleSteps.Length; i++)
                {
                    float dd = Theme.S(24);
                    Gfx.FillRound(g, Theme.Subtle, new RectangleF(pad, y, dd, dd), dd / 2);
                    Gfx.TextCenter(g, (i + 1).ToString(), Theme.F(9f, Theme.W.Bold), Theme.Ink, new Rectangle(pad, y, (int)dd, (int)dd));
                    int h = Gfx.Wrap(g, IdleSteps[i], Theme.F(10f), Theme.Muted, pad + Theme.S(36), y + Theme.S(2), inner - Theme.S(36));
                    y += Math.Max((int)dd, h) + Theme.S(12);
                }
                return;
            }

            if (State == Mode.Listening)
            {
                // Minimal radar: grey rings, a rotating black sweep line and a pulsing centre.
                float cx = Width / 2f, cy = y + Theme.S(70), R = Theme.S(62);
                for (int k = 0; k < 2; k++)
                {
                    float ph = (Phase / 2.2f + k / 2f) % 1f, rr = R * (0.35f + 0.65f * ph);
                    using (var p = new Pen(Theme.A(Theme.Ink, (int)(70 * (1 - ph))), Theme.S(1.5f))) g.DrawEllipse(p, cx - rr, cy - rr, rr * 2, rr * 2);
                }
                using (var p = new Pen(Theme.Border, Theme.S(1.5f))) g.DrawEllipse(p, cx - R, cy - R, R * 2, R * 2);
                double a = (Phase * 2.2) % (Math.PI * 2);
                using (var p = new Pen(Theme.Ink, Theme.S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(p, cx, cy, cx + (float)Math.Cos(a) * R, cy + (float)Math.Sin(a) * R);
                Gfx.Dot(g, Theme.Ink, cx, cy, Theme.S(8));
                y += Theme.S(150);
                var tf = Theme.F(14f, Theme.W.Bold);
                Gfx.TextCenter(g, "Listening for the device…  " + Elapsed, tf, Theme.Ink, new Rectangle(pad, y, inner, Gfx.Measure("A", tf).Height));
                y += Gfx.Measure("A", tf).Height + Theme.S(8);
                var msg = Warning ?? Tip;
                var fl = TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(g, msg, Theme.F(10f), new Rectangle(pad, y, inner, Height - y), Warning != null ? Theme.Error : Theme.Muted, fl);
                return;
            }

            if (State == Mode.NoResults)
            {
                var tf = Theme.F(15f, Theme.W.Bold);
                Gfx.Text(g, "No devices found", tf, Theme.Ink, new Rectangle(pad, y, inner, Theme.S(30)));
                y += Gfx.Measure("A", tf).Height + Theme.S(10);
                Gfx.Wrap(g, NoResultsText, Theme.F(10f), Theme.Muted, pad, y, inner);
                return;
            }

            // ---- Device mode
            var d = Dev; if (d == null) return;
            var ip = d.PrimaryIp;
            bool live = (DateTime.Now - d.Last).TotalSeconds < 20;
            var lf = Theme.F(8.5f, Theme.W.Regular, true);
            Gfx.Dot(g, live ? Theme.Live : Theme.Border, pad + Theme.S(4), y + Theme.S(8), Theme.S(8));
            Gfx.Text(g, live ? "DEVICE FOUND · LIVE" : "DEVICE FOUND · LAST SEEN " + U.Ago(d.Last).ToUpperInvariant(), lf, Theme.Muted, new Rectangle(pad + Theme.S(16), y, inner, Theme.S(18)), TextFormatFlags.VerticalCenter);
            y += Theme.S(18) + Theme.S(8);

            var ipf = ip != null ? Theme.F(34f, Theme.W.Bold) : Theme.F(24f, Theme.W.Bold);
            int ih = Gfx.Measure("0", ipf).Height;
            Gfx.Text(g, ip ?? "No IP address", ipf, Theme.Ink, new Rectangle(pad - Theme.S(2), y, inner + Theme.S(4), ih), TextFormatFlags.EndEllipsis);
            y += ih + Theme.S(8);

            var vf = Theme.F(11f, Theme.W.Semibold);
            string vendor = string.IsNullOrEmpty(d.Vendor) ? (d.Mac == null ? "Answered discovery" : "Unknown maker") : d.Vendor;
            var vs = Gfx.Measure(vendor, vf);
            int vh = vs.Height;
            Gfx.Text(g, vendor, vf, Theme.Ink, new Rectangle(pad, y, Math.Min(vs.Width + 1, inner), vh), TextFormatFlags.EndEllipsis);
            if (d.Names.Count > 0 && vs.Width + Theme.S(20) < inner)
                Gfx.Text(g, string.Join("  ·  ", d.BestNames.Take(2)), Theme.F(11f), Theme.Muted, new Rectangle(pad + vs.Width + Theme.S(8), y, inner - vs.Width - Theme.S(8), vh), TextFormatFlags.EndEllipsis);
            y += vh;
            if (d.Mac != null)
            {
                var mf = Theme.F(9f, Theme.W.Regular, true);
                y += Theme.S(2);
                Gfx.Text(g, d.Mac, mf, Theme.Muted, new Rectangle(pad, y, inner, Gfx.Measure("A", mf).Height));
            }
            Chip.Paint(g, chips, Theme.F(9f));
            if (!credRect.IsEmpty && Cred != null) DrawCreds(g, Cred);
            if (ip == null && dhcpHelpY >= 0)
                Gfx.Wrap(g, DhcpHelp, Theme.F(9.5f), Theme.Muted, pad, dhcpHelpY, inner);
        }

        void DrawCreds(Graphics g, Cred cr)
        {
            Gfx.FillRound(g, Theme.Subtle, credRect, Theme.S(12));
            int x = credRect.X + credInnerPad;
            Gfx.Text(g, "DEFAULT LOGIN", Theme.F(8.5f, Theme.W.Regular, true), Theme.Muted, new Rectangle(x, credLabelY, credRect.Width, Theme.S(16)));
            if (credAnyRow)
            {
                int userRight = credRect.Right - credInnerPad - (credHasUser ? Theme.S(62) + Theme.S(10) : 0);
                int passRight = credRect.Right - credInnerPad - (credHasPass ? Theme.S(62) + Theme.S(10) : 0);
                DrawCredRow(g, "User", credUserText, true, credUserRowY, x, userRight);
                DrawCredRow(g, "Pass", credPassText, credHasPass, credPassRowY, x, passRight);
            }
            if (credNoteY >= 0)
                Gfx.Wrap(g, cr.Note, Theme.F(8.5f), Theme.Muted, x, credNoteY, credRect.Width - credInnerPad * 2);
        }

        // One "User"/"Pass" line. `real` = a genuine value in mono ink; otherwise a muted note.
        void DrawCredRow(Graphics g, string label, string value, bool real, int rowY, int x, int valueRight)
        {
            var vc = TextFormatFlags.VerticalCenter;
            Gfx.Text(g, label, Theme.F(9.5f), Theme.Muted, new Rectangle(x, rowY, Theme.S(46), Theme.S(28)), vc);
            int vx = x + Theme.S(50);
            var font = real ? Theme.F(11.5f, Theme.W.Semibold, true) : Theme.F(10f);
            Gfx.Text(g, value ?? "-", font, real ? Theme.Ink : Theme.Muted, new Rectangle(vx, rowY, Math.Max(0, valueRight - vx), Theme.S(28)), vc | TextFormatFlags.EndEllipsis);
        }
    }

    // ------------------------------------------------------------------ "Also found" rows
    class DeviceRow : Smooth
    {
        public Device Dev;
        public DeviceRow() { Cursor = Cursors.Hand; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(BackColor);
            var d = Dev; if (d == null) return;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Gfx.FillRound(g, hover ? Color.FromArgb(250, 250, 248) : Theme.Card, r, Theme.S(12));
            Gfx.StrokeRound(g, hover ? Color.FromArgb(190, 188, 182) : Theme.Border, r, Theme.S(12));

            int pad = Theme.S(16);
            var ip = d.PrimaryIp;
            bool live = (DateTime.Now - d.Last).TotalSeconds < 20;
            string tag = d.Dhcp ? "DHCP" : null;
            var tagF = Theme.F(9f, Theme.W.Semibold);
            int tagW = tag != null ? Gfx.Measure(tag, tagF).Width + Theme.S(20) : 0;
            int right = Width - pad - Theme.S(14) - (tag != null ? tagW + Theme.S(10) : 0);

            var tf = Theme.F(12f, Theme.W.Bold);
            int th = Gfx.Measure("A", tf).Height;
            var sf = Theme.F(9.5f);
            int sh = Gfx.Measure("A", sf).Height;
            int top = (Height - th - sh - Theme.S(2)) / 2;
            Gfx.Dot(g, live ? Theme.Live : Theme.Border, pad + Theme.S(3), top + th / 2f, Theme.S(7));
            int x = pad + Theme.S(16);
            Gfx.Text(g, ip ?? "No IP address", tf, Theme.Ink, new Rectangle(x, top, right - x, th), TextFormatFlags.EndEllipsis);
            var parts = new List<string>();
            parts.Add(string.IsNullOrEmpty(d.Vendor) ? (d.Mac ?? "") : d.Vendor);
            if (d.Names.Count > 0) parts.Add(d.BestNames[0]);
            Gfx.Text(g, string.Join(" · ", parts.Where(p => p != "")), sf, Theme.Muted, new Rectangle(x, top + th + Theme.S(2), right - x, sh), TextFormatFlags.EndEllipsis);

            if (tag != null)
            {
                var tr = new Rectangle(Width - pad - Theme.S(14) - tagW - Theme.S(10), (Height - Theme.S(26)) / 2, tagW, Theme.S(26));
                Gfx.FillRound(g, Theme.Subtle, tr, tr.Height / 2f);
                Gfx.TextCenter(g, tag, tagF, Theme.Ink, tr);
            }
            // chevron
            float vx = Width - pad - Theme.S(4), cy = Height / 2f, s = Theme.S(4);
            using (var p = new Pen(Theme.Muted, Math.Max(1.4f, Theme.Scale * 1.5f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(p, new[] { new PointF(vx - s, cy - s), new PointF(vx, cy), new PointF(vx - s, cy + s) });
        }
    }

    class RowList : Panel
    {
        public readonly Dictionary<string, DeviceRow> Rows = new Dictionary<string, DeviceRow>();
        List<string> order = new List<string>();
        int scrollY, contentH;
        public event Action<Device> RowClicked;

        public RowList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
        }

        public void Sync(List<Device> devs)
        {
            SuspendLayout();
            var keys = new HashSet<string>(devs.Select(d => d.Key));
            foreach (var k in Rows.Keys.Where(k => !keys.Contains(k)).ToList()) { Controls.Remove(Rows[k]); Rows[k].Dispose(); Rows.Remove(k); }
            foreach (var d in devs)
            {
                DeviceRow row;
                if (!Rows.TryGetValue(d.Key, out row))
                {
                    row = new DeviceRow();
                    row.Click += (s, e) => { if (RowClicked != null) RowClicked(((DeviceRow)s).Dev); };
                    row.MouseWheel += (s, e) => ScrollBy(-e.Delta * Theme.S(60) / 120);
                    row.MouseEnter += (s, e) => { try { Focus(); } catch { } };
                    Rows[d.Key] = row; Controls.Add(row);
                }
                row.Dev = d;
                row.Invalidate();
            }
            order = devs.Select(d => d.Key).ToList();
            Relayout();
            ResumeLayout();
            Invalidate();
        }

        public void RefreshRows() { foreach (var r in Rows.Values) r.Invalidate(); }

        void ScrollBy(int delta)
        {
            int max = Math.Max(0, contentH - ClientSize.Height);
            int ny = Math.Max(0, Math.Min(max, scrollY + delta));
            if (ny != scrollY) { scrollY = ny; Relayout(); Invalidate(); }
        }
        protected override void OnMouseWheel(MouseEventArgs e) { ScrollBy(-e.Delta * Theme.S(60) / 120); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

        public void Relayout()
        {
            int h = Theme.S(68), gap = Theme.S(8);
            contentH = order.Count * h + Math.Max(0, order.Count - 1) * gap;
            int w = ClientSize.Width - (contentH > ClientSize.Height ? Theme.S(10) : 0);
            scrollY = Math.Max(0, Math.Min(scrollY, Math.Max(0, contentH - ClientSize.Height)));
            for (int i = 0; i < order.Count; i++) Rows[order[i]].Bounds = new Rectangle(0, i * (h + gap) - scrollY, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(BackColor);
            if (contentH > ClientSize.Height && contentH > 0)
            {
                int h = ClientSize.Height, th = Math.Max(Theme.S(40), h * h / contentH);
                int ty = (int)((h - th) * (scrollY / (float)Math.Max(1, contentH - h)));
                Gfx.FillRound(g, Color.FromArgb(190, 188, 182), new RectangleF(ClientSize.Width - Theme.S(5), ty, Theme.S(4), th), Theme.S(2));
            }
        }
    }

    // ------------------------------------------------------------------ bottom status bar
    class BottomBar : Smooth
    {
        public string Line1 = "", Line2 = "";
        public bool Spinning, LineTwoClickable, LineTwoError;
        public Color DotColor = Theme.Border;
        public float Phase;
        public readonly FlatButton Btn = new FlatButton("Stop", FlatButton.Kind.Subtle) { FontPt = 10.5f };
        public event Action LineTwoClicked;
        Rectangle line2Rect;

        public BottomBar() { BackColor = Theme.Card; Btn.BackColor = Theme.Card; Controls.Add(Btn); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int bw = Theme.S(108), bh = Theme.S(44);
            Btn.Bounds = new Rectangle(Width - Theme.S(20) - bw, (Height - bh) / 2, bw, bh);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = LineTwoClickable && line2Rect.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (LineTwoClickable && line2Rect.Contains(e.Location) && LineTwoClicked != null) LineTwoClicked();
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(Theme.Card);
            using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, 0, Width, 0);
            float cx = Theme.S(20) + Theme.S(14), cy = Height / 2f;
            if (Spinning) Gfx.Spinner(g, cx, cy, Theme.S(12), Phase, Math.Max(1.6f, Theme.Scale * 2f));
            else
            {
                using (var p = new Pen(Theme.Border, Math.Max(1.6f, Theme.Scale * 2f))) g.DrawEllipse(p, cx - Theme.S(12), cy - Theme.S(12), Theme.S(24), Theme.S(24));
                Gfx.Dot(g, DotColor, cx, cy, Theme.S(9));
            }
            int x = Theme.S(20) + Theme.S(40), w = (Btn.Visible ? Btn.Left - Theme.S(12) : Width - Theme.S(20)) - x;
            var f1 = Theme.F(10.5f, Theme.W.Semibold); var f2 = Theme.F(9f);
            int h1 = Gfx.Measure("A", f1).Height, h2 = Gfx.Measure("A", f2).Height;
            int top = (Height - h1 - h2 - Theme.S(2)) / 2;
            Gfx.Text(g, Line1, f1, Theme.Ink, new Rectangle(x, top, w, h1), TextFormatFlags.EndEllipsis);
            string l2 = Line2 + (LineTwoClickable ? "  ▾" : "");
            var s2 = Gfx.Measure(l2, f2);
            line2Rect = new Rectangle(x, top + h1 + Theme.S(2), Math.Min(s2.Width + 2, w), h2);
            Gfx.Text(g, l2, f2, LineTwoError ? Theme.Error : Theme.Muted, line2Rect, TextFormatFlags.EndEllipsis);
        }
    }

    // ------------------------------------------------------------------ "laptop IP changed" banner
    class Banner : Smooth
    {
        public string Line1 = "", Line2 = "Restored when you close IP Finder";
        public readonly FlatButton RestoreBtn = new FlatButton("Restore", FlatButton.Kind.Inverse) { FontPt = 10f };
        public Banner() { Controls.Add(RestoreBtn); RestoreBtn.BackColor = Theme.Ink; }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int bw = Theme.S(92), bh = Theme.S(36);
            RestoreBtn.Bounds = new Rectangle(Width - Theme.S(12) - bw, (Height - bh) / 2, bw, bh);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(BackColor);
            Gfx.FillRound(g, Theme.Ink, new RectangleF(0, 0, Width, Height), Theme.S(12));
            int x = Theme.S(16), w = RestoreBtn.Left - x - Theme.S(8);
            var f1 = Theme.F(10f, Theme.W.Semibold); var f2 = Theme.F(8.5f);
            int h1 = Gfx.Measure("A", f1).Height, h2 = Gfx.Measure("A", f2).Height, top = (Height - h1 - h2 - Theme.S(2)) / 2;
            Gfx.Text(g, Line1, f1, Color.White, new Rectangle(x, top, w, h1), TextFormatFlags.EndEllipsis);
            Gfx.Text(g, Line2, f2, Theme.OnInkMuted, new Rectangle(x, top + h1 + Theme.S(2), w, h2), TextFormatFlags.EndEllipsis);
        }
    }

    // ------------------------------------------------------------------ toast message
    class Toast : Smooth
    {
        public bool IsError;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(BackColor);
            Gfx.FillRound(g, IsError ? Theme.Error : Theme.Ink, new RectangleF(0, 0, Width, Height), Height / 2f);
            Gfx.TextCenter(g, Text, Theme.F(9.5f, Theme.W.Semibold), Color.White, new Rectangle(Theme.S(16), 0, Width - Theme.S(32), Height));
        }
    }

    class LightRenderer : ToolStripProfessionalRenderer
    {
        public LightRenderer() : base(new LightColors()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? Theme.Ink : Color.FromArgb(160, 158, 152); base.OnRenderItemText(e); }
        class LightColors : ProfessionalColorTable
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

    // ------------------------------------------------------------------ main window
    class MainForm : Form
    {
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        enum ScanState { Idle, Scanning, Stopping, Done }

        readonly bool demo;
        readonly DeviceTable table = new DeviceTable();
        readonly IScanner scanner;

        // controls
        readonly IconButton closeBtn = new IconButton(IconButton.Kind.Close), minBtn = new IconButton(IconButton.Kind.Min), moreBtn = new IconButton(IconButton.Kind.More);
        readonly HeroCard hero = new HeroCard();
        readonly RowList others = new RowList();
        readonly BottomBar bar = new BottomBar();
        readonly Banner banner = new Banner();
        readonly Toast toast = new Toast();
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 33 };

        // state
        ScanState state = ScanState.Idle;
        List<AdapterInfo> adapters = new List<AdapterInfo>();
        string selectedAdapterId, heroKey, connectedKey;
        List<Device> snapshot = new List<Device>();
        DateTime scanStart, lastSlow = DateTime.MinValue, lastAdapter = DateTime.MinValue, toastUntil = DateTime.MinValue;
        int lastVersion = -1;
        bool closing, busyConnecting;
        volatile bool closeAfterConnect;   // volatile: set on the UI thread, read by the Connect background thread
        Rectangle alsoRect;
        readonly Stopwatch clock = Stopwatch.StartNew();
        double lastTick;

        const int W = 460, H = 760;   // window size at 100% scaling

        public MainForm(bool demoMode)
        {
            demo = demoMode;
            using (var g = CreateGraphics()) Theme.Scale = Math.Max(1f, g.DpiX / 96f);
            Text = "IP Finder";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ClientSize = new Size(Theme.S(W), Theme.S(H));
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Controls.AddRange(new Control[] { toast, closeBtn, minBtn, moreBtn, hero, others, banner, bar });
            banner.Visible = false; toast.Visible = false;

            // wire up clicks
            closeBtn.Click += (s, e) => Close();
            minBtn.Click += (s, e) => WindowState = FormWindowState.Minimized;
            moreBtn.Click += (s, e) => ShowMoreMenu();
            hero.MainBtn.Click += (s, e) => OnHeroMain();
            hero.SecondBtn.Click += (s, e) => OnCopy();
            hero.CopyRequested += (t, l) => { try { Clipboard.SetText(t); ShowToast(l + " copied", false); } catch { ShowToast("Couldn't access the clipboard.", true); } };
            others.RowClicked += d => { heroKey = d.Key; RefreshDevices(true); };
            bar.Btn.Click += (s, e) => { if (state == ScanState.Scanning) StopScan(); else StartScan(); };
            bar.LineTwoClicked += ShowAdapterMenu;
            banner.RestoreBtn.Click += (s, e) => RestoreNetwork(false);

            scanner = demo ? (IScanner)new DemoScanner(table) : new Scanner(table);
            RefreshAdapters();
            UpdateAll();
            anim.Tick += (s, e) => Tick();
            anim.Start();
            FormClosing += OnClosingForm;
            Shown += (s, e) => StartupRestore();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000 | 0x00080000; // WS_MINIMIZEBOX | WS_SYSMENU: taskbar minimize/restore works
                cp.ClassStyle |= 0x00020000;        // CS_DROPSHADOW: soft window shadow
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { } // rounded corners on Windows 11
        }

        // ---------------------------------------------------------- layout
        void DoLayout()
        {
            int w = ClientSize.Width, h = ClientSize.Height, m = Theme.S(20);
            int bs = Theme.S(40);
            closeBtn.Bounds = new Rectangle(w - Theme.S(8) - bs, Theme.S(6), bs, Theme.S(36));
            minBtn.Bounds = new Rectangle(closeBtn.Left - bs, Theme.S(6), bs, Theme.S(36));
            moreBtn.Bounds = new Rectangle(minBtn.Left - bs, Theme.S(6), bs, Theme.S(36));

            int top = Theme.S(100), barH = Theme.S(76);
            int hh = hero.Measure(w - m * 2);
            bool hasOthers = others.Rows.Count > 0;

            // Make the window tall enough that the card (plus one "Also found" row) sits above the banner
            // and bottom bar instead of covering them. Back to normal size when it fits; never taller than the screen.
            int below = Theme.S(14) + (banner.Visible ? Theme.S(60 + 14) : 0) + barH;
            int need = top + hh + (hasOthers ? Theme.S(20 + 18 + 8 + 68) : 0) + below;
            var area = Screen.FromControl(this).WorkingArea;
            int wantH = Math.Min(Math.Max(Theme.S(H), need), area.Height);
            if (wantH != h)
            {
                ClientSize = new Size(w, wantH);
                if (Bottom > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height);   // keep it on screen
                h = ClientSize.Height;
            }

            bar.Bounds = new Rectangle(0, h - barH, w, barH);
            int bottom = bar.Top - Theme.S(14);
            if (banner.Visible) { banner.Bounds = new Rectangle(m, bottom - Theme.S(60), w - m * 2, Theme.S(60)); bottom = banner.Top - Theme.S(14); }

            hero.Bounds = new Rectangle(m, top, w - m * 2, hh);

            alsoRect = new Rectangle(m, hero.Bottom + Theme.S(20), w - m * 2, Theme.S(18));
            others.Visible = hasOthers;
            others.Bounds = new Rectangle(m, alsoRect.Bottom + Theme.S(8), w - m * 2, Math.Max(0, bottom - alsoRect.Bottom - Theme.S(8)));

            if (toast.Visible)
            {
                var ts = Gfx.Measure(toast.Text, Theme.F(9.5f, Theme.W.Semibold));
                int tw = Math.Min(w - m * 2, ts.Width + Theme.S(36)), th = Theme.S(40);
                toast.Bounds = new Rectangle((w - tw) / 2, bottom - th, tw, th);
                toast.BringToFront();
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Gfx.Hq(g); g.Clear(Theme.Bg);
            using (var p = new Pen(Theme.Border)) g.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            int m = Theme.S(20);

            // logo: black rounded square with a white dot, then the app name
            var lr = new RectangleF(m, Theme.S(13), Theme.S(22), Theme.S(22));
            Gfx.FillRound(g, Theme.Ink, lr, Theme.S(6));
            Gfx.Dot(g, Color.White, lr.X + lr.Width / 2, lr.Y + lr.Height / 2, Theme.S(8));
            Gfx.Text(g, "IP Finder", Theme.F(11.5f, Theme.W.Bold), Theme.Ink, new Rectangle(m + Theme.S(32), Theme.S(8), Theme.S(200), Theme.S(32)), TextFormatFlags.VerticalCenter);

            // step strip: 1 Plugged in / 2 Found / 3 Connect
            var cur = Current;
            bool s1 = cur != null && cur.Up, s2 = snapshot.Any(d => d.PrimaryIp != null), s3 = NetConfig.AppliedIp != null || connectedKey != null;
            string[] labels = { "1 · Plugged in", "2 · Found", "3 · Connect" };
            bool[] done = { s1, s2, s3 };
            int gap = Theme.S(6), cw = (ClientSize.Width - m * 2 - gap * 2) / 3, y = Theme.S(54);
            for (int i = 0; i < 3; i++)
            {
                int x = m + i * (cw + gap);
                Gfx.FillRound(g, done[i] ? Theme.Ink : Theme.Border, new RectangleF(x, y, cw, Theme.S(4)), Theme.S(2));
                Gfx.Text(g, labels[i], Theme.F(9f, done[i] ? Theme.W.Semibold : Theme.W.Regular), done[i] ? Theme.Ink : Theme.Muted, new Rectangle(x, y + Theme.S(10), cw, Theme.S(18)));
            }

            if (others.Rows.Count > 0)
                Gfx.Text(g, "Also found  ·  " + others.Rows.Count, Theme.F(9f, Theme.W.Semibold), Theme.Muted, alsoRect, TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < Theme.S(48)) { try { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); } catch { } } // drag window
        }

        // ---------------------------------------------------------- adapters
        AdapterInfo Current { get { return adapters.FirstOrDefault(a => a.Id == selectedAdapterId); } }

        void RefreshAdapters()
        {
            adapters = demo ? DemoScanner.FakeAdapters() : AdapterInfo.ListWired();
            if (selectedAdapterId == null || !adapters.Any(a => a.Id == selectedAdapterId))
                selectedAdapterId = adapters.Count > 0 ? adapters[0].Id : null;
            lastAdapter = DateTime.Now;
        }

        void ShowAdapterMenu()
        {
            RefreshAdapters();
            if (adapters.Count < 2) return;
            var menu = new ContextMenuStrip { Renderer = new LightRenderer(), ShowImageMargin = false, Font = Theme.F(10f) };
            foreach (var a in adapters)
            {
                var item = new ToolStripMenuItem((a.Id == selectedAdapterId ? "✓  " : "     ") + a.Name + "  —  " + (a.Up ? "connected" : "no cable") + "   (" + a.Description + ")");
                var id = a.Id;
                item.Click += (s, e) =>
                {
                    if (state == ScanState.Scanning) { ShowToast("Stop the scan before switching ports.", true); return; }
                    selectedAdapterId = id; RefreshAdapters(); UpdateAll();
                };
                menu.Items.Add(item);
            }
            menu.Show(bar, new Point(Theme.S(60), -menu.PreferredSize.Height - Theme.S(4)));
        }

        void ShowMoreMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new LightRenderer(), ShowImageMargin = false, Font = Theme.F(10f) };
            var restore = new ToolStripMenuItem("Restore my network settings") { Enabled = NetConfig.Pending };
            restore.Click += (s, e) => RestoreNetwork(false);
            var credsItem = new ToolStripMenuItem("Default logins (view / edit list)…");
            credsItem.Click += (s, e) => Creds.OpenFile();
            var logs = new ToolStripMenuItem("Open log folder");
            logs.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + Log.Dir + "\""); } catch { } };
            var about = new ToolStripMenuItem("About IP Finder");
            about.Click += (s, e) =>
            {
                var news = Program.WhatsNew();
                MessageBox.Show(this,
                    "IP Finder " + Program.Version + "\n\nFinds the IP address of a camera, panel or controller plugged into this laptop. You don't need to change any network settings.\n\n" +
                    "It listens for the device's own announcements (ARP, DHCP, ONVIF, mDNS, UPnP, LLDP) using Windows' built-in packet monitor, and checks common factory-default addresses." +
                    (news.Length > 0 ? "\n\nWhat's new in " + Program.Version + ":\n" + news : ""),
                    "About IP Finder", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            menu.Items.Add(restore); menu.Items.Add(credsItem); menu.Items.Add(logs); menu.Items.Add(new ToolStripSeparator()); menu.Items.Add(about);
            menu.Show(moreBtn, new Point(moreBtn.Width - Theme.S(230), moreBtn.Height + Theme.S(2)));
        }

        // ---------------------------------------------------------- scanning
        void StartScan()
        {
            if (state == ScanState.Scanning || state == ScanState.Stopping) return;
            RefreshAdapters();
            var a = Current;
            if (a == null) { ShowToast("No Ethernet port found. Plug in a USB Ethernet adapter.", true); return; }
            List<string> macs, ips;
            if (demo) { macs = new List<string> { a.Mac }; ips = new List<string>(); } else AdapterInfo.AllOwn(out macs, out ips);
            table.SetOwn(macs, ips);
            table.Clear();
            Identify.Reset();
            heroKey = null; connectedKey = null;
            snapshot = new List<Device>();
            hero.Dev = null; hero.Cred = null;
            others.Sync(snapshot);
            scanner.Start(a);
            scanStart = DateTime.Now;
            state = ScanState.Scanning;
            UpdateAll();
        }

        void StopScan()
        {
            if (state != ScanState.Scanning) return;
            scanner.Stop();
            state = ScanState.Stopping;
            UpdateAll();
        }

        // Called ~30 times a second by the timer: animations + polling the scanner.
        void Tick()
        {
            double now = clock.Elapsed.TotalSeconds, dt = Math.Min(0.1, now - lastTick);
            lastTick = now;
            hero.Phase += (float)dt; bar.Phase += (float)dt;
            if (hero.State == HeroCard.Mode.Listening) hero.Invalidate();
            if (bar.Spinning) bar.Invalidate();

            if (state == ScanState.Stopping && !scanner.Running) { state = ScanState.Done; UpdateAll(); }
            if (state == ScanState.Scanning && (DateTime.Now - scanStart).TotalMinutes >= 3) StopScan();
            if (toast.Visible && DateTime.Now > toastUntil) { toast.Visible = false; DoLayout(); }

            if ((DateTime.Now - lastSlow).TotalMilliseconds > 300)
            {
                lastSlow = DateTime.Now;
                if ((DateTime.Now - lastAdapter).TotalSeconds > 2) RefreshAdapters();
                int v = table.Version;
                RefreshDevices(v != lastVersion);
                lastVersion = v;
            }
        }

        // Picks which device goes in the big card and which go in the list below it.
        void RefreshDevices(bool dataChanged)
        {
            if (dataChanged) snapshot = table.Snapshot();
            if (dataChanged && !demo)
                foreach (var d in snapshot) Identify.Start(d, ReachableIp(d), table);   // ask devices we can already talk to
            Device heroDev = snapshot.FirstOrDefault(d => d.Key == heroKey)
                ?? snapshot.FirstOrDefault(d => d.PrimaryIp != null)
                ?? snapshot.FirstOrDefault();
            if (heroDev != null) heroKey = heroDev.Key;
            if (dataChanged) others.Sync(snapshot.Where(d => heroDev == null || d.Key != heroDev.Key).ToList());
            hero.Dev = heroDev;
            hero.Cred = heroDev != null ? Creds.Lookup(heroDev.Vendor, heroDev.Names) : null;
            UpdateAll();
        }

        // An address of this device the laptop can talk to directly: on the same range as one of the laptop's addresses.
        string ReachableIp(Device d)
        {
            var a = Current;
            if (a == null) return null;
            foreach (var ip in d.IpSeen.Keys)
                foreach (var kv in a.Addrs)
                {
                    uint mask = U.IpToUint(kv.Value);
                    if ((U.IpToUint(ip) & mask) == (U.IpToUint(kv.Key) & mask)) return ip;
                }
            return null;
        }

        int lastSec = -1;
        void UpdateAll()
        {
            var cur = Current;
            var el = DateTime.Now - scanStart;
            string clockText = string.Format("{0}:{1:00}", (int)el.TotalMinutes, el.Seconds);
            int found = snapshot.Count;

            // ---- big card
            if (hero.Dev != null) hero.State = HeroCard.Mode.Device;
            else if (state == ScanState.Scanning || state == ScanState.Stopping) hero.State = HeroCard.Mode.Listening;
            else if (state == ScanState.Done) hero.State = HeroCard.Mode.NoResults;
            else hero.State = HeroCard.Mode.Idle;
            hero.Elapsed = clockText;
            hero.ConnectedToThis = hero.Dev != null && hero.Dev.Key == connectedKey;
            hero.Warning = scanner.Warning;
            if (cur != null && !cur.Up) hero.Warning = "No cable detected. Plug into the device's network port.";
            hero.Tip = el.TotalSeconds > 25 ? "Still quiet. Power-cycle the device or unplug and replug its cable. It will announce its IP when it starts up."
                     : scanner.Sweeping ? "Also checking common factory-default addresses…"
                     : "Most devices show up within a few seconds.";
            hero.MainBtn.Enabled = !busyConnecting;

            // ---- bottom bar
            bar.Spinning = state == ScanState.Scanning || state == ScanState.Stopping;
            bar.Btn.Visible = state != ScanState.Idle || found > 0;
            if (state == ScanState.Scanning) { bar.Line1 = (found == 0 ? "Scanning" : found == 1 ? "1 device" : found + " devices") + " · " + clockText; bar.Btn.Text = "Stop"; bar.Btn.Style = FlatButton.Kind.Subtle; }
            else if (state == ScanState.Stopping) { bar.Line1 = "Stopping…"; bar.Btn.Text = "Stop"; }
            else if (state == ScanState.Done) { bar.Line1 = "Scan finished · " + (found == 1 ? "1 device" : found + " devices"); bar.Btn.Text = "Scan again"; bar.Btn.Style = FlatButton.Kind.Subtle; }
            else bar.Line1 = "Ready";
            bar.Btn.Enabled = state != ScanState.Stopping;
            if (cur == null) { bar.Line2 = "No Ethernet port found"; bar.LineTwoError = true; bar.DotColor = Theme.Error; }
            else
            {
                bar.Line2 = cur.Name + " · " + (cur.Up ? "cable connected" : "no cable") + (cur.Ipv4 != null ? " · " + cur.Ipv4 : "");
                bar.LineTwoError = false; bar.DotColor = cur.Up ? Theme.Live : Theme.Border;
            }
            bar.LineTwoClickable = adapters.Count > 1;
            bar.Invalidate(); bar.Btn.Invalidate();

            // ---- banner
            bool showBanner = NetConfig.Pending;
            banner.Line1 = NetConfig.AppliedIp != null ? "Laptop is temporarily " + NetConfig.AppliedIp : "Your Ethernet settings were changed";
            if (banner.Visible != showBanner) banner.Visible = showBanner;
            banner.Invalidate();

            // re-measure the card (its height depends on content) and repaint
            DoLayout();
            hero.Invalidate();
            int sec = (int)el.TotalSeconds;
            if (sec != lastSec) { lastSec = sec; others.RefreshRows(); }
        }

        void ShowToast(string text, bool error)
        {
            toast.Text = text; toast.IsError = error; toast.Visible = true;
            toastUntil = DateTime.Now.AddSeconds(error ? 6 : 3.5);
            DoLayout(); toast.Invalidate();
        }

        // ---------------------------------------------------------- button actions
        void OnHeroMain()
        {
            if (hero.State == HeroCard.Mode.Idle || hero.State == HeroCard.Mode.NoResults) { StartScan(); return; }
            if (hero.State == HeroCard.Mode.Device) OnConnect(hero.Dev);
        }

        void OnCopy()
        {
            var ip = hero.Dev == null ? null : hero.Dev.PrimaryIp;
            if (ip == null) return;
            try
            {
                Clipboard.SetText(ip);
                hero.SecondBtn.Text = "Copied ✓";
                var t = new System.Windows.Forms.Timer { Interval = 1400 };
                t.Tick += (s, e) => { t.Stop(); t.Dispose(); hero.SecondBtn.Text = "Copy IP address"; };
                t.Start();
            }
            catch { ShowToast("Couldn't access the clipboard.", true); }
        }

        // Connect: give the laptop a free address next to the device, then open its web page.
        void OnConnect(Device dev)
        {
            var ip = dev == null ? null : dev.PrimaryIp;
            var a = Current;
            if (ip == null || a == null || busyConnecting) return;
            busyConnecting = true;
            hero.MainBtn.Text = "Setting up laptop…"; hero.MainBtn.Arrow = null; hero.MainBtn.Enabled = false;
            var avoid = table.AllKnownIps();
            var key = dev.Key;
            new Thread(() =>
            {
                string msg; bool err = false;
                try
                {
                    if (demo) { Thread.Sleep(1200); NetConfig.AppliedIp = DemoScanner.FakeConnect(ip); NetConfig.AppliedFor = ip; msg = "Connected. Opening " + ip + " in your browser."; }
                    else
                    {
                        var cur = AdapterInfo.Refresh(a.Id) ?? a;
                        bool sameNet = cur.Addrs.Any(kv => { uint m = U.IpToUint(kv.Value); return (U.IpToUint(kv.Key) & m) == (U.IpToUint(ip) & m) && !U.IsLinkLocal(kv.Key); });
                        if (!sameNet)
                        {
                            var mine = NetConfig.PickIp(ip, cur, avoid);
                            if (mine == null) throw new Exception("Couldn't find a free address next to " + ip);
                            var e2 = NetConfig.Apply(cur, mine);
                            if (e2 != null) throw new Exception(e2);
                            table.AddOwnIp(mine);
                            NetConfig.AppliedFor = ip;
                            NetConfig.WaitForAddress(a.Id, mine, 10000);
                        }
                        bool up = NetConfig.Ping(ip);
                        // Skip the browser if the user closed the app meanwhile: the settings are about to be restored.
                        if (!closeAfterConnect) Process.Start("explorer.exe", "\"http://" + ip + "\"");   // explorer opens the browser without admin rights
                        msg = up ? "Connected. Opening " + ip + " in your browser." : ip + " isn't answering ping yet. Opening the browser anyway.";
                    }
                }
                catch (Exception ex) { msg = ex.Message; err = true; Log.Write("connect failed: " + ex); }
                BeginInvoke((Action)(() =>
                {
                    busyConnecting = false;
                    if (closeAfterConnect) { Close(); return; }
                    if (!err) connectedKey = key;
                    // Now the laptop is on the device's range, so it can ask the device what model it is.
                    if (!err && !demo) Identify.Start(dev, ip, table);
                    ShowToast(msg, err);
                    UpdateAll();
                }));
            }) { IsBackground = true }.Start();
        }

        void RestoreNetwork(bool silent)
        {
            if (!NetConfig.Pending) return;
            string err = demo ? DemoScanner.FakeRestore() : NetConfig.Restore();
            connectedKey = null;
            if (!silent) ShowToast(err == null ? "Network settings restored." : "Restore failed: " + err, err != null);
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

        // When the window closes: stop scanning, stop pktmon, put network settings back.
        void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            if (closing) return;
            if (busyConnecting)
            {
                closeAfterConnect = true;
                e.Cancel = true;
                Hide();
                return;
            }
            closing = true;
            anim.Stop();
            Hide();
            scanner.Stop();
            var until = DateTime.Now.AddSeconds(8);
            while (scanner.Running && DateTime.Now < until) Thread.Sleep(100);
            if (!demo && Pktmon.Available) { string o; Proc.Run(Pktmon.Exe, "stop", 10000, out o); }
            if (NetConfig.Pending) { var err = demo ? DemoScanner.FakeRestore() : NetConfig.Restore(); if (err != null) Log.Write("restore on exit failed: " + err); }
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
                    () => { t.Observe("00:40:8C:10:22:9C", "10.20.30.45", "arp"); t.LookingFor("00:40:8C:10:22:9C", "10.20.30.1"); }
                };
                int[] delays = { 2600, 1500, 2500, 3000 };
                for (int i = 0; i < script.Length && run; i++)
                {
                    var until = DateTime.Now.AddMilliseconds(delays[i]);
                    while (run && DateTime.Now < until) Thread.Sleep(50);
                    if (run) script[i]();
                }
                while (run) Thread.Sleep(50);
                Thread.Sleep(600);
            }) { IsBackground = true };
            th.Start();
        }
        public void Stop() { run = false; }
        public static List<AdapterInfo> FakeAdapters()
        {
            return new List<AdapterInfo> { new AdapterInfo { Id = "demo", Name = "Ethernet", Description = "Realtek USB GbE", Mac = "00:E0:4C:68:01:02", Up = true,
                Addrs = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(NetConfig.AppliedIp ?? "169.254.83.17", "255.255.0.0") } } };
        }
        static bool pending;
        public static string FakeConnect(string ip) { pending = true; var p = ip.Split('.'); return p[0] + "." + p[1] + "." + p[2] + "." + (int.Parse(p[3]) + 1); }
        public static string FakeRestore() { pending = false; NetConfig.AppliedIp = null; return null; }
        public static bool FakePending { get { return pending; } }
    }
}
