using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace IPFinder
{
    // The grid shows a filtered view of the scanner's snapshot. It never edits that snapshot.
    class DeviceGrid : DataGridView
    {
        const int Tick = 0, Ip = 1, Maker = 2, Model = 3, Mac = 4, Status = 5;
        // Current row key -> the key the tech actually ticked. If we guessed a MAC from an
        // IP-only row, keep checking that IP in case a second MAC turns up later.
        readonly Dictionary<string, string> ticked = new Dictionary<string, string>();
        public bool NeedsRetick { get; private set; }
        public event Action TicksChanged;
        int sortBy = -1;
        bool descending, updating;
        string selectedKey;
        List<Device> devices = new List<Device>();
        string filter = "";

        public Device Selected { get; private set; }
        public event Action DeviceChanged;
        public event Action<string, string> CopyRequested;

        public DeviceGrid()
        {
            DoubleBuffered = true;
            AccessibleName = "Device Discovery";
            ReadOnly = true;
            AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = false;
            MultiSelect = RowHeadersVisible = EnableHeadersVisualStyles = false;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            BorderStyle = BorderStyle.None;
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = Theme.S(36);
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            Columns.Add(new DataGridViewTextBoxColumn {
                HeaderText = "", Width = Theme.S(40), Resizable = DataGridViewTriState.False,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable
            });
            AddColumn("IP address", 21, 124);
            AddColumn("Manufacturer", 17, 107);
            AddColumn("Model", 21, 108);
            AddColumn("MAC address", 23, 155);
            AddColumn("Status", 21, 134);
            Columns[Ip].DefaultCellStyle.Font = Columns[Mac].DefaultCellStyle.Font = Theme.F(10, monospace: true);
            Columns[Status].DefaultCellStyle.Padding = new Padding(Theme.S(21), 0, 0, 0);
            Columns[Status].DefaultCellStyle.Font = Theme.F(9);
            foreach (var bar in Controls.OfType<ScrollBar>()) Theme.ThemeScrollBarWhenCreated(bar);
            // Let the grid handle wheel notches in whole rows, just as it does over the cells.
            new ScrollStrip(VerticalScrollBar, ScrollToPixel) { HeaderHeight = ColumnHeadersHeight, Wheel = OnMouseWheel };
            ApplyTheme();
            Resize += (s, e) => FitColumns();
            ColumnHeaderMouseClick += (s, e) => {
                if (e.Button != MouseButtons.Left || e.ColumnIndex < 0) return;
                if (e.ColumnIndex == Tick) TickAllShown(); else SortOn(e.ColumnIndex);
            };
        }

        // The grid scrolls by whole rows, and every row is the same height.
        void ScrollToPixel(int y)
        {
            if (Rows.Count == 0) return;
            int height = Rows[0].Height;
            // Use the nearest row in either direction. At the bottom round up
            // so a partly visible last row comes fully into view.
            int bottom = VerticalScrollBar.Maximum - VerticalScrollBar.LargeChange + 1;
            int row = y >= bottom ? (y + height - 1) / height : (int)Math.Round((double)y / height);
            FirstDisplayedScrollingRowIndex = Math.Min(Rows.Count - 1, row);
        }

        void AddColumn(string title, float weight, int minWidth)
        {
            Columns.Add(new DataGridViewTextBoxColumn {
                HeaderText = title, FillWeight = weight, MinimumWidth = Theme.S(minWidth),
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
        }

        public void ApplyTheme()
        {
            BackgroundColor = Theme.Card;
            GridColor = Theme.Border;
            DefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Theme.Card, ForeColor = Theme.Ink, Font = Theme.F(9.5f),
                SelectionBackColor = Theme.Selection, SelectionForeColor = Theme.Ink,
                Padding = new Padding(Theme.S(8), 0, Theme.S(3), 0)
            };
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Theme.Subtle, ForeColor = Theme.Muted, Font = Theme.F(9, Theme.W.Semibold),
                SelectionBackColor = Theme.Subtle, SelectionForeColor = Theme.Ink,
                Alignment = DataGridViewContentAlignment.MiddleLeft, Padding = DefaultCellStyle.Padding
            };
            Columns[Ip].DefaultCellStyle.SelectionForeColor = Theme.Accent;
            Columns[Status].DefaultCellStyle.ForeColor = Theme.Muted;
            foreach (var bar in Controls.OfType<ScrollBar>()) Theme.ApplyScrollBar(bar);
        }

        // On narrow screens the same information fits on two lines per device.
        void FitColumns()
        {
            if (Width == 0) return;
            bool maker = Width >= Theme.S(730), mac = Width >= Theme.S(590);
            if (Columns[Maker].Visible == maker && Columns[Mac].Visible == mac) return;
            updating = true;
            if (CurrentCell != null) CurrentCell = Rows[CurrentCell.RowIndex].Cells[Ip];
            Columns[Ip].MinimumWidth = Theme.S(mac ? 124 : 140);
            Columns[Model].MinimumWidth = Theme.S(mac ? 108 : 84);   // fits the smallest window without scrolling sideways
            Columns[Maker].Visible = maker;
            Columns[Mac].Visible = mac;
            foreach (DataGridViewRow row in Rows) row.Height = RowHeight();
            updating = false;
            Invalidate();
        }

        int RowHeight() { return Theme.S(Columns[Maker].Visible ? 43 : 50); }
        public static string ModelOf(Device d) { return d.BestNames.FirstOrDefault() ?? "Unknown model"; }
        public static string MakerOf(Device d) { return string.IsNullOrEmpty(d.Vendor) ? "Unknown" : d.Vendor; }
        public static string StatusOf(Device d)
        {
            if (d.PrimaryIp == null) return d.Dhcp ? "Waiting for DHCP" : "No IP yet";
            if (d.SameIpAs.Count > 0) return "Duplicate IP";
            return U.IsLinkLocal(d.PrimaryIp) ? "Link-local" : "IP found";
        }

        static string ValueOf(Device d, int column)
        {
            switch (column)
            {
                case Model: return ModelOf(d);
                case Ip: return d.PrimaryIp;
                case Maker: return MakerOf(d);
                case Mac: return d.Mac;
                default: return StatusOf(d);
            }
        }

        static bool Matches(Device d, string query)
        {
            if (query.Length == 0) return true;
            string text = string.Join(" ", d.BestNames.Concat(d.IpSeen.Keys).Concat(new[] { MakerOf(d), d.Mac }));
            if (text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            var compact = query.Replace(":", "").Replace("-", "").Replace(".", "");
            return compact.Length >= 2 && d.Mac != null &&
                d.Mac.Replace(":", "").IndexOf(compact, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void SortOn(int column)
        {
            descending = sortBy == column && !descending;
            sortBy = column;
            foreach (DataGridViewColumn c in Columns)
                c.HeaderCell.SortGlyphDirection = c.Index != column ? SortOrder.None :
                    descending ? SortOrder.Descending : SortOrder.Ascending;
            RefreshRows(devices, filter);
        }

        // An IP-only reply can later merge into a row with a MAC. Follow it only
        // when that address now belongs to exactly one device.
        string Follow(string key)
        {
            if (key == null || !key.StartsWith("ip:")) return key;
            string ip = key.Substring(3);
            var matches = devices.Where(d => d.IpSeen.ContainsKey(ip)).Take(2).ToList();
            return matches.Count == 1 ? matches[0].Key : null;
        }

        public int TickCount => ticked.Count;

        // Include hidden ticks. Losing a tick during discovery must never mean "export all".
        public List<Device> ExportDevices()
        {
            if (NeedsRetick) return new List<Device>();
            return ticked.Count == 0 ? devices : devices.Where(d => ticked.ContainsKey(d.Key)).ToList();
        }

        List<string> ShownKeys() { return Rows.Cast<DataGridViewRow>().Select(r => ((Device)r.Tag).Key).ToList(); }

        void ToggleTick(Device d)
        {
            NeedsRetick = false;
            if (!ticked.Remove(d.Key)) ticked.Add(d.Key, d.Key);
            InvalidateColumn(Tick);
            TicksChanged?.Invoke();
        }

        // The heading's box ticks every row on screen, or clears them when they're all ticked already.
        void TickAllShown()
        {
            var shown = ShownKeys();
            if (shown.Count == 0) return;
            NeedsRetick = false;
            bool all = shown.All(ticked.ContainsKey);
            foreach (var key in shown) { if (all) ticked.Remove(key); else ticked[key] = key; }
            InvalidateColumn(Tick);
            TicksChanged?.Invoke();
        }

        // Space ticks or unticks the highlighted row, so the keyboard works too.
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None && Selected != null)
            {
                ToggleTick(Selected);
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        public void RefreshRows(List<Device> snapshot, string query)
        {
            devices = snapshot;
            filter = query.Trim();
            if (devices.Count == 0) { selectedKey = null; ticked.Clear(); NeedsRetick = false; }
            if (selectedKey == null && devices.Count > 0) selectedKey = devices[0].Key;
            selectedKey = Follow(selectedKey) ?? selectedKey;
            foreach (var tick in ticked.Where(t => t.Value.StartsWith("ip:")).ToList())
            {
                var next = Follow(tick.Value);
                if (next == tick.Key) continue;
                ticked.Remove(tick.Key);
                // Never transfer a tick from one MAC to another, even if the old IP disappeared.
                if (next == null || tick.Key != tick.Value) NeedsRetick = true;
                else if (!ticked.ContainsKey(next)) ticked.Add(next, tick.Value);
            }

            var visible = devices.Where(d => Matches(d, filter));
            if (sortBy == Ip)
            {
                // Numeric order puts .9 before .100. Missing addresses always go last.
                visible = visible.OrderBy(d => d.PrimaryIp == null)
                    .ThenBy(d => d.PrimaryIp == null ? 0L : (descending ? -1L : 1L) * U.IpToUint(d.PrimaryIp));
            }
            else if (sortBy >= 0)
                visible = descending ? visible.OrderByDescending(d => ValueOf(d, sortBy)) : visible.OrderBy(d => ValueOf(d, sortBy));

            updating = true;
            try
            {
                int index = 0, selected = -1;
                foreach (var d in visible)
                {
                    if (index == Rows.Count) { Rows.Add(); Rows[index].Height = RowHeight(); }
                    var row = Rows[index];
                    row.Tag = d;
                    for (int col = Ip; col <= Status; col++)
                    {
                        var value = ValueOf(d, col) ?? "—";
                        if ((string)row.Cells[col].Value != value) row.Cells[col].Value = value;
                    }
                    if (d.Key == selectedKey) selected = index;
                    index++;
                }
                while (Rows.Count > index) Rows.RemoveAt(Rows.Count - 1);
                if (selected < 0)
                {
                    CurrentCell = null;
                    ClearSelection();
                }
                else if (CurrentCell == null || CurrentCell.RowIndex != selected || !Rows[selected].Selected)
                    CurrentCell = Rows[selected].Cells[Ip];
                Selected = selected < 0 ? null : (Device)Rows[selected].Tag;
            }
            finally { updating = false; }
            // The grid only redraws a cell when its text changes, and tick cells have no text.
            // Redraw them so each tick moves with its device when rows re-sort.
            InvalidateColumn(Tick);
            DeviceChanged?.Invoke();
        }

        protected override void OnSelectionChanged(EventArgs e)
        {
            base.OnSelectionChanged(e);
            if (updating) return;
            Selected = SelectedRows.Count == 0 ? null : SelectedRows[0].Tag as Device;
            if (Selected != null) selectedKey = Selected.Key;
            DeviceChanged?.Invoke();
        }

        protected override void OnCellMouseDown(DataGridViewCellMouseEventArgs e)
        {
            base.OnCellMouseDown(e);
            if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.ColumnIndex == Tick) ToggleTick((Device)Rows[e.RowIndex].Tag);
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var row = Rows[e.RowIndex];
            CurrentCell = row.Cells[e.ColumnIndex];
            var device = (Device)row.Tag;
            var menu = MenuRenderer.CreateMenu();
            foreach (int col in new[] { e.ColumnIndex, Ip, Mac, Model, Maker, Status }.Where(c => c != Tick).Distinct())
            {
                string label = Columns[col].HeaderText, value = ValueOf(device, col);
                if (value != null) menu.Items.Add("Copy " + label, null, (s, args) => CopyRequested?.Invoke(value, label));
            }
            menu.Show(Cursor.Position);
        }

        // A duplicate IP shows its status in red. This runs just before each cell is drawn,
        // so the colour also follows a Dark/Light switch.
        protected override void OnCellFormatting(DataGridViewCellFormattingEventArgs e)
        {
            base.OnCellFormatting(e);
            if (e.RowIndex < 0 || e.ColumnIndex != Status) return;
            var device = Rows[e.RowIndex].Tag as Device;
            if (device != null && device.PrimaryIp != null && device.SameIpAs.Count > 0)
                e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Theme.Error;
        }

        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
        {
            base.OnCellPainting(e);
            // Our boxes and dots turn on smoothing. Put the drawing settings back after each cell,
            // or the grid smooths its thin row lines too and they come out half as bright.
            var settings = e.Graphics.Save();
            PaintCell(e);
            e.Graphics.Restore(settings);
        }

        void PaintCell(DataGridViewCellPaintingEventArgs e)
        {
            if (e.ColumnIndex == Tick) { PaintTick(e); return; }
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var rect = e.CellBounds;
            var g = e.Graphics;
            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            int col = e.ColumnIndex;
            bool stacked = (col == Model && !Columns[Maker].Visible) || (col == Ip && !Columns[Mac].Visible);
            if (stacked)
            {
                e.PaintBackground(e.ClipBounds, true);
                rect.Inflate(-Theme.S(10), -Theme.S(5));
                rect.Height /= 2;
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                Gfx.Text(g, (string)e.Value, e.CellStyle.Font, selected ? e.CellStyle.SelectionForeColor : Theme.Ink, rect, flags);
                rect.Y += rect.Height;
                var other = Rows[e.RowIndex].Cells[col == Model ? Maker : Mac];
                Gfx.Text(g, (string)other.Value, Theme.F(8.5f, monospace: col == Ip), Theme.Muted, rect, flags);
            }
            else e.Paint(e.ClipBounds, DataGridViewPaintParts.All);
            if (col == Status)
            {
                var device = (Device)Rows[e.RowIndex].Tag;
                var dot = device?.PrimaryIp == null ? Theme.Warning : device.SameIpAs.Count > 0 ? Theme.Error : Theme.Live;
                Gfx.Hq(g);
                Gfx.Dot(g, dot, rect.Left + Theme.S(12), rect.Top + rect.Height / 2, Theme.S(6));
            }
            e.Handled = true;
        }

        // The heading gets a tick only when every row shown is ticked.
        void PaintTick(DataGridViewCellPaintingEventArgs e)
        {
            var g = e.Graphics;
            e.PaintBackground(e.ClipBounds, e.RowIndex >= 0);
            bool on = e.RowIndex < 0
                ? Rows.Count > 0 && ShownKeys().All(ticked.ContainsKey)
                : ticked.ContainsKey(((Device)Rows[e.RowIndex].Tag).Key);

            int size = Theme.S(16);
            var box = new Rectangle(e.CellBounds.Left + (e.CellBounds.Width - size) / 2,
                                    e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size);
            Gfx.Hq(g);
            if (on)
            {
                Gfx.FillRound(g, Theme.Primary, box, Theme.S(3));
                Gfx.TextCenter(g, "\uE73E", Theme.Icon, Theme.OnPrimary, box);
            }
            else Gfx.StrokeRound(g, Theme.Muted, box, Theme.S(3), 1.5f * Theme.Scale);

            // The highlighted row's accent bar sits on the far left, which is now this column.
            if (e.RowIndex >= 0 && (e.State & DataGridViewElementStates.Selected) != 0)
                using (var brush = new SolidBrush(Theme.Accent))
                    g.FillRectangle(brush, e.CellBounds.Left, e.CellBounds.Top, Theme.S(3), e.CellBounds.Height);
            e.Handled = true;
        }
    }
}
