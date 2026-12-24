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
        readonly FlatButton deviceTab = new FlatButton("Device Discovery", FlatButton.Kind.ActiveTab, "\uE721");
        readonly FlatButton switchTab = new FlatButton("Port Locator", FlatButton.Kind.Tab) { DrawIcon = Gfx.NetworkIcon };
        readonly Panel card = new Panel { Visible = false };
        readonly Surface portPanel = new Surface(), announcement = new Surface(), activity = new Surface();
        readonly Label heading = Caption(11, Theme.W.Semibold), hint = Caption(10.5f);
        readonly Label nameCaption = Caption(), portCaption = Caption(), nameLine = Caption(), portLine = Caption();
        readonly Label announcementTitle = Caption(13, Theme.W.Semibold), activityTitle = Caption(13, Theme.W.Semibold);
        readonly Label activityInfo = Caption(10), switchNote = Caption(9.5f);
        const string FindSwitchLabel = "Find Switch";
        readonly FlatButton find = new FlatButton(FindSwitchLabel, FlatButton.Kind.Primary, "\uE72C") { Visible = false };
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
            "1. Connect the Ethernet cable you want to trace to your laptop.\n\n" +
            "2. Select your Ethernet adapter and click " + FindSwitchLabel + ". Discovery may take up to two minutes.\n\n" +
            "3. If no switch is detected, use Blink port light to locate the physical switch port.";

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int message, IntPtr w, IntPtr l);

        void SetupSwitch()
        {
            Controls.AddRange(new Control[] { deviceTab, switchTab, card, find });
            card.Controls.AddRange(new Control[] { portPanel, announcement, activity, switchNote });
            portPanel.Controls.AddRange(new Control[] { heading, hint, nameCaption, nameLine, portCaption, portLine, more, copy });
            announcement.Controls.AddRange(new Control[] { announcementTitle, details });
            activity.Controls.AddRange(new Control[] { activityTitle, activityInfo, blink });
            activityInfo.Text = "Identify the physical switch port by cycling your laptop's Ethernet connection for up to one minute. " +
                "Watch for the corresponding link LED to turn off and on. IP Finder waits five seconds after the link returns before repeating.";
            switchNote.Text = "Automatic switch identification requires a managed switch with LLDP or CDP enabled. " +
                "Unmanaged switches are not supported for automatic identification.\n" +
                "IP Finder does not verify PoE delivery, cable wiring, or cable integrity.";
            Theme.ThemeScrollBarWhenCreated(details);
            // A text box scrolls by lines: 0xCE asks for the first line shown, 0xB6 moves by a number of lines.
            new ScrollStrip(details, line => SendMessage(details.Handle, 0xB6, IntPtr.Zero, (IntPtr)(line - (int)SendMessage(details.Handle, 0xCE, IntPtr.Zero, IntPtr.Zero))));
            announcement.Paint += (s, e) => DrawAnnouncement(e.Graphics);
            deviceTab.Click += (s,e) => SelectMode(false);
            switchTab.Click += (s,e) => SelectMode(true);
            find.Click += (s,e) => FindSwitch();
            more.Click += (s,e) => { expanded = !expanded; UpdateAll(); };
            blink.Click += (s,e) => { if (blinking) StopBlink(); else StartBlink(); UpdateAll(); };
            copy.Click += (s,e) => CopyText(result?.Details(), result?.IsBridge == false ? "Device info" : "Switch info");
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
            if (a == null || !a.Up || a.Wifi || blinking || scanner.Running) return;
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
            bool wifi = a != null && a.Wifi;
            bool up = a != null && a.Up && !wifi;   // tracing a port needs a cable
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

            bool looking = search != null, found = result != null, neighbour = found && !result.IsBridge;
            bool disconnected = !up && !blinking;
            heading.ForeColor = disconnected || failed ? Theme.Error : found && result.IsBridge ? Theme.Live :
                  searched ? Theme.Warning : Theme.Ink;
            heading.Text = wifi ? "Port Locator needs a cable" :
                disconnected ? "No Ethernet connection" :
                looking ? (cancel.IsCancellationRequested ? "Stopping…" : "Listening for a switch…") :
                failed ? "Couldn't listen on this adapter" :
                neighbour ? "Neighbour found · Switch unconfirmed" :
                found ? "●  Switch identified" :
                searched ? "Switch unidentified" : "Switch Discovery";
            nameCaption.Text = neighbour ? "Device name" : "Switch name";
            portCaption.Text = neighbour ? "Port" : "Connected port";
            hint.Visible = !found;
            if (looking) hint.Text = "This can take about two minutes. Keep the cable connected.";
            else if (failed) hint.Text = "Check the selected Ethernet adapter and administrator access, then try again.";
            else if (searched && !found) hint.Text = "This may be an unmanaged switch, or switch discovery may be turned off. " +
                "Use Blink port light to locate the physical port.";

            find.Text = looking ? "Stop" : searched || failed ? "Scan again" : FindSwitchLabel;
            find.Enabled = looking ? !cancel.IsCancellationRequested : up && !blinking;
            find.Style = looking ? FlatButton.Kind.Secondary : FlatButton.Kind.Primary;
            find.Symbol = looking ? "\uE71A" : "\uE72C";
            nameCaption.Visible = portCaption.Visible = nameLine.Visible = portLine.Visible = found;
            more.Visible = copy.Visible = found;
            copy.Text = neighbour ? "Copy device info" : "Copy switch info";
            more.Text = expanded ? "Hide details" : "More details";
            details.Visible = found && expanded;
            announcementTitle.Text = (neighbour ? "Device" : "Switch") + (details.Visible ? " Details" : " Information");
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
                TimeSpan.FromSeconds(Math.Max(0, BlinkSeconds - (int)elapsed.Elapsed.TotalSeconds)).ToString(@"mm\:ss") : "Port Identification";
            PlaceSwitchControls();
        }

        void ApplySwitchTheme()
        {
            card.BackColor = Theme.Bg;
            portPanel.BackColor = announcement.BackColor = activity.BackColor = details.BackColor = Theme.Card;
            Theme.ApplyScrollBar(details);
            announcementTitle.ForeColor = activityTitle.ForeColor = details.ForeColor = Theme.Ink;
            nameCaption.ForeColor = portCaption.ForeColor = Theme.Muted;
            hint.ForeColor = switchNote.ForeColor = activityInfo.ForeColor = Theme.Muted;
        }

        void PlaceSwitchControls()
        {
            bool compact = card.Height < Theme.S(425) || card.Width < Theme.S(850);
            int gap = Theme.S(compact ? 8 : 16), x = Theme.S(compact ? 10 : 22);
            int row = Theme.S(compact ? 30 : 38), labelH = Theme.S(compact ? 23 : 30);
            int w = card.Width, noteH = switchNote.GetPreferredSize(new Size(w, 0)).Height;
            switchNote.SetBounds(0, card.Height - noteH, w, noteH);

            int blinkWidth = Theme.S(compact ? 154 : 173), padY = Theme.S(compact ? 5 : 17);
            int textWidth = w - 3*x - blinkWidth;
            activityTitle.Font = announcementTitle.Font = Theme.F(compact ? 11 : 13, Theme.W.Semibold);
            activityInfo.Font = Theme.F(compact ? 9.5f : 10);
            int textH = activityInfo.GetPreferredSize(new Size(textWidth, 0)).Height;
            int activityH = labelH + textH + 2 * padY;
            activity.SetBounds(0, switchNote.Top - gap - activityH, w, activityH);
            blink.SetBounds(w - x - blinkWidth, (activityH - row) / 2, blinkWidth, row);
            activityTitle.SetBounds(x, padY, textWidth, labelH);
            activityInfo.SetBounds(x, activityTitle.Bottom, textWidth, textH);

            int left = (w - gap) * 56 / 100;
            portPanel.SetBounds(0, 0, left, activity.Top - gap);
            announcement.SetBounds(left + gap, 0, w - gap - left, portPanel.Height);
            int inner = left - 2*x;
            heading.SetBounds(x, x, inner, labelH);
            copy.SetBounds(x, portPanel.Height - x - row, Theme.S(164), row);
            more.SetBounds(copy.Right + gap, copy.Top, Theme.S(137), row);
            if (result == null)
            {
                hint.SetBounds(x, heading.Bottom, inner, portPanel.Height - x - heading.Bottom);
                bool tight = hint.Height < Theme.S(128);
                hint.Font = Theme.F(tight ? 9 : compact || hint.Height < Theme.S(160) ? 9.5f : 10.5f);
                if (search == null && !failed && !searched)
                    hint.Text = tight ? SwitchSteps.Replace("\n\n", "\n") : SwitchSteps;
            }
            else
            {
                int room = copy.Top - heading.Bottom;
                // In short windows, put the label beside each value instead of above it.
                if (room < Theme.S(130))
                {
                    int labelW = Theme.S(116), h = room / 2;
                    nameCaption.SetBounds(x, heading.Bottom, labelW, h);
                    nameLine.SetBounds(x + labelW, nameCaption.Top, inner - labelW, h);
                    portCaption.SetBounds(x, nameLine.Bottom, labelW, h);
                    portLine.SetBounds(x + labelW, portCaption.Top, inner - labelW, h);
                }
                else
                {
                    int captionH = Theme.S(22), space = Theme.S(10);
                    int h = Math.Min(Theme.S(74), (room - space) / 2);
                    int y = heading.Bottom + (room - 2*h - space) / 2;
                    nameCaption.SetBounds(x, y, inner, captionH);
                    nameLine.SetBounds(x, nameCaption.Bottom, inner, h - captionH);
                    portCaption.SetBounds(x, nameLine.Bottom + space, inner, captionH);
                    portLine.SetBounds(x, portCaption.Bottom, inner, h - captionH);
                }
                ShowSwitchValue(nameLine, result.Name, false);
                ShowSwitchValue(portLine, result.Port, true);
            }
            announcementTitle.SetBounds(x, x, announcement.Width - 2*x, labelH);
            int top = announcementTitle.Bottom + Theme.S(4);
            details.SetBounds(x, top, announcementTitle.Width, announcement.Height - top - x);
        }

        // Long interface names need smaller type. The full text is also in More details.
        static void ShowSwitchValue(Label line, string value, bool port)
        {
            line.Text = value ?? "Not advertised";
            line.ForeColor = value == null ? Theme.Muted : port ? Theme.Accent : Theme.Ink;
            if (value == null) { line.Font = Theme.F(10.5f); return; }
            for (int pt = port ? 26 : 24; pt >= 10; pt--)
            {
                var font = Theme.F(pt, Theme.W.Bold, monospace: port);
                var size = Gfx.Measure(value, font);
                if (pt == 10 || (size.Height + Theme.S(4) <= line.Height && size.Width <= line.Width - Theme.S(12)))
                {
                    line.Font = font;
                    break;
                }
            }
        }

        void DrawAnnouncement(Graphics g)
        {
            if (details.Visible) return;
            string[] labels = { "Discovery protocol", "Advertised VLAN", "Management IP address",
                result?.IsBridge == false ? "Device MAC address" : "Switch MAC address" };
            string[] values = { result?.Protocol, result?.Vlan, result?.Ip, result?.Mac };
            int x = details.Left, w = details.Width;
            int h = Math.Min(Theme.S(54), details.Height / labels.Length);
            using (var pen = new Pen(Theme.Border))
            {
                for (int i = 0; i < labels.Length; i++)
                {
                    int y = details.Top + i*h;
                    int labelW = Gfx.Measure(labels[i], Theme.F(9.5f)).Width + Theme.S(8);
                    Gfx.Text(g, labels[i], Theme.F(9.5f), Theme.Muted, new Rectangle(x, y, labelW, h), TextFormatFlags.VerticalCenter);
                    Gfx.Text(g, values[i] ?? "—", Theme.F(9.5f, monospace: i >= 2), Theme.Ink, new Rectangle(x + labelW, y, w - labelW, h),
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    g.DrawLine(pen, x, y+h, x+w, y+h);
                }
            }
        }

        // Restart time varies. Wait five seconds after the link returns before the next restart.
        const int BlinkSeconds = 60;

        void StartBlink()
        {
            RefreshAdapters();
            var a = Current;
            if (a == null || !a.Up || a.Wifi || search != null || cableId != a.Id) return;
            if (NetConfig.Pending) { ShowToast("Press Restore first, so the laptop has its own network settings back.", true); return; }
            string warning = "IP Finder will restart your laptop's Ethernet adapter repeatedly for up to one minute. " +
                "It waits five seconds after the link returns before restarting again.\n\n" +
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
