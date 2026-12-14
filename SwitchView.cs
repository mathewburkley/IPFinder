using System;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IPFinder
{
    partial class MainForm
    {
        readonly FlatButton deviceTab = new FlatButton("Device", FlatButton.Kind.Primary);
        readonly FlatButton switchTab = new FlatButton("Switch", FlatButton.Kind.Subtle);
        readonly Panel card = new Panel { BackColor = Theme.Card, Visible = false };
        readonly Label heading = SwitchLabel(14, Theme.W.Bold);
        readonly Label nameLine = SwitchLabel(19, Theme.W.Bold);
        readonly Label portLine = SwitchLabel(24, Theme.W.Bold);
        readonly Label hint = SwitchLabel(11, Theme.W.Regular);
        readonly FlatButton find = new FlatButton("Find switch", FlatButton.Kind.Primary);
        readonly FlatButton blink = new FlatButton("Try blinking port", FlatButton.Kind.Secondary);
        readonly FlatButton copy = new FlatButton("Copy switch info", FlatButton.Kind.Secondary);
        readonly FlatButton more = new FlatButton("More details", FlatButton.Kind.Subtle);
        readonly TextBox details = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Ink, Font = Theme.F(10) };

        bool switchMode, expanded, searched, failed, blinking, showSteps;
        string cableId;
        SwitchInfo result;
        Task<SwitchInfo> search;
        CancellationTokenSource cancel;
        readonly Stopwatch elapsed = new Stopwatch();
        UdpClient senderSocket;

        // The how-to steps shown before a search, like the Device tab's.
        static readonly string[] SwitchSteps = {
            "Unplug the device and plug the drop into your laptop.",
            "Press Find switch. It listens for up to two minutes.",
            "Nothing found? Press Try blinking port and watch the switch lights."
        };
        const string SwitchNote = "Works with managed switches that share their name (LLDP or CDP). " +
            "It doesn't test PoE or the cable itself.";

        static Label SwitchLabel(float size, Theme.W weight)
        {
            return new Label { Font = Theme.F(size, weight), ForeColor = Theme.Ink, AutoEllipsis = true, UseMnemonic = false };
        }

        void SetupSwitch()
        {
            Controls.AddRange(new Control[] { deviceTab, switchTab, card });
            card.Controls.AddRange(new Control[] { heading, nameLine, portLine, hint, details, more, find, copy, blink });
            card.Paint += (s,e) => DrawSwitchSteps(e.Graphics);
            deviceTab.Click += (s,e) => SelectMode(false);
            switchTab.Click += (s,e) => SelectMode(true);
            find.Click += (s,e) => FindSwitch();
            more.Click += (s,e) => { expanded = !expanded; UpdateAll(); };
            blink.Click += (s,e) => { if (blinking) StopBlink(); else StartBlink(); UpdateAll(); };
            copy.Click += (s,e) => {
                try { Clipboard.SetText(result.Details()); ShowToast("Switch info copied", false); }
                catch { ShowToast("Couldn't copy switch info", true); }
            };
        }

        void SelectMode(bool useSwitch)
        {
            if (switchMode == useSwitch) return;
            if (busyConnecting || scanner.Running || search != null || state == ScanState.Scanning)
            {
                ShowToast("Finish or stop the scan first.", true);
                return;
            }
            StopBlink();
            switchMode = useSwitch;
            deviceTab.Style = useSwitch ? FlatButton.Kind.Subtle : FlatButton.Kind.Primary;
            switchTab.Style = useSwitch ? FlatButton.Kind.Primary : FlatButton.Kind.Subtle;
            deviceTab.Invalidate();
            switchTab.Invalidate();
            hero.Visible = !useSwitch;
            card.Visible = useSwitch;
            cableId = null;
            RefreshAdapters();
            UpdateAll();
        }

        void FindSwitch()
        {
            if (search != null) { cancel.Cancel(); UpdateAll(); return; }
            RefreshAdapters();
            var a = Current;
            if (a == null || !a.Up || blinking || scanner.Running) return;
            cableId = a.Id;
            result = null;
            expanded = failed = searched = false;
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            elapsed.Restart();
            search = Task.Run(() => Listen(a, token));
            UpdateAll();
        }

        SwitchInfo Listen(AdapterInfo a, CancellationToken token)
        {
            if (demo)
            {
                token.WaitHandle.WaitOne(1600);
                return new SwitchInfo { Name = "IDF-03-SW02", Port = "Gi1/0/24", Model = "Cisco Catalyst 9200L",
                    Mac = "00:11:22:33:44:55", Ip = "192.0.2.15", Protocol = "LLDP", Vlan = "120", IsBridge = true };
            }
            var pm = new Pktmon(a);
            try
            {
                pm.Prepare();
                var timer = Stopwatch.StartNew();
                SwitchInfo neighbour = null;
                // Listen in 20-second chunks for about two minutes. Each chunk ends with a short
                // gap while the capture is saved, so fewer, longer chunks miss fewer announcements.
                // (Cisco CDP is sent about once a minute, LLDP about every 30 seconds.)
                while (!token.IsCancellationRequested && timer.Elapsed.TotalSeconds < 120)
                {
                    var frames = pm.Cycle(20000, () => token.IsCancellationRequested, true);
                    if (frames == null) throw new InvalidOperationException("Cannot capture on selected adapter");
                    foreach (var frame in frames)
                    {
                        var info = SwitchInfo.Parse(frame, a.Mac);
                        if (info == null) continue;
                        if (info.IsBridge) return info;
                        neighbour = info;
                    }
                }
                return neighbour;
            }
            finally { pm.Cleanup(); }
        }

        void UpdateSwitch(AdapterInfo a)
        {
            bool up = a != null && a.Up;
            if (!up || cableId != a.Id)
            {
                cancel?.Cancel();
                StopBlink();
                result = null;
                searched = failed = expanded = false;
                cableId = a?.Id;
            }
            if (search != null && search.IsCompleted)
            {
                if (search.IsFaulted) Log.Write("Switch capture: " + search.Exception.GetBaseException().Message);
                if (!cancel.IsCancellationRequested)
                {
                    failed = search.IsFaulted;
                    if (!failed) { result = search.Result; searched = true; }
                }
                cancel.Dispose();
                cancel = null;
                search = null;
            }

            bool looking = search != null, found = result != null;
            string speed = up && a.Speed > 0 && a.Speed < 1000000000000L ?
                "  ·  " + (a.Speed / 1000000) + " Mbps" : "";
            bar.Btn.Visible = false;
            bar.Spinning = looking;
            bar.Line1 = up ? "Ethernet connected" + speed : "Cable disconnected";
            bar.DotColor = !up ? Theme.Error : searched && !found ? Theme.Unidentified : Theme.Live;
            heading.ForeColor = !up || failed ? Theme.Error : found && result.IsBridge ? Theme.Live :
                searched ? Theme.Unidentified : Theme.Ink;
            heading.Text = !up ? "Cable disconnected" : blinking ? "Trying to blink port" :
                looking ? (cancel.IsCancellationRequested ? "Stopping…" : "Listening for a switch…") :
                failed ? "Couldn't listen on this adapter" : found ? (result.IsBridge ? "Switch found" : "Network neighbour found") :
                searched ? "Switch unidentified" : "Plug into the drop";
            nameLine.Text = found ? result.Name ?? result.Mac ?? result.Source : "";
            portLine.Text = blinking ? TimeSpan.FromSeconds(Math.Max(0, 300 - (int)elapsed.Elapsed.TotalSeconds)).ToString(@"mm\:ss") :
                found ? "Port " + (result.Port ?? "unknown") : "";
            hint.Text = blinking ? "Look for a pulsing activity light. Other ports may flash too. Some switches won’t show it." :
                looking ? "This can take about two minutes. Keep the cable connected." :
                failed ? "Check the selected Ethernet adapter and administrator access, then try again." :
                found ? (result.IsBridge ? result.Model ?? result.Description ?? Vendors.Lookup(result.Mac ?? result.Source)
                    : "This device did not confirm it is a switch.") :
                searched ? "This may be an unmanaged switch, or switch discovery may be turned off." : "";

            // Nothing to show yet (or no cable): show the steps instead of the empty name/port lines.
            bool steps = !blinking && !looking && !failed && !found && !searched;
            if (steps != showSteps) { showSteps = steps; card.Invalidate(); }
            nameLine.Visible = portLine.Visible = !steps;
            find.Text = looking ? "Stop" : searched || failed ? "Scan again" : "Find switch";
            find.Enabled = looking ? !cancel.IsCancellationRequested : up;
            find.Visible = !blinking;
            more.Visible = copy.Visible = found && !blinking;
            more.Text = expanded ? "Hide details" : "More details";
            details.Visible = found && expanded && !blinking;
            if (details.Visible && details.Tag != result)
            {
                details.Text = result.Details();
                details.Tag = result;
            }
            blink.Visible = up && !looking;
            blink.Text = blinking ? "Stop blinking" : "Try blinking port";
            blink.Style = blinking ? FlatButton.Kind.Primary : FlatButton.Kind.Secondary;
        }

        void PlaceSwitchControls()
        {
            int x = Theme.S(18), w = card.Width - 2*x, bottom = card.Height - x;
            int row = Theme.S(48), gap = Theme.S(8);
            heading.SetBounds(x, x, w, Theme.S(32));
            nameLine.SetBounds(x, Theme.S(54), w, Theme.S(38));
            portLine.SetBounds(x, Theme.S(94), w, Theme.S(48));
            blink.SetBounds(x, bottom-row, w, row);
            int y = bottom-row-gap-row;
            find.SetBounds(x, y, copy.Visible ? (w-gap)/2 : w, row);
            copy.SetBounds(find.Right+gap, y, (w-gap)/2, row);
            more.SetBounds(x, Theme.S(145), w, Theme.S(38));
            int start = more.Visible ? more.Bottom+gap : result != null || blinking ? portLine.Bottom : nameLine.Top;
            hint.Visible = !details.Visible && !showSteps;
            hint.Bounds = details.Bounds = new Rectangle(x, start, w, Math.Max(0, y-gap-start));
        }

        // Draws the numbered steps and the capability note, the same way the Device tab does.
        void DrawSwitchSteps(Graphics g)
        {
            if (!showSteps) return;
            Gfx.Hq(g);
            int x = Theme.S(18), w = card.Width - 2*x, y = nameLine.Top;
            float dot = Theme.S(24);
            for (int i = 0; i < SwitchSteps.Length; i++)
            {
                Gfx.FillRound(g, Theme.Subtle, new RectangleF(x, y, dot, dot), dot/2);
                Gfx.TextCenter(g, (i+1).ToString(), Theme.F(9f, Theme.W.Bold), Theme.Ink, new Rectangle(x, y, (int)dot, (int)dot));
                int h = Gfx.Wrap(g, SwitchSteps[i], Theme.F(10f), Theme.Muted, x + Theme.S(36), y + Theme.S(2), w - Theme.S(36));
                y += Math.Max((int)dot, h) + Theme.S(12);
            }
            Gfx.Wrap(g, SwitchNote, Theme.F(9f), Theme.Muted, x, y + Theme.S(6), w);
        }

        // A short burst of local multicast every two seconds. Never toggle the adapter.
        void StartBlink()
        {
            RefreshAdapters();
            var a = Current;
            if (a == null || !a.Up || search != null || cableId != a.Id) return;

            try
            {
                if (!demo && a.Ipv4 == null)
                {
                    // IPv6 link-local normally works even while Windows waits for DHCP.
                    if (a.LinkLocal == null) { ShowToast("Waiting for a local address. Try again shortly.", true); return; }
                    senderSocket = new UdpClient(new IPEndPoint(a.LinkLocal, 0));
                    var group = IPAddress.Parse("ff12::4242");
                    group.ScopeId = a.LinkLocal.ScopeId;
                    senderSocket.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface, (int)group.ScopeId);
                    senderSocket.Connect(new IPEndPoint(group, 49152));
                }
                else if (!demo)
                {
                    var ip = IPAddress.Parse(a.Ipv4);
                    senderSocket = new UdpClient(new IPEndPoint(ip, 0));
                    senderSocket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
                    senderSocket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                    senderSocket.Connect("239.255.42.99", 49152);
                }
                blinking = true;
                elapsed.Restart();
            }
            catch (SocketException) { BlinkError(); }
        }

        readonly byte[] pulseData = new byte[64];
        void Pulse()
        {
            if (elapsed.Elapsed.TotalMinutes >= 5) { StopBlink(); return; }
            if (demo || elapsed.ElapsedMilliseconds % 2000 >= 600) return;
            try { senderSocket.Send(pulseData, pulseData.Length); }
            catch (SocketException) { BlinkError(); }
        }

        void BlinkError()
        {
            StopBlink();
            ShowToast("Couldn't send activity on this adapter.", true);
        }

        void StopBlink()
        {
            blinking = false;
            senderSocket?.Close();
            senderSocket = null;
        }
    }
}
