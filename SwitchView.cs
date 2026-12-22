using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IPFinder
{
    partial class MainForm
    {
        readonly FlatButton deviceTab = new FlatButton("Discover devices", FlatButton.Kind.ActiveTab, "\uE721");
        readonly FlatButton switchTab = new FlatButton("Trace switch port", FlatButton.Kind.Tab, "\uE7F4");
        readonly Panel card = new Panel { Visible = false };
        readonly Surface portPanel = new Surface(), announcement = new Surface(), activity = new Surface();
        readonly Label heading = Caption(11, Theme.W.Semibold), nameLine = Caption(17, Theme.W.Bold);
        readonly Label portLine = Caption(), hint = Caption(10.5f);
        readonly Label announcementTitle = Caption(13, Theme.W.Semibold), activityTitle = Caption(13, Theme.W.Semibold);
        readonly Label activityInfo = Caption(10), switchNote = Caption(9.5f);
        readonly FlatButton find = new FlatButton("Find switch", FlatButton.Kind.Primary, "\uE72C") { Visible = false };
        readonly FlatButton blink = new FlatButton("Blink port light", FlatButton.Kind.Secondary, "\uE9D9");
        readonly FlatButton copy = new FlatButton("Copy switch info", FlatButton.Kind.Secondary, "\uE8C8");
        readonly FlatButton more = new FlatButton("More details", FlatButton.Kind.Secondary) { Chevron = true };
        readonly TextBox details = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Ink, Font = Theme.F(10) };

        bool switchMode, expanded, searched, failed;
        string cableId;
        SwitchInfo result;
        Task<SwitchInfo> search;
        CancellationTokenSource cancel;
        readonly Stopwatch elapsed = new Stopwatch();
        Task<string> blinkTask;
        volatile bool stopBlink;
        bool blinking => blinkTask != null;

        const string SwitchSteps =
            "1. Unplug the device and connect the drop to your laptop.\n\n" +
            "2. Press Find switch. It listens for up to two minutes.\n\n" +
            "3. Nothing found? Blink the port light and watch the switch.";

        void SetupSwitch()
        {
            Controls.AddRange(new Control[] { deviceTab, switchTab, card, find });
            card.Controls.AddRange(new Control[] { portPanel, announcement, activity, switchNote });
            portPanel.Controls.AddRange(new Control[] { heading, portLine, nameLine, hint, more, copy });
            announcement.Controls.AddRange(new Control[] { announcementTitle, details });
            activity.Controls.AddRange(new Control[] { activityTitle, activityInfo, blink });
            announcementTitle.Text = "Switch announcement";
            activityTitle.Text = "Port activity light";
            switchNote.Text = "Switch identification requires LLDP or CDP on a managed switch. IP Finder cannot test PoE or cable wiring.";
            announcement.Paint += (s, e) => DrawAnnouncement(e.Graphics);
            deviceTab.Click += (s,e) => SelectMode(false);
            switchTab.Click += (s,e) => SelectMode(true);
            find.Click += (s,e) => FindSwitch();
            more.Click += (s,e) => { expanded = !expanded; UpdateAll(); };
            blink.Click += (s,e) => { if (blinking) StopBlink(); else StartBlink(); UpdateAll(); };
            copy.Click += (s,e) => CopyText(result?.Details(), "Switch info");
        }

        void SelectMode(bool useSwitch)
        {
            if (switchMode == useSwitch) return;
            if (busyConnecting || scanner.Running || search != null || state == ScanState.Scanning)
            {
                ShowToast("Finish or stop the scan first.", true);
                return;
            }
            if (blinking) { ShowToast("Stop blinking first.", true); return; }
            switchMode = useSwitch;
            deviceTab.Style = useSwitch ? FlatButton.Kind.Tab : FlatButton.Kind.ActiveTab;
            switchTab.Style = useSwitch ? FlatButton.Kind.ActiveTab : FlatButton.Kind.Tab;
            searchBox.Visible = export.Visible = scanStatus.Visible = results.Visible = inspector.Visible = scan.Visible = !useSwitch;
            card.Visible = find.Visible = useSwitch;
            toast.Visible = false;
            cableId = null;
            RefreshAdapters();
            DoLayout();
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
                    var frames = pm.Cycle(20000, () => token.IsCancellationRequested);
                    if (token.IsCancellationRequested) return null;
                    if (frames == null) throw new InvalidOperationException("Cannot capture on selected adapter");
                    foreach (var frame in frames)
                    {
                        var info = SwitchInfo.Parse(frame, a.Mac);
                        if (info == null) continue;
                        if (info.IsBridge) return info;
                        neighbour = info;
                    }
                }
                // Don't blame the switch if we never heard our own adapter.
                if (neighbour == null && !pm.AdapterSeen) throw new InvalidOperationException("Selected adapter not found in the capture");
                return neighbour;
            }
            finally { pm.Cleanup(); }
        }

        void UpdateSwitch(AdapterInfo a)
        {
            if (blinking && blinkTask.IsCompleted)
            {
                string problem = blinkTask.IsFaulted ? blinkTask.Exception.GetBaseException().Message : blinkTask.Result;
                blinkTask = null;
                RefreshAdapters();
                a = Current;
                if (problem != null) { Log.Write("Blink: " + problem); ShowToast(problem, true); }
                if (closeRequested) { BeginInvoke(new Action(Close)); return; }
            }
            bool up = a != null && a.Up;
            // The link drops on purpose while blinking, so that doesn't mean the cable was moved.
            if (!blinking && (!up || cableId != a.Id))
            {
                cancel?.Cancel();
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
            heading.ForeColor = !up || failed ? Theme.Error : found && result.IsBridge ? Theme.Live :
                searched ? Theme.Unidentified : Theme.Ink;
            heading.Text = !up ? "Cable disconnected" :
                looking ? (cancel.IsCancellationRequested ? "Stopping…" : "Listening for a switch…") :
                failed ? "Couldn't listen on this adapter" :
                found ? (result.IsBridge ? "●  Switch found via " : "Network neighbour found via ") + result.Protocol :
                searched ? "Switch unidentified" : "Plug into the drop";
            nameLine.Text = found ? result.Name ?? result.Mac ?? result.Source : "";
            portLine.Text = found ? result.Port ?? "Port unknown" : "";
            hint.Text = looking ? "This can take about two minutes. Keep the cable connected." :
                failed ? "Check the selected Ethernet adapter and administrator access, then try again." :
                found ? (result.IsBridge ? result.Model ?? result.Description ?? Vendors.Lookup(result.Mac ?? result.Source)
                    : "This device did not confirm it is a switch.") :
                searched ? "This may be an unmanaged switch, or switch discovery may be turned off." : SwitchSteps;

            find.Text = looking ? "Stop" : searched || failed ? "Scan again" : "Find switch";
            find.Enabled = looking ? !cancel.IsCancellationRequested : up && !blinking;
            find.Style = looking ? FlatButton.Kind.Secondary : FlatButton.Kind.Primary;
            find.Symbol = looking ? "\uE71A" : "\uE72C";
            nameLine.Visible = portLine.Visible = more.Visible = copy.Visible = found;
            more.Text = expanded ? "Hide details" : "More details";
            details.Visible = found && expanded;
            announcementTitle.Text = details.Visible ? "Switch details" : "Switch announcement";
            if (details.Tag != result)
            {
                details.Text = result?.Details() ?? "";
                details.Tag = result;
                announcement.Invalidate();
            }
            blink.Enabled = blinking ? !stopBlink : up && !looking;
            blink.Text = !blinking ? "Blink port light" : stopBlink ? "Stopping…" : "Stop blinking";
            blink.Style = blinking ? FlatButton.Kind.Primary : FlatButton.Kind.Secondary;
            activityTitle.Text = blinking ? "Blinking port light    " +
                TimeSpan.FromSeconds(Math.Max(0, BlinkSeconds - (int)elapsed.Elapsed.TotalSeconds)).ToString(@"mm\:ss") : "Port activity light";
            activityInfo.Text = blinking ? "Look for the one port whose light goes fully off, then comes back, about every ten seconds." :
                "Restarts your laptop’s Ethernet about every ten seconds for a minute, so its port light goes off and on.";
            PlaceSwitchControls();
        }

        void ApplySwitchTheme()
        {
            card.BackColor = Theme.Bg;
            portPanel.BackColor = announcement.BackColor = activity.BackColor = details.BackColor = Theme.Card;
            nameLine.ForeColor = announcementTitle.ForeColor = activityTitle.ForeColor = details.ForeColor = Theme.Ink;
            hint.ForeColor = switchNote.ForeColor = activityInfo.ForeColor = Theme.Muted;
            portLine.ForeColor = Theme.Accent;
        }

        void PlaceSwitchControls()
        {
            bool compact = card.Height < Theme.S(400) || card.Width < Theme.S(850);
            int gap = Theme.S(compact ? 9 : 18), x = Theme.S(compact ? 12 : 24);
            int w = card.Width, noteH = Theme.S(compact ? 34 : 27);
            switchNote.SetBounds(0, card.Height - noteH, w, noteH);
            int activityH = Theme.S(compact ? 78 : 114);
            activity.SetBounds(0, switchNote.Top - gap - activityH, w, activityH);
            int left = (w - gap) * 56 / 100;
            portPanel.SetBounds(0, 0, left, activity.Top - gap);
            announcement.SetBounds(left + gap, 0, w - gap - left, portPanel.Height);
            int row = Theme.S(compact ? 32 : 38);
            int inner = left - 2*x;
            int labelH = Theme.S(compact ? 23 : 31);
            heading.SetBounds(x, x, inner, labelH);
            copy.SetBounds(x, portPanel.Height - x - row, Theme.S(164), row);
            more.SetBounds(copy.Right + gap, copy.Top, Theme.S(137), row);
            if (result == null)
            {
                hint.SetBounds(x, heading.Bottom, inner, portPanel.Height - x - heading.Bottom);
            }
            else
            {
                int room = copy.Top - heading.Bottom;
                int bigH = Math.Min(Theme.S(89), room * 47 / 100);
                int nameH = Math.Min(Theme.S(43), room * 28 / 100);
                int extra = Math.Max(0, room - bigH - nameH - Theme.S(43));
                portLine.SetBounds(x, heading.Bottom + extra / 3, inner, bigH);
                nameLine.SetBounds(x, portLine.Bottom, inner, nameH);
                hint.SetBounds(x, nameLine.Bottom, inner, Math.Min(Theme.S(43), copy.Top - nameLine.Bottom));
                // Long interface names need smaller type. The full text is also in More details.
                float pt = compact ? 22 : 36;
                while (pt > 11 && (Gfx.Measure(portLine.Text, Theme.F(pt, monospace: true)).Width > inner - Theme.S(10) ||
                                    Theme.F(pt, monospace: true).Height > bigH)) pt -= 2;
                portLine.Font = Theme.F(pt, monospace: true);
                nameLine.Font = Theme.F(compact ? 12 : 17, Theme.W.Bold);
            }
            hint.Font = Theme.F(compact ? 9.5f : 10.5f);
            announcementTitle.SetBounds(x, x, announcement.Width - 2*x, labelH);
            details.SetBounds(x, announcementTitle.Bottom + Theme.S(6), announcementTitle.Width,
                announcement.Height - announcementTitle.Bottom - x - Theme.S(6));
            blink.SetBounds(w - x - Theme.S(173), (activityH - row) / 2, Theme.S(173), row);
            activityTitle.SetBounds(x, compact ? Theme.S(5) : x, blink.Left - 2*x, labelH);
            activityInfo.SetBounds(x, activityTitle.Bottom, activityTitle.Width, activityH - activityTitle.Bottom - Theme.S(6));
        }

        void DrawAnnouncement(Graphics g)
        {
            if (details.Visible) return;
            string[] labels = { "Protocol", "Advertised VLAN", "Management IP", result?.Mac == null && result?.Source != null ? "Source MAC" : "Chassis MAC" };
            string[] values = { result?.Protocol, result?.Vlan, result?.Ip, result?.Mac ?? result?.Source };
            int x = details.Left, w = details.Width;
            int h = Math.Min(Theme.S(54), details.Height / labels.Length);
            using (var pen = new Pen(Theme.Border))
            {
                for (int i = 0; i < labels.Length; i++)
                {
                    int y = details.Top + i*h;
                    var rect = new Rectangle(x, y, w, h);
                    Gfx.Text(g, labels[i], Theme.F(9.5f), Theme.Muted, rect, TextFormatFlags.VerticalCenter);
                    Gfx.Text(g, values[i] ?? "—", Theme.F(9.5f, monospace: i >= 2), Theme.Ink, rect,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    g.DrawLine(pen, x, y+h, x+w, y+h);
                }
            }
        }

        // Restarts the laptop's Ethernet adapter about every ten seconds, so the light on its switch port
        // goes dark and comes back. Cisco switches shut a port after five drops in ten seconds, so keep it slow.
        const int BlinkSeconds = 60;

        void StartBlink()
        {
            RefreshAdapters();
            var a = Current;
            if (a == null || !a.Up || search != null || cableId != a.Id) return;
            if (NetConfig.Pending) { ShowToast("Press Restore first, so the laptop has its own network settings back.", true); return; }
            string warning = "IP Finder will restart your laptop's Ethernet adapter about every ten seconds for up to a minute. " +
                "The light on its switch port should go off and come back on each time.\n\n" +
                "Anything using this adapter (" + a.Name + ") will disconnect while it runs. Your IP settings stay the same.";
            if (SystemInformation.TerminalServerSession)
                warning += "\n\nYou're using this laptop over Remote Desktop. You may lose this session until blinking stops.";
            if (MessageBox.Show(this, warning, "Blink port light", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                                MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            stopBlink = false;
            elapsed.Restart();
            blinkTask = Task.Run(() => BlinkLink(a));
        }

        // Runs in the background. Returns a message for the user if something went wrong, otherwise null.
        string BlinkLink(AdapterInfo a)
        {
            var timer = Stopwatch.StartNew();
            Func<bool> done = () => stopBlink || timer.Elapsed.TotalSeconds >= BlinkSeconds;
            if (demo) { while (!done()) Thread.Sleep(100); return null; }

            // Settings may have changed while the confirmation was open.
            a = AdapterInfo.Refresh(a.Id);
            if (a == null || a.Index < 0 || !a.Up) return "Check the adapter and cable before blinking.";
            var hardware = AdapterPower.InstanceId(a.Id);
            if (hardware == null) return "Windows can't restart this adapter.";
            NetConfig.Save(a, restarting: true);
            string problem = null;
            try
            {
                while (problem == null && !done())
                {
                    bool restarted = AdapterPower.Restart(hardware);
                    // Never go round again until the adapter is back.
                    if (!AdapterPower.TurnOn(a.Id)) problem = "Windows hasn't started the adapter again. Restart the laptop to bring it back.";
                    else if (!restarted) problem = "Windows couldn't restart this adapter, so the port light can't be blinked.";
                    else if (!AdapterPower.WaitFor(a.Id, true, 15000, () => closeRequested) && !closeRequested) problem = "The link didn't come back. Check the cable.";
                    var lit = Stopwatch.StartNew();
                    while (problem == null && !done() && lit.ElapsedMilliseconds < 5000) Thread.Sleep(100);
                }
            }
            finally
            {
                // Checks the settings are the original ones, puts back any that aren't, then removes the backup.
                var err = NetConfig.Restore();
                if (err != null && problem == null) problem = err;
            }
            return problem;
        }

        void StopBlink() { stopBlink = true; }
    }
}
