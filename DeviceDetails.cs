using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace IPFinder
{
    // The middle of the inspector scrolls independently of Copy IP and Connect.
    class DeviceDetails : Control
    {
        readonly FlatButton copyUser = new FlatButton("Copy", FlatButton.Kind.Secondary) { FontPt = 8.5f };
        readonly FlatButton copyPass = new FlatButton("Copy", FlatButton.Kind.Secondary) { FontPt = 8.5f };
        readonly List<KeyValuePair<string, string>> fields = new List<KeyValuePair<string, string>>();
        Device device;
        Cred login;
        string username, password;
        int loginTop, fieldsTop;
        public string DeviceKey => device?.Key;
        public event Action<string, string> CopyRequested;

        public DeviceDetails()
        {
            DoubleBuffered = ResizeRedraw = true;
            TabStop = false;
            Controls.AddRange(new Control[] { copyUser, copyPass });
            copyUser.AccessibleName = "Copy default username";
            copyPass.AccessibleName = "Copy default password";
            copyUser.Click += (s, e) => CopyRequested?.Invoke(username, "Username");
            copyPass.Click += (s, e) => CopyRequested?.Invoke(password, "Password");
        }

        void Add(string name, string value)
        {
            if (!string.IsNullOrEmpty(value)) fields.Add(new KeyValuePair<string, string>(name, value));
        }

        static string MethodName(string method)
        {
            switch (method)
            {
                case "announce": case "arp": case "probe": case "arpscan": return "ARP";
                case "mdns": return "mDNS";
                case "discovery": return "Device discovery";
                default: return method.ToUpperInvariant();
            }
        }

        public void SetDevice(Device d)
        {
            device = d;
            fields.Clear();
            login = null;
            if (d != null)
            {
                if (d.SameIpAs.Count > 0) Add("Duplicate IP", "Also used by " + string.Join(", ", d.SameIpAs));
                Add("Model", DeviceGrid.ModelOf(d));
                Add("Also known as", string.Join(", ", d.BestNames.Skip(1)));
                Add("Manufacturer", DeviceGrid.MakerOf(d));
                Add("MAC address", d.Mac);
                Add("Subnet mask", d.Mask);
                if (d.Gateway != null) Add("Gateway", d.Gateway);
                else if (d.Looking.Count > 0) Add("Looking for", d.Looking.OrderByDescending(pair => pair.Value).First().Key);
                if (d.Dhcp) Add("IP assignment", "DHCP");
                else if (d.PrimaryIp != null && !U.IsLinkLocal(d.PrimaryIp) &&
                        (d.Methods.Contains("announce") || d.Methods.Contains("arp"))) Add("IP assignment", "Likely static");
                if (d.PrimaryIp != null && U.IsLinkLocal(d.PrimaryIp)) Add("Address type", "Link-local");
                Add("Other IPs", string.Join(", ", d.OtherIps));
                Add("Discovered via", string.Join(", ", d.Methods.Select(MethodName).Distinct()));
                login = Creds.Lookup(d.Vendor, d.Names, d.Methods.Contains("onvif"));
            }
            username = login == null || Creds.None(login.User) ? null : login.User;
            password = login == null || Creds.None(login.Pass) ? null : login.Pass;
            copyUser.Visible = username != null;
            copyPass.Visible = password != null && !password.StartsWith("(");
            AccessibleName = d == null ? "No device selected" : DeviceGrid.ModelOf(d) + " " + d.PrimaryIp;
            Invalidate();
        }

        string Note
        {
            get
            {
                if (device == null) return "Select a device in the table to see its details. The first device found is selected automatically.";
                if (login == null) return "No default login listed.";
                return login.Note ?? "";
            }
        }

        int FieldHeight(string value)
        {
            int available = Math.Max(Theme.S(80), Width - Theme.S(112));
            return Math.Max(Theme.S(26), Gfx.WrapHeight(value, Theme.F(9.5f), available) + Theme.S(9));
        }

        public void FitContent()
        {
            int fieldSpace = fields.Sum(pair => FieldHeight(pair.Value));
            // Keep both copy buttons in view on short screens. The network fields
            // move below the login and remain reachable by scrolling.
            bool loginFirst = login != null && Theme.S(192) + fieldSpace > Parent.Height;
            loginTop = loginFirst ? Theme.S(98) : Theme.S(108) + fieldSpace;
            int y = loginTop;
            if (device != null)
            {
                y += Theme.S(25);
                int w = Theme.S(51), h = Theme.S(25);
                copyUser.SetBounds(Width - w, y, w, h);
                copyPass.SetBounds(Width - w, y + Theme.S(29), w, h);
                if (username != null || password != null) y += Theme.S(59);
            }
            int end = y + Gfx.WrapHeight(Note, Theme.F(9), Math.Max(1, Width)) + Theme.S(8);
            fieldsTop = loginFirst ? end : Theme.S(108);
            Height = loginFirst ? fieldsTop + fieldSpace : end;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Gfx.Hq(g);
            g.Clear(Theme.Card);
            var right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
            var line = new Rectangle(0, 0, Width, Theme.S(22));
            Gfx.Text(g, "Selected device", Theme.F(10.5f, Theme.W.Semibold), Theme.Muted, line);
            if (device != null)
            {
                bool live = (DateTime.Now - device.Last).TotalSeconds < 20;
                Gfx.Text(g, live ? "●  Live" : "Last seen " + U.Ago(device.Last), Theme.F(8.5f),
                         live ? Theme.Live : Theme.Muted, line, right);
            }

            var box = new Rectangle(0, Theme.S(32), Width, Theme.S(65));
            Gfx.FillRound(g, Theme.Selection, box, Theme.S(6));
            Gfx.Text(g, "DEVICE IP ADDRESS", Theme.F(8, Theme.W.Semibold), Theme.Muted,
                new Rectangle(Theme.S(12), Theme.S(40), Width, Theme.S(16)));
            var ip = device?.PrimaryIp;
            string label = device == null ? "No device selected" : ip ?? DeviceGrid.StatusOf(device);
            Gfx.Text(g, label, ip == null ? Theme.F(13, Theme.W.Semibold) : Theme.F(18, monospace: true),
                ip == null ? Theme.Muted : Theme.Accent, new Rectangle(Theme.S(12), Theme.S(55), Width - Theme.S(16), Theme.S(34)),
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            int y = fieldsTop;
            using (var pen = new Pen(Theme.Border))
            {
                foreach (var pair in fields)
                {
                    int h = FieldHeight(pair.Value), x = Theme.S(112);
                    Gfx.Text(g, pair.Key, Theme.F(9.5f), Theme.Muted, new Rectangle(0, y, x, h), TextFormatFlags.VerticalCenter);
                    Gfx.Text(g, pair.Value, Theme.F(9.5f), Theme.Ink, new Rectangle(x, y, Width - x, h),
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                    y += h;
                    g.DrawLine(pen, 0, y - 1, Width, y - 1);
                }
            }
            y = loginTop;
            if (device != null)
            {
                Gfx.Text(g, "DEFAULT LOGIN", Theme.F(8.5f, Theme.W.Semibold), Theme.Muted,
                    new Rectangle(0, y + Theme.S(6), Width, Theme.S(18)));
                y += Theme.S(25);
                if (username != null || password != null)
                {
                    DrawLogin(g, "Username", username, copyUser);
                    DrawLogin(g, "Password", password?.Trim('(', ')'), copyPass);
                    y += Theme.S(59);
                }
            }
            Gfx.Wrap(g, Note, Theme.F(9), Theme.Muted, 0, y + Theme.S(3), Width);
        }

        void DrawLogin(Graphics g, string label, string text, FlatButton button)
        {
            int x = Theme.S(76), end = button.Visible ? button.Left - Theme.S(8) : Width;
            Gfx.Text(g, label, Theme.F(9.5f), Theme.Muted, new Rectangle(0, button.Top, x, button.Height), TextFormatFlags.VerticalCenter);
            Gfx.Text(g, text ?? "—", Theme.F(9.5f, monospace: button.Visible), Theme.Ink,
                new Rectangle(x, button.Top, end - x, button.Height),
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
