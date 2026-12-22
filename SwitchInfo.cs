using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace IPFinder
{
    // One advertisement. Never combine fields from different neighbours.
    class SwitchInfo
    {
        public string Name, Port, Model, Description, Mac, Source, Ip, Vlan, Protocol, PortLabel;

        public string Details()
        {
            return string.Join(Environment.NewLine, new[] {
                (IsBridge ? "Switch name: " : "Device name: ") + (Name ?? "Not advertised"),
                (IsBridge ? "Connected port: " : "Port: ") + (Port ?? "Not advertised"),
                PortLabel == null ? null : "Port description: " + PortLabel,
                "Discovery protocol: " + Protocol,
                Vlan == null ? null : "Advertised VLAN: " + Vlan,
                Ip == null ? null : "Management IP address: " + Ip,
                Mac == null ? null : (IsBridge ? "Switch MAC address: " : "Device MAC address: ") + Mac,
                Mac == null && Source != null ? "Frame source MAC: " + Source : null,
                Model == null ? null : "Model: " + Model,
                Description,
                "Another switch may sit between you and this port."
            }.Where(x => x != null));
        }

        static string Read(byte[] b, int p, int n)
        {
            var s = Regex.Replace(Encoding.UTF8.GetString(b, p, n), @"[\p{C}\s]+", " ").Trim();
            return s.Length == 0 ? null : s;
        }

        public static SwitchInfo Parse(byte[] b, string ownMac)
        {
            if (b.Length < 14) return null;
            int p = 14, end = b.Length, type = U.BE16(b, 12);
            while (type == 0x8100 || type == 0x88a8)
            {
                if (p + 4 > end) return null;
                type = U.BE16(b, p + 2);
                p += 4;
            }
            bool cdp = type <= 1500 && U.Mac(b, 0) == "01:00:0C:CC:CC:CC";
            if (!cdp && type != 0x88cc) return null;
            var s = new SwitchInfo { Source = U.Mac(b, 6), Protocol = cdp ? "CDP" : "LLDP" };
            if (s.Source == ownMac) return null;
            bool bridge = false, identified = false, live = false;
            if (cdp)
            {
                end = Math.Min(end, p + type);
                if (p + 12 > end || U.Mac(b, p) != "AA:AA:03:00:00:0C" ||
                    U.BE16(b, p + 6) != 0x2000 || b[p + 9] == 0) return null;
                p += 12;
            }

            // Each field starts with a type and length. CDP includes its header in the length.
            while (p + (cdp ? 4 : 2) <= end)
            {
                int h = U.BE16(b, p);
                int tag = cdp ? h : h >> 9;
                int n = cdp ? U.BE16(b, p + 2) - 4 : h & 511;
                p += cdp ? 4 : 2;
                if (n < 0 || p + n > end) return null;
                if (tag == 0) break;
                if (cdp)
                {
                    if (tag == 1) s.Name = Read(b, p, n);
                    if (tag == 3) s.Port = Read(b, p, n);
                    if (tag == 4 && n == 4) bridge = (b[p + 3] & 14) != 0;
                    if (tag == 5) s.Description = Read(b, p, n);
                    if (tag == 6) s.Model = Read(b, p, n);
                    if (tag == 10 && n == 2) s.Vlan = U.BE16(b, p).ToString();
                    if ((tag == 2 || tag == 22) && n >= 13 && b[p+4] == 1 && b[p+5] == 1 &&
                        b[p+6] == 0xcc && U.BE16(b, p+7) == 4) s.Ip = U.Ip(b, p+9);
                }
                else
                {
                    if (tag == 1 && n > 1)
                    {
                        identified = true;
                        if (n == 7 && b[p] == 4) s.Mac = U.Mac(b, p+1);
                    }
                    if (tag == 2 && n > 1)
                        s.Port = b[p] == 3 && n == 7 ? U.Mac(b, p+1) : Read(b, p+1, n-1);
                    if (tag == 3 && n == 2) live = U.BE16(b, p) > 0;
                    if (tag == 4) s.PortLabel = Read(b, p, n);
                    if (tag == 5) s.Name = Read(b, p, n);
                    if (tag == 6) s.Description = Read(b, p, n);
                    if (tag == 7 && n == 4) bridge = (U.BE16(b, p+2) & 0x404) != 0;
                    if (tag == 8 && n >= 6 && b[p] == 5 && b[p+1] == 1) s.Ip = U.Ip(b, p+2);
                    if (tag == 127 && n == 6 && U.BE16(b,p) == 0x80 && U.BE16(b,p+2) == 0xc201)
                        s.Vlan = U.BE16(b,p+4).ToString();
                }
                p += n;
            }
            if (cdp ? s.Name == null : !identified || !live || s.Port == null) return null;
            s.IsBridge = bridge;
            return s;
        }

        public bool IsBridge;
    }
}
