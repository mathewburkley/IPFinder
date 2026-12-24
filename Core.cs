// IP Finder - core engine: capture, parsing, probing, device table, network config.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace IPFinder
{
    // ------------------------------------------------------------------ logging
    static class Log
    {
        static readonly object L = new object();
        public static string Dir = Path.Combine(Path.GetTempPath(), "IPFinder");
        public static string FilePath { get { return Path.Combine(Dir, "log.txt"); } }

        public static void Init()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 2000000) fi.Delete();
                Write("==== IP Finder " + Program.Version + " started " + DateTime.Now + " | " + Environment.OSVersion + " | 64-bit process: " + Environment.Is64BitProcess);
            }
            catch { }
        }

        public static void Write(string s)
        {
            try { lock (L) File.AppendAllText(FilePath, DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine); }
            catch { }
        }
    }

    // ------------------------------------------------------------------ helpers
    static class U
    {
        public static string Mac(byte[] b, int o)
        {
            return string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}", b[o], b[o + 1], b[o + 2], b[o + 3], b[o + 4], b[o + 5]);
        }
        public static string Ip(byte[] b, int o) { return b[o] + "." + b[o + 1] + "." + b[o + 2] + "." + b[o + 3]; }
        public static int BE16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
        public static uint BE32(byte[] b, int o) { return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]; }

        public static uint IpToUint(string ip)
        {
            var p = ip.Split('.');
            return (uint.Parse(p[0]) << 24) | (uint.Parse(p[1]) << 16) | (uint.Parse(p[2]) << 8) | uint.Parse(p[3]);
        }
        public static string UintToIp(uint v) { return (v >> 24) + "." + ((v >> 16) & 255) + "." + ((v >> 8) & 255) + "." + (v & 255); }
        public static bool IsLinkLocal(string ip) { return ip != null && ip.StartsWith("169.254."); }

        public static bool IsUsableHostIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return false;
            uint v;
            try { v = IpToUint(ip); } catch { return false; }
            // This text comes from devices on the network, and Connect puts it in a command line.
            // Turn the number back into text: if it differs, there was something extra in there.
            if (UintToIp(v) != ip) return false;
            if (v == 0 || v == 0xFFFFFFFF) return false;
            uint a = v >> 24;
            if (a == 127 || a == 0 || a >= 224) return false;
            return true;
        }

        public static string NormMac(string m)
        {
            if (m == null) return "";
            var s = Regex.Replace(m, "[^0-9A-Fa-f]", "").ToUpperInvariant();
            if (s.Length != 12) return s;
            return s.Substring(0, 2) + ":" + s.Substring(2, 2) + ":" + s.Substring(4, 2) + ":" + s.Substring(6, 2) + ":" + s.Substring(8, 2) + ":" + s.Substring(10, 2);
        }

        public static string Ago(DateTime t)
        {
            var s = (DateTime.Now - t).TotalSeconds;
            if (s < 2) return "just now";
            if (s < 60) return ((int)s) + "s ago";
            if (s < 3600) return ((int)(s / 60)) + "m ago";
            return ((int)(s / 3600)) + "h ago";
        }

        public static double NowSec() { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; }

        public static bool IsWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }
    }

    // ------------------------------------------------------------------ processes
    static class Proc
    {
        public static int Run(string file, string args, int timeoutMs, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    var so = p.StandardOutput.ReadToEndAsync();
                    var se = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        output = "(timed out)";
                        Log.Write("> " + Path.GetFileName(file) + " " + args + " => TIMEOUT");
                        return -1;
                    }
                    p.WaitForExit();
                    output = (so.Result ?? "") + (se.Result ?? "");
                    var shown = output.Trim().Replace("\r", "").Replace("\n", " | ");
                    if (shown.Length > 600) shown = shown.Substring(0, 600) + "...";
                    Log.Write("> " + Path.GetFileName(file) + " " + args + " => " + p.ExitCode + " | " + shown);
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                Log.Write("> " + file + " " + args + " => EXCEPTION " + ex.Message);
                return -2;
            }
        }

        public static string Netsh { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe"); } }
    }

    // ------------------------------------------------------------------ vendor lookup
    static class Vendors
    {
        static Dictionary<int, string> map;
        static readonly object L = new object();

        static void Load()
        {
            map = new Dictionary<int, string>();
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("oui.gz"))
                using (var gz = new GZipStream(s, CompressionMode.Decompress))
                using (var r = new StreamReader(gz, Encoding.UTF8))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        int tab = line.IndexOf('\t');
                        if (tab != 6) continue;
                        map[Convert.ToInt32(line.Substring(0, 6), 16)] = line.Substring(7);
                    }
                }
            }
            catch (Exception ex) { Log.Write("OUI load failed: " + ex.Message); }
        }

        public static string Lookup(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return "";
            lock (L) { if (map == null) Load(); }
            var h = mac.Replace(":", "");
            if (h.Length < 6) return "";
            int k = Convert.ToInt32(h.Substring(0, 6), 16);
            if (((k >> 16) & 0x02) != 0) return "Private / random MAC";
            string v;
            return map.TryGetValue(k, out v) ? v : "Unknown maker";
        }
    }

    // ------------------------------------------------------------------ default logins
    // One known default login per manufacturer. Shown on the device card so a tech
    // doesn't have to look it up. The real list lives in an editable text file
    // (see FilePath) that techs can correct and extend; the array below seeds that file
    // and is the fallback if the file can't be read.
    class Cred { public string Match, Vendor, User, Pass, Note; }

    static class Creds
    {
        static List<Cred> list;
        static DateTime loadedWrite;
        static readonly object L = new object();

        // %ProgramData%\IPFinder\default-logins.txt  (shared by all users on the laptop)
        public static string FilePath
        { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IPFinder", "default-logins.txt"); } }

        // match-keyword | vendor | username | password | note
        //   "-"      = none / not applicable
        //   "(text)" = not a real password (e.g. the device makes you set one)
        static readonly string[] BuiltIn = {
            "hikvision|Hikvision|admin|12345|Units since ~2015 (firmware 5.3.0+) have NO default - you set the admin password on first login (activation). 12345 is older units only.",
            "dahua|Dahua|admin|admin|Newer firmware makes you set a password on first setup; admin/admin is older units only.",
            "axis|Axis|root|(set on first login)|No fixed default - you create the admin/root password on first access.",
            "hanwha|Hanwha Vision (Wisenet)|admin|(set on first login)|Newer units set the password on first login. Older Samsung/Wisenet: try 4321 or 1111111.",
            "uniview|Uniview|admin|123456|",
            "bosch|Bosch|service|(set on first login)|Newer cameras set the password on first login; older may use 'service' with no password.",
            "vivotek|Vivotek|root|(leave blank)|Older units have a blank password; newer set it on first login.",
            "pelco|Pelco|admin|admin|Sarix / IP cameras.",
            "avigilon|Avigilon|administrator|(leave blank)|Older units; newer are managed from ACC.",
            "mobotix|Mobotix|admin|meinsm|",
            "acti|ACTi|Admin|123456|Note the capital A in Admin.",
            "panasonic|Panasonic / i-PRO|admin|12345|Older units; newer i-PRO set the password on first login.",
            "sony|Sony|admin|admin|",
            "mercury security|Mercury Security|admin|password|Only works while DIP switch 1 is ON. Log in within about 5 minutes of turning it on, make your own login, then turn DIP 1 back OFF.",
            "hid|HID|-|-|HID VertX/Edge/Aero controllers vary by model - verify the default for the specific unit. Many are managed from the access software.",
            "2n|2N|admin|2n|Intercoms.",
            "ubiquiti|Ubiquiti|ubnt|ubnt|Legacy only - UniFi devices get their password during adoption.",
            "verkada|Verkada|-|-|Cloud-managed - there is no local device login.",
        };

        public static bool None(string s) { s = s == null ? "" : s.Trim(); return s == "" || s == "-" || s == "—"; }

        static List<Cred> Parse(IEnumerable<string> lines)
        {
            var res = new List<Cred>();
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var p = line.Split('|');
                if (p.Length < 4) continue;
                res.Add(new Cred { Match = p[0].Trim().ToLowerInvariant(), Vendor = p[1].Trim(), User = p[2].Trim(), Pass = p[3].Trim(), Note = p.Length > 4 ? p[4].Trim() : "" });
            }
            return res;
        }

        // Writes the starter file (with a how-to header) the first time, so techs can edit it.
        static void EnsureFile()
        {
            try
            {
                if (File.Exists(FilePath)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var sb = new StringBuilder();
                sb.AppendLine("# IP Finder - default device logins");
                sb.AppendLine("# One device per line:   match-keyword | vendor | username | password | note");
                sb.AppendLine("#   match-keyword  text to look for in the detected maker/model (lower case)");
                sb.AppendLine("#   username/pass  use  -  for none, or (text) for 'no fixed default'");
                sb.AppendLine("# Lines starting with # are ignored. Edit freely - your changes replace the built-in list.");
                sb.AppendLine("# WARNING: these are COMMON defaults only. Verify them. Many newer cameras make you");
                sb.AppendLine("#   set a password on first login, and repeated wrong logins can lock some panels.");
                sb.AppendLine();
                foreach (var e in BuiltIn) sb.AppendLine(e);
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch (Exception ex) { Log.Write("creds file write failed: " + ex.Message); }
        }

        // Built-in lines that a newer version corrected: old line -> new line. The logins file is only
        // written once, so without this a laptop would keep the old text forever.
        static readonly Dictionary<string, string> Corrected = new Dictionary<string, string> {
            { "mercury|Mercury Security|-|-|Mercury LP/EP panels are set up from the access-control head-end, not a device login. Verify any web-page default with your head-end docs.",
              "mercury security|Mercury Security|admin|password|Only works while DIP switch 1 is ON. Log in within about 5 minutes of turning it on, make your own login, then turn DIP 1 back OFF." },
            // "mercury" alone also matched Shenzhen Mercury, which makes home routers.
            { "mercury|Mercury Security|admin|password|Only works while DIP switch 1 is ON. Log in within about 5 minutes of turning it on, make your own login, then turn DIP 1 back OFF.",
              "mercury security|Mercury Security|admin|password|Only works while DIP switch 1 is ON. Log in within about 5 minutes of turning it on, make your own login, then turn DIP 1 back OFF." },
        };

        // Swap in corrected lines. A line the tech edited no longer matches the old text, so it's left alone.
        static void UpdateFile()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var lines = File.ReadAllLines(FilePath);
                bool changed = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    string fixedLine;
                    if (Corrected.TryGetValue(lines[i].Trim(), out fixedLine)) { lines[i] = fixedLine; changed = true; }
                }
                if (changed) File.WriteAllLines(FilePath, lines);
            }
            catch (Exception ex) { Log.Write("creds file update failed: " + ex.Message); }
        }

        static void Load()
        {
            try
            {
                EnsureFile();
                UpdateFile();
                if (File.Exists(FilePath))
                {
                    loadedWrite = File.GetLastWriteTimeUtc(FilePath);
                    list = Parse(File.ReadAllLines(FilePath));
                    if (list.Count > 0) return;
                }
            }
            catch (Exception ex) { Log.Write("creds load failed: " + ex.Message); }
            list = Parse(BuiltIn);
        }

        // Finds the first entry whose keyword appears in the vendor name or reported names.
        // isCamera: the device answered ONVIF (cameras do; alarm panels don't).
        public static Cred Lookup(string vendor, IEnumerable<string> names, bool isCamera)
        {
            List<Cred> entries;
            lock (L)
            {
                if (list == null) Load();
                else
                {
                    try
                    {
                        if (File.Exists(FilePath) && File.GetLastWriteTimeUtc(FilePath) != loadedWrite) Load();
                    }
                    catch { }
                }
                entries = list;
            }
            return LookupIn(entries, vendor, names, isCamera);
        }

        // Is the keyword in the text, without cutting a word or a number in half? "acti" isn't in
        // "Actiontec" and "2n" isn't in "T42N", but "b8512" is in "B8512G" and "1502" is in "LP1502".
        static bool HasKeyword(string text, string keyword)
        {
            for (int at = text.IndexOf(keyword, StringComparison.Ordinal); at >= 0; at = text.IndexOf(keyword, at + 1, StringComparison.Ordinal))
            {
                int end = at + keyword.Length;
                if ((at == 0 || !SameKind(text[at - 1], text[at])) &&
                    (end == text.Length || !SameKind(text[end - 1], text[end]))) return true;
            }
            return false;
        }

        static bool SameKind(char a, char b)
        {
            return (char.IsLetter(a) && char.IsLetter(b)) || (char.IsDigit(a) && char.IsDigit(b));
        }

        public static Cred LookupIn(IEnumerable<Cred> entries, string vendor, IEnumerable<string> names, bool isCamera)
        {
            var hay = ((vendor ?? "") + " " + (names == null ? "" : string.Join(" ", names))).ToLowerInvariant();
            if (hay.Trim().Length == 0) return null;
            foreach (var c in entries)
            {
                if (c.Match.Length == 0 || !HasKeyword(hay, c.Match)) continue;
                // Bosch makes cameras and alarm panels with the same MAC prefix. The Bosch entry is a
                // camera login, so skip it for non-camera devices while still allowing later custom entries.
                if (c.Match == "bosch" && !isCamera) continue;
                return c;
            }
            return null;
        }

        public static void OpenFile()
        {
            EnsureFile();
            try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + FilePath + "\"") { UseShellExecute = true }); }
            catch { try { Process.Start(new ProcessStartInfo(FilePath) { UseShellExecute = true }); } catch (Exception ex) { Log.Write("open creds failed: " + ex.Message); } }
        }
    }

    // ------------------------------------------------------------------ device model
    class Device
    {
        public string Key, Mac, Vendor = "";
        public Dictionary<string, DateTime> IpSeen = new Dictionary<string, DateTime>();
        public Dictionary<string, DateTime> Looking = new Dictionary<string, DateTime>();
        public List<string> Names = new List<string>();
        public HashSet<string> Methods = new HashSet<string>();
        public bool Dhcp;
        public string Mask, Gateway;   // only when the device reported its own settings (e.g. Hikvision/Dahua discovery)
        public string Location;        // its UPnP description page, from its UPnP announcement
        // The same camera can use different IDs for ONVIF and UPnP. Only needed in the live table.
        public readonly Dictionary<string, string> ReplyIds = new Dictionary<string, string>();
        public List<string> SameIpAs = new List<string>();   // MACs of other devices with the same main IP (filled by Snapshot)
        public bool UsesLaptopIp;      // one of the laptop's own adapters has this IP too (filled by Snapshot)
        public DateTime First, Last;
        public int Packets;

        // The main IP is the address the device is using now. Traffic the device sends from an
        // address proves it uses it. An address in a list it advertises (ONVIF, mDNS, SSDP, LLDP)
        // is only a claim.
        public string PrimaryIp { get; private set; }
        bool primarySent;          // the device has sent traffic from PrimaryIp
        double primaryHeard, pendingHeard;   // monotonic seconds (Stopwatch) so clock jumps don't stall tracking
        string pendingIp, previousIp;
        const int QuietSeconds = 10;
        bool replyOnly, answersForOthers;
        string otherReplyIp;
        public string TentativeIp => replyOnly ? PrimaryIp : null;
        public string LastReplyIp => PrimaryIp ?? previousIp;
        public bool OnlyProxyReplies => answersForOthers && PrimaryIp == null && !Dhcp && Names.Count == 0 && Looking.Count == 0;

        void SetPrimary(string ip, bool sent, double heard)
        {
            // These settings and the UPnP page belong to the old address.
            Mask = Gateway = Location = null;
            if (answersForOthers && ip != null) ReplyIds.Clear();
            previousIp = PrimaryIp;
            PrimaryIp = ip;
            primarySent = sent;
            replyOnly = false;
            primaryHeard = heard;
            pendingIp = null;
        }

        // A camera might send just one packet after a change. The UI timer checks
        // again even if the camera stays silent for the rest of the scan.
        public bool FollowIfQuiet(double nowSec)
        {
            if (pendingIp == null || nowSec - primaryHeard < QuietSeconds) return false;
            SetPrimary(pendingIp, true, pendingHeard);
            return true;
        }

        public bool MatchesMove(string method, string id, string ip)
        {
            if (id == null || !ReplyIds.TryGetValue(method, out var previous) || previous != id) return false;
            // After conflicting ARP, a shared model name is too weak. Only a UUID
            // match at the exact second address can resolve the uncertainty.
            return !answersForOthers || (PrimaryIp == null && ip == otherReplyIp && id.StartsWith("uuid:", StringComparison.Ordinal));
        }

        // Matching discovery IDs at two local addresses confirm the move. ARP may have
        // arrived first and detached the old address. Keep its original quiet timer.
        public void ConfirmMove()
        {
            replyOnly = answersForOthers = false;
            otherReplyIp = null;
            if (PrimaryIp != null) return;
            SetPrimary(previousIp, true, primaryHeard);
            IpSeen[PrimaryIp] = DateTime.Now;
        }

        // Returns false when the address was ignored.
        public bool RecordIp(string ip, string method)
        {
            bool answer = method == "arpreply" || method == "arpscan";
            // The device said "this is my address": an ARP announcement, a DHCP request or its maker's discovery reply.
            bool announced = method == "announce" || method == "dhcp" || method == "discovery";
            bool sent = announced || answer || method == "arp" || method == "ip";
            double mono = U.NowSec();

            // A quiet camera may only answer ARP. A router may answer on someone else's behalf.
            // Keep a lone answer until we see the sender's own traffic. Two different answers
            // from the same MAC leave us unsure which address, if either, belongs to it.
            if (answer && (answersForOthers || (PrimaryIp != null && ip != PrimaryIp)))
            {
                if (replyOnly)
                {
                    IpSeen.Remove(PrimaryIp);
                    answersForOthers = true;
                    otherReplyIp = ip;
                    SetPrimary(null, false, primaryHeard);
                }
                else if (answersForOthers && ip != previousIp && ip != otherReplyIp)
                    otherReplyIp = null;   // a third address rules out a simple camera move
                return false;
            }

            var now = DateTime.Now;
            // A link-local alias only takes over from a normal address if the device announces it.
            bool linkLocalAlias = !announced && U.IsLinkLocal(ip) && !U.IsLinkLocal(PrimaryIp);
            // Prefer a new normal IP over link-local, even if the device only lists it (ONVIF): cameras often
            // have both and answer from the link-local one. But if it just left that normal IP, wait for proof.
            bool newNormal = U.IsLinkLocal(PrimaryIp) && !U.IsLinkLocal(ip) && ip != previousIp;
            if (ip == PrimaryIp)
            {
                if (!answer && sent) replyOnly = false;
                if (sent) { primarySent = true; primaryHeard = mono; pendingIp = null; }
            }
            else if (PrimaryIp == null)
            {
                SetPrimary(ip, sent, mono);
                replyOnly = answer;
            }
            else if ((sent || newNormal) && !linkLocalAlias)
            {
                if (announced || newNormal || replyOnly || !primarySent || mono - primaryHeard >= QuietSeconds)
                {
                    if (replyOnly && sent) IpSeen.Remove(PrimaryIp);
                    SetPrimary(ip, sent, mono);
                }
                // A late packet from the previous address shouldn't undo a fresh change.
                else if (ip != previousIp) { pendingIp = ip; pendingHeard = mono; }
            }

            IpSeen[ip] = now;
            Looking.Remove(ip);
            if (IpSeen.Count > 6)
            {
                var oldest = IpSeen.Where(k => k.Key != PrimaryIp && k.Key != pendingIp).OrderBy(k => k.Value).First();
                IpSeen.Remove(oldest.Key);
            }
            return true;
        }

        // Names worth showing. Factory hostnames like "axis-b8a44f6708cb" or "MAC000FE50E07E2"
        // (a word + 12 hex digits, usually the MAC) say nothing the card doesn't already show, so they're hidden.
        static readonly Regex MacHostname = new Regex(@"^[A-Za-z0-9]+-?[0-9A-Fa-f]{12}$");
        public List<string> BestNames
        {
            get { return Names.Where(n => !MacHostname.IsMatch(n)).ToList(); }
        }

        public List<string> OtherIps
        {
            get { var p = PrimaryIp; return IpSeen.OrderByDescending(k => k.Value).Select(k => k.Key).Where(k => k != p).ToList(); }
        }

        public Device Clone()
        {
            return new Device
            {
                Key = Key, Mac = Mac, Vendor = Vendor, PrimaryIp = PrimaryIp,
                replyOnly = replyOnly, answersForOthers = answersForOthers,
                primarySent = primarySent, primaryHeard = primaryHeard, pendingHeard = pendingHeard, previousIp = previousIp, pendingIp = pendingIp,
                IpSeen = new Dictionary<string, DateTime>(IpSeen),
                Looking = new Dictionary<string, DateTime>(Looking),
                Names = new List<string>(Names),
                Methods = new HashSet<string>(Methods),
                Dhcp = Dhcp, Mask = Mask, Gateway = Gateway, Location = Location, First = First, Last = Last, Packets = Packets
            };
        }
    }

    class DeviceTable
    {
        readonly object L = new object();
        readonly Dictionary<string, Device> d = new Dictionary<string, Device>();
        public readonly HashSet<string> OwnMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> OwnIps = new HashSet<string>();
        // False once a scan stops. Every device looks quiet when nobody is listening, so silence
        // only counts as a sign of an IP change during a scan.
        public volatile bool Listening = true;
        int version;

        public void Clear() { lock (L) { d.Clear(); version++; } }
        public bool IsOwnMac(string mac) { lock (L) return OwnMacs.Contains(mac); }
        public bool IsOwnIp(string ip) { lock (L) return OwnIps.Contains(ip); }
        // The row key can be a MAC or "ip:...". The device can report a mask while work is pending.
        public bool StillAt(string key, string ip, AdapterInfo adapter = null)
        {
            lock (L) return key != null && ip != null && d.TryGetValue(key, out var device) &&
                device.PrimaryIp == ip && !OwnIps.Contains(ip) &&
                (adapter == null || !adapter.Wifi || NetConfig.AlreadyReachable(ip, device.Mask, adapter));
        }

        public void SetOwn(IEnumerable<string> macs, IEnumerable<string> ips)
        {
            lock (L)
            {
                var newIps = new HashSet<string>(ips);
                if (!OwnIps.SetEquals(newIps)) version++;   // a conflict may have started or ended
                OwnMacs.Clear(); OwnIps.Clear();
                foreach (var m in macs) OwnMacs.Add(U.NormMac(m));
                OwnIps.UnionWith(newIps);
            }
        }

        // The laptop got a new address (Connect). Remember it's ours, and forget any device "looking for" it.
        public void AddOwnIp(string ip)
        {
            lock (L)
            {
                OwnIps.Add(ip);
                foreach (var x in d.Values) x.Looking.Remove(ip);
                version++;
            }
        }

        Device Get(string mac)
        {
            Device x;
            if (!d.TryGetValue(mac, out x))
            {
                x = new Device { Key = mac, Mac = mac, Vendor = Vendors.Lookup(mac), First = DateTime.Now };
                d[mac] = x;
            }
            x.Last = DateTime.Now; x.Packets++;
            return x;
        }

        void AddIp(Device x, string ip, string method)
        {
            string tentative = x.TentativeIp, location = x.Location;
            bool accepted = x.RecordIp(ip, method);
            if (tentative != null && !x.IpSeen.ContainsKey(tentative))
            {
                // We lost the ARP match. The socket reply still identifies the camera's IP.
                if (x.PrimaryIp != null) x.ReplyIds.Clear();
                if (x.Methods.Contains("onvif") || x.Methods.Contains("ssdp"))
                {
                    var camera = FindOrCreateByIp(tentative);
                    camera.RecordIp(tentative, x.Methods.Contains("onvif") ? "onvif" : "ssdp");
                    camera.Last = x.Last;
                    if (camera.PrimaryIp == tentative) camera.Location = location ?? camera.Location;
                    foreach (var name in x.Names) AddNameTo(camera, name);
                    x.Names.Clear();
                    if (x.Methods.Remove("onvif")) camera.Methods.Add("onvif");
                    if (x.Methods.Remove("ssdp")) camera.Methods.Add("ssdp");
                }
            }
            if (accepted) MergeByIp(x, ip);
        }

        void MergeByIp(Device x, string ip)
        {
            // merge an IP-only entry learned from a socket reply
            Device io;
            if (x.Mac != null && d.TryGetValue("ip:" + ip, out io))
            {
                foreach (var n in io.Names) AddNameTo(x, n);
                foreach (var m in io.Methods) x.Methods.Add(m);
                if (x.PrimaryIp == ip && x.Location == null) x.Location = io.Location;
                if (io.First < x.First) x.First = io.First;
                d.Remove("ip:" + ip);
            }
        }

        static void AddNameTo(Device x, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            // "AXIS P3265-LVE - B8A44F6708CB H.264 1" -> "AXIS P3265-LVE": cut at the serial (12 hex digits,
            // usually the MAC). Anything after it is a stream or service label, not part of the model.
            name = Regex.Replace(name, @"\s+(-\s+)?[0-9A-Fa-f]{12}\b.*$", "").Trim();
            // "MAC000FE50E07E2 [08:00:3e:26:0a:5b]" -> "MAC000FE50E07E2": Linux devices (e.g. Mercury boards)
            // announce their hostname with a MAC in brackets. The bracket part is never useful.
            name = Regex.Replace(name, @"\s*\[[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}\]$", "").Trim();
            if (name.Length == 0) return;
            if (name.Length > 48) name = name.Substring(0, 48);
            // Already have this name, or a longer one that contains it? Nothing new to add.
            if (x.Names.Any(n => n.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)) return;
            // The new name contains ones we already have (e.g. "P3265-LVE" then "AXIS P3265-LVE")? Swap in the longer one.
            int first = x.Names.FindIndex(n => name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
            if (first >= 0)
            {
                x.Names.RemoveAll(n => name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
                x.Names.Insert(Math.Min(first, x.Names.Count), name);
                return;
            }
            if (x.Names.Count >= 4) return;
            x.Names.Add(name);
        }

        public void Observe(string mac, string ip, string method)
        {
            lock (L)
            {
                if (OwnMacs.Contains(mac)) return;
                var x = Get(mac);
                if (method != null) x.Methods.Add(method == "arpreply" ? "arp" : method);
                if (U.IsUsableHostIp(ip))
                {
                    // An ARP probe asks if an address is free. Don't assign it to this
                    // device or merge it with a different device already using it.
                    if (method == "probe") { if (!OwnIps.Contains(ip)) RememberQuestion(x, ip); }
                    else AddIp(x, ip, method);
                }
                version++;
            }
        }

        static void RememberQuestion(Device x, string ip)
        {
            if (x.IpSeen.ContainsKey(ip)) return;
            x.Looking[ip] = DateTime.Now;
            if (x.Looking.Count > 6) x.Looking.Remove(x.Looking.OrderBy(k => k.Value).First().Key);
        }

        public void LookingFor(string mac, string ip)
        {
            lock (L)
            {
                if (OwnMacs.Contains(mac) || !U.IsUsableHostIp(ip) || OwnIps.Contains(ip)) return;   // asking for the laptop isn't useful info
                RememberQuestion(Get(mac), ip);
                version++;
            }
        }

        public void Name(string mac, string name)
        {
            lock (L)
            {
                if (OwnMacs.Contains(mac)) return;
                Device x;
                if (!d.TryGetValue(mac, out x)) x = Get(mac);
                string before = string.Join("|", x.Names);
                AddNameTo(x, name);
                if (string.Join("|", x.Names) != before) version++;   // redraw only if the names changed
            }
        }

        public void SetLocation(string mac, string url)
        {
            lock (L)
            {
                Device x;
                if (url == null || !d.TryGetValue(mac, out x) || x.Location == url) return;
                x.Location = url;
                version++;
            }
        }

        // The device told us its own network settings (Hikvision/Dahua discovery reply).
        public void NetInfo(string mac, string ip, string mask, string gw)
        {
            lock (L)
            {
                if (OwnMacs.Contains(mac)) return;
                var x = Get(mac);
                x.Methods.Add("discovery");
                if (U.IsUsableHostIp(ip)) AddIp(x, ip, "discovery");
                if (ip != null && ip == x.PrimaryIp)
                {
                    x.Mask = string.IsNullOrEmpty(mask) ? null : mask;
                    x.Gateway = U.IsUsableHostIp(gw) ? gw : null;   // "0.0.0.0" clears a previous gateway
                    if (x.Gateway != null) x.Looking.Remove(x.Gateway);
                }
                version++;
            }
        }

        public void Dhcp(string mac, string hostname)
        {
            lock (L)
            {
                if (OwnMacs.Contains(mac)) return;
                var x = Get(mac);
                x.Dhcp = true;
                x.Methods.Add("dhcp");
                AddNameTo(x, hostname);
                version++;
            }
        }

        // A socket reply has a source IP but no Ethernet header. ARP alone may point at a proxy.
        // Follow a move only when both replies identify the same device on the same local MAC.
        public void DiscoveryReply(AdapterInfo link, string mac, string ip, string method, List<string> names, string location, string id)
        {
            lock (L)
            {
                if (!U.IsUsableHostIp(ip) || OwnIps.Contains(ip) || OwnMacs.Contains(mac)) return;
                if (mac == null) { ObserveIpOnly(ip, method, names); return; }
                var x = Get(mac);
                string prior = x.LastReplyIp;
                bool gateway = link.Gateways.Contains(prior);
                bool local = link.OnLink(U.IpToUint(ip)) && !link.Gateways.Contains(ip) && !gateway;
                bool follows = local && ip != prior && x.MatchesMove(method, id, ip) &&
                               prior != null && link.OnLink(U.IpToUint(prior)) &&
                               (x.PrimaryIp != null || d.ContainsKey("ip:" + prior)) &&
                               !d.Values.Any(other => other.Mac != null && other != x && other.PrimaryIp == ip);
                if (follows)
                {
                    x.ConfirmMove();
                    MergeByIp(x, prior);
                    AddIp(x, ip, "ip");
                }
                else if (!gateway) AddIp(x, ip, "arpreply");
                if (!follows && x.PrimaryIp != ip)
                {
                    // Keep the reply separate. Don't put a camera's name or web page on its router.
                    ObserveIpOnly(ip, method, names);
                    return;
                }
                if (local && id != null) x.ReplyIds[method] = id;
                x.Methods.Add("arp");
                x.Methods.Add(method);
                if (location != null && x.PrimaryIp == ip) x.Location = location;
                foreach (var name in names) AddNameTo(x, name);
                version++;
            }
        }

        Device FindOrCreateByIp(string ip)
        {
            var x = d.Values.FirstOrDefault(v => v.IpSeen.ContainsKey(ip));
            if (x == null)
            {
                x = new Device { Key = "ip:" + ip, First = DateTime.Now };
                d[x.Key] = x;
            }
            return x;
        }

        // reply received on our own socket: we know the IP but not (yet) the MAC
        public void ObserveIpOnly(string ip, string method, IEnumerable<string> names)
        {
            lock (L)
            {
                if (!U.IsUsableHostIp(ip) || OwnIps.Contains(ip)) return;
                var x = FindOrCreateByIp(ip);
                x.RecordIp(ip, method);
                x.Last = DateTime.Now;
                if (method != null) x.Methods.Add(method);
                if (names != null) foreach (var n in names) AddNameTo(x, n);
                version++;
            }
        }

        public List<Device> Snapshot()
        {
            int first = -1;
            return SnapshotIfChanged(ref first);
        }

        public List<Device> SnapshotIfChanged(ref int lastVersion)
        {
            List<Device> list;
            lock (L)
            {
                double now = U.NowSec();
                if (Listening)
                    foreach (var device in d.Values)
                        if (device.FollowIfQuiet(now)) version++;
                if (lastVersion == version) return null;
                lastVersion = version;
                list = d.Values.Where(v => !v.OnlyProxyReplies).OrderBy(v => v.First).Select(v => v.Clone()).ToList();
                // A laptop address can change while we're still waiting for the device's MAC.
                foreach (var x in list) x.UsesLaptopIp = x.PrimaryIp != null && OwnIps.Contains(x.PrimaryIp);
            }
            // Group once by main IP. Only devices in the same group need comparing.
            var groups = list.Where(x => x.Mac != null && x.PrimaryIp != null).GroupBy(x => x.PrimaryIp);
            foreach (var group in groups)
            {
                if (group.Count() < 2) continue;
                foreach (var x in group)
                    x.SameIpAs = group.Where(other => other != x).Select(other => other.Mac).ToList();
            }
            foreach (var x in list) if (x.UsesLaptopIp) x.SameIpAs.Add("this laptop");
            return list;
        }

        public List<string> AllKnownIps()
        {
            lock (L)
            {
                var s = new HashSet<string>();
                foreach (var v in d.Values)
                {
                    s.UnionWith(v.IpSeen.Keys);
                    s.UnionWith(v.Looking.Keys);
                    if (v.Gateway != null) s.Add(v.Gateway);
                }
                return s.ToList();
            }
        }
    }

    // ------------------------------------------------------------------ pcap / pcapng reader
    static class PcapReader
    {
        public class Frame { public int If; public byte[] Data; }

        public static List<Frame> Read(string path, out List<string> ifNames)
        {
            ifNames = new List<string>();
            var frames = new List<Frame>();
            byte[] b;
            try { b = File.ReadAllBytes(path); } catch (Exception ex) { Log.Write("read capture failed: " + ex.Message); return frames; }
            if (b.Length < 24) return frames;

            uint m = BitConverter.ToUInt32(b, 0);
            if (m == 0xA1B2C3D4 || m == 0xD4C3B2A1 || m == 0xA1B23C4D || m == 0x4D3CB2A1)
                return ReadPcap(b, ifNames);

            var linktypes = new List<int>();
            bool le = true;
            int pos = 0;
            while (pos + 12 <= b.Length)
            {
                uint type = R32(b, pos, le);
                if (type == 0x0A0D0D0A)
                {
                    uint bom = BitConverter.ToUInt32(b, pos + 8);
                    le = bom == 0x1A2B3C4D;
                    linktypes.Clear(); ifNames.Clear();
                }
                uint len = R32(b, pos + 4, le);
                if (len < 12 || pos + len > b.Length) break;
                try
                {
                    if (type == 1) // IDB
                    {
                        linktypes.Add(R16(b, pos + 8, le));
                        string name = "", desc = "";
                        int op = pos + 16, end = pos + (int)len - 4;
                        while (op + 4 <= end)
                        {
                            int code = R16(b, op, le), olen = R16(b, op + 2, le);
                            if (code == 0) break;
                            if (op + 4 + olen > end) break;
                            if (code == 2) name = Encoding.UTF8.GetString(b, op + 4, olen).TrimEnd('\0');
                            if (code == 3) desc = Encoding.UTF8.GetString(b, op + 4, olen).TrimEnd('\0');
                            op += 4 + ((olen + 3) & ~3);
                        }
                        ifNames.Add((name + " " + desc).Trim());
                    }
                    else if (type == 6) // EPB
                    {
                        int ifid = (int)R32(b, pos + 8, le);
                        int cap = (int)R32(b, pos + 20, le);
                        if (cap > 0 && pos + 28 + cap <= pos + len && LinkOk(linktypes, ifid))
                        {
                            var f = new byte[cap]; Buffer.BlockCopy(b, pos + 28, f, 0, cap);
                            frames.Add(new Frame { If = ifid, Data = f });
                        }
                    }
                    else if (type == 3) // SPB
                    {
                        int orig = (int)R32(b, pos + 8, le);
                        int cap = Math.Min(orig, (int)len - 16);
                        if (cap > 0 && LinkOk(linktypes, 0))
                        {
                            var f = new byte[cap]; Buffer.BlockCopy(b, pos + 12, f, 0, cap);
                            frames.Add(new Frame { If = 0, Data = f });
                        }
                    }
                    else if (type == 2) // obsolete packet block
                    {
                        int ifid = R16(b, pos + 8, le);
                        int cap = (int)R32(b, pos + 20, le);
                        if (cap > 0 && pos + 28 + cap <= pos + len && LinkOk(linktypes, ifid))
                        {
                            var f = new byte[cap]; Buffer.BlockCopy(b, pos + 28, f, 0, cap);
                            frames.Add(new Frame { If = ifid, Data = f });
                        }
                    }
                }
                catch { }
                pos += (int)len;
            }
            return frames;
        }

        static bool LinkOk(List<int> lt, int ifid) { return ifid < lt.Count ? lt[ifid] == 1 : lt.Count == 0 || lt[0] == 1; }

        static List<Frame> ReadPcap(byte[] b, List<string> ifNames)
        {
            var frames = new List<Frame>();
            uint m = BitConverter.ToUInt32(b, 0);
            bool le = m == 0xA1B2C3D4 || m == 0xA1B23C4D;
            if (R32(b, 20, le) != 1) return frames;
            int pos = 24;
            while (pos + 16 <= b.Length)
            {
                int cap = (int)R32(b, pos + 8, le);
                if (cap < 0 || pos + 16 + cap > b.Length) break;
                var f = new byte[cap]; Buffer.BlockCopy(b, pos + 16, f, 0, cap);
                frames.Add(new Frame { If = 0, Data = f });
                pos += 16 + cap;
            }
            return frames;
        }

        static uint R32(byte[] b, int o, bool le)
        {
            return le ? BitConverter.ToUInt32(b, o) : (((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]);
        }
        static int R16(byte[] b, int o, bool le) { return le ? (b[o] | (b[o + 1] << 8)) : ((b[o] << 8) | b[o + 1]); }
    }

    // ------------------------------------------------------------------ packet analysis
    static class Analyzer
    {
        static readonly Regex XAddr = new Regex(@"XAddrs[^>]*>([^<]*)<", RegexOptions.IgnoreCase);
        static readonly Regex Scope = new Regex(@"onvif://www\.onvif\.org/(name|hardware)/([^\s<]+)", RegexOptions.IgnoreCase);
        // Match the endpoint or SSDP device ID, never ONVIF's per-message random ID.
        static readonly Regex Endpoint = new Regex(@"(?:<(?:[\w.-]+:)?Address\b[^>]*>|^USN:)\s*(?:urn:)?uuid:([\w-]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);

        public static string ReplyIdentity(string text, string method, List<string> names)
        {
            var match = Endpoint.Match(text);
            if (match.Success) return "uuid:" + match.Groups[1].Value.ToLowerInvariant();
            // Older ONVIF cameras sometimes send only their scopes. Require the same MAC too.
            return method == "onvif" && names.Any(n => !string.IsNullOrWhiteSpace(n)) ? "onvif:" + string.Join("|", names) : null;
        }
        static readonly Regex UrlIp = new Regex(@"https?://(\d{1,3}(?:\.\d{1,3}){3})");

        public static void Frame(byte[] f, DeviceTable t, AdapterInfo adapter = null)
        {
            try { Inner(f, t, adapter); } catch { }
        }

        static void Inner(byte[] f, DeviceTable t, AdapterInfo adapter)
        {
            if (f.Length < 14) return;
            if ((f[6] & 1) != 0) return;                     // multicast source MAC = invalid
            string src = U.Mac(f, 6);
            if (src == "00:00:00:00:00:00" || t.IsOwnMac(src)) return;
            string dst = U.Mac(f, 0);
            bool dstGroup = (f[0] & 1) != 0;

            int off = 12;
            int et = U.BE16(f, off); off += 2;
            while ((et == 0x8100 || et == 0x88A8) && f.Length >= off + 4) { et = U.BE16(f, off + 2); off += 4; }

            if (et == 0x0806) Arp(f, off, src, t);
            else if (et == 0x0800) Ipv4(f, off, src, dst, dstGroup || t.IsOwnMac(dst) ? adapter : null, t);
            else if (et == 0x88CC) Lldp(f, off, src, t);
        }

        static void Arp(byte[] f, int o, string src, DeviceTable t)
        {
            if (f.Length < o + 28) return;
            if (U.BE16(f, o) != 1 || U.BE16(f, o + 2) != 0x0800 || f[o + 4] != 6 || f[o + 5] != 4) return;
            int op = U.BE16(f, o + 6);
            string sha = U.Mac(f, o + 8);
            string spa = U.Ip(f, o + 14);
            string tpa = U.Ip(f, o + 24);
            if (t.IsOwnMac(sha)) return;
            if (op == 1)
            {
                if (spa == "0.0.0.0") t.Observe(sha, tpa, "probe");          // checking whether tpa is free
                else if (spa == tpa) t.Observe(sha, spa, "announce");        // gratuitous ARP
                else { t.Observe(sha, spa, "arp"); t.LookingFor(sha, tpa); }  // asking for its gateway / a peer
            }
            else if (op == 2)
            {
                if (spa == tpa) t.Observe(sha, spa, "announce");
                else t.Observe(sha, spa, "arpreply");
            }
        }

        static void Ipv4(byte[] f, int o, string src, string dst, AdapterInfo replyAdapter, DeviceTable t)
        {
            if (f.Length < o + 20 || (f[o] >> 4) != 4) return;
            int ihl = (f[o] & 0xF) * 4;
            if (ihl < 20 || f.Length < o + ihl) return;
            int total = U.BE16(f, o + 2);
            int proto = f[o + 9];
            string sip = U.Ip(f, o + 12);
            // Routers can forward multicast as well as unicast with their own MAC.
            // Trust broadcasts and link-local multicast (224.0.0.x) across subnets.
            // Other sources need to be on our subnet or identify themselves below.
            bool local = dst == "FF:FF:FF:FF:FF:FF" || (U.BE32(f, o + 16) >> 8) == 0xE00000 ||
                         (replyAdapter != null && replyAdapter.OnLink(U.BE32(f, o + 12)));
            if (local && U.IsUsableHostIp(sip))
                t.Observe(src, sip, "ip");

            if (proto != 17) return;
            int u = o + ihl;
            if (f.Length < u + 8) return;
            int sport = U.BE16(f, u), dport = U.BE16(f, u + 2), ulen = U.BE16(f, u + 4);
            int p = u + 8;
            int plen = Math.Min(ulen - 8, f.Length - p);
            if (total > 0) plen = Math.Min(plen, o + total - p);
            if (plen <= 0) return;

            if (dport == 67 && sport == 68) Dhcp(f, p, plen, src, t);
            else if (sport == 3702 || dport == 3702)
            {
                var s = Encoding.UTF8.GetString(f, p, plen);
                List<string> ips, names;
                Onvif(s, out ips, out names);
                if (ips.Count > 0 || names.Count > 0)
                {
                    if (!local && ips.Contains(sip)) t.Observe(src, sip, "ip");
                    t.Observe(src, null, "onvif");
                    // Prefer the address that sent the reply over other advertised interfaces.
                    foreach (var ip in ips.OrderByDescending(ip => ip == sip)) t.Observe(src, ip, "onvif");
                    foreach (var n in names) t.Name(src, n);
                }
            }
            else if (sport == 1900)
            {
                var s = Encoding.UTF8.GetString(f, p, plen);
                string ip, location;
                Ssdp(s, out ip, out location);
                if (!local && ip == sip) t.Observe(src, sip, "ip");
                if (ip != null) { t.Observe(src, ip, "ssdp"); t.SetLocation(src, location); }
            }
            else if (sport == 37020 || sport == 37810)
            {
                string ip, mask, gw, model, mac;
                if (VendorDiscovery(Encoding.UTF8.GetString(f, p, plen), out ip, out mask, out gw, out model, out mac))
                {
                    // If the reply names a different MAC than the Ethernet sender, a router forwarded it.
                    var claimed = U.NormMac(mac);
                    if (claimed.Length == 17 && claimed != src) return;
                    t.NetInfo(src, ip, mask, gw);
                    if (model != null) t.Name(src, model);
                }
            }
            else if (sport == 5353) Mdns(f, p, plen, src, sip, t);
        }

        static void Dhcp(byte[] f, int p, int len, string src, DeviceTable t)
        {
            if (len < 240 || f[p] != 1) return;
            if (U.BE32(f, p + 236) != 0x63825363) return;
            string chaddr = U.Mac(f, p + 28);
            string ciaddr = U.Ip(f, p + 12);
            string host = null, vendor = null;
            int i = p + 240, end = p + len;
            while (i < end)
            {
                int code = f[i];
                if (code == 0) { i++; continue; }
                if (code == 255 || i + 1 >= end) break;
                int l = f[i + 1];
                if (i + 2 + l > end) break;
                if (code == 12) host = Encoding.ASCII.GetString(f, i + 2, l).Trim('\0', ' ');
                if (code == 60) vendor = Encoding.ASCII.GetString(f, i + 2, l).Trim('\0', ' ');
                i += 2 + l;
            }
            if (t.IsOwnMac(chaddr)) return;
            t.Dhcp(chaddr, host);
            if (vendor != null && !vendor.StartsWith("MSFT") && !vendor.StartsWith("udhcp")) t.Name(chaddr, vendor);
            if (U.IsUsableHostIp(ciaddr)) t.Observe(chaddr, ciaddr, "dhcp");
        }

        public static void Onvif(string xml, out List<string> ips, out List<string> names)
        {
            ips = new List<string>(); names = new List<string>();
            if (xml.IndexOf("ProbeMatch", StringComparison.OrdinalIgnoreCase) < 0 && xml.IndexOf("Hello", StringComparison.OrdinalIgnoreCase) < 0) return;
            foreach (Match m in XAddr.Matches(xml))
                foreach (Match u in UrlIp.Matches(m.Groups[1].Value))
                    if (!ips.Contains(u.Groups[1].Value)) ips.Add(u.Groups[1].Value);
            string nm = null, hw = null;
            foreach (Match m in Scope.Matches(xml))
            {
                string v;
                try { v = Uri.UnescapeDataString(m.Groups[2].Value.Replace('_', ' ')); } catch { v = m.Groups[2].Value; }
                if (m.Groups[1].Value.ToLowerInvariant() == "name") { if (nm == null) nm = v; }
                else if (hw == null) hw = v;
            }
            if (nm != null && hw != null && nm.Equals(hw, StringComparison.OrdinalIgnoreCase)) hw = null;
            if (nm != null) names.Add(nm);
            if (hw != null) names.Add(hw);
        }

        // Hikvision SADP replies (XML, UDP 37020) and Dahua DHDiscover replies (JSON, UDP 37810) include
        // the device's own IP, subnet mask, gateway and model. They're multicast, so they reach the
        // laptop even when it's on a different range from the device.
        public static bool VendorDiscovery(string s, out string ip, out string mask, out string gw, out string model, out string mac)
        {
            ip = Field(s, "IPv4Address", "IPAddress");
            mask = Field(s, "IPv4SubnetMask", "SubnetMask");
            gw = Field(s, "IPv4Gateway", "DefaultGateway");
            model = Field(s, "DeviceDescription", "DeviceType");
            mac = Field(s, "MAC", "Mac", "mac");
            if (model != null && model.All(char.IsDigit)) model = null;   // Hikvision's DeviceType is a number code, not a model
            return ip != null && mask != null;
        }

        // The value of <key>value</key> (XML) or "key" : "value" (JSON), trying each key in turn.
        static string Field(string s, params string[] keys)
        {
            foreach (var k in keys)
            {
                var m = Regex.Match(s, "<" + k + ">\\s*([^<]+?)\\s*</" + k + ">");
                if (!m.Success) m = Regex.Match(s, "\"" + k + "\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success) return m.Groups[1].Value;
            }
            return null;
        }

        // UPnP announcement: we only take the device's IP from it. Its SERVER line names the OS and
        // network software (e.g. "Linux/5.15, UPnP/1.0, Portable SDK..."), which is no use as a device name.
        public static void Ssdp(string s, out string ip, out string location)
        {
            ip = null; location = null;
            if (!(s.StartsWith("NOTIFY") || s.StartsWith("HTTP/1.1 200"))) return;
            foreach (var raw in s.Split('\n'))
            {
                var line = raw.Trim();
                int c = line.IndexOf(':');
                if (c < 0) continue;
                var k = line.Substring(0, c).Trim().ToUpperInvariant();
                var v = line.Substring(c + 1).Trim();
                if (k == "LOCATION") { var m = UrlIp.Match(v); if (m.Success) { ip = m.Groups[1].Value; location = v; } }
            }
        }

        static void Mdns(byte[] b, int o, int len, string src, string sip, DeviceTable t)
        {
            if (len < 12) return;
            int flags = U.BE16(b, o + 2);
            if ((flags & 0x8000) == 0) return;
            int qd = U.BE16(b, o + 4), rr = U.BE16(b, o + 6) + U.BE16(b, o + 8) + U.BE16(b, o + 10);
            int end = o + len, p = o + 12;
            for (int i = 0; i < qd; i++) { ReadName(b, o, end, ref p); p += 4; }
            for (int i = 0; i < rr && p < end; i++)
            {
                var name = ReadName(b, o, end, ref p);
                if (p + 10 > end) return;
                int type = U.BE16(b, p); int rdlen = U.BE16(b, p + 8);
                int rd = p + 10; p = rd + rdlen;
                if (p > end) return;
                if (type == 1 && rdlen == 4)
                {
                    // A responder can include address records for other hosts.
                    if (U.Ip(b, rd) != sip) continue;
                    t.Observe(src, sip, "mdns");
                    var n = name.EndsWith(".local") ? name.Substring(0, name.Length - 6) : name;
                    if (n.Length > 0 && !n.StartsWith("_")) t.Name(src, n);
                }
                else if (type == 12)
                {
                    int q = rd;
                    var target = ReadName(b, o, end, ref q);
                    int dot = target.IndexOf("._");
                    if (dot > 0 && !target.StartsWith("_")) t.Name(src, target.Substring(0, dot));
                }
            }
        }

        static string ReadName(byte[] b, int msg, int end, ref int p)
        {
            var sb = new StringBuilder();
            int pos = p; bool jumped = false; int guard = 0;
            while (pos < end && guard++ < 64)
            {
                int l = b[pos];
                if (l == 0) { pos++; break; }
                if ((l & 0xC0) == 0xC0)
                {
                    if (pos + 1 >= end) break;
                    int ptr = msg + (((l & 0x3F) << 8) | b[pos + 1]);
                    if (!jumped) p = pos + 2;
                    jumped = true; pos = ptr; continue;
                }
                if (pos + 1 + l > end) break;
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.UTF8.GetString(b, pos + 1, l));
                pos += 1 + l;
            }
            if (!jumped) p = pos;
            return sb.ToString();
        }

        static void Lldp(byte[] f, int o, string src, DeviceTable t)
        {
            int p = o;
            while (p + 2 <= f.Length)
            {
                int h = U.BE16(f, p); int type = h >> 9, len = h & 0x1FF;
                int v = p + 2;
                if (type == 0 || v + len > f.Length) break;
                if (type == 5 && len > 0) t.Name(src, Encoding.UTF8.GetString(f, v, len).Trim('\0', ' '));
                if (type == 8 && len >= 6 && f[v] == 5 && f[v + 1] == 1) t.Observe(src, U.Ip(f, v + 2), "lldp");
                p = v + len;
            }
            t.Observe(src, null, "lldp");
        }
    }

    // ------------------------------------------------------------------ adapters
    class AdapterInfo
    {
        public string Id, Name, Description, Mac;
        public int Index = -1;
        public long Speed;
        public bool Up;
        public bool Dhcp;
        public bool Wifi;
        public string WifiCardId;   // the radio behind this connection (may differ from a virtual adapter's ID)
        public List<KeyValuePair<string, string>> Addrs = new List<KeyValuePair<string, string>>(); // ip, mask
        public List<string> Gateways = new List<string>();

        public string Ipv4 { get { return Addrs.Count > 0 ? Addrs[0].Key : null; } }

        public bool SameWifi(AdapterInfo current)
        {
            return !WifiCards.Changed && current != null && current.Up && current.Id == Id && current.Index == Index &&
                   current.Mac == Mac && Addrs.SequenceEqual(current.Addrs) && Gateways.SequenceEqual(current.Gateways);
        }

        // DHCP or Connect may change Ethernet mid-scan. Reject a reply on an old socket.
        public AdapterInfo ReplyLink(AdapterInfo current, string boundIp)
        {
            if (current == null || !current.Up || current.Id != Id || (Wifi && !SameWifi(current))) return null;
            return current.Addrs.Any(kv => kv.Key == boundIp) ? current : null;
        }

        public bool OnLink(uint ip)
        {
            foreach (var addr in Addrs)
            {
                uint mask = U.IpToUint(addr.Value);
                if (mask != 0 && (U.IpToUint(addr.Key) & mask) == (ip & mask)) return true;
            }
            return false;
        }

        // Every address on this adapter's own network, for the Wi-Fi scan. A network bigger than
        // 255.255.252.0 is cut down to the 1,022 addresses around the laptop, so the scan stays quick.
        public List<string> NetworkHosts()
        {
            var hosts = new List<string>();
            if (Addrs.Count == 0) return hosts;
            uint mask = Math.Max(U.IpToUint(Addrs[0].Value), 0xFFFFFC00);
            uint net = U.IpToUint(Addrs[0].Key) & mask, broadcast = net | ~mask;
            for (uint ip = net + 1; ip < broadcast; ip++) hosts.Add(U.UintToIp(ip));
            return hosts;
        }

        static readonly string[] Skip = { "virtual", "hyper-v", "vmware", "virtualbox", "tap-", "tunnel", "vpn", "loopback", "bluetooth",
            "wan miniport", "npcap", "wintun", "wireguard", "fortinet", "anyconnect", "juniper", "zscaler", "pangp", "globalprotect", "docker", "wsl" };

        public static bool IsWiredType(NetworkInterfaceType t)
        {
            return t == NetworkInterfaceType.Ethernet || t == NetworkInterfaceType.GigabitEthernet || t == NetworkInterfaceType.FastEthernetFx
                || t == NetworkInterfaceType.FastEthernetT || t == NetworkInterfaceType.Ethernet3Megabit;
        }

        public static AdapterInfo From(NetworkInterface n)
        {
            var a = new AdapterInfo { Id = n.Id, Name = n.Name, Description = n.Description, Up = n.OperationalStatus == OperationalStatus.Up,
                                      Wifi = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 };
            if (a.Wifi) a.WifiCardId = n.Id;
            try { a.Speed = n.Speed; } catch (NetworkInformationException) { }
            try { a.Mac = U.NormMac(n.GetPhysicalAddress().ToString()); } catch { a.Mac = ""; }
            try
            {
                var props = n.GetIPProperties();
                try { var v4 = props.GetIPv4Properties(); if (v4 != null) { a.Index = v4.Index; a.Dhcp = v4.IsDhcpEnabled; } } catch { }
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string mask = "255.255.0.0";
                    try { if (ua.IPv4Mask != null && ua.IPv4Mask.ToString() != "0.0.0.0") mask = ua.IPv4Mask.ToString(); } catch { }
                    a.Addrs.Add(new KeyValuePair<string, string>(ua.Address.ToString(), mask));
                }
                // prefer a non-link-local address first
                a.Addrs = a.Addrs.OrderBy(k => U.IsLinkLocal(k.Key) ? 1 : 0).ToList();
                foreach (var g in props.GatewayAddresses)
                    if (g.Address.AddressFamily == AddressFamily.InterNetwork && g.Address.ToString() != "0.0.0.0") a.Gateways.Add(g.Address.ToString());
            }
            catch { }
            return a;
        }

        // A gateway doesn't tell us whether a virtual switch uses a cable or a radio.
        public static bool CarriesWifi(AdapterInfo a, Dictionary<int, string> radios)
        {
            return a.Up && a.Ipv4 != null && radios.ContainsKey(a.Index) && radios[a.Index] != null &&
                   a.Description.StartsWith("Hyper-V Virtual Ethernet", StringComparison.OrdinalIgnoreCase);
        }

        // Is this a real Ethernet or Wi-Fi card, not a VPN or another virtual adapter?
        public static bool IsRealCard(AdapterInfo a, NetworkInterfaceType type)
        {
            if (!IsWiredType(type) && type != NetworkInterfaceType.Wireless80211) return false;
            var desc = (a.Description + " " + a.Name).ToLowerInvariant();
            return !Skip.Any(s => desc.Contains(s)) && !a.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase);
        }

        // The laptop's Ethernet and Wi-Fi adapters, Ethernet first.
        public static List<AdapterInfo> ListAdapters(List<AdapterInfo> active = null)
        {
            var list = new List<AdapterInfo>();
            try
            {
                var all = NetworkInterface.GetAllNetworkInterfaces();
                var radios = WifiCards.SharedInterfaces(all.Select(n => n.Id));
                foreach (var n in all)
                {
                    var a = From(n);
                    // A VPN can cover the same address even when it isn't selectable.
                    if (a.Up) active?.Add(a);
                    if (a.Mac.Length != 17 || a.Mac == "00:00:00:00:00:00") continue;
                    if (CarriesWifi(a, radios)) { a.Wifi = true; a.WifiCardId = radios[a.Index]; a.Name = "Wi-Fi (Hyper-V)"; }
                    else if (!IsRealCard(a, n.NetworkInterfaceType)) continue;
                    list.Add(a);
                }
            }
            catch (Exception ex) { Log.Write("adapter list failed: " + ex.Message); }
            return list.OrderBy(a => a.Wifi).ThenByDescending(a => a.Up).ThenBy(a => a.Name).ToList();
        }

        public static AdapterInfo Refresh(string id)
        {
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                    if (n.Id == id) return From(n);
            }
            catch { }
            return null;
        }

        public static void AllOwn(out List<string> macs, out List<string> ips)
        {
            macs = new List<string>(); ips = new List<string>();
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try { var m = U.NormMac(n.GetPhysicalAddress().ToString()); if (m.Length == 17) macs.Add(m); } catch { }
                    try
                    {
                        foreach (var ua in n.GetIPProperties().UnicastAddresses)
                            if (ua.Address.AddressFamily == AddressFamily.InterNetwork) ips.Add(ua.Address.ToString());
                    }
                    catch { }
                }
            }
            catch { }
        }

        // (network, mask, gateway list) of every other active interface
        public static List<uint[]> OtherSubnets(string exceptId, out HashSet<string> otherGateways)
        {
            var res = new List<uint[]>();
            otherGateways = new HashSet<string>();
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.Id == exceptId || n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var a = From(n);
                    foreach (var kv in a.Addrs)
                    {
                        uint ip = U.IpToUint(kv.Key), m = U.IpToUint(kv.Value);
                        res.Add(new[] { ip & m, m });
                    }
                    foreach (var g in a.Gateways) otherGateways.Add(g);
                }
            }
            catch { }
            return res;
        }
    }

    // ------------------------------------------------------------------ Wi-Fi cards, from Windows' own Wi-Fi service
    static class WifiCards
    {
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(int version, IntPtr reserved, out int negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        delegate void Notification(IntPtr data, IntPtr context);
        [DllImport("wlanapi.dll")] static extern int WlanRegisterNotification(IntPtr handle, int source, bool ignoreDuplicate,
            Notification callback, IntPtr context, IntPtr reserved, IntPtr previous);

        // Two different sites can give the laptop identical IP settings. Listen for a connection
        // change on the selected radio without reading the network name or location.
        static readonly Notification callback = NetworkEvent;   // keep the Windows callback alive
        static IntPtr watch;
        static string radio;
        public static volatile bool Changed;

        static void NetworkEvent(IntPtr data, IntPtr context)
        {
            // WLAN_NOTIFICATION_DATA starts with source, code and interface GUID.
            int code = Marshal.ReadInt32(data, 4);
            if (code != 9 && code != 10 && code != 14 && code != 20 && code != 21) return; // joining, joined, removed, leaving, left
            var id = (Guid)Marshal.PtrToStructure(IntPtr.Add(data, 8), typeof(Guid));
            if (radio == null || id.ToString("B").Equals(radio, StringComparison.OrdinalIgnoreCase)) Changed = true;
        }

        public static bool Watch(string id)
        {
            StopWatching();
            radio = id;
            Changed = false;
            try
            {
                const int AutoConfig = 8;
                if (WlanOpenHandle(2, IntPtr.Zero, out _, out watch) == 0 &&
                    WlanRegisterNotification(watch, AutoConfig, false, callback, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0)
                    return true;
            }
            catch (Exception ex) { Log.Write("Wi-Fi notifications: " + ex.Message); }
            StopWatching();
            return false;
        }

        public static void StopWatching()
        {
            if (watch != IntPtr.Zero) WlanCloseHandle(watch, IntPtr.Zero);
            watch = IntPtr.Zero;
        }

        [DllImport("iphlpapi.dll")] static extern int ConvertInterfaceGuidToLuid(ref Guid guid, out ulong luid);
        [DllImport("iphlpapi.dll")] static extern int ConvertInterfaceLuidToIndex(ref ulong luid, out int index);
        [DllImport("iphlpapi.dll")] static extern int GetIfStackTable(out IntPtr table);
        [DllImport("iphlpapi.dll")] static extern void FreeMibTable(IntPtr table);

        // Each Windows stack row gives the index above and the index below. Follow the chain
        // upwards from this radio only, through any intermediate bridge or switch.
        public static HashSet<int> Above(int radio, int[][] layers)
        {
            var found = new HashSet<int> { radio };
            bool added;
            do
            {
                added = false;
                foreach (var pair in layers)
                    if (pair[0] > 0 && found.Contains(pair[1]) && found.Add(pair[0])) added = true;
            } while (added);
            found.Remove(radio);
            return found;
        }

        public static Dictionary<int, string> SharedInterfaces(IEnumerable<string> listed)
        {
            var result = new Dictionary<int, string>();
            var hidden = ConnectedIds().Except(listed, StringComparer.OrdinalIgnoreCase).ToList();
            if (hidden.Count == 0) return result;
            IntPtr table = IntPtr.Zero;
            try
            {
                if (GetIfStackTable(out table) != 0) return result;
                int count = Marshal.ReadInt32(table);
                var layers = new int[count][];
                for (int i = 0; i < count; i++)
                    layers[i] = new[] { Marshal.ReadInt32(table, 4 + i * 8), Marshal.ReadInt32(table, 8 + i * 8) };
                foreach (string id in hidden)
                {
                    var guid = new Guid(id);
                    if (ConvertInterfaceGuidToLuid(ref guid, out ulong luid) != 0 ||
                        ConvertInterfaceLuidToIndex(ref luid, out int index) != 0) continue;
                    foreach (int upper in Above(index, layers))
                        result[upper] = result.ContainsKey(upper) ? null : id;  // skip an ambiguous link
                }
            }
            catch (Exception ex) { Log.Write("Wi-Fi interface stack: " + ex.Message); }
            finally { if (table != IntPtr.Zero) FreeMibTable(table); }
            return result;
        }

        // Only connected radios can be carrying a virtual switch's traffic.
        static List<string> ConnectedIds()
        {
            var ids = new List<string>();
            IntPtr handle = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                int version;
                if (WlanOpenHandle(2, IntPtr.Zero, out version, out handle) != 0) return ids;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0) return ids;
                // The reply is a count, 4 unused bytes, then 532 bytes per card: its ID (16), description (512) and state (4).
                int count = Marshal.ReadInt32(list);
                for (int i = 0; i < count; i++)
                {
                    var card = IntPtr.Add(list, 8 + i * 532);
                    if (Marshal.ReadInt32(card, 528) == 1) // wlan_interface_state_connected
                        ids.Add(((Guid)Marshal.PtrToStructure(card, typeof(Guid))).ToString("B"));
                }
            }
            catch (Exception ex) { Log.Write("Wi-Fi cards: " + ex.Message); }
            finally
            {
                if (list != IntPtr.Zero) WlanFreeMemory(list);
                if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
            }
            return ids;
        }
    }

    // ------------------------------------------------------------------ ARP via Windows IP Helper
    static class Arp
    {
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        static extern int SendARP(uint destIp, uint srcIp, byte[] mac, ref uint len);

        public const int NoReply = 67;   // ERROR_BAD_NET_NAME on Windows 10/11
        static int logged, loggedErrors;

        static uint ToNet(string ip) { return BitConverter.ToUInt32(IPAddress.Parse(ip).GetAddressBytes(), 0); }

        public static string Resolve(string ip, string src) => Resolve(ip, src, out _);

        public static string Resolve(string ip, string src, out int result)
        {
            result = -1;
            if (string.IsNullOrEmpty(src)) return null;
            try
            {
                var mac = new byte[6]; uint len = 6;
                // Never retry a rejected source through a different adapter.
                result = SendARP(ToNet(ip), ToNet(src), mac, ref len);
                if (result == 0 && len == 6 && mac.Any(x => x != 0)) return U.Mac(mac, 0);
                // Ordinary unanswered requests shouldn't hide a later Windows error in the log.
                int count = result == NoReply ? Interlocked.Increment(ref logged) : Interlocked.Increment(ref loggedErrors);
                if (count <= 3) Log.Write("SendARP " + ip + " -> " + result);
            }
            catch (Exception ex) { if (Interlocked.Increment(ref loggedErrors) <= 3) Log.Write("SendARP error: " + ex.Message); }
            return null;
        }
    }

    // ------------------------------------------------------------------ temporary on-link routes (removed afterwards)
    static class Routes
    {
        [DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint destination, out int index);

        // The browser uses Windows' route, even if discovery used a different adapter.
        public static bool UsesAdapter(string ip, int index)
        {
            uint destination = BitConverter.ToUInt32(IPAddress.Parse(ip).GetAddressBytes(), 0);
            return index >= 0 && GetBestInterface(destination, out int best) == 0 && best == index;
        }

        public static bool Add(string prefix, int ifIndex)
        {
            string o;
            return Proc.Run(Proc.Netsh, "interface ipv4 add route prefix=" + prefix + " interface=" + ifIndex + " metric=1 store=active", 8000, out o) == 0;
        }
        public static void Delete(string prefix, int ifIndex)
        {
            string o;
            Proc.Run(Proc.Netsh, "interface ipv4 delete route prefix=" + prefix + " interface=" + ifIndex + " store=active", 8000, out o);
        }
    }

    // ------------------------------------------------------------------ pktmon (built into Windows 10 2004+ / 11)
    class Pktmon
    {
        public static string Exe
        {
            get
            {
                var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pktmon.exe");
                if (!File.Exists(p))
                {
                    var sn = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative", "pktmon.exe");
                    if (File.Exists(sn)) p = sn;
                }
                return p;
            }
        }
        public static bool Available { get { return U.IsWindows && File.Exists(Exe); } }

        readonly AdapterInfo ad;
        string comp = "nics";
        bool filterByName;
        string convertVerb = "etl2pcap";
        int fileFlip;
        readonly string dir = Path.Combine(Log.Dir, "cap");

        public Pktmon(AdapterInfo a) { ad = a; }

        int Run(string args, out string o) { return Proc.Run(Exe, args, 20000, out o); }

        public void Prepare()
        {
            string o;
            Directory.CreateDirectory(dir);
            Run("stop", out o);
            Run("filter remove", out o);

            string list;
            int rc = Run("list", out list);
            if (rc != 0 || list.IndexOf("Id", StringComparison.OrdinalIgnoreCase) < 0) Run("comp list", out list);
            string want = ad.Mac.Replace(":", "");
            foreach (Match m in Regex.Matches(list, @"^\s*(\d+)\s+([0-9A-Fa-f]{2}(?:[:-][0-9A-Fa-f]{2}){5})\s", RegexOptions.Multiline))
            {
                if (U.NormMac(m.Groups[2].Value).Replace(":", "") == want) { comp = m.Groups[1].Value; break; }
            }
            filterByName = comp == "nics";
            Log.Write("pktmon component for " + ad.Description + " = " + comp);
        }

        static readonly Regex AnyMac = new Regex(@"[0-9A-Fa-f]{2}(?:[:-][0-9A-Fa-f]{2}){5}");

        // When pktmon falls back to capturing all NICs, keep only interface blocks that belong to
        // the selected adapter. Prefer MAC matches; otherwise match the description as long as the
        // block doesn't name a different adapter's MAC.
        public static HashSet<int> MatchInterfaces(IList<string> names, AdapterInfo ad)
        {
            var byMac = new HashSet<int>();
            var byDesc = new HashSet<int>();
            bool hasMac = !string.IsNullOrEmpty(ad.Mac);
            bool hasDesc = !string.IsNullOrEmpty(ad.Description);
            for (int i = 0; i < names.Count; i++)
            {
                var label = names[i] ?? "";
                if (hasMac && label.Replace("-", ":").IndexOf(ad.Mac, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    byMac.Add(i);
                    continue;
                }
                if (hasDesc && label.IndexOf(ad.Description, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var m = AnyMac.Match(label);
                    if (!m.Success || !hasMac || U.NormMac(m.Value) == ad.Mac) byDesc.Add(i);
                }
            }
            return byMac.Count > 0 ? byMac : byDesc;
        }

        // False if a capture of every adapter never named ours, so its packets couldn't be picked out.
        public bool AdapterSeen { get; private set; }

        // Captures for ms milliseconds, returns frames (null on failure).
        public List<byte[]> Cycle(int ms, Func<bool> stopping)
        {
            string o;
            fileFlip ^= 1;
            string etl = Path.Combine(dir, "cap" + fileFlip + ".etl");
            string pcap = Path.Combine(dir, "cap" + fileFlip + ".pcapng");
            try { File.Delete(pcap); } catch { }

            int rc = Run("start --capture --comp " + comp + " --pkt-size 0 --file-name \"" + etl + "\"", out o);
            if (rc != 0 && comp != "nics")
            {
                comp = "nics"; filterByName = true;
                Run("stop", out o);
                rc = Run("start --capture --comp nics --pkt-size 0 --file-name \"" + etl + "\"", out o);
            }
            if (rc != 0) return null;

            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < ms && !stopping()) Thread.Sleep(100);
            Run("stop", out o);
            if (stopping()) { try { File.Delete(etl); } catch { } return new List<byte[]>(); }

            rc = Run(convertVerb + " \"" + etl + "\" --out \"" + pcap + "\"", out o);
            if (rc != 0 || !File.Exists(pcap))
            {
                convertVerb = convertVerb == "etl2pcap" ? "pcapng" : "etl2pcap";
                rc = Run(convertVerb + " \"" + etl + "\" --out \"" + pcap + "\"", out o);
            }
            if (!File.Exists(pcap)) return null;

            List<string> names;
            var frames = PcapReader.Read(pcap, out names);
            try { File.Delete(pcap); File.Delete(etl); } catch { }
            if (!filterByName) { AdapterSeen = true; return frames.Select(f => f.Data).ToList(); }
            var wantIfs = MatchInterfaces(names, ad);
            if (wantIfs.Count > 0) AdapterSeen = true;
            // Never mix traffic from other adapters (such as Wi-Fi) when our adapter wasn't matched.
            return frames.Where(f => wantIfs.Contains(f.If)).Select(f => f.Data).ToList();
        }

        public void Cleanup()
        {
            string o;
            Run("stop", out o);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ scanner
    interface IScanner
    {
        bool Running { get; }
        string Warning { get; }
        bool Sweeping { get; }
        void Start(AdapterInfo a);
        void Stop();
        bool PauseSweep(int ms);   // true once the address check has stopped and removed its routes
        void ResumeSweep();
    }

    class Scanner : IScanner
    {
        readonly DeviceTable t;
        volatile bool stopRequested, sweeping;
        bool stop => stopRequested || (ad.Wifi && WifiCards.Changed);
        volatile string warning;
        AdapterInfo ad;
        readonly List<Thread> threads = new List<Thread>();
        volatile Socket sock; string sockIp;

        // Common factory-default addresses (scanned even if they overlap the Wi-Fi subnet).
        public static readonly string[] KnownDefaults = {
            "192.168.1.64",  // Hikvision
            "192.0.0.64",    // Hikvision (older firmware)
            "192.168.1.108", // Dahua and OEMs
            "192.168.0.90",  // Axis
            "192.168.1.100", // Hanwha / generic
            "192.168.0.251", // Mercury LP panels (DIP default)
            "192.168.1.13",  // Uniview
            "192.168.0.100", "192.168.1.10", "192.168.0.10", "192.168.1.250", "192.168.0.250"
        };

        public Scanner(DeviceTable table) { t = table; }

        public bool Running { get { lock (threads) return threads.Any(x => x.IsAlive); } }
        public string Warning { get { return warning; } }
        public bool Sweeping { get { return sweeping; } }

        public void Start(AdapterInfo a)
        {
            ad = a; stopRequested = false; holdSweep = false; warning = null;
            Log.Write("Scan start on " + a.Name + " / " + a.Description + " mac " + a.Mac + " ip " + (a.Ipv4 ?? "none") + " idx " + a.Index);
            lock (threads)
            {
                threads.Clear();
                threads.Add(Spawn(CaptureLoop));
                threads.Add(Spawn(ProbeLoop));
                threads.Add(Spawn(ReceiveLoop));
                threads.Add(Spawn(SweepLoop));
            }
        }

        public void Stop() { stopRequested = true; Log.Write("Scan stop requested"); }

        Thread Spawn(ThreadStart fn)
        {
            var th = new Thread(() => { try { fn(); } catch (Exception ex) { Log.Write("thread error: " + ex); } }) { IsBackground = true };
            th.Start();
            return th;
        }

        string CurrentIp()
        {
            var a = AdapterInfo.Refresh(ad.Id);
            if (ad.Wifi && !ad.SameWifi(a)) return null;
            return a == null ? null : a.Ipv4;
        }

        // ---- passive capture
        void CaptureLoop()
        {
            if (!Pktmon.Available)
            {
                warning = "Packet capture isn't available on this Windows version (needs Windows 10 2004+). Using active checks only.";
                return;
            }
            var pm = new Pktmon(ad);
            try
            {
                pm.Prepare();
                int cycle = 0, fails = 0;
                while (!stop)
                {
                    var frames = pm.Cycle(cycle == 0 ? 3000 : 5000, () => stop);
                    if (frames == null)
                    {
                        if (++fails >= 3) { warning = "Packet capture failed to start. Using active checks only (see log)."; break; }
                        Thread.Sleep(1000); continue;
                    }
                    fails = 0;
                    // DHCP or Connect may have changed the selected adapter since startup.
                    var current = AdapterInfo.Refresh(ad.Id);
                    foreach (var f in frames) Analyzer.Frame(f, t, current);
                    if (cycle < 3 || frames.Count > 0) Log.Write("capture cycle " + cycle + ": " + frames.Count + " frames");
                    cycle++;
                }
            }
            finally { pm.Cleanup(); }
        }

        // ---- multicast discovery probes
        static readonly byte[] SsdpSearch = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: ssdp:all\r\n\r\n");

        public static byte[] OnvifProbe(bool typed)
        {
            var x = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                "<e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\" " +
                "xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\" xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\">" +
                "<e:Header><w:MessageID>uuid:" + Guid.NewGuid() + "</w:MessageID>" +
                "<w:To e:mustUnderstand=\"true\">urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>" +
                "<w:Action e:mustUnderstand=\"true\">http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action></e:Header>" +
                "<e:Body><d:Probe>" + (typed ? "<d:Types>dn:NetworkVideoTransmitter</d:Types>" : "") + "</d:Probe></e:Body></e:Envelope>";
            return Encoding.UTF8.GetBytes(x);
        }

        // Hikvision's SADP "who's there?" (what their SADP tool sends).
        static byte[] SadpProbe()
        {
            return Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><Probe><Uuid>" +
                Guid.NewGuid().ToString().ToUpperInvariant() + "</Uuid><Types>inquiry</Types></Probe>");
        }

        // Dahua's DHDiscover search (what their ConfigTool sends): a 32-byte "DHIP" header, then JSON.
        static byte[] DahuaProbe()
        {
            var json = Encoding.ASCII.GetBytes("{\"method\":\"DHDiscover.search\",\"params\":{\"mac\":\"\",\"uni\":1}}\n");
            var b = new byte[32 + json.Length];
            b[0] = 0x20;
            Encoding.ASCII.GetBytes("DHIP").CopyTo(b, 4);
            BitConverter.GetBytes(json.Length).CopyTo(b, 16);   // length, little-endian (twice, as the format wants)
            BitConverter.GetBytes(json.Length).CopyTo(b, 24);
            json.CopyTo(b, 32);
            return b;
        }

        static byte[] MdnsQuery()
        {
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0 }, 0, 12);
            foreach (var q in new[] { "_services._dns-sd._udp.local", "_http._tcp.local", "_axis-video._tcp.local" })
            {
                foreach (var label in q.Split('.')) { var b = Encoding.ASCII.GetBytes(label); ms.WriteByte((byte)b.Length); ms.Write(b, 0, b.Length); }
                ms.Write(new byte[] { 0, 0, 12, 0, 1 }, 0, 5);
            }
            return ms.ToArray();
        }

        void OpenSocket(string ip)
        {
            CloseSocket();
            try
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.Bind(new IPEndPoint(IPAddress.Parse(ip), 0));
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Parse(ip).GetAddressBytes());
                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);   // stay on this network: don't cross a router
                s.EnableBroadcast = true;
                s.ReceiveTimeout = 500;
                sock = s; sockIp = ip;
                Log.Write("probe socket bound to " + ip);
            }
            catch (Exception ex) { Log.Write("probe socket failed: " + ex.Message); }
        }

        void CloseSocket()
        {
            var s = sock; sock = null;
            if (s != null) try { s.Close(); } catch { }
        }

        void ProbeLoop()
        {
            double next = 0;
            try
            {
                while (!stop)
                {
                    if (U.NowSec() >= next)
                    {
                        next = U.NowSec() + 6;
                        var ip = CurrentIp();
                        if (ip != null)
                        {
                            if (ip != sockIp || sock == null) OpenSocket(ip);
                            var s = sock;
                            if (s != null)
                            {
                                try
                                {
                                    var wsd = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 3702);
                                    s.SendTo(OnvifProbe(true), wsd);
                                    s.SendTo(OnvifProbe(false), wsd);
                                    s.SendTo(SsdpSearch, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                                    s.SendTo(MdnsQuery(), new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
                                    s.SendTo(SadpProbe(), new IPEndPoint(IPAddress.Parse("239.255.255.250"), 37020));
                                    s.SendTo(DahuaProbe(), new IPEndPoint(IPAddress.Parse("239.255.255.251"), 37810));
                                }
                                catch (Exception ex) { Log.Write("probe send failed: " + ex.Message); }
                            }
                        }
                    }
                    Thread.Sleep(200);
                }
            }
            finally { CloseSocket(); }
        }

        void ReceiveLoop()
        {
            var buf = new byte[65535];
            while (!stop)
            {
                var s = sock;
                if (s == null) { Thread.Sleep(200); continue; }
                try
                {
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n = s.ReceiveFrom(buf, ref ep);
                    string local = ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                    var link = ad.ReplyLink(AdapterInfo.Refresh(ad.Id), local);
                    if (link == null || s != sock || stop) continue;
                    var from = ((IPEndPoint)ep).Address.ToString();
                    var text = Encoding.UTF8.GetString(buf, 0, n);
                    string vip, vmask, vgw, vmodel, vmac;
                    if (Analyzer.VendorDiscovery(text, out vip, out vmask, out vgw, out vmodel, out vmac))
                    {
                        var dm = U.NormMac(vmac);
                        if (dm.Length != 17) dm = Arp.Resolve(from, local);
                        if (s != sock || stop) continue;
                        if (dm != null) { t.NetInfo(dm, vip, vmask, vgw); if (vmodel != null) t.Name(dm, vmodel); }
                        continue;
                    }
                    List<string> ips, names; string sip;
                    Analyzer.Onvif(text, out ips, out names);
                    string location;
                    Analyzer.Ssdp(text, out sip, out location);
                    string method = ips.Count > 0 || names.Count > 0 ? "onvif" : (sip != null ? "ssdp" : null);
                    if (method == null) continue;
                    var mac = Arp.Resolve(from, local);
                    if (s != sock || stop) continue;
                    t.DiscoveryReply(link, mac, from, method, names, location, Analyzer.ReplyIdentity(text, method, names));
                }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                catch (Exception ex) { Log.Write("receive error: " + ex.Message); Thread.Sleep(200); }
            }
        }

        // ---- one-time ARP check: common factory-default addresses on Ethernet, the laptop's own network on Wi-Fi
        // The check adds temporary routes and deletes them when it ends. If Connect gave the laptop an
        // address in the same range meanwhile, that delete could remove the route Connect needs. So
        // Connect and Restore pause the check first, and afterwards it carries on with what's left.
        readonly object sweepLock = new object();
        volatile bool holdSweep;

        public bool PauseSweep(int ms)
        {
            lock (sweepLock) holdSweep = true;
            var timer = Stopwatch.StartNew();
            while (sweeping && timer.ElapsedMilliseconds < ms) Thread.Sleep(50);
            return !sweeping;
        }

        public void ResumeSweep() { holdSweep = false; }

        void SweepLoop()
        {
            var tried = new HashSet<string>();
            while (!stop && !SweepRest(tried)) Thread.Sleep(100);
        }

        // Checks every address not tried yet. Returns false if it was paused before the end.
        bool SweepRest(HashSet<string> tried)
        {
            string local = null;
            for (int i = 0; i < 600 && !stop; i++)   // wait (up to ~60s) for the adapter to have an IPv4 address
            {
                local = CurrentIp();
                if (local != null) break;
                Thread.Sleep(100);
            }
            if (stop || local == null) { Log.Write("sweep skipped: no IPv4 on adapter"); return true; }
            lock (sweepLock)
            {
                if (holdSweep) return false;
                sweeping = true;
            }
            int idx = -1;
            var routes = new List<string>();
            var targets = new List<string>();
            try
            {
                // Read the adapter again: Connect may have changed its address during a pause.
                var cur = AdapterInfo.Refresh(ad.Id) ?? ad;
                idx = cur.Index;
                if (idx < 0) { Log.Write("sweep skipped: no interface index"); return true; }
                local = cur.Ipv4 ?? local;
                HashSet<string> otherGw;
                var others = AdapterInfo.OtherSubnets(ad.Id, out otherGw);
                Func<uint, uint, bool> overlapsOther = (net, mask) => others.Any(o => { uint m = Math.Min(mask, o[1]); return (net & m) == (o[0] & m) || (net & o[1]) == o[0]; });
                Func<uint, bool> onOurLink = ip => cur.Addrs.Any(kv => { uint m = U.IpToUint(kv.Value); return (U.IpToUint(kv.Key) & m) == (ip & m); });

                // On Wi-Fi, ask every address on the network the laptop has joined. That needs no temporary
                // routes, so the laptop's normal Wi-Fi traffic isn't disturbed.
                // (ad is the adapter the tech picked. cur is a fresh copy that can't tell Hyper-V's Wi-Fi from Ethernet.)
                if (ad.Wifi) targets.AddRange(cur.NetworkHosts());
                else foreach (var cidr in new[] { "192.168.0.0/24", "192.168.1.0/24" })
                {
                    if (stop) break;
                    uint net = U.IpToUint(cidr.Split('/')[0]), mask = 0xFFFFFF00;
                    if (overlapsOther(net, mask)) { Log.Write("sweep: " + cidr + " overlaps another adapter, checking known defaults only"); continue; }
                    if (!onOurLink(net) && Routes.Add(cidr, idx)) routes.Add(cidr);
                    for (uint h = 1; h < 255; h++) targets.Add(U.UintToIp(net | h));
                }
                foreach (var ip in KnownDefaults)
                {
                    if (stop || ad.Wifi) break;
                    if (targets.Contains(ip) || otherGw.Contains(ip) || t.IsOwnIp(ip)) continue;
                    uint v = U.IpToUint(ip);
                    if (!onOurLink(v) && Routes.Add(ip + "/32", idx)) routes.Add(ip + "/32");
                    targets.Add(ip);
                }
                if (stop) return true;
                targets.RemoveAll(x => t.IsOwnIp(x) || x == local || tried.Contains(x));
                Log.Write("sweep: " + targets.Count + " addresses, " + routes.Count + " temporary routes");

                var q = new Queue<string>(targets);
                var workers = new List<Thread>();
                int found = 0;
                for (int i = 0; i < Math.Min(64, targets.Count); i++)
                {
                    var w = new Thread(() =>
                    {
                        while (!stop && !holdSweep)
                        {
                            string ip;
                            lock (q) { if (q.Count == 0) return; ip = q.Dequeue(); }
                            var mac = Arp.Resolve(ip, local);
                            if (mac != null && !t.IsOwnMac(mac)) { t.Observe(mac, ip, "arpscan"); Interlocked.Increment(ref found); }
                            lock (tried) tried.Add(ip);
                        }
                    }) { IsBackground = true };
                    w.Start(); workers.Add(w);
                }
                foreach (var w in workers) w.Join();
                Log.Write((q.Count > 0 ? "sweep paused, " : "sweep done, ") + found + " answered");
                return q.Count == 0;
            }
            finally
            {
                foreach (var r in routes) Routes.Delete(r, idx);
                sweeping = false;
            }
        }
    }

    // ------------------------------------------------------------------ ask a reachable device what model it is
    // Once the laptop can talk to a device directly (same range, e.g. after Connect), ask it, in order:
    // ONVIF, its UPnP description page, Axis's open device-info page, then (if still nothing) SNMP and
    // finally its web page title. All read-only questions that need no password.
    static class Identify
    {
        sealed class Attempt
        {
            public string Location;
            public bool Running, Retry, Found;
        }
        static readonly Dictionary<string, Attempt> asked = new Dictionary<string, Attempt>();
        static readonly Queue<Action> waiting = new Queue<Action>();
        const int MaxWorkers = 8;
        static int workers;

        public static void Reset()
        {
            lock (asked) { asked.Clear(); waiting.Clear(); }
        }

        // A busy site can reply with hundreds of devices at once. Share a small set of workers.
        static void Enqueue(Action lookup)
        {
            lock (asked)
            {
                waiting.Enqueue(lookup);
                if (workers >= MaxWorkers) return;
                workers++;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    while (true)
                    {
                        Action next;
                        lock (asked)
                        {
                            if (waiting.Count == 0) { workers--; return; }
                            next = waiting.Dequeue();
                        }
                        try { next(); } catch (Exception ex) { Log.Write("model lookup: " + ex.Message); }
                    }
                });
            }
        }

        // A network change can block a lookup after it was queued. Forget only
        // this attempt so the next adapter refresh can try again.
        static bool KeepAttempt(string key, Attempt attempt, bool allowed)
        {
            lock (asked)
            {
                if (!asked.TryGetValue(key, out var current) || current != attempt) return false;
                if (!allowed) asked.Remove(key);
                return allowed;
            }
        }

        // Ask in the background, once per device + address.
        public static void Start(Device dev, string ip, DeviceTable t, AdapterInfo adapter, bool afterConnect = false)
        {
            if (dev.Mac == null || ip == null || adapter == null) return;
            string mac = dev.Mac, vendor = dev.Vendor ?? "", key = mac + " " + ip;
            Attempt attempt;
            lock (asked)
            {
                if (!asked.TryGetValue(key, out attempt)) asked[key] = attempt = new Attempt();
                else if (attempt.Found || (!afterConnect && (dev.Location == null || dev.Location == attempt.Location))) return;
                if (dev.Location != null) attempt.Location = dev.Location;
                if (attempt.Running) { attempt.Retry = true; return; }
                attempt.Running = true;
            }
            // Stop or a new scan discards queued requests. A device can also move while waiting.
            bool StillCurrent()
            {
                // Read Windows' routes outside the queue lock so Stop stays responsive.
                bool allowed = t.StillAt(mac, ip, adapter) && Routes.UsesAdapter(ip, adapter.Index) &&
                    (!adapter.Wifi || (!WifiCards.Changed && !NetConfig.OverlapsOtherSubnet(ip, "255.255.255.255", adapter.Id, out _)));
                return KeepAttempt(key, attempt, allowed);
            }
            Enqueue(() =>
            {
                while (true)
                {
                    string location;
                    lock (asked) { location = attempt.Location; attempt.Retry = false; }
                    var names = new List<string>();
                    bool onvif = false;   // answered ONVIF = it's a camera (or video encoder)
                    try
                    {
                        if (!StillCurrent()) return;
                        names.AddRange(Onvif(ip));
                        onvif = names.Count > 0;
                        if (location != null && StillCurrent()) Add(names, Upnp(location, ip));
                        if (vendor.IndexOf("Axis", StringComparison.OrdinalIgnoreCase) >= 0 && StillCurrent()) Add(names, Axis(ip));
                        if (names.Count == 0 && StillCurrent()) Add(names, Snmp(ip));
                        if (names.Count == 0 && StillCurrent()) Add(names, WebTitle(ip));
                        Log.Write("identify " + ip + ": " + (names.Count > 0 ? string.Join(" | ", names) : "no answer"));
                    }
                    catch (Exception ex) { Log.Write("identify " + ip + " failed: " + ex.Message); }
                    if (!StillCurrent()) return;
                    bool retry;
                    lock (asked)
                    {
                        if (!KeepAttempt(key, attempt, t.StillAt(mac, ip, adapter))) return;
                        attempt.Found = names.Count > 0;
                        retry = !attempt.Found && attempt.Retry;
                        if (!retry) attempt.Running = false;
                        foreach (var n in names) t.Name(mac, n);
                        if (onvif) t.Observe(mac, ip, "onvif");
                    }
                    if (!retry) return;
                }
            });
        }

        static void Add(List<string> names, string n) { if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim()); }

        // ONVIF discovery sent straight to the device; the reply names its model.
        static List<string> Onvif(string ip)
        {
            var names = new List<string>();
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.ReceiveTimeout = 2000;
                    s.SendTo(Scanner.OnvifProbe(false), new IPEndPoint(IPAddress.Parse(ip), 3702));
                    var buf = new byte[65535];
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n = s.ReceiveFrom(buf, ref ep);
                    List<string> ips;
                    Analyzer.Onvif(Encoding.UTF8.GetString(buf, 0, n), out ips, out names);
                }
            }
            catch { }
            return names;
        }

        // UPnP description page: <modelName> plus <modelNumber> if it adds anything.
        static string Upnp(string url, string ip)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || uri.Host != ip || uri.UserInfo.Length != 0) return null;
            var xml = Http(url, null);
            if (xml == null) return null;
            string name = Tag(xml, "modelName"), number = Tag(xml, "modelNumber");
            if (name == null) return Tag(xml, "friendlyName");
            if (number != null && name.IndexOf(number, StringComparison.OrdinalIgnoreCase) < 0) name += " " + number;
            return name;
        }

        static string Tag(string xml, string tag)
        {
            var m = Regex.Match(xml, "<" + tag + ">\\s*([^<]+?)\\s*</" + tag + ">", RegexOptions.IgnoreCase);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        }

        // Axis cameras answer this without a password, e.g. "AXIS P3265-LVE Dome Camera".
        static string Axis(string ip)
        {
            const string body = "{\"apiVersion\":\"1.0\",\"method\":\"getAllUnrestrictedProperties\"}";
            var json = Http("http://" + ip + "/axis-cgi/basicdeviceinfo.cgi", body)
                    ?? Http("https://" + ip + "/axis-cgi/basicdeviceinfo.cgi", body);
            if (json == null) return null;
            var m = Regex.Match(json, "\"ProdFullName\"\\s*:\\s*\"([^\"]+)\"");
            if (!m.Success) m = Regex.Match(json, "\"ProdNbr\"\\s*:\\s*\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        // SNMP "what are you?" (sysDescr) with the common read-only community "public".
        // Switches and some servers answer, e.g. "Cisco IOS Software, C2960 ...".
        static readonly byte[] SysDescrOid = { 0x06, 0x08, 0x2B, 6, 1, 2, 1, 1, 1, 0 };
        static readonly byte[] SnmpGet = {
            0x30, 0x29, 0x02, 0x01, 0x01,                                   // message, SNMP v2c
            0x04, 0x06, (byte)'p', (byte)'u', (byte)'b', (byte)'l', (byte)'i', (byte)'c',
            0xA0, 0x1C, 0x02, 0x04, 0, 0, 0, 1, 0x02, 0x01, 0, 0x02, 0x01, 0,   // get-request, id 1
            0x30, 0x0E, 0x30, 0x0C,                                         // one variable:
            0x06, 0x08, 0x2B, 6, 1, 2, 1, 1, 1, 0, 0x05, 0x00 };            // sysDescr, no value
        static string Snmp(string ip)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.ReceiveTimeout = 1500;
                    s.SendTo(SnmpGet, new IPEndPoint(IPAddress.Parse(ip), 161));
                    var b = new byte[4096];
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n = s.ReceiveFrom(b, ref ep);
                    // The reply repeats the sysDescr ID, then the text as: 0x04 <length> <text>
                    for (int i = 0; i + SysDescrOid.Length + 4 <= n; i++)
                    {
                        bool match = true;
                        for (int k = 0; k < SysDescrOid.Length && match; k++) match = b[i + k] == SysDescrOid[k];
                        if (!match) continue;
                        int j = i + SysDescrOid.Length;
                        if (b[j] != 0x04) return null;   // no text, e.g. "no such object"
                        int len = b[j + 1], start = j + 2;
                        if (len == 0x81) { len = b[j + 2]; start = j + 3; }
                        else if (len == 0x82) { len = (b[j + 2] << 8) | b[j + 3]; start = j + 4; }
                        var text = Encoding.ASCII.GetString(b, start, Math.Max(0, Math.Min(len, n - start))).Trim();
                        // Bare Linux/Windows version strings don't name the product.
                        if (text.Length == 0 || text.StartsWith("Linux") || text.StartsWith("Hardware:")) return null;
                        return text;
                    }
                }
            }
            catch { }
            return null;
        }

        // Last resort: the title of its web page (also works on a login page).
        static readonly string[] JunkTitles = { "index", "login", "log in", "sign in", "web", "web client", "document", "untitled",
            "loading", "loading...", "home", "redirect", "redirecting", "welcome", "default", "web service", "401 unauthorized", "404 not found" };
        static string WebTitle(string ip)
        {
            var html = Http("http://" + ip + "/", null) ?? Http("https://" + ip + "/", null);
            if (html == null) return null;
            var m = Regex.Match(html, @"<title[^>]*>\s*([^<]{3,80}?)\s*</title>", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var title = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            return JunkTitles.Contains(title.ToLowerInvariant()) ? null : title;
        }

        // GET (or POST JSON) with short timeouts; returns up to 64 KB of the reply, or null.
        static string Http(string url, string postJson)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.AllowAutoRedirect = false;
                req.Timeout = 3000; req.ReadWriteTimeout = 3000; req.Proxy = null; req.UserAgent = "IPFinder";
                // Devices use self-signed certificates. We only read a model name, so don't reject them.
                req.ServerCertificateValidationCallback = (a, b, c, d) => true;
                if (postJson != null)
                {
                    var body = Encoding.UTF8.GetBytes(postJson);
                    req.Method = "POST"; req.ContentType = "application/json"; req.ContentLength = body.Length;
                    using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                    return (int)resp.StatusCode < 300 ? ReadText(resp) : null;
            }
            catch (WebException ex)
            {
                // An error page (e.g. "401 login required") can still carry a useful title.
                try { if (ex.Response != null) using (ex.Response) return ReadText(ex.Response); } catch { }
            }
            catch { }
            return null;
        }

        static string ReadText(WebResponse r)
        {
            using (var s = r.GetResponseStream())
            {
                var buf = new byte[65536]; int total = 0, n;
                while (total < buf.Length && (n = s.Read(buf, total, buf.Length - total)) > 0) total += n;
                return Encoding.UTF8.GetString(buf, 0, total);
            }
        }
    }

    // ------------------------------------------------------------------ restart the adapter (Blink port light)
    // One Windows command stops the adapter and starts it again, which drops the link for a moment. We
    // never set the adapter to "disabled", so a crash or a power cut can't leave that setting behind.
    static class AdapterPower
    {
        // Windows' own ID for the hardware behind an adapter, e.g. "PCI\VEN_8086&DEV_15BB...". Null if unknown.
        public static string InstanceId(string adapterId)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}\" + adapterId + @"\Connection"))
                    return key == null ? null : key.GetValue("PnpInstanceID") as string;
            }
            catch (Exception ex) { Log.Write("adapter hardware ID: " + ex.Message); return null; }
        }

        // Runs Windows' device tool and waits for it to finish. Unlike Proc.Run, this never stops the tool
        // early and isn't connected to its output, so it finishes the job even if IP Finder is closed.
        static int Pnputil(string args)
        {
            try
            {
                var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
                using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }))
                {
                    p.WaitForExit();
                    Log.Write("> pnputil " + args + " => " + p.ExitCode);
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { Log.Write("> pnputil " + args + " => " + ex.Message); return -1; }
        }

        public static bool Restart(string instanceId) { return Pnputil("/restart-device \"" + instanceId + "\"") == 0; }

        // Waits until Windows lists the adapter again and, if link is true, until its cable is connected too.
        public static bool WaitFor(string adapterId, bool link, int ms, Func<bool> stopping)
        {
            var timer = Stopwatch.StartNew();
            while (true)
            {
                var a = AdapterInfo.Refresh(adapterId);
                if (a != null && a.Index >= 0 && (a.Up || !link)) return true;
                if (timer.ElapsedMilliseconds >= ms || stopping()) return false;
                Thread.Sleep(100);
            }
        }

        // Safety net: if the adapter is missing after a restart, tell Windows to turn it on and look for it again.
        public static bool TurnOn(string adapterId)
        {
            if (WaitFor(adapterId, false, 3000, () => false)) return true;
            var id = InstanceId(adapterId);
            if (id == null) return false;
            Pnputil("/enable-device \"" + id + "\"");
            Pnputil("/scan-devices");
            return WaitFor(adapterId, false, 10000, () => false);
        }
    }

    // ------------------------------------------------------------------ temporary laptop IP (Connect button)
    static class NetConfig
    {
        static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IPFinder"); }
        }

        // One backup file per adapter: restore-<adapter id>.txt. (Older versions used a single restore.txt; it matches too.)
        static string[] BackupFiles()
        {
            try { return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "restore*.txt") : new string[0]; }
            catch { return new string[0]; }
        }

        public static bool DemoMode;
        static bool? pendingCache;
        static void RefreshPending() { pendingCache = BackupFiles().Length > 0; }
        public static bool Pending
        {
            get
            {
                if (DemoMode) return DemoScanner.FakePending;
                if (!pendingCache.HasValue) RefreshPending();
                return pendingCache.Value;
            }
        }
        public static string AppliedIp;
        public static string AppliedFor;
        static string appliedId;   // the adapter AppliedIp was set on

        static int Netsh(string args) { string o; return Proc.Run(Proc.Netsh, args, 20000, out o); }

        // The adapter's IP settings, one per line, as they're written in the backup file.
        public static List<string> SettingsLines(AdapterInfo a)
        {
            var lines = new List<string> { "dhcp=" + (a.Dhcp ? "1" : "0") };
            // A static adapter can have a manually entered 169.254 address alongside other addresses.
            // Only skip the automatic fallback address when the adapter is using DHCP.
            foreach (var kv in a.Addrs)
                if (!a.Dhcp || !U.IsLinkLocal(kv.Key)) lines.Add("addr=" + kv.Key + "/" + kv.Value);
            lines.AddRange(a.Gateways.Select(g => "gw=" + g));
            return lines;
        }

        // Does the adapter already have the settings in this backup? With DHCP the addresses come from
        // the network, so only the DHCP switch itself matters.
        public static bool SameSettings(IEnumerable<string> backup, AdapterInfo now)
        {
            var saved = backup.Where(l => l.StartsWith("dhcp=") || l.StartsWith("addr=") || l.StartsWith("gw=")).ToList();
            if (now.Dhcp || saved.Contains("dhcp=1")) return now.Dhcp && saved.Contains("dhcp=1");
            return new HashSet<string>(saved).SetEquals(SettingsLines(now));
        }

        // restarting: Blink is about to restart the adapter, so Restore should turn it on if it's missing.
        public static string Save(AdapterInfo a, bool restarting = false)
        {
            // If this adapter already has a backup, keep it: it holds the ORIGINAL settings from the first change.
            foreach (var f in BackupFiles())
                if (File.ReadAllLines(f).Contains("id=" + a.Id, StringComparer.OrdinalIgnoreCase)) return null;
            var sb = new StringBuilder();
            sb.AppendLine("id=" + a.Id);
            sb.AppendLine("name=" + a.Name);
            sb.AppendLine("idx=" + a.Index);
            foreach (var line in SettingsLines(a)) sb.AppendLine(line);
            if (restarting) sb.AppendLine("restarting=1");
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, "restore-" + a.Id + ".txt");
            File.WriteAllText(path, sb.ToString());
            RefreshPending();
            Log.Write("saved adapter settings: " + sb.ToString().Replace(Environment.NewLine, "; "));
            return path;
        }

        public const string StandardMask = "255.255.255.0";

        public static bool AlreadyReachable(string deviceIp, string deviceMask, AdapterInfo adapter)
        {
            bool hasMask = !string.IsNullOrEmpty(deviceMask);
            // Discovery replies come from the device. Don't let malformed text reach IpToUint on the UI thread.
            if (hasMask && (!IPAddress.TryParse(deviceMask, out var parsed) ||
                parsed.AddressFamily != AddressFamily.InterNetwork || parsed.ToString() != deviceMask)) return false;
            uint target = U.IpToUint(deviceIp), dm = hasMask ? U.IpToUint(deviceMask) : 0;
            if (hasMask && (dm == 0 || (~dm & (~dm + 1)) != 0)) return false;
            return adapter.Addrs.Any(kv =>
            {
                uint mine = U.IpToUint(kv.Key), lm = U.IpToUint(kv.Value);
                return lm != 0 && (mine & lm) == (target & lm) && (!hasMask || (mine & dm) == (target & dm));
            });
        }

        public static bool OverlapsOtherSubnet(string ip, string mask, string adapterId, out HashSet<string> otherGateways)
        {
            uint m = U.IpToUint(mask), net = U.IpToUint(ip) & m;
            foreach (var other in AdapterInfo.OtherSubnets(adapterId, out otherGateways))
            {
                uint both = m & other[1];   // the wider of the two masks
                if ((net & both) == (other[0] & both)) return true;
            }
            return false;
        }

        // The subnet mask Connect gives the laptop. Hikvision and Dahua discovery replies include the
        // device's own mask, so use it: the laptop then lands on exactly the device's range.
        // Otherwise use 255.255.255.0. Also use 255.255.255.0 when the reported mask is odd, or when it is
        // wider than /24 and would overlap another adapter's range (such as the laptop's Wi-Fi).
        public static string LaptopMask(string deviceIp, string deviceMask, string adapterId)
        {
            if (deviceMask == null) return StandardMask;
            uint m;
            try { m = U.IpToUint(deviceMask); } catch { return StandardMask; }   // not an address at all
            if (U.UintToIp(m) != deviceMask) return StandardMask;   // reject extra or oversized octets
            // A real mask is all ones then all zeros: 255.255.254.0 is fine, 255.0.255.0 isn't.
            // Allow /16 (255.255.0.0) to /30 (255.255.255.252).
            uint hostBits = ~m;
            if ((hostBits & (hostBits + 1)) != 0 || m < 0xFFFF0000 || m > 0xFFFFFFFC) return StandardMask;
            if (m < 0xFFFFFF00)
            {
                HashSet<string> gateways;
                if (OverlapsOtherSubnet(deviceIp, U.UintToIp(m), adapterId, out gateways)) return StandardMask;
            }
            return U.UintToIp(m);   // rebuilt from the number, so netsh only ever sees digits and dots
        }

        // Prefer nearby addresses in case we only know the default mask. If those
        // are busy, work back from the last usable address in the actual subnet.
        public static IEnumerable<string> LaptopAddresses(string deviceIp, string mask, ICollection<string> avoid)
        {
            uint d = U.IpToUint(deviceIp), block = d & 0xFFFFFFF8;
            uint m = U.IpToUint(mask), net = d & m, broadcast = net | ~m;
            var preferred = new List<uint>();
            for (int k = 1; k < 8; k++)
            {
                foreach (int s in new[] { k, -k })
                {
                    long c = (long)d + s;
                    if (c > block && c < block + 7) preferred.Add((uint)c);
                }
            }
            for (uint h = 200; h < 250; h++) preferred.Add((d & 0xFFFFFF00) | h);
            var rest = Enumerable.Range(1, (int)(broadcast - net) - 1).Select(h => broadcast - (uint)h);
            var reserved = new HashSet<string>(avoid);
            return preferred.Concat(rest).Where(c => c > net && c < broadcast && c != d)
                            .Distinct().Select(U.UintToIp).Where(ip => !reserved.Contains(ip));
        }

        public static bool CandidateAvailable(string mac, int result)
        {
            if (result == 0 && !string.IsNullOrEmpty(mac)) return false;
            if (result == Arp.NoReply && string.IsNullOrEmpty(mac)) return true;
            throw new InvalidOperationException("Windows couldn't check for a free Ethernet address (ARP result " + result + "). Check the cable and try again.");
        }

        public static string PickIp(string deviceIp, string mask, AdapterInfo a, ICollection<string> avoid)
        {
            if (a.Index < 0 || a.Ipv4 == null)
                throw new InvalidOperationException("Wait for Windows to assign an Ethernet IPv4 address, then try Connect again.");
            // Stop at the first free address. Bound the wait if everything answers (proxy ARP).
            var timer = Stopwatch.StartNew();
            foreach (var ip in LaptopAddresses(deviceIp, mask, avoid))
            {
                if (timer.Elapsed.TotalSeconds >= 20) throw new TimeoutException("Timed out looking for a free laptop IP near " + deviceIp);
                bool local = a.OnLink(U.IpToUint(ip));
                bool route = !local && Routes.Add(ip + "/32", a.Index);
                try
                {
                    // No reply can also mean the address wasn't on this link. Check the route first.
                    if ((!local && !route) || !Routes.UsesAdapter(ip, a.Index))
                        throw new InvalidOperationException("Couldn't check for a free IP on the selected Ethernet adapter. Check the connection and try again.");
                    var mac = Arp.Resolve(ip, a.Ipv4, out int result);
                    if (CandidateAvailable(mac, result)) return ip;
                    Log.Write("candidate " + ip + " in use by " + mac);
                }
                finally { if (route) Routes.Delete(ip + "/32", a.Index); }
            }
            return null;
        }

        // A positive exit code is a refusal from Windows. A timeout or start error (negative)
        // leaves the result uncertain, so keep the backup even if the adapter still looks unchanged.
        public static bool ConfirmedUnchanged(int result, AdapterInfo before, AdapterInfo now)
        {
            return result > 0 && now != null && now.Index >= 0 && now.Id == before.Id &&
                   SameSettings(SettingsLines(before), now);
        }

        // Restore on exit uses the original backup. A failed Connect should undo only
        // its own change, even when another camera was already connected.
        public sealed class AddressChange
        {
            public readonly AdapterInfo Before;
            public readonly string NewBackup;
            readonly string ip, mask;
            readonly string oldIp = AppliedIp, oldTarget = AppliedFor, oldId = appliedId;

            public AddressChange(AdapterInfo before, string ip, string mask, string newBackup)
            {
                Before = before;
                this.ip = ip;
                this.mask = mask;
                NewBackup = newBackup;
            }

            public bool CanUndo(AdapterInfo current)
            {
                if (current == null || current.Id != Before.Id || current.Index < 0) return false;
                return SameSettings(SettingsLines(Before), current) ||
                       (!current.Dhcp && current.Gateways.Count == 0 && current.Addrs.Count == 1 &&
                        current.Ipv4 == ip && current.Addrs[0].Value == mask);
            }

            public string Undo()
            {
                var error = RestoreOne(NewBackup, this);
                if (error == null) { AppliedIp = oldIp; AppliedFor = oldTarget; appliedId = oldId; }
                return error;
            }
        }

        public static string Apply(AdapterInfo a, string ip, string mask, out AddressChange change)
        {
            change = null;
            // Finding a free IP can take a while. Save the settings just before changing them.
            var current = AdapterInfo.Refresh(a.Id);
            if (current == null || !current.Up || current.Index < 0 || current.Index != a.Index || current.Ipv4 != a.Ipv4)
                return "The Ethernet connection changed. Check the adapter and try again.";
            a = current;
            string createdBackup;
            try { createdBackup = Save(a); } catch (Exception ex) { return "Couldn't save current settings: " + ex.Message; }
            int rc = Netsh("interface ipv4 set address name=" + a.Index + " source=static address=" + ip + " mask=" + mask);
            if (rc != 0)
            {
                // An earlier Connect's backup always holds the original settings.
                if (createdBackup != null && ConfirmedUnchanged(rc, a, AdapterInfo.Refresh(a.Id)))
                {
                    try { File.Delete(createdBackup); } catch (Exception ex) { Log.Write(ex.Message); }
                    RefreshPending();
                    return "Windows refused the address change. The adapter's settings are unchanged.";
                }
                return "Couldn't confirm the address change. The backup was kept. Press Restore to check your settings.";
            }
            change = new AddressChange(a, ip, mask, createdBackup);
            AppliedIp = ip;
            appliedId = a.Id;
            return null;
        }

        // Put back every adapter we have a backup for. A backup for an adapter that isn't
        // plugged in is kept, so it gets restored the next time that adapter is present.
        public static string Restore()
        {
            var errors = new List<string>();
            foreach (var f in BackupFiles())
            {
                var err = RestoreOne(f);
                if (err != null) errors.Add(err);
            }
            return errors.Count == 0 ? null : string.Join(" ", errors);
        }

        static string RestoreOne(string file, AddressChange change = null)
        {
            try
            {
                var lines = change == null ? File.ReadAllLines(file) : SettingsLines(change.Before).ToArray();
                Func<string, string> get = k => lines.Where(l => l.StartsWith(k + "=")).Select(l => l.Substring(k.Length + 1)).FirstOrDefault();
                var addrs = lines.Where(l => l.StartsWith("addr=")).Select(l => l.Substring(5)).ToList();
                var gw = get("gw");
                // Look the adapter up by its ID. Don't fall back to the saved index number:
                // Windows can give that number to a different adapter after this one is unplugged.
                string id = change?.Before.Id ?? get("id");
                if (get("restarting") == "1") AdapterPower.TurnOn(id);   // stopped halfway through a restart
                var cur = AdapterInfo.Refresh(id);
                if (cur == null || cur.Index < 0) return "Plug in " + (change?.Before.Name ?? get("name") ?? "the adapter") + " to restore its settings.";
                if (change != null && !change.CanUndo(cur)) return "Ethernet settings changed again. Check them before restoring.";
                int idx = cur.Index;

                if (SameSettings(lines, cur)) Log.Write("adapter already has its original settings");
                else if (get("dhcp") == "1" || addrs.Count == 0)
                {
                    // Already on DHCP (someone changed it in Windows)? Then there's nothing to undo, and
                    // netsh can report an error for it, which would keep "Restore needed" on forever.
                    if (!cur.Dhcp && Netsh("interface ipv4 set address name=" + idx + " source=dhcp") != 0)
                        return "Windows refused to switch the adapter back to DHCP (see log).";
                }
                else
                {
                    var p = addrs[0].Split('/');
                    if (Netsh("interface ipv4 set address name=" + idx + " source=static address=" + p[0] + " mask=" + p[1] + " gateway=" + (gw ?? "none")) != 0)
                        return "Windows refused to restore the primary address.";
                    foreach (var extra in addrs.Skip(1))
                    {
                        var q = extra.Split('/');
                        if (Netsh("interface ipv4 add address name=" + idx + " address=" + q[0] + " mask=" + q[1]) != 0)
                            return "Couldn't restore address " + q[0] + ". The backup was kept.";
                    }
                    foreach (var line in lines.Where(l => l.StartsWith("gw=")).Skip(1))
                    {
                        var gateway = line.Substring(3);
                        // An earlier restore attempt may have added this route already, and "add" fails on a duplicate.
                        Netsh("interface ipv4 delete route prefix=0.0.0.0/0 interface=" + idx + " nexthop=" + gateway);
                        if (Netsh("interface ipv4 add route prefix=0.0.0.0/0 interface=" + idx + " nexthop=" + gateway) != 0)
                            return "Couldn't restore gateway " + gateway + ". The backup was kept.";
                    }
                }
                if (change != null)
                {
                    var after = AdapterInfo.Refresh(id);
                    if (after == null || !SameSettings(lines, after)) return "Windows hasn't confirmed the previous Ethernet settings.";
                }
                // A second Connect reuses the original backup. Leave it for Restore or exit.
                if (file != null) File.Delete(file);
                RefreshPending();
                if (id == appliedId) { AppliedIp = null; AppliedFor = null; appliedId = null; }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static bool WaitForAddress(string adapterId, string ip, int ms)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < ms)
            {
                var a = AdapterInfo.Refresh(adapterId);
                if (a != null && a.Addrs.Any(k => k.Key == ip)) return true;
                Thread.Sleep(300);
            }
            return false;
        }

        public static bool Ping(string ip)
        {
            try { using (var p = new System.Net.NetworkInformation.Ping()) for (int i = 0; i < 4; i++) { if (p.Send(ip, 1000).Status == IPStatus.Success) return true; } }
            catch { }
            return false;
        }

        // The device's web page address. Most devices answer on http:// and send the browser on
        // to https:// themselves. Newer firmware may serve https:// only, with port 80 closed.
        // Opening http:// first avoids a certificate warning when the device doesn't need https://.
        public static string WebAddress(string ip)
        {
            if (!PortOpen(ip, 80) && PortOpen(ip, 443)) return "https://" + ip;
            return "http://" + ip;
        }

        static bool PortOpen(string ip, int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect(ip, port, null, null);
                    using (ar.AsyncWaitHandle)
                    {
                        if (!ar.AsyncWaitHandle.WaitOne(1500)) return false;
                        client.EndConnect(ar);
                        return client.Connected;
                    }
                }
            }
            catch { return false; }   // the device refused the connection
        }
    }
}
